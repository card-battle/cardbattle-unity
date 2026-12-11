using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using AGame.Core;

/// <summary>
/// Owns the entire "Bag" socket domain for the app session — bag:state's subscribe lifecycle
/// plus bag:deposit/bag:withdraw response listening — previously duplicated/scattered across
/// PocketPopup, CreateTableViewUI (both handled bag:state independently) and ProcessPocketViewUI
/// (bag:deposit/bag:withdraw, wired per-Show/Hide). SingletonMono, self-instantiating like
/// CardDataCache — whichever UI touches BagManager.Instance first spins it up; from then on it
/// lives for the app's lifetime same as NetworkManager/CardDataCache.
///
/// bag:state has an actual subscribe/unsubscribe contract server-side, so it's wired via
/// NetworkManager.RegisterSubscription — invokeImmediately:false here, since PocketPopup,
/// CreateTableViewUI and JoinTableViewUI (ResubscribeBagState below) already own firing the
/// initial subscribe from their own OnEnable, whichever of them opens first and self-instantiates
/// this singleton; this registration exists purely so a later reconnect still replays it
/// automatically, from whichever scene happens to be active at the time (NetworkManager itself is
/// the persistent singleton doing the replaying, see RegisterSubscription's doc comment) — never
/// unsubscribed.
/// bag:deposit/bag:withdraw have no such contract — they're plain request/response event names
/// where Off() only affects local listening, never the server — so those are also just wired
/// once in Awake with the same lifetime as this singleton.
///
/// This replaces the old per-popup subscribe-on-OnEnable/unsubscribe-on-OnDisable pattern, which
/// had a real bug: two concurrently-open bag:state consumers shared one
/// NetworkManager._subscriptions entry keyed by SocketEvents.BagState, so whichever popup closed
/// first would call EmitBagStateUnsubscribe() and silently cut off the other still-open one.
/// </summary>
public class BagManager : SingletonMono<BagManager>
{
    /// <summary>bag:state's current in-flight deposit/withdraw operation (null if none) — updated unconditionally from every payload, same as PocketPopup used to track it locally. Mostly read on-demand (e.g. PocketPopup.OpenPickerOrConfirmActiveOperation) rather than pushed, since it's usually only needed at click-time — but see OnActiveOperationRefreshed for the one case (checking right after a popup opens) that can't just read this synchronously, since the response hasn't necessarily arrived yet.</summary>
    public BagOperation ActiveOperation { get; private set; }

    /// <summary>Fires every time bag:state responds (state/update/error alike) and ActiveOperation has just been refreshed to match — lets a caller react to a specific ResubscribeBagState's response instead of reading ActiveOperation synchronously right after firing it, which can't see a response that hasn't arrived yet (e.g. PocketPopup.ShowAsync prompting for a leftover in-progress operation the moment its popup opens).</summary>
    public event Action OnActiveOperationRefreshed;

    /// <summary>Passthrough for bag:deposit's response — see BagSocketClient.OnBagDeposit. Wired once in Awake instead of per-popup Show/Hide, since Off() here only affects local listening, not any server-side subscription.</summary>
    public event Action<BagDepositResponse> OnBagDeposit;

    /// <summary>Passthrough for bag:withdraw's response — see BagSocketClient.OnBagWithdraw.</summary>
    public event Action<BagWithdrawResponse> OnBagWithdraw;

    /// <summary>
    /// Every mint this session's bag:state has told us about, full raw snapshot regardless of
    /// status — independent of CardDataCache.BagCardData, which (see CardDataCache.SetBagCardData)
    /// deliberately excludes "claimable"/"pending_deposit" cards from what it displays/stores.
    /// ApplyBagCardDelta's "update" push only ever carries what actually changed, so it has to
    /// reconstruct the full picture by upserting/removing against *something* that remembers
    /// every mint bag:state has ever mentioned — reading CardDataCache.BagCardData for that would
    /// silently lose track of any excluded mint the moment SetBagCardData drops it, so an
    /// unrelated later delta would look like that mint just vanished (e.g. a still-pending
    /// deposit misread as cancelled). Reset wholesale by ApplyBagStateSnapshot on every full
    /// "state" push (that's always the authoritative complete picture); ApplyBagCardDelta only
    /// ever upserts/removes individual entries.
    /// </summary>
    private readonly Dictionary<string, CardTileData> _bagCardsByMint = new();

    protected override void Awake()
    {
        base.Awake();

        if (!NetworkManager.HasInstance)
        {
            GameLog.LogWarning("[BagManager] No NetworkManager — bag data unavailable.");
            return;
        }

        BagSocketClient.OnBagState(HandleBagState);
        NetworkManager.Instance.RegisterSubscription(SocketEvents.BagState,
            () => BagSocketClient.EmitBagStateSubscribe(), invokeImmediately: false);

        BagSocketClient.OnBagDeposit(payload => OnBagDeposit?.Invoke(payload));
        BagSocketClient.OnBagWithdraw(payload => OnBagWithdraw?.Invoke(payload));
    }

    /// <summary>Re-sends bag:state's subscribe message on demand — called from PocketPopup's ShowAsync and CreateTableViewUI/JoinTableViewUI's OnEnable, every time any of those popups opens, including the very first (Awake's RegisterSubscription above deliberately skips its own immediate-fire via invokeImmediately:false, so this is the only thing that sends the initial subscribe — avoids double-firing back to back on first open). A no-op if there's no NetworkManager yet.</summary>
    public void ResubscribeBagState()
    {
        if (!NetworkManager.HasInstance) return;
        BagSocketClient.EmitBagStateSubscribe();
    }

    /// <summary>bag:state's "state" snapshot -> CardDataCache.BagCardData (full replace), "update" push -> incremental ChangedCards/RemovedMints delta — moved here from PocketPopup/CreateTableViewUI, which both duplicated this handling. Ignores the "unsubscribed" ack.</summary>
    private void HandleBagState(BagStatePayload payload)
    {
        if (payload == null) return;

        GameLog.Log($"[BagManager] bag:state <- {JsonConvert.SerializeObject(payload)}");

        ActiveOperation = payload.ActiveOperation;
        OnActiveOperationRefreshed?.Invoke();

        switch (payload.Type)
        {
            case "state":
                ApplyBagStateSnapshot(payload.Cards);
                break;
            case "update":
                ApplyBagCardDelta(payload.ChangedCards, payload.RemovedMints);
                break;
            case "error":
                GameLog.LogWarning(
                    $"[BagManager] bag:state error ({payload.Action}): {payload.Code} {payload.Message}");
                break;
        }
    }

    /// <summary>bag:state's "state" snapshot — maps via CardDataCache.MapBagCards, resets _bagCardsByMint wholesale to match (it's a full authoritative picture, same as this resets CardDataCache's own BagCardData), then replaces BagCardData wholesale (which fires CardDataCache.OnBagCardDataChanged for every reactive consumer).</summary>
    private void ApplyBagStateSnapshot(List<BagCard> cards)
    {
        var mapped = CardDataCache.Instance.MapBagCards(cards);

        _bagCardsByMint.Clear();
        foreach (var card in mapped)
        {
            if (!string.IsNullOrEmpty(card?.TokenId)) _bagCardsByMint[card.TokenId] = card;
        }

        CardDataCache.Instance.SetBagCardData(mapped);
    }

    /// <summary>bag:state's "update" push — upserts ChangedCards and drops RemovedMints against _bagCardsByMint (this manager's own full-picture accumulator, not CardDataCache.BagCardData — see that field's doc comment for why), same reuse-by-mint convention as the full "state" snapshot.</summary>
    private void ApplyBagCardDelta(List<BagCard> changedCards, List<string> removedMints)
    {
        bool hasChanges = changedCards is { Count: > 0 };
        bool hasRemovals = removedMints is { Count: > 0 };
        if (!hasChanges && !hasRemovals) return;

        if (hasRemovals)
        {
            foreach (var mint in removedMints) _bagCardsByMint.Remove(mint);
        }

        if (hasChanges)
        {
            var mappedChanges = CardDataCache.Instance.MapBagCards(changedCards);
            foreach (var mapped in mappedChanges) _bagCardsByMint[mapped.TokenId] = mapped;
        }

        CardDataCache.Instance.SetBagCardData(_bagCardsByMint.Values.ToList());
    }
}
