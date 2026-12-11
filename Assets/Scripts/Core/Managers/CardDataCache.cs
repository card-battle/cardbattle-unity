using System;
using System.Collections.Generic;
using AGame.Core;
using Cysharp.Threading.Tasks;
using UnityEngine;

/// <summary>
/// Session-wide registry of every CardTileData seen so far, keyed by TokenId (the asset's
/// on-chain id/mint — see CardTileData.TokenId), plus the owner-scoped WalletCardData/
/// BagCardData lists themselves — moved here from GameManager since both are "which
/// CardTileData do we currently have" state, not session/auth/profile state. The by-TokenId
/// dictionary accumulates across every source that hands it cards — currently only
/// SetWalletCardData/SetBagCardData; opponents' cards (rendered directly from match-event
/// payloads by PvpBattleUI/LobbyTableUI, not through this cache) still never enter it — and is
/// never pruned. WalletCardData is replaced wholesale on every chain fetch (SetWalletCardData);
/// BagCardData is instead maintained incrementally by SetBagCardData moving individual cards
/// between the two lists as each one's own CardTileData.ListType changes, which is also what
/// keeps a card mid-deposit ("pending_deposit") on WalletCardData instead of BagCardData — see
/// SetBagCardData's own doc comment.
///
/// SingletonMono like GameManager: self-instantiating (no GameObject needs placing in any
/// particular scene) and survives scene loads, since both Home and Lobby need it.
/// </summary>
public class CardDataCache : SingletonMono<CardDataCache>
{
    [Tooltip(
        "Card data (name/price/image) from the most recent GetAssetsByOwner call, already trimmed to what the game needs. Read-only from other scripts.")]
    [SerializeField]
    private List<CardTileData> _walletCardData;

    [Tooltip(
        "Card data for PocketPopup's Bag tab (BagViewUI), mirroring _walletCardData's shape for the wallet tab. Set from PocketPopup's bag:state subscription (see SetBagCardData) — BagViewUI reads it.")]
    [SerializeField]
    private List<CardTileData> _bagCardData;

    private readonly Dictionary<string, CardTileData> _cardsByTokenId = new();

    // Guards StartWalletAssetsRefetch against overlapping calls — OnApplicationPause(false)
    // and OnApplicationFocus(true) commonly both fire on the same resume.
    private bool _isRefetchingWalletAssets;

    // Whether the in-flight refetch (if any) should be showing loading/a failure popup — starts
    // as whatever the call that kicked it off passed, but StartWalletAssetsRefetch can flip this
    // true mid-flight (see its own doc comment) if a "loud" caller (RefetchWalletAssets) shows up
    // while a silent background-stale refetch is still running, so that caller's expected
    // loading/error feedback isn't just dropped on the floor.
    private bool _refetchShowLoading;

    // The RefetchWalletAssets caller's own close action (e.g. PocketPopup.Hide) — invoked if the
    // failure popup gets closed instead of retried (see RefetchWalletAssetsAsync's catch), so
    // that view doesn't sit open on a card list it knows failed to refresh. Only ever set by a
    // "loud" (showLoading true) caller; a silent background-stale refetch has no view to close.
    private Action _refetchOnClose;

    // Stamped by OnApplicationPause/Focus's "going to background" branch, cleared once
    // RefetchWalletAssetsIfBackgroundStale consumes it on the matching resume.
    private DateTime? _backgroundedAtUtc;

    // The currently in-flight refetch, if any — .Preserve()d so it can be awaited more than once
    // (a "loud" caller piggybacking on an already-running silent refetch awaits the same task the
    // original caller is awaiting). Callers that just want to sequence work after a refetch
    // settles (e.g. PocketPopup fetching SOL balance only once wallet assets are done, instead of
    // racing UIManager's loading overlay against it) should await RefetchWalletAssets's own
    // returned UniTask rather than assuming it's fire-and-forget.
    private UniTask _walletAssetsRefetchTask = UniTask.CompletedTask;

    public List<CardTileData> WalletCardData => _walletCardData;
    public List<CardTileData> BagCardData => _bagCardData;
    public IReadOnlyDictionary<string, CardTileData> AllCards => _cardsByTokenId;

    /// <summary>Raised whenever WalletCardData changes (SetWalletCardData or Clear). Subscribers get the new list (null after Clear).</summary>
    public event Action<List<CardTileData>> OnWalletCardDataChanged;

    /// <summary>Raised whenever BagCardData changes (SetBagCardData or Clear). Subscribers get the new list (null after Clear) — lets BagViewUI/TableCardViewUI refresh reactively instead of a caller having to call SetData() on every view manually.</summary>
    public event Action<List<CardTileData>> OnBagCardDataChanged;

    /// <summary>
    /// Wallet cards fetched straight from the chain render as CardTileState.Available (see
    /// CardTile.SetState) unless mid-deposit: pending_deposit is deliberately left untouched here
    /// rather than reset, since a card mid-deposit is still genuinely wallet-owned on-chain until
    /// its transaction actually confirms (see SetBagCardData) — a fresh chain fetch would still
    /// legitimately return it, and this must not stomp on that in-flight tag just because a
    /// background refetch (RefetchWalletAssetsIfBackgroundStale) happened to race with it.
    /// CardTileData.ReuseOrUpdate is what makes that safe: it never touches Status/ListType for a
    /// reused instance, only the on-chain-sourced fields (see its own doc comment), so this only
    /// needs to stamp ListType = Wallet — the one thing this fetch path is actually authoritative
    /// for — rather than also touching Status itself.
    /// </summary>
    public void SetWalletCardData(List<CardTileData> cardData)
    {
        if (cardData != null)
        {
            foreach (var card in cardData)
            {
                if (card != null) card.ListType = CardListType.Wallet;
            }
        }

        _walletCardData = cardData;
        Merge(_walletCardData);
        OnWalletCardDataChanged?.Invoke(_walletCardData);
    }

    /// <summary>
    /// Same shape as SetWalletCardData but for BagViewUI's tab, including the push (see
    /// OnBagCardDataChanged, always fired — every bag:state push is worth a reactive re-check
    /// even if this particular call moved nothing) — BagViewUI/TableCardViewUI's Bag mode both
    /// refresh reactively off it instead of a caller (BagManager's bag:state handling,
    /// FakeCardDataMenu) having to call SetData() on every view manually. Every caller already
    /// hands this the full authoritative bag-domain list straight from the server (see
    /// BagManager's own _bagCardsByMint accumulator, which always reconstructs the complete
    /// picture rather than just this round's delta).
    ///
    /// Each card's own ListType decides which of the two lists it lives in — "claimable" (pot
    /// cards from an unclaimed match, not bag inventory) means neither; "pending_deposit" means
    /// Wallet, status and all, rather than Bag, so it reads better staying visible (with
    /// CardTile's Deposit badge) in the Wallet tab it came from than disappearing until the
    /// deposit actually confirms; everything else means Bag. A card whose incoming ListType
    /// differs from what it's currently tagged with gets moved between the two cached lists
    /// directly (see MoveCard) — this replaces what used to be whole-list mint-set diffing
    /// (addedToBag/removedFromBag) with a single per-card check, and as a side effect keeps both
    /// lists' existing ordering stable across a push instead of re-deriving it from
    /// BagManager's own Dictionary (whose enumeration order isn't guaranteed once entries are
    /// added/removed repeatedly over a session) — PocketViewUI.RebuildCardGrid/
    /// TableCardViewUI.SetData rely on that stability to skip redundant CardTile.SetData calls.
    ///
    /// Two cases a plain per-card pass over cardData can't catch, since both drop a mint from the
    /// payload entirely via RemovedMints rather than advancing it to some other status still
    /// present in cardData, so neither ever reaches the loop below at all:
    /// - A deposit that gets cancelled (bag:state's "operation_cancelled" update reason — see
    ///   BagStatePayload's doc comment). Caught by scanning WalletCardData itself for any card
    ///   still flagged "pending_deposit" whose mint isn't anywhere in this push's raw mints —
    ///   reset back to a plain wallet card.
    /// - A card that leaves the bag domain entirely (most commonly a confirmed withdraw —
    ///   "withdraw_confirmed") rather than just changing status. Caught by scanning BagCardData
    ///   itself the same way — any card still in it whose mint isn't in this push's raw mints
    ///   gets its Status cleared and ListType flipped back to Wallet, so it's actually available
    ///   there again instead of lingering in BagCardData forever with a stale status.
    /// </summary>
    public void SetBagCardData(List<CardTileData> cardData)
    {
        var rawMints = MintsOf(cardData);
        var wallet = _walletCardData != null ? new List<CardTileData>(_walletCardData) : new List<CardTileData>();
        var bag = _bagCardData != null ? new List<CardTileData>(_bagCardData) : new List<CardTileData>();
        bool walletChanged = false;

        if (cardData != null)
        {
            foreach (var card in cardData)
            {
                if (card == null) continue;

                CardListType? target = card.Status switch
                {
                    "claimable" => null,
                    "pending_deposit" => CardListType.Wallet,
                    _ => CardListType.Bag,
                };

                if (card.ListType == target) continue;

                walletChanged |= MoveCard(card, target, wallet, bag);
            }

            Merge(cardData);
        }

        foreach (var card in wallet)
        {
            if (card?.Status == "pending_deposit" && !rawMints.Contains(card.TokenId))
            {
                card.SetStatus(null);
                walletChanged = true;
            }
        }

        foreach (var card in new List<CardTileData>(bag))
        {
            if (card == null || rawMints.Contains(card.TokenId)) continue;

            card.SetStatus(null);
            walletChanged |= MoveCard(card, CardListType.Wallet, wallet, bag);
        }

        _bagCardData = bag;
        if (walletChanged) _walletCardData = wallet;

        OnBagCardDataChanged?.Invoke(_bagCardData);
        if (walletChanged) OnWalletCardDataChanged?.Invoke(_walletCardData);
    }

    /// <summary>
    /// Removes card from whichever of wallet/bag its own (pre-update) ListType says it's
    /// currently in, sets ListType to target, then adds it to whichever of wallet/bag target
    /// says it belongs in now — null on either side just means "neither list" (e.g. a
    /// newly-registered card with no ListType yet, or "claimable" as a target). Returns whether
    /// the wallet list specifically was touched (added to or removed from), since BagCardData's
    /// own OnBagCardDataChanged always fires regardless (see SetBagCardData) but
    /// OnWalletCardDataChanged doesn't.
    /// </summary>
    private static bool MoveCard(CardTileData card, CardListType? target, List<CardTileData> wallet,
        List<CardTileData> bag)
    {
        bool walletTouched = false;

        if (card.ListType == CardListType.Wallet) walletTouched |= wallet.Remove(card);
        else if (card.ListType == CardListType.Bag) bag.Remove(card);

        card.ListType = target;

        if (target == CardListType.Wallet)
        {
            wallet.Add(card);
            walletTouched = true;
        }
        else if (target == CardListType.Bag) bag.Add(card);

        return walletTouched;
    }

    /// <summary>
    /// Builds the CardTileData list PocketPopup's bag:state handling feeds into SetBagCardData,
    /// for both the full "state" snapshot and the "update" push's ChangedCards. If AllCards
    /// already has this TokenId, that exact instance is reused with just its Status updated
    /// (bumping Version only if it actually changed — same "mutate in place" contract as
    /// ReuseOrUpdate, so a render loop diffing Version still notices) — a partial "update" delta
    /// can omit BagCard's own Name/ImageUrl/etc entirely
    /// ([JsonProperty(NullValueHandling.Ignore)] on BagCard.Name), so trusting them over the
    /// already-cached copy would silently blank already-good data. A mint never seen before has
    /// no cached copy to preserve, so it's built straight from this BagCard's own fields —
    /// bag:state now carries full display data (Name/ImageUrl/CollectionAddress/InsuredValue,
    /// plus BackImageUrl via Files[1]) itself, no separate WalletAssetService fetch needed.
    /// Cards with no Mint are skipped.
    /// Output preserves cards' original order.
    /// </summary>
    public List<CardTileData> MapBagCards(List<BagCard> cards)
    {
        if (cards == null) return new List<CardTileData>();

        var mapped = new List<CardTileData>(cards.Count);

        foreach (var card in cards)
        {
            if (string.IsNullOrEmpty(card?.Mint)) continue;

            if (_cardsByTokenId.TryGetValue(card.Mint, out var previous))
            {
                previous.SetStatus(card.Status);
                mapped.Add(previous);
                continue;
            }

            var fresh = new CardTileData
            {
                Name = card.Name,
                ImageUrl = card.ImageUrl,
                BackImageUrl = card.Files?.Count > 1 ? card.Files[1] : null,
                TokenId = card.Mint,
                CollectionAddress = card.CollectionAddress,
                Status = card.Status,
                // Grading/Population/Vault/etc. aren't part of bag:state's own payload (only
                // InsuredValue/Category are) — left set here so CardDetailUI.Show() knows this
                // card still needs its off-chain metadata JSON fetched (see
                // FetchBagCardMetadataDetail/CardTileData.ApplyMetadataDetail) the first time its
                // detail view is opened, rather than fetching it for every bag card up front
                // whether or not it's ever viewed.
                MetadataUrl = card.MetadataUrl,
                CardDetailData = new CardDetailData
                {
                    InsuredValue = card.InsuredValue,
                    Category = card.Category,
                },
            };

            Merge(new[] { fresh });
            mapped.Add(fresh);
        }

        return mapped;
    }

    /// <summary>
    /// GETs metadataUrl (an arbitrary off-chain URI, e.g. a bag card's own MetadataUrl — not a
    /// backend REST endpoint) and parses its "attributes" list into a CardDetailData, the same
    /// way HeliusService.BuildAttributeLookup/SolanaNft.FetchOneNft do for on-chain assets.
    /// Called by CardDetailUI.Show() the first time a bag card's detail view opens (see
    /// CardTileData.MetadataUrl). Returns null (swallowing the error) on any fetch/parse failure
    /// (bad URL, unreachable host, malformed JSON) — the caller just leaves MetadataUrl set so
    /// the next open retries, rather than the card losing its InsuredValue/Category or crashing.
    /// </summary>
    public async UniTask<CardDetailData> FetchBagCardMetadataDetail(string metadataUrl)
    {
        if (string.IsNullOrEmpty(metadataUrl)) return null;

        BagCardMetadataJson metadata;
        try
        {
            metadata = await RestHelper.GetJson<BagCardMetadataJson>(metadataUrl);
        }
        catch (Exception e)
        {
            GameLog.LogWarning($"[CardDataCache] Failed to fetch bag card metadata from {metadataUrl}: {e.Message}");
            return null;
        }

        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (metadata?.attributes != null)
        {
            foreach (var attribute in metadata.attributes)
            {
                if (!string.IsNullOrEmpty(attribute.trait_type) && !attributes.ContainsKey(attribute.trait_type))
                    attributes[attribute.trait_type] = attribute.value;
            }
        }

        return CardDetailData.FromAttributeLookup(attributes, "Solana");
    }

    private static HashSet<string> MintsOf(List<CardTileData> cards)
    {
        var mints = new HashSet<string>();
        if (cards == null) return mints;

        foreach (var card in cards)
        {
            if (!string.IsNullOrEmpty(card?.TokenId)) mints.Add(card.TokenId);
        }

        return mints;
    }

    /// <summary>Upserts every card in cards into the by-TokenId registry, overwriting any previous entry for the same TokenId. Cards with no TokenId are skipped. AllCards itself (not a separate rebuilt lookup) is what HeliusService/SolanaNft read for their reuse-if-unchanged previous-fetch check — see CardTileData.DeepEqual.</summary>
    public void Merge(IEnumerable<CardTileData> cards)
    {
        if (cards == null) return;

        foreach (var card in cards)
        {
            if (string.IsNullOrEmpty(card?.TokenId)) continue;

            _cardsByTokenId[card.TokenId] = card;
        }
    }

    /// <summary>Looks up a single previously-merged card by TokenId. Returns null if never seen (or tokenId is null/empty) rather than throwing — callers (e.g. LobbyTable rendering an opponent's card stack) should treat that as "not loaded yet", not an error.</summary>
    public CardTileData GetByTokenId(string tokenId)
    {
        if (string.IsNullOrEmpty(tokenId)) return null;
        return _cardsByTokenId.GetValueOrDefault(tokenId);
    }

    /// <summary>
    /// Separate from NetworkManager's own OnApplicationPause/OnApplicationFocus (which only
    /// reconnects the socket if it actually dropped — see NetworkManager.ReconnectIfNeeded): a
    /// wallet's cards can change on-chain (claimed, sold, transferred elsewhere) while this app
    /// was backgrounded even if the socket connection survived, so this refetches unconditionally
    /// on every resume instead of piggybacking on the reconnect signal.
    ///
    /// Safe to leave enabled in the Editor (unlike a plain "refetch on every resume"): in the
    /// Editor, OnApplicationFocus/Pause track the Game View window's focus, not real app
    /// backgrounding, so clicking into the Console/Inspector/Scene view (or alt-tabbing away and
    /// back) fires these just as much as an actual resume would — but RefetchWalletAssetsIfBackgroundStale's
    /// GameManager.WalletCacheTimeSeconds gate means that only actually triggers a refetch if the
    /// window sat unfocused for that long, not on every quick blip, so this doubles as a way to test
    /// the background-refetch path in the Editor by leaving it unfocused for a while. Both Pause and
    /// Focus are kept on device: OEMs aren't fully consistent about firing one vs. the other for
    /// every kind of interruption (e.g. handing off to an external wallet app to sign a tx).
    /// </summary>
    private void OnApplicationPause(bool pauseStatus)
    {
        if (pauseStatus) _backgroundedAtUtc = DateTime.UtcNow;
        else RefetchWalletAssetsIfBackgroundStale();
    }

    private void OnApplicationFocus(bool hasFocus)
    {
        if (hasFocus) RefetchWalletAssetsIfBackgroundStale();
        else _backgroundedAtUtc = DateTime.UtcNow;
    }

    /// <summary>
    /// Kicks off a wallet-asset refetch (see RefetchWalletAssetsAsync, which shows UIManager's
    /// loading overlay for the duration — same as LoginScene's own wallet fetch step) off an app
    /// resume/refocus (see OnApplicationPause/Focus above), but only if the app was actually
    /// backgrounded for at least GameManager.WalletCacheTimeSeconds (see GameConfig) — not just
    /// however long it's been since the last refetch while sitting in the foreground the whole
    /// time. _backgroundedAtUtc is stamped
    /// by the "going to background" branch of OnApplicationPause/Focus and cleared here so a
    /// short foreground blip in between two resumes doesn't get double-counted.
    ///
    /// Also gated on GameManager.CurrentState being Home/Lobby/Game/QuickPlay: LoginScene hasn't populated
    /// UserProfile.WalletAddress yet (StartWalletAssetsRefetch's own check would no-op anyway,
    /// but there's nothing meaningful to refresh before login regardless), so a resume/refocus
    /// while still on Login just leaves _backgroundedAtUtc set rather than clearing it — the full
    /// backgrounded duration still counts once state actually advances and this fires again.
    /// </summary>
    private void RefetchWalletAssetsIfBackgroundStale()
    {
        if (_backgroundedAtUtc == null) return;

        if (!GameManager.HasInstance) return;
        var state = GameManager.Instance.CurrentState;
        if (state != GameManager.GameState.Home && state != GameManager.GameState.Lobby &&
            state != GameManager.GameState.Game && state != GameManager.GameState.QuickPlay)
            return;

        var backgroundFor = DateTime.UtcNow - _backgroundedAtUtc.Value;
        _backgroundedAtUtc = null;
        if (backgroundFor.TotalSeconds < GameManager.Instance.WalletCacheTimeSeconds) return;

        // Silent: the player never asked for this one (it's just a resume-triggered background
        // refresh), so no loading overlay — see RefetchWalletAssets for the force-refetch path
        // that does show one.
        StartWalletAssetsRefetch(showLoading: false, onClose: null).Forget();
    }

    /// <summary>
    /// Force-refetches wallet assets unconditionally, ignoring any cooldown — called by views
    /// that display wallet cards on open, via GameManager.RefetchSolBalanceThenWalletAssetsAsync
    /// (PocketPopup's ShowAsync, CreateTableViewUI/JoinTableViewUI's OnEnable) since on-chain state
    /// (mint/sale/transfer) can change between opens regardless of how recently the app last
    /// refetched. Still no-ops before the wallet's first fetch and while a previous refetch is
    /// already in flight — see StartWalletAssetsRefetch. onClose (typically that view's own Hide)
    /// is invoked if a failure popup ends up shown for this refetch and the player closes it
    /// instead of retrying — see RefetchWalletAssetsAsync's catch — so that view doesn't sit open
    /// on data it knows failed to refresh.
    ///
    /// Returns the in-flight UniTask so a caller that needs to sequence its own work after this
    /// settles (see GameManager.RefetchSolBalanceThenWalletAssetsAsync, which awaits this after
    /// its own SOL balance fetch instead of racing UIManager's single non-stacking loading
    /// overlay) can await it — safe to also ignore entirely for fire-and-forget callers, same as
    /// before.
    /// </summary>
    public UniTask RefetchWalletAssets(Action onClose = null)
    {
        return StartWalletAssetsRefetch(showLoading: true, onClose);
    }

    /// <summary>
    /// Shared guard + kickoff for RefetchWalletAssetsIfBackgroundStale and RefetchWalletAssets.
    /// No-ops before the wallet's first fetch (mirrors LoginScene.StartWalletAssetsStep's own
    /// WalletCardData == null check — there's nothing to refresh yet, and this also covers
    /// cold-boot resume/focus events firing before login ever populates
    /// UserProfile.WalletAddress) and while a previous refetch is still in flight.
    /// </summary>
    private UniTask StartWalletAssetsRefetch(bool showLoading, Action onClose)
    {
        if (_isRefetchingWalletAssets)
        {
            // A silent background-stale refetch is already running and a "loud" caller just
            // showed up wanting to piggyback on it (e.g. PocketPopup opened while the app's
            // resume refetch is still in flight) — upgrade that in-flight fetch to show loading
            // now (and, via _refetchShowLoading/_refetchOnClose, honor a failure popup — and this
            // caller's own onClose — for it too) instead of just dropping this caller's expected
            // feedback since no second fetch actually starts.
            if (showLoading)
            {
                _refetchOnClose = onClose;
                if (!_refetchShowLoading)
                {
                    _refetchShowLoading = true;
                    if (UIManager.HasInstance) UIManager.Instance.ShowLoadingLogo();
                }
            }

            // Same in-flight task the original caller is awaiting — .Preserve()d below so
            // multiple awaiters are safe.
            return _walletAssetsRefetchTask;
        }

        if (_walletCardData == null) return UniTask.CompletedTask;
        if (!GameManager.HasInstance || string.IsNullOrEmpty(GameManager.Instance.UserProfile?.WalletAddress))
            return UniTask.CompletedTask;
        if (!WalletAssetService.HasInstance) return UniTask.CompletedTask;

        _walletAssetsRefetchTask = RefetchWalletAssetsAsync(showLoading, onClose).Preserve();
        return _walletAssetsRefetchTask;
    }

    private async UniTask RefetchWalletAssetsAsync(bool showLoading, Action onClose)
    {
        _isRefetchingWalletAssets = true;
        _refetchShowLoading = showLoading;
        _refetchOnClose = onClose;
        if (_refetchShowLoading && UIManager.HasInstance) UIManager.Instance.ShowLoadingLogo();
        try
        {
            GameLog.Log("[CardDataCache] Refetching wallet assets.");
            var walletAddress = GameManager.Instance.UserProfile.WalletAddress;
            var cards = await WalletAssetService.Active.GetAssetsByOwner(walletAddress);
            SetWalletCardData(cards);
        }
        catch (Exception e)
        {
            GameLog.LogError($"[CardDataCache] Wallet asset refetch on resume failed: {e.Message}");
            // _refetchShowLoading/_refetchOnClose (not the showLoading/onClose params) since
            // StartWalletAssetsRefetch may have upgraded them mid-flight. Still silent (never
            // surfaced to the player at all) if it stayed false the whole time — just stays
            // logged instead of popping an unprompted error dialog; it'll get another shot next
            // time RefetchWalletAssetsIfBackgroundStale or a force-refetch fires.
            // Already covered by NETWORK_LOST (typically bag:state dropped in the same OnEnable
            // that started this refetch — see CreateTableViewUI/JoinTableViewUI): skip the second
            // dialog, but still run the close callback so the view doesn't sit open on a card list
            // it knows failed to refresh, same as closing this popup without retrying would.
            if (_refetchShowLoading && UIManager.HasInstance && UIManager.Instance.IsNetworkLostActive)
            {
                _refetchOnClose?.Invoke();
            }
            else if (_refetchShowLoading && UIManager.HasInstance)
            {
                // Captured now (not read fresh off the field) because a "Try again" retry below
                // reassigns _refetchOnClose for its own run before this popup's onClosed can fire.
                var closeCallback = _refetchOnClose;
                bool retried = false;

                // A "Try again" tap is a foreground user action regardless of how this refetch
                // got started, so its own retry always shows loading. Closing the popup instead
                // of retrying runs closeCallback (e.g. PocketPopup.Hide) so that view doesn't sit
                // open on a card list it knows failed to refresh. PopupConfirm.Close invokes
                // onClosed after onConfirm too, so `retried` guards against running both.
                UIManager.Instance.ShowPopupConfirm(
                    LanguageManager.Localized(LanguageManager.StringTableId.Message, "CARDS_REFRESH_FAILED",
                        "We couldn't refresh your cards. Please try again."),
                    title: LanguageManager.Localized(LanguageManager.StringTableId.Message, "CARDS_REFRESH_FAILED_TITLE",
                        "Unable to Refresh Cards"),
                    confirmText: LanguageManager.Localized(LanguageManager.StringTableId.Common, "TRY_AGAIN", "Try Again"),
                    onConfirm: () =>
                    {
                        retried = true;
                        // Through StartWalletAssetsRefetch, not RefetchWalletAssetsAsync directly —
                        // it's already false again by the time this runs (reset in the finally
                        // below), so calling the async method directly here would start a real
                        // in-flight retry without ever updating _walletAssetsRefetchTask, leaving
                        // any concurrent piggybacking caller (see StartWalletAssetsRefetch) awaiting
                        // the stale, already-completed task from this failed attempt instead.
                        StartWalletAssetsRefetch(showLoading: true, onClose: closeCallback).Forget();
                    },
                    onClosed: () =>
                    {
                        if (!retried) closeCallback?.Invoke();
                    });
            }
        }
        finally
        {
            _isRefetchingWalletAssets = false;
            if (_refetchShowLoading && UIManager.HasInstance) UIManager.Instance.HideLoading();
            _refetchShowLoading = false;
            _refetchOnClose = null;
        }
    }

    /// <summary>Wipes every card this instance holds (WalletCardData, BagCardData, and the by-TokenId registry) — called from GameManager.ClearData so a fresh login doesn't carry over the previous session's cards, same "fresh session" boundary as UserProfile/ImageCache.</summary>
    public void Clear()
    {
        _walletCardData = null;
        _bagCardData = null;
        _cardsByTokenId.Clear();
        OnWalletCardDataChanged?.Invoke(_walletCardData);
        OnBagCardDataChanged?.Invoke(_bagCardData);
    }
}

/// <summary>One off-chain trait (e.g. { trait_type: "The Grade", value: "GEM MT 10" }) from a bag card's MetadataUrl JSON — same shape as HeliusAssetAttribute (HeliusService.cs)/Metaplex's own offchainData.attributes, just this cache's own copy since neither of those types is shared/public.</summary>
internal class BagCardMetadataAttribute
{
    public string trait_type;
    public string value;
}

/// <summary>The subset of a bag card's off-chain MetadataUrl JSON this cache actually reads — standard NFT metadata shape (name/image/attributes/properties.files), matching what BagCard.Files' own doc comment already describes server-side syncing from (metadata.properties.files[].uri). Deserialized via RestHelper.GetJson in FetchAndApplyBagCardMetadata; unrecognized fields are ignored by Newtonsoft rather than erroring.</summary>
internal class BagCardMetadataJson
{
    public string name;
    public string image;
    public List<BagCardMetadataAttribute> attributes;
}