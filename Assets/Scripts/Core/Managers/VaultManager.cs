using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using AGame.Core;

/// <summary>
/// Owns every QuickPlayScene socket concern — pve:vault's subscribe/unsubscribe contract and the
/// live House-vault cache (cards + packs), plus listening on pve:card-lock/pve:quote/pve:create/
/// pve:game/pve:error — split out of QuickTableGroup1UI/QuickTableViewUI the same way LobbyManager
/// was split out of LobbyMainUI/CreateTableViewUI, so neither UI component wires raw
/// NetworkManager/PveSocketClient listeners directly. Emitting is still done by whichever UI
/// component triggers the action (EmitPveCardLock/EmitPveQuote/EmitPveCreatePrepare etc.) — only
/// listening is centralized here, mirroring LobbyManager's own split (it doesn't own
/// EmitPvpCreateTablePrepare either, just OnCreateTableResponse).
///
/// Plain AGame.Core.Singleton (not SingletonMono), same reasoning as LobbyManager's own doc
/// comment — everything here is exclusively used by QuickPlayScene UI, so no MonoBehaviour/
/// DontDestroyOnLoad object is needed. Initialize()/Shutdown() are explicit instance methods
/// guarded by _started, called from QuickPlayScene.Start()/OnDestroy() — pve:vault is the only
/// one of these with its own subscribe/unsubscribe contract (mirrors pvp:join-room); the rest
/// (card-lock/quote/create/game/error) are just listened on for the scene's lifetime, same as
/// LobbyManager listens on pvp:create-table/pvp:join-table/etc. without a subscribe step.
/// </summary>
public class VaultManager : Singleton<VaultManager>
{
    // Every card pve:vault's last snapshot/update told us about, keyed by mint — rebuilt wholesale
    // on {type:"state"}, patched in place on {type:"update"} (a delta, not a full resend) or a
    // pve:card-lock ack (a delta of one).
    private readonly Dictionary<string, PveVaultCard> _cards = new();

    // Every active set's Packs, flattened the same way _cards flattens Cards — only ever rebuilt
    // on {type:"state"} (a pack's own MintList doesn't change via {type:"update"}, which only
    // ever carries locked/lockedByMe deltas for individual cards).
    private readonly List<PveVaultPack> _packs = new();

    /// <summary>Raw card snapshot keyed by mint, kept live via pve:vault and pve:card-lock acks — QuickTableGroup1UI reads this directly instead of owning its own copy. Values are live references: a lock/release mutates a card's Locked/LockedByMe in place, visible to anyone already holding a reference to it.</summary>
    public IReadOnlyDictionary<string, PveVaultCard> Cards => _cards;

    /// <summary>Every PveVaultPack from the last {type:"state"} snapshot's active sets — QuickTableViewUI's Pack1/2/3 tabs read this to know what each tab represents.</summary>
    public IReadOnlyList<PveVaultPack> Packs => _packs;

    /// <summary>Fires whenever pve:vault's own card/pack data has just been (re)applied — a {type:"state"} snapshot, a {type:"update"} delta that actually changed something, or Shutdown's clear. QuickTableGroup1UI/QuickTableViewUI refresh their own displays off this instead of handling the raw socket payload themselves.</summary>
    public event Action OnVaultUpdated;

    /// <summary>Passthrough for pve:card-lock's ack, after this class has already applied its Locked/LockedByMe delta onto the matching Cards entry (see HandleCardLock) — QuickTableGroup1UI reacts to update its tile/OnCardToggled, same "cache already updated, UI just reacts" split as OnVaultUpdated.</summary>
    public event Action<PveCardLockAck> OnCardLockAck;

    /// <summary>Passthrough for pve:quote's response — see PveSocketClient.OnPveQuote. QuickTableViewUI keeps its own UI reaction (filling _userWinProbText/_houseWinProbText) subscribed to this.</summary>
    public event Action<PveQuoteResponse> OnQuoteResponse;

    /// <summary>Passthrough for pve:create's response — see PveSocketClient.OnPveCreate. QuickTableViewUI keeps its own UI reaction (building/signing/sending quick_play on "prepared", clearing selections on error) subscribed to this.</summary>
    public event Action<PveCreateResponse> OnCreateResponse;

    /// <summary>Passthrough for pve:game's push — see PveSocketClient.OnPveGame. QuickTableViewUI keeps its own UI reaction ("joined" closes the popup and fires OnPveMatchJoined) subscribed to this.</summary>
    public event Action<PveGameEvent> OnGameEvent;

    /// <summary>Passthrough for pve:error — shared shape for every pve:* handler (see PveErrorPayload's own doc comment). Always logged (covers failures with no dedicated UI surface) and also passed through — QuickTableViewUI is the sole subscriber, surfacing every pve:* rejection as one generic toast (same shape as LobbySceneUI's own pvp:error handling) rather than each QuickTableGroup1UI/QuickTableGroup2UI reacting individually.</summary>
    public event Action<PveErrorPayload> OnError;

    private bool _started;

    /// <summary>Wires every pve:* listener and sends pve:vault's subscribe. No-ops if already started (idempotent, since VaultManager itself persists across QuickPlayScene visits even though its subscriptions shouldn't).</summary>
    public void Initialize()
    {
        if (_started) return;

        if (!NetworkManager.HasInstance)
        {
            GameLog.LogWarning("[VaultManager] No NetworkManager — vault data unavailable.");
            return;
        }

        _started = true;

        PveSocketClient.OnPveVault(HandlePveVault);
        NetworkManager.Instance.RegisterSubscription(SocketEvents.PveVault, PveSocketClient.EmitPveVaultSubscribe);
        PveSocketClient.OnPveCardLock(HandleCardLock);
        PveSocketClient.OnPveQuote(payload => OnQuoteResponse?.Invoke(payload));
        PveSocketClient.OnPveCreate(payload => OnCreateResponse?.Invoke(payload));
        PveSocketClient.OnPveGame(payload => OnGameEvent?.Invoke(payload));
        PveSocketClient.OnPveError(HandlePveError);
    }

    /// <summary>Tears down pve:vault's subscribe/unsubscribe contract (mirrors LobbyManager.Shutdown — an explicit unsubscribe emit, not just dropping the resubscribe-on-reconnect registration) and stops listening on the plain request/response events, then clears the cached cards/packs so a stale snapshot from this visit doesn't leak into the next one. No-ops if never started.</summary>
    public void Shutdown()
    {
        if (!_started) return;
        _started = false;

        if (NetworkManager.HasInstance)
        {
            NetworkManager.Instance.UnregisterSubscription(SocketEvents.PveVault);
            PveSocketClient.EmitPveVaultUnsubscribe();
            NetworkManager.Instance.Off(SocketEvents.PveVault);
            NetworkManager.Instance.Off(SocketEvents.PveCardLock);
            NetworkManager.Instance.Off(SocketEvents.PveQuote);
            NetworkManager.Instance.Off(SocketEvents.PveCreate);
            NetworkManager.Instance.Off(SocketEvents.PveGame);
            NetworkManager.Instance.Off(SocketEvents.PveError);
        }

        _cards.Clear();
        _packs.Clear();
        OnVaultUpdated?.Invoke();
    }

    /// <summary>
    /// Applies a pve:card-lock {action:"cancel"} to the cache immediately, without waiting for the
    /// server's own "cancelled" ack or the paired pve:vault delta — every card this user holds
    /// drops to Locked=false/LockedByMe=false, mirroring HandleCardLock's "released" case but for
    /// the whole selection at once.
    ///
    /// Needed because the emit is fire-and-forget while the caller
    /// (QuickTableGroup1UI.ResetSelections) goes on to re-render synchronously: without this the
    /// cache still reports every one of those mints as LockedByMe, so the re-render re-checks the
    /// tiles and ReconcileHouseSelection reads the just-cleared _lockedByMeMints baseline as a
    /// *fresh lock*, refilling the House preview one frame after clearing it — then clearing it a
    /// third time once the real delta lands.
    ///
    /// Deliberately does NOT raise OnVaultUpdated: the only caller re-renders itself immediately
    /// afterwards, and firing here would re-enter that same refresh mid-reset.
    /// </summary>
    public void MarkMyLocksReleasedLocally()
    {
        foreach (var card in _cards.Values)
        {
            if (card.LockedByMe != true) continue;

            card.Locked = false;
            card.LockedByMe = false;
            card.LockedByName = null;
        }
    }

    /// <summary>Resolves a pack's MintList against the last known vault card data — mints not currently known (e.g. a stale pack referencing a card that's since left the vault) are silently skipped rather than producing a null entry.</summary>
    public List<CardTileData> GetCardsForMints(IEnumerable<string> mints)
    {
        var result = new List<CardTileData>();
        foreach (var mint in mints ?? Array.Empty<string>())
        {
            if (!string.IsNullOrEmpty(mint) && _cards.TryGetValue(mint, out var card))
                result.Add(ToCardTileData(card));
        }

        return result;
    }

    /// <summary>Shared mapping from the raw pve:vault card shape to the display-layer CardTileData — used by GetCardsForMints and by QuickTableGroup1UI's own tile rendering, so both read the same field mapping, including Lock/LockByMe (CardTileData.Lock's own doc comment). BackImageUrl/CollectionAddress/MetadataUrl/CardDetailData.Category mirror CardDataCache.MapBagCards' own BagCard mapping — same BagCard-style fields, just sourced from PveVaultCard.</summary>
    public static CardTileData ToCardTileData(PveVaultCard card) => new()
    {
        Name = card.Name,
        ImageUrl = card.ImageUrl,
        BackImageUrl = card.Files?.Count > 1 ? card.Files[1] : null,
        TokenId = card.Mint,
        CollectionAddress = card.CollectionAddress,
        MetadataUrl = card.MetadataUrl,
        CardDetailData = new CardDetailData { InsuredValue = card.InsuredValue, Category = card.Category },
        Lock = card.Locked == true,
        LockByMe = card.LockedByMe == true,
        LockedByName = card.LockedByName,
    };

    /// <summary>pve:vault's response — {type:"state"} is a full snapshot (rebuild _cards/_packs from every active set), {type:"update"} is a delta (patch just the named cards' locked/lockedByMe in place).</summary>
    private void HandlePveVault(PveVaultEvent evt)
    {
        if (evt == null) return;

        GameLog.Log($"[VaultManager] {SocketEvents.PveVault} <- {JsonConvert.SerializeObject(evt)}");

        switch (evt.Type)
        {
            case "state":
                _cards.Clear();
                _packs.Clear();
                foreach (var set in evt.Sets ?? new List<PveVaultSet>())
                {
                    if (set == null || !set.Active) continue;
                    foreach (var card in set.Cards ?? new List<PveVaultCard>())
                    {
                        if (string.IsNullOrEmpty(card?.Mint)) continue;
                        _cards[card.Mint] = card;
                    }

                    foreach (var pack in set.Packs ?? new List<PveVaultPack>())
                    {
                        if (pack != null) _packs.Add(pack);
                    }
                }

                OnVaultUpdated?.Invoke();
                break;

            case "update":
                bool changed = false;
                foreach (var delta in evt.Cards ?? new List<PveVaultCard>())
                {
                    if (string.IsNullOrEmpty(delta?.Mint) || !_cards.TryGetValue(delta.Mint, out var existing))
                        continue;

                    // Only overwrite what the delta actually carried. A "update" delta is
                    // documented as {mint, locked, lockedByMe} (see the PvE integration doc's
                    // own pve:vault section) — lockedByName isn't in it at all, and a delta
                    // that omits a field must not be read as "this field is now false/null":
                    // assigning verbatim would silently drop a card's locker name on every
                    // broadcast, and (worse) flip a still-held card to "not locked by me",
                    // which QuickTableGroup1UI.ReconcileHouseSelection would then relay
                    // onward as a confirmed release.
                    existing.Locked = delta.Locked ?? existing.Locked;
                    existing.LockedByMe = delta.LockedByMe ?? existing.LockedByMe;
                    existing.LockedByName = delta.LockedByName ?? existing.LockedByName;
                    changed = true;
                }

                if (changed) OnVaultUpdated?.Invoke();
                break;
        }
    }

    /// <summary>pve:card-lock's ack — applies its Locked/LockedByMe delta onto the matching Cards entry (mirrors HandlePveVault's own {type:"update"} case, just for a single mint) before passing it through OnCardLockAck. "cancelled" (a release-all) has no single mint to apply, so it only ever reaches subscribers via OnCardLockAck for them to react to as they see fit (QuickTableGroup1UI.ResetSelections already applies that visually itself before this would even arrive).</summary>
    private void HandleCardLock(PveCardLockAck ack)
    {
        GameLog.Log($"[VaultManager] {SocketEvents.PveCardLock} <- {JsonConvert.SerializeObject(ack)}");

        if (ack?.Mint != null && _cards.TryGetValue(ack.Mint, out var card))
        {
            switch (ack.Type)
            {
                case "locked":
                    card.Locked = true;
                    card.LockedByMe = true;
                    break;
                case "released":
                    card.Locked = false;
                    card.LockedByMe = false;
                    break;
            }
        }

        OnCardLockAck?.Invoke(ack);
    }

    /// <summary>pve:error — listen-only, shared shape with pvp:error/game:error. Always logged (covers PvE failures with no dedicated UI surface) and also passed through OnError for whichever UI reaction actually applies.</summary>
    private void HandlePveError(PveErrorPayload error)
    {
        GameLog.LogError($"[VaultManager] {SocketEvents.PveError} <- {error?.Code} {error?.Message}");
        OnError?.Invoke(error);
    }
}
