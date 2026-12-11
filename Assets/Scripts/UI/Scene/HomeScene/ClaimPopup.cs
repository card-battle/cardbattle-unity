using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using AGame.Core;
using Cysharp.Threading.Tasks;
using Newtonsoft.Json;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// HomeScene's "Claim" popup (ClaimPopup.prefab) — CardClaimUI's chip opens this the same way
/// CardBarUI's Cards chip opens PocketPopup. Show() re-fetches both GET /pvp/claimable
/// (RestService.GetAllClaimable) and GET /pve/claimable (RestService.GetPveAllClaimable) every
/// time, same "no caching, always refetch on open" approach as PocketPopup.Show/
/// ProcessPocketViewUI.Show — claimable status changes any time another match/game settles, so a
/// stale list would be wrong more often than a fresh one is expensive. The PvE list is reshaped
/// into the PvP DTO shape (see ToPvpShape) so both render through the same row/pool below —
/// _pveMatchIds is what tells _detailView (via HandleRowClaimClicked's isPve) whether a row's
/// MatchId is really a PveClaimState.GameAddress, so Confirm calls the matching gameAddress-scoped
/// REST/chain calls instead of the matchId-scoped PvP ones (see ClaimDetailViewUI.PrepareClaimAsync).
///
/// Pools ClaimElementUI rows into the prefab's ScrollView/Viewport/Content the same
/// reuse-in-place-over-churn shape as TableCardViewUI/ResultPopup's own ObjectPool usage. Tapping
/// a row's Claim button doesn't fire the claim request directly (see ClaimElementUI.OnClaimClicked's
/// doc comment) — it opens _detailView (ClaimDetailViewUI, on the prefab's ViewDetail node), a
/// review screen with its own Confirm/Back, mirroring PocketPopup's CardDetailUI-on-tap split
/// (browse the list, drill into one item, act from there). ClaimDetailViewUI owns everything about
/// that review screen (its own GameTag/FMV+stake card lists/fee-summary/Confirm-Back), so this
/// class only hands it a PvpClaimState (+ isPve) and the row that opened it.
/// </summary>
public class ClaimPopup : MonoBehaviour
{
    [SerializeField] private Button _scrimButton;
    [SerializeField] private Button _backButton;
    [SerializeField] private Transform _content;
    [SerializeField] private ClaimElementUI _rowPrefab;
    [SerializeField] private ClaimDetailViewUI _detailView;

    // Wallet USDC balance, shown at the list level (ClaimDetailViewUI has its own copy for the
    // fee-summary screen). Populated once FetchUsdcBalanceAsync's GameManager.FetchAndCacheUsdcBalance
    // resolves (success or not — see HandleUsdcBalanceChanged), and kept live via
    // GameManager.OnUsdcBalanceChanged for the rest of this popup's session (e.g. a claim's rake
    // getting paid while ClaimDetailViewUI is open on top of this list).
    [SerializeField] private TextMeshProUGUI _balanceText;

    // Opens on a list row's pot/stake card tap (see RenderRows/HandleRowCardClicked) — same
    // per-popup overlay convention as PocketPopup._cardDetailUI/HistoryPopup._cardDetailUI.
    // ClaimDetailViewUI's own FMV/Fee tiles are a separate click affordance (toggling fee
    // offset — see ClaimDetailViewUI.HandleFmvTileClicked) and don't go through this.
    [SerializeField] private CardDetailUI _cardDetailUI;

    // Optional — ClaimPopup.prefab doesn't have a dedicated "nothing to claim" node yet. No-ops
    // if left unassigned; wire a GameObject here later once one exists.
    [SerializeField] private GameObject _emptyState;

    private ObjectPool<ClaimElementUI> _rowPool;
    private readonly List<ClaimElementUI> _activeRows = new();

    // One entry per matchId currently being tracked after a claim_game submit (see
    // HandleClaimSubmitted/TrackClaimUntilCompleteAsync) — keyed by matchId rather than by row
    // instance since RenderRows can repurpose a pooled row for a different match while a poll for
    // an older match is still in flight. Torn down in both Hide and OnDestroy (see
    // CancelPendingClaimPolls) — a claim that resolves while the popup is closed is instead
    // picked up by Show's own fresh GET /pvp/claimable fetch on next open.
    private readonly Dictionary<string, CancellationTokenSource> _pendingClaimPolls = new();

    // Set by Show's optional autoOpenMatchId, consumed (and cleared) the moment RenderRows next
    // runs — see RenderRows' own doc comment for why this lives here instead of being handled
    // inline in FetchClaimableAsync (RenderRows is the one place every fetch outcome, success or
    // failure, funnels through).
    private string _autoOpenMatchId;

    // MatchId (really PveClaimState.GameAddress, see ToPvpShape) of every row this popup built
    // from GET /pve/claimable rather than GET /pvp/claimable — checked by HandleRowClaimClicked
    // so it can tell _detailView.Show(data, isPve) which REST/chain calls to use (PveClaimState's
    // gameAddress-scoped endpoints vs PvpClaimState's matchId-scoped ones — see
    // ClaimDetailViewUI.PrepareClaimAsync). Repopulated wholesale by every RenderRows call, same
    // lifecycle as _activeRows.
    private readonly HashSet<string> _pveMatchIds = new();

    private void Awake()
    {
        if (_rowPrefab != null && _content != null)
            _rowPool = new ObjectPool<ClaimElementUI>(_rowPrefab, 0, _content);

        if (_scrimButton != null) _scrimButton.onClick.AddListener(Hide);
        if (_backButton != null) _backButton.onClick.AddListener(Hide);
        if (_detailView != null) _detailView.OnClaimSubmitted += HandleClaimSubmitted;
    }

    private void OnDestroy()
    {
        if (_scrimButton != null) _scrimButton.onClick.RemoveListener(Hide);
        if (_backButton != null) _backButton.onClick.RemoveListener(Hide);
        if (_detailView != null) _detailView.OnClaimSubmitted -= HandleClaimSubmitted;

        CancelPendingClaimPolls();
    }

    // Show/Hide toggle gameObject's active state — mirrors ClaimDetailViewUI's own
    // OnEnable/OnDisable subscription, so _balanceText stays live for as long as this popup (list
    // or detail screen on top of it) is actually on screen.
    private void OnEnable()
    {
        if (GameManager.HasInstance) GameManager.Instance.OnUsdcBalanceChanged += HandleUsdcBalanceChanged;
    }

    private void OnDisable()
    {
        if (GameManager.HasInstance) GameManager.Instance.OnUsdcBalanceChanged -= HandleUsdcBalanceChanged;
    }

    private void HandleUsdcBalanceChanged(double balance)
    {
        if (_balanceText != null)
        {
            var balanceValue = NumberFormat.Shorten((decimal)balance);
            _balanceText.text = LanguageManager.Localized(LanguageManager.StringTableId.HomeScene, "BALANCE_DISPLAY", $"Your balance: {balanceValue} USDC", balanceValue);
        }
    }

    /// <summary>Cancels every in-flight TrackClaimUntilCompleteAsync loop — called from both Hide and OnDestroy. Means a claim that finishes COMPLETED while the popup is closed won't trigger BagManager.ResubscribeBagState() here; Show's own fresh GET /pvp/claimable fetch is what picks up the resolved status on next open instead.</summary>
    private void CancelPendingClaimPolls()
    {
        foreach (var cts in _pendingClaimPolls.Values) cts.Cancel();
        _pendingClaimPolls.Clear();
    }

    /// <summary>autoOpenMatchId (e.g. GameSceneUI routing a just-won match's Claim tap through GameManager.PendingClaimMatchId) drills straight into that match's ClaimDetailViewUI once the claimable list below actually loads — empty/null, or a matchId this fetch's list doesn't contain, just leaves the plain list showing (see RenderRows).</summary>
    public void Show(string autoOpenMatchId = null)
    {
        _detailView?.Hide();
        _autoOpenMatchId = autoOpenMatchId;
        if (_balanceText != null) _balanceText.text = LanguageManager.Localized(LanguageManager.StringTableId.HomeScene, "BALANCE_DISPLAY", "Your balance: -- USDC", "--");
        FetchClaimDataAsync().Forget();
    }

    public void Hide()
    {
        gameObject.SetActive(false);
        _detailView?.Hide();
        CancelPendingClaimPolls();
    }

    private async UniTaskVoid FetchClaimDataAsync()
    {
        // Declining the balance retry already Hide()s — don't go on to fetch claimables, whose
        // RenderRows would reactivate the popup the player just closed.
        if (!await FetchUsdcBalanceAsync()) return;
        await FetchClaimableAsync();
    }

    /// <summary>False once the player declines the retry (the popup is already hidden by then);
    /// true when the balance loaded, or there's no GameManager to load it from.</summary>
    private async UniTask<bool> FetchUsdcBalanceAsync()
    {
        if (!GameManager.HasInstance) return true;

        while (true)
        {
            UIManager.Instance.ShowLoadingLogo();
            bool success = await GameManager.Instance.FetchAndCacheUsdcBalance();
            UIManager.Instance.HideLoading();

            if (success)
            {
                // OnEnable's OnUsdcBalanceChanged subscription isn't live yet — gameObject only
                // activates once RenderRows is about to paint (see its own doc comment) — so this
                // popup's very first balance display has to be applied directly instead of relying
                // on the event FetchAndCacheUsdcBalance just raised.
                HandleUsdcBalanceChanged(GameManager.Instance.UsdcBalance);
                return true;
            }

            bool retry = await ShowRetryPopupAsync(
                LanguageManager.Localized(LanguageManager.StringTableId.Message, "BALANCE_LOAD_FAILED", "Failed to load your USDC balance."),
                LanguageManager.Localized(LanguageManager.StringTableId.Message, "BALANCE_LOAD_FAILED_TITLE", "Claim Error"));
            if (!retry)
            {
                Hide();
                return false;
            }
        }
    }

    /// <summary>Shows a "Try again" popup and waits for the user's actual choice instead of just firing onConfirm and moving on — true once they tap Try again, false once they close the popup instead (scrim tap). PopupConfirm.Close invokes onClosed after onConfirm too (see PopupConfirm.cs), but UniTaskCompletionSource.TrySetResult no-ops once a result is already set, so a Try again tap always wins over the onClosed that follows it.</summary>
    private static async UniTask<bool> ShowRetryPopupAsync(string message, string title)
    {
        var result = new UniTaskCompletionSource<bool>();
        UIManager.Instance.ShowPopupConfirm(message, title: title,
            confirmText: LanguageManager.Localized(LanguageManager.StringTableId.Common, "TRY_AGAIN", "Try Again"),
            onConfirm: () => result.TrySetResult(true),
            onClosed: () => result.TrySetResult(false));
        return await result.Task;
    }

    /// <summary>
    /// GET /pvp/claimable + GET /pve/claimable, fetched together every open (mirrors
    /// GameManager.FetchAndCacheProfile's try/catch/ApiException shape) so this one list shows
    /// every match/game the player can claim from, PvP and PvE alike. Renders an empty list (not
    /// a no-op) on any failure/missing-token path so the popup never gets stuck showing a stale
    /// list. Loops on "Try again" the same way FetchUsdcBalanceAsync does; closing the retry
    /// popup instead hides the whole ClaimPopup rather than leaving it stuck on an empty list.
    /// A failure on either call retries both together rather than partially — simpler than
    /// tracking which of the two still needs a refetch, and both calls are cheap.
    /// </summary>
    private async UniTask FetchClaimableAsync()
    {
        if (!GameManager.HasInstance || string.IsNullOrEmpty(GameManager.Instance.GetAccessToken()))
        {
            GameLog.LogError("[ClaimPopup] FetchClaimableAsync: no access token — log in first.");
            RenderRows(null);
            return;
        }

        while (true)
        {
            UIManager.Instance.ShowLoadingLogo();

            GameLog.Log("[ClaimPopup] GET /pvp/claimable, GET /pve/claimable — fetching claimable matches...");

            List<PvpClaimState> pvpClaims;
            List<PveClaimState> pveClaims;
            try
            {
                var baseUrl = NetworkManager.Instance.BaseUrl;
                var accessToken = GameManager.Instance.GetAccessToken();
                pvpClaims = await RestService.GetAllClaimable(baseUrl, accessToken);
                pveClaims = await RestService.GetPveAllClaimable(baseUrl, accessToken);
            }
            catch (Exception e)
            {
                UIManager.Instance.HideLoading();
                GameLog.LogError($"[ClaimPopup] GetAllClaimable/GetPveAllClaimable failed: {e.Message}");

                bool retry = await ShowRetryPopupAsync(
                    LanguageManager.Localized(LanguageManager.StringTableId.Message, "CLAIMS_LOAD_FAILED", "Failed to load claimable matches."),
                    LanguageManager.Localized(LanguageManager.StringTableId.Message, "CLAIMS_LOAD_FAILED_TITLE", "Claim Error"));
                if (!retry)
                {
                    RenderRows(null);
                    Hide();
                    return;
                }

                continue;
            }

            GameLog.Log($"[ClaimPopup] GET /pvp/claimable <- {JsonConvert.SerializeObject(pvpClaims)}");
            GameLog.Log($"[ClaimPopup] GET /pve/claimable <- {JsonConvert.SerializeObject(pveClaims)}");
            UIManager.Instance.HideLoading();

            var pveShaped = (pveClaims ?? Enumerable.Empty<PveClaimState>()).Select(ToPvpShape).Where(c => c != null).ToList();

            _pveMatchIds.Clear();
            foreach (var pve in pveShaped) _pveMatchIds.Add(pve.MatchId);

            var claims = new List<PvpClaimState>(pvpClaims ?? Enumerable.Empty<PvpClaimState>());
            claims.AddRange(pveShaped);
            RenderRows(claims);
            return;
        }
    }

    /// <summary>
    /// Reshapes one GET /pve/claimable item into the PvpClaimState shape RenderRows/ClaimElementUI
    /// already know how to draw — same "reshape into the shared render type" precedent as
    /// HistoryPopup.ToPvpShape. GameAddress stands in for MatchId (still unique, still what
    /// RenderRows/TrackClaimUntilCompleteAsync key rows off); MatchNumberId prefers the newer
    /// GameNumber (short display number, not yet in Endpoint-Design.xlsx) and falls back to
    /// GameAddress if a server hasn't rolled it out yet. OwnStakeCards is populated from the
    /// item's own ownStakeCards (PvE does have per-game own-stake cards — see
    /// PveClaimStateCard's doc comment). RakeUsdc carries straight through to FeeUsdc — both are
    /// already USDC decimal strings, no unit conversion needed. The row this produces is added to
    /// _pveMatchIds so HandleRowClaimClicked knows to leave its Claim tap a no-op (see that
    /// field's own doc comment for why).
    /// </summary>
    private static PvpClaimState ToPvpShape(PveClaimState item)
    {
        if (item == null || string.IsNullOrEmpty(item.GameAddress)) return null;

        return new PvpClaimState
        {
            MatchId = item.GameAddress,
            MatchNumberId = string.IsNullOrEmpty(item.GameNumber) ? item.GameAddress : item.GameNumber,
            Status = item.Status,
            BlockedReason = item.BlockedReason,
            TotalPotCards = item.TotalPotCards,
            CardsClaimed = item.CardsClaimed,
            PotCards = ToPvpClaimStateCards(item.PotCards),
            OwnStakeCards = ToPvpClaimStateCards(item.OwnStakeCards),
            FeeUsdc = item.RakeUsdc,
        };
    }

    /// <summary>PveClaimStateCard → PvpClaimStateCard, preferring the card's own catalog fields and falling back to CardDataCache by mint for entries the API still sends without them — e.g. potCards items, which mostly arrive empty in practice. Files/MetadataUrl are passed straight through with no cache fallback: CardTileData has no equivalent cached "raw metadata JSON URL"/multi-file list to fall back to (its own MetadataUrl field means something different — see that field's own doc comment). Claimable/Status/RelatedMatchNumberId also pass straight through now that PveClaimStateCard carries them (confirmed live capture) — same fields ClaimElementUI.ToCardTileData(List&lt;PvpClaimStateCard&gt;) already reads into CardTileData.ClaimStatus/Claimable downstream.</summary>
    private static List<PvpClaimStateCard> ToPvpClaimStateCards(List<PveClaimStateCard> cards)
    {
        if (cards == null) return new List<PvpClaimStateCard>();

        return cards.Where(card => !string.IsNullOrEmpty(card?.Mint)).Select(card =>
        {
            var cached = string.IsNullOrEmpty(card.Name) && CardDataCache.HasInstance
                ? CardDataCache.Instance.GetByTokenId(card.Mint)
                : null;

            return new PvpClaimStateCard
            {
                Mint = card.Mint,
                Name = !string.IsNullOrEmpty(card.Name) ? card.Name : cached?.Name ?? string.Empty,
                ImageUrl = !string.IsNullOrEmpty(card.ImageUrl) ? card.ImageUrl : cached?.ImageUrl ?? string.Empty,
                Files = card.Files,
                MetadataUrl = card.MetadataUrl,
                Category = !string.IsNullOrEmpty(card.Category) ? card.Category : cached?.CardDetailData?.Category ?? string.Empty,
                CollectionAddress = !string.IsNullOrEmpty(card.CollectionAddress) ? card.CollectionAddress : cached?.CollectionAddress ?? string.Empty,
                InsuredValue = card.InsuredValue,
                Claimed = card.Claimed,
                Claimable = card.Claimable,
                Status = card.Status,
                RelatedMatchNumberId = card.RelatedMatchNumberId,
            };
        }).ToList();
    }

    /// <summary>Reuses already-active rows in place and only touches the pool for the count delta (see ClaimElementUI.SetCards/TableCardViewUI.SetData for the same shape) — defensively re-subscribes OnClaimClicked on every row handed out by the pool, same "pooled instance may already carry this listener" reasoning as TableCardViewUI.SetData's tile.OnClicked wiring. Matches existing rows to claims by MatchId rather than by position: TrackClaimUntilCompleteAsync looks its row up by MatchId while polling in the background, so a positional reuse could silently repaint that row to a different match if the filtered list's order/membership shifts between fetches. Also the single place every FetchClaimableAsync outcome (success or the two failure/no-token paths, all of which call this with claims possibly null) funnels through, so it doubles as where Show's _autoOpenMatchId gets consumed — see the bottom of this method.</summary>
    private void RenderRows(List<PvpClaimState> claims)
    {
        // Every FetchClaimDataAsync outcome (success, no token, or give-up-on-retry) funnels
        // through here — this is deliberately where the popup first becomes visible, so it never
        // pops open on stale/empty rows while UIManager's loading overlay is the only thing
        // covering the fetch (see Show/HandleUsdcBalanceChanged's own doc comments).
        gameObject.SetActive(true);

        if (_rowPool == null) return;

        claims = claims?.Where(claim =>
            claim?.Status == "CLAIMABLE" || claim?.Status == "PENDING" || claim?.Status == "BLOCKED").ToList();

        var newActiveRows = new List<ClaimElementUI>(claims?.Count ?? 0);
        var spareRows = new List<ClaimElementUI>(_activeRows);

        foreach (var claim in claims ?? Enumerable.Empty<PvpClaimState>())
        {
            ClaimElementUI row = !string.IsNullOrEmpty(claim?.MatchId)
                ? spareRows.Find(r => r.Data?.MatchId == claim.MatchId)
                : null;

            if (row != null)
            {
                spareRows.Remove(row);
            }
            else if (spareRows.Count > 0)
            {
                row = spareRows[0];
                spareRows.RemoveAt(0);
            }
            else
            {
                row = _rowPool.Get();
            }

            row.transform.SetAsLastSibling();
            row.OnClaimClicked -= HandleRowClaimClicked;
            row.OnClaimClicked += HandleRowClaimClicked;
            row.OnCardClicked -= HandleRowCardClicked;
            row.OnCardClicked += HandleRowCardClicked;
            row.SetData(claim);
            newActiveRows.Add(row);
        }

        foreach (var spare in spareRows) _rowPool.Release(spare);

        _activeRows.Clear();
        _activeRows.AddRange(newActiveRows);

        if (_emptyState != null) _emptyState.SetActive(_activeRows.Count == 0);

        // One-shot: cleared here regardless of whether a matching row was found, so a later plain
        // Show() (e.g. reopening from CardClaimUI's chip) doesn't reapply a stale auto-open.
        string autoOpenMatchId = _autoOpenMatchId;
        _autoOpenMatchId = null;
        if (!string.IsNullOrEmpty(autoOpenMatchId))
        {
            var autoOpenRow = _activeRows.Find(r => r.Data?.MatchId == autoOpenMatchId);
            if (autoOpenRow?.Data != null) _detailView?.Show(autoOpenRow.Data, _pveMatchIds.Contains(autoOpenMatchId));
        }
    }

    /// <summary>
    /// A row built from GET /pve/claimable (see ToPvpShape/_pveMatchIds) still opens the same
    /// _detailView — it just tells it MatchId is really a PveClaimState.GameAddress (isPve: true)
    /// so ClaimDetailViewUI.PrepareClaimAsync/TryCancelClaimAsync call the PvE RestService/
    /// ContractManager overloads (POST /pve/games/{gameAddress}/claims[/cancel]) instead of the
    /// PvP ones — same "one shared review screen, branch only at the two REST/chain calls" split
    /// ToPvpShape already uses to get both kinds of claim into one rendered list.
    /// </summary>
    private void HandleRowClaimClicked(PvpClaimState data)
    {
        if (data == null) return;

        bool isPve = !string.IsNullOrEmpty(data.MatchId) && _pveMatchIds.Contains(data.MatchId);
        _detailView?.Show(data, isPve);
    }

    /// <summary>ClaimElementUI.OnCardClicked — opens _cardDetailUI for whichever pot/stake card tile was tapped on the list row. Leaves showTransferButton at its default false, same as HistoryPopup/LobbySceneUI/GameSceneUI's own CardDetailUI.Show calls.</summary>
    private void HandleRowCardClicked(CardTileData data)
    {
        if (_cardDetailUI != null) _cardDetailUI.Show(data);
    }

    /// <summary>
    /// ClaimDetailViewUI.OnClaimSubmitted — fired once claim_game has been signed + sent (not yet
    /// COMPLETED server-side; that view closes immediately rather than waiting it out). Starts
    /// tracking matchId here instead, unless it's already being tracked (defensive against a
    /// double-fire; shouldn't normally happen since ClaimDetailViewUI only invokes this once per
    /// successful submit).
    /// </summary>
    private void HandleClaimSubmitted(string matchId)
    {
        if (SoundManager.HasInstance) SoundManager.Instance.PlaySFX(SoundKey.card_claim);

        if (string.IsNullOrEmpty(matchId) || _pendingClaimPolls.ContainsKey(matchId)) return;

        var cts = new CancellationTokenSource();
        _pendingClaimPolls[matchId] = cts;
        TrackClaimUntilCompleteAsync(matchId, _pveMatchIds.Contains(matchId), cts.Token).Forget();
    }

    /// <summary>
    /// Polls GET /pvp/matches/{matchId}/claim (RestService.GetClaimState), or GET
    /// /pve/games/{gameAddress}/claim (RestService.GetPveClaimState, reshaped via ToPvpShape)
    /// when isPve — matchId is really a PveClaimState.GameAddress in that case, same substitution
    /// ClaimDetailViewUI.PrepareClaimAsync uses — every 3s while the status is PENDING, feeding
    /// each fresh PvpClaimState straight into matchId's row via SetData (re-looked-up by
    /// Data.MatchId every tick — never cached across an await, since RenderRows can hand that
    /// pooled instance to a different match while this loop is sleeping) so ApplyStatus is the
    /// only thing that ever decides the row's Claim/Processing display. Drops the row once
    /// COMPLETED (SetData wouldn't help there — nothing to show), same tail-release shape as
    /// RenderRows' trim loop. Stops on a failed fetch or any status other than PENDING/COMPLETED —
    /// this is a background tracker, not a UI action, so there's no popup alert to show on either
    /// exit.
    /// </summary>
    private async UniTaskVoid TrackClaimUntilCompleteAsync(string matchId, bool isPve, CancellationToken token)
    {
        try
        {
            while (true)
            {
                PvpClaimState state;
                try
                {
                    if (isPve)
                    {
                        GameLog.Log($"[ClaimPopup] GET /pve/games/{matchId}/claim — polling claim status...");
                        var pveState = await RestService.GetPveClaimState(
                            NetworkManager.Instance.BaseUrl, GameManager.Instance.GetAccessToken(), matchId);
                        GameLog.Log($"[ClaimPopup] GET /pve/games/{matchId}/claim <- {JsonConvert.SerializeObject(pveState)}");
                        state = ToPvpShape(pveState);
                    }
                    else
                    {
                        GameLog.Log($"[ClaimPopup] GET /pvp/matches/{matchId}/claim — polling claim status...");
                        state = await RestService.GetClaimState(
                            NetworkManager.Instance.BaseUrl, GameManager.Instance.GetAccessToken(), matchId);
                        GameLog.Log($"[ClaimPopup] GET /pvp/matches/{matchId}/claim <- {JsonConvert.SerializeObject(state)}");
                    }
                }
                catch (Exception e)
                {
                    GameLog.LogError($"[ClaimPopup] GetClaimState failed for match {matchId}: {e.Message}");
                    return;
                }

                if (state?.Status == "COMPLETED")
                {
                    var row = _activeRows.Find(r => r.Data?.MatchId == matchId);
                    if (row != null)
                    {
                        _activeRows.Remove(row);
                        _rowPool.Release(row);
                        if (_emptyState != null) _emptyState.SetActive(_activeRows.Count == 0);
                    }

                    if (BagManager.HasInstance) BagManager.Instance.ResubscribeBagState();
                    return;
                }

                _activeRows.Find(r => r.Data?.MatchId == matchId)?.SetData(state);

                if (state?.Status != "PENDING")
                {
                    GameLog.LogWarning($"[ClaimPopup] Claim for match {matchId} resolved to " +
                                        $"{state?.Status ?? "unknown"} instead of COMPLETED.");
                    return;
                }

                await UniTask.Delay(TimeSpan.FromSeconds(3), cancellationToken: token);
            }
        }
        catch (OperationCanceledException)
        {
            // ClaimPopup was hidden or destroyed (see CancelPendingClaimPolls) — nothing left to update.
        }
        finally
        {
            _pendingClaimPolls.Remove(matchId);
        }
    }
}
