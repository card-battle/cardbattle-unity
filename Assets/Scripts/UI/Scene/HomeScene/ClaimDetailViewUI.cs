using System;
using System.Collections.Generic;
using System.Linq;
using AGame.Core;
using Cysharp.Threading.Tasks;
using Newtonsoft.Json;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// ClaimPopup's "ViewDetail" review screen (ClaimPopup.prefab's ViewDetail node, which this
/// component lives on) — GameTag/FMV+stake card lists/fee-summary for one match, with its own
/// Confirm/Back, opened by ClaimPopup.HandleRowClaimClicked when a list row's Claim button is
/// tapped (mirrors PocketPopup's CardDetailUI-on-tap split: browse the list, drill into one item,
/// act from there). Only one match can be reviewed at a time, so Show/Hide fully own this
/// component's state — ClaimPopup just hands over the PvpClaimState; this view never touches the
/// list row itself (see ClaimPopup.TrackClaimUntilCompleteAsync for that).
///
/// The FMV list (contentFmv) renders PotCards followed by OwnStakeCards as one combined,
/// checkable strip — tapping any tile offers it to cover the fee instead of paying USDC,
/// mirroring it into the (read-only) fee list (contentFee). LineSep is a static divider inside
/// contentFmv, repositioned in code to the boundary between the two groups since that boundary
/// moves with PotCards.Count.
///
/// Confirm fires the real POST /pvp/matches/{matchId}/claims request — or POST
/// /pve/games/{gameAddress}/claims when Show's isPve is true (see _pendingClaimIsPve) — then
/// hands the unsigned claim_game instruction(s) it returns straight to the matching
/// ContractManager.SubmitClaimGameAsync overload to sign + broadcast (mirrors
/// JoinTableViewUI/CreateTableViewUI's prepare-then-submit shape; see PrepareClaimAsync's own
/// doc comment for the retry-on-failure behavior and the isPve branch).
/// </summary>
public class ClaimDetailViewUI : MonoBehaviour
{
    [SerializeField] private TextMeshProUGUI _gameTagText;
    [SerializeField] private TextMeshProUGUI _fmvText;
    [SerializeField] private TextMeshProUGUI _feeText;
    [SerializeField] private Button _confirmButton;
    [SerializeField] private Button _backButton;
    [SerializeField] private Button _scrimButton;
    [SerializeField] private ScrollRect _scrollRect;


    // ScrollFMV/ScrollFee's Content — pot cards (checkable) and the cards currently offered to
    // cover the fee, mirroring ClaimElementUI's own pooled-CardTile row shape one level deeper.
    [Header("FMV/Fee card lists")] [SerializeField]
    private CardTile _cardTilePrefab;

    [SerializeField] private Transform _contentFmv;
    [SerializeField] private Transform _contentFee;
    [SerializeField] private TextMeshProUGUI _amountFeeText;
    [SerializeField] private TextMeshProUGUI _amountOffsetText;
    [SerializeField] private TextMeshProUGUI _amountTotalText;
    [SerializeField] private TextMeshProUGUI _insuffText;

    // Wallet USDC balance, shown alongside the fee summary so the insufficient-funds warning has
    // a number to back it up — mirrors ClaimPopup's own _balanceText at the list level.
    [SerializeField] private TextMeshProUGUI _balanceText;

    // Static divider inside contentFmv marking where PotCards end and OwnStakeCards begin —
    // ignored by contentFmv's GridLayoutGroup (LayoutElement.ignoreLayout) so it never counts as
    // a cell itself; repositioned in code (PositionFmvLineSep) since that boundary moves with
    // PotCards.Count. Anchored/pivoted to its parent's left edge so its anchoredPosition.x is a
    // direct pixel offset from the start of the row, independent of contentFmv's own width
    // (which grows via ContentSizeFitter as tiles are added).
    [SerializeField] private RectTransform _fmvLineSep;

    // Extra pixel gap inserted between the last PotCard cell and the first OwnStakeCards cell, on
    // top of contentFmv's GridLayoutGroup.spacing.x (which every cell-to-cell gap already has).
    // Applied by pulling OwnStakeCards tiles out of the grid's management (LayoutElement
    // .ignoreLayout, same trick _fmvLineSep itself uses) and nudging them right, so the gap can be
    // any size independent of the grid's uniform cellSize — a real spacer *cell* can't be smaller
    // than cellSize.x since GridLayoutGroup enforces that size on every cell it manages.
    [SerializeField] private float _groupGap;

    [SerializeField] private float _scaleReduce;

    private ObjectPool<CardTile> _fmvTilePool;
    private readonly List<CardTile> _activeFmvTiles = new();
    private ObjectPool<CardTile> _feeTilePool;
    private readonly List<CardTile> _activeFeeTiles = new();

    // Pot cards checked in the FMV list (offered to cover the fee instead of USDC) — mirrored
    // into the fee list and summed for Offset/Total. Cleared on every Show/Hide so a previous
    // match's picks can't leak into the next one.
    private readonly List<CardTileData> _selectedFeeCards = new();

    // Set by Show, cleared by Hide — which match this view is currently reviewing, so
    // _confirmButton's tap (which carries no data of its own) knows what to PrepareClaim for.
    private PvpClaimState _pendingClaim;

    // Set by Show alongside _pendingClaim — true when this review screen is showing a PvE Quick
    // Play game reshaped into PvpClaimState (ClaimPopup.ToPvpShape; _pendingClaim.MatchId is
    // really that game's GameAddress in that case), so PrepareClaimAsync/TryCancelClaimAsync call
    // RestService/ContractManager's PvE overloads (POST /pve/games/{gameAddress}/claims[/cancel])
    // instead of the PvP ones. Every other part of this view (fee/offset UI, card lists) is
    // identical between the two — only the two REST/chain calls actually differ.
    private bool _pendingClaimIsPve;

    // Mirrors RecomputeFeeSummary's last insufficient-funds verdict so HandleConfirmClicked can
    // refuse a tap that races ahead of _confirmButton.interactable actually being applied.
    private bool _insufficientFunds;

    // Fired with the matchId right before Hide() once claim_game has been signed + sent
    // (SubmitClaimGameAsync succeeded) — NOT once it's actually COMPLETED server-side, since this
    // view closes immediately rather than sitting on a "confirming" spinner. ClaimPopup owns
    // tracking the match the rest of the way (polling GET /pvp/matches/{matchId}/claim against
    // the row until it's COMPLETED) — see ClaimPopup.HandleClaimSubmitted.
    public event Action<string> OnClaimSubmitted;

    private void Awake()
    {
        if (_cardTilePrefab != null && _contentFmv != null)
            _fmvTilePool = new ObjectPool<CardTile>(_cardTilePrefab, 0, _contentFmv);
        if (_cardTilePrefab != null && _contentFee != null)
            _feeTilePool = new ObjectPool<CardTile>(_cardTilePrefab, 0, _contentFee);

        if (_backButton != null) _backButton.onClick.AddListener(Hide);
        if (_scrimButton != null) _scrimButton.onClick.AddListener(Hide);
        if (_confirmButton != null) _confirmButton.onClick.AddListener(HandleConfirmClicked);
    }

    private void OnDestroy()
    {
        if (_backButton != null) _backButton.onClick.RemoveListener(Hide);
        if (_scrimButton != null) _scrimButton.onClick.RemoveListener(Hide);
        if (_confirmButton != null) _confirmButton.onClick.RemoveListener(HandleConfirmClicked);
    }

    // Show/Hide toggle gameObject's active state, so this window exactly matches "a match is
    // currently under review" — keeps the insufficient-funds verdict live against balance updates
    // that land while the view is open (e.g. CardBarUI's own poll), not just the reading captured
    // at Show.
    private void OnEnable()
    {
        if (GameManager.HasInstance) GameManager.Instance.OnUsdcBalanceChanged += HandleUsdcBalanceChanged;
    }

    private void OnDisable()
    {
        if (GameManager.HasInstance) GameManager.Instance.OnUsdcBalanceChanged -= HandleUsdcBalanceChanged;
    }

    private void HandleUsdcBalanceChanged(double _) => RecomputeFeeSummary();

    /// <summary>
    /// Populates GameTag/FMV/cards-lists/fee-summary for one match and opens the view. The FMV
    /// list (contentFmv) is checkable — tapping a pot card offers it to cover the fee instead of
    /// paying USDC, mirroring it into the fee list (contentFee) — so both lists and the
    /// fee/offset/total summary all start from the same selection state (cleared here).
    ///
    /// Doesn't re-check this match's claim status on open — PrepareClaim (POST
    /// /pvp/matches/{matchId}/claims, or POST /pve/games/{gameAddress}/claims when isPve) is the
    /// server's own idempotent gate, so a match/game that's already PENDING/BLOCKED/COMPLETED
    /// just comes back as an ApiException from Confirm (handled in PrepareClaimAsync) instead of
    /// being pre-empted by a client-side read here.
    /// </summary>
    public void Show(PvpClaimState data, bool isPve = false)
    {
        // Activated up front (rather than at the end, as before) because RealignFmvGroups needs
        // contentFmv active in hierarchy for LayoutRebuilder.ForceRebuildLayoutImmediate to
        // actually compute anything — it silently no-ops on an inactive object, which left
        // OwnStakeCards tiles reading stale/default positions before this reorder.
        gameObject.SetActive(true);
        if (_scrollRect != null) _scrollRect.horizontalNormalizedPosition = 0f;

        _pendingClaim = data;
        _pendingClaimIsPve = isPve;
        _selectedFeeCards.Clear();

        if (_gameTagText != null) _gameTagText.text = $"#{data?.MatchNumberId}";

        var potCards = ClaimElementUI.ToCardTileData(data?.PotCards);
        var stakeCards = ClaimElementUI.ToCardTileData(data?.OwnStakeCards);
        SetFmvCards(potCards, stakeCards);
        SetFeeCards(_selectedFeeCards);

        double totalFmv = potCards.Concat(stakeCards)
            .Sum(card => FilterHelper.ParseNumeric(card.CardDetailData?.InsuredValue));
        if (_fmvText != null) _fmvText.text = $"${NumberFormat.Shorten((decimal)totalFmv)}";

        RecomputeFeeSummary();
    }

    /// <summary>Closes the view and drops whichever match it was reviewing — called on Back, on ClaimPopup's own Show/Hide, and after a successful Confirm.</summary>
    public void Hide()
    {
        gameObject.SetActive(false);
        _pendingClaim = null;
        _pendingClaimIsPve = false;
        _selectedFeeCards.Clear();
    }

    /// <summary>
    /// Renders PotCards followed by OwnStakeCards as one combined, checkable strip (reuse-in-place,
    /// same shape as ClaimElementUI.SetCards) — tapping any tile toggles whether it's offered to
    /// cover the fee. LineSep is repositioned to the boundary between the two groups afterward so
    /// it visually separates them without being a cell itself.
    /// </summary>
    private void SetFmvCards(List<CardTileData> potCards, List<CardTileData> stakeCards)
    {
        if (_fmvTilePool == null) return;

        var cards = new List<CardTileData>(potCards ?? Enumerable.Empty<CardTileData>());
        cards.AddRange(stakeCards ?? Enumerable.Empty<CardTileData>());

        int potCount = potCards?.Count ?? 0;
        int count = cards.Count;
        for (int i = 0; i < count; i++)
        {
            CardTile tile;
            if (i < _activeFmvTiles.Count)
            {
                tile = _activeFmvTiles[i];
            }
            else
            {
                tile = _fmvTilePool.Get();
                tile.transform.SetAsLastSibling();
                _activeFmvTiles.Add(tile);
            }

            tile.OnClicked -= HandleFmvTileClicked;
            tile.OnClicked += HandleFmvTileClicked;
            tile.SetData(cards[i], _scaleReduce);
            // Only an actually-claimable card can be offered as a fee offset (see the "Claim API
            // (REST)" sheet: "enable a card action only when claimable=true") — e.g. a pot card
            // that already shows ClaimStatus=="CLAIM" but was already claimed by another session
            // has Claimable==false, so hide its checkbox rather than let it look pickable.
            tile.SetCheckVisible(cards[i].Claimable);
            tile.ShowClaimState(cards[i].ClaimStatus);
        }

        for (int j = _activeFmvTiles.Count - 1; j >= count; j--)
        {
            _activeFmvTiles[j].OnClicked -= HandleFmvTileClicked;
            _activeFmvTiles[j].ReleaseImage();
            _fmvTilePool.Release(_activeFmvTiles[j]);
            _activeFmvTiles.RemoveAt(j);
        }

        RealignFmvGroups(potCount, count);
        PositionFmvLineSep(potCount, stakeCards?.Count ?? 0);
    }

    /// <summary>
    /// Widens the gap between the last PotCard cell and the first OwnStakeCards cell by _groupGap,
    /// on top of GridLayoutGroup's own spacing.x. Since GridLayoutGroup forces every cell it
    /// manages to the same cellSize, a real grid-managed spacer can't be narrower than a whole
    /// cell — so instead this re-includes every tile in the grid's layout, force-rebuilds once to
    /// get fresh contiguous positions/sizes for the current PotCards/OwnStakeCards split, then
    /// pulls the OwnStakeCards tiles back out (LayoutElement.ignoreLayout, same trick _fmvLineSep
    /// uses) and nudges each one right by _groupGap. Re-running the rebuild with everyone
    /// temporarily included avoids compounding the shift on tiles that were already stake-side
    /// (and already nudged) on a previous Show() call.
    ///
    /// contentFmv's own ContentSizeFitter sizes it off GridLayoutGroup's preferred-width, which
    /// only counts grid-managed (non-ignoreLayout) children — so once OwnStakeCards tiles are
    /// pulled out, the fitter under-measures by _groupGap and clips/scrollbars against the wrong
    /// width. Fixed by adding a LayoutElement directly on contentFmv: its default layoutPriority
    /// (1) beats GridLayoutGroup's own contribution (priority 0), so its preferredWidth — the
    /// grid's natural width (captured before excluding anything) plus _groupGap — wins instead.
    /// </summary>
    private void RealignFmvGroups(int potCount, int count)
    {
        if (!(_contentFmv is RectTransform contentRect)) return;

        for (int i = 0; i < count; i++)
        {
            var le = _activeFmvTiles[i].GetComponent<LayoutElement>();
            if (le != null) le.ignoreLayout = false;
        }

        var contentLayoutElement = contentRect.GetComponent<LayoutElement>();
        if (contentLayoutElement != null) contentLayoutElement.preferredWidth = -1f;

        LayoutRebuilder.ForceRebuildLayoutImmediate(contentRect);

        bool hasGap = _groupGap != 0f && potCount > 0 && potCount < count;
        if (!hasGap) return;

        if (contentLayoutElement == null) contentLayoutElement = contentRect.gameObject.AddComponent<LayoutElement>();
        contentLayoutElement.preferredWidth = LayoutUtility.GetPreferredWidth(contentRect) + _groupGap;

        for (int i = potCount; i < count; i++)
        {
            var tile = _activeFmvTiles[i];
            var rt = (RectTransform)tile.transform;
            var le = tile.GetComponent<LayoutElement>();
            if (le == null) le = tile.gameObject.AddComponent<LayoutElement>();
            le.ignoreLayout = true;
            rt.anchoredPosition = new Vector2(rt.anchoredPosition.x + _groupGap, rt.anchoredPosition.y);
        }

        LayoutRebuilder.ForceRebuildLayoutImmediate(contentRect);
    }

    /// <summary>
    /// Moves LineSep to sit in the gap right after the last PotCard cell — GridLayoutGroup lays
    /// cells out left-to-right from contentFmv's left edge (it skips LineSep itself, since
    /// LineSep's LayoutElement.ignoreLayout excludes it from that arithmetic), so the boundary is
    /// just potCount whole cells (cellSize.x + spacing.x each), centered in the following gap
    /// (widened by RealignFmvGroups' _groupGap, so the centering shifts by half of that too).
    /// Hidden whenever either side is empty — a divider with nothing on one side isn't separating
    /// anything.
    /// </summary>
    private void PositionFmvLineSep(int potCount, int stakeCount)
    {
        if (_fmvLineSep == null) return;

        bool show = potCount > 0 && stakeCount > 0;
        _fmvLineSep.gameObject.SetActive(show);
        if (!show) return;

        var grid = _contentFmv != null ? _contentFmv.GetComponent<GridLayoutGroup>() : null;
        float cellStep = grid != null ? grid.cellSize.x + grid.spacing.x : 0;
        float spacing = grid != null ? grid.spacing.x : 0;

        _fmvLineSep.anchoredPosition = new Vector2(potCount * cellStep - spacing / 2f + _groupGap / 2f,
            _fmvLineSep.anchoredPosition.y);
    }

    /// <summary>Read-only mirror of whichever pot cards are currently checked in the FMV list — no click handling of its own, same reuse-in-place shape as SetFmvCards.</summary>
    private void SetFeeCards(List<CardTileData> cards)
    {
        if (_feeTilePool == null) return;

        int count = cards?.Count ?? 0;
        for (int i = 0; i < count; i++)
        {
            CardTile tile;
            if (i < _activeFeeTiles.Count)
            {
                tile = _activeFeeTiles[i];
            }
            else
            {
                tile = _feeTilePool.Get();
                tile.transform.SetAsLastSibling();
                _activeFeeTiles.Add(tile);
            }

            tile.SetData(cards[i], _scaleReduce);
        }

        for (int j = _activeFeeTiles.Count - 1; j >= count; j--)
        {
            _activeFeeTiles[j].ReleaseImage();
            _feeTilePool.Release(_activeFeeTiles[j]);
            _activeFeeTiles.RemoveAt(j);
        }
    }

    /// <summary>
    /// Toggles one pot card's checked state and keeps the fee list/summary in sync — matches the
    /// tapped tile by its own Data reference (same reasoning as ClaimPopup.HandleRowClaimClicked),
    /// since tiles are pooled/reused. Checking (not unchecking) is refused with a popup alert
    /// instead of toggling if it would push the offset above the required fee — RecomputeFeeSummary
    /// clamps Total at 0 rather than refunding the excess, so over-covering is a dead loss for the
    /// player, not a harmless overshoot. A non-claimable card's whole tile is still tappable (its
    /// checkbox is merely hidden by SetFmvCards, not disabled) — swallow the tap outright rather
    /// than let a hidden checkbox silently flip on.
    /// </summary>
    private void HandleFmvTileClicked(CardTileData data)
    {
        if (data == null || !data.Claimable) return;

        var tile = _activeFmvTiles.Find(t => t.Data == data);
        if (tile == null) return;

        bool nowChecked = !tile.IsChecked;

        if (nowChecked)
        {
            double feeRequired = FilterHelper.ParseNumeric(_pendingClaim?.FeeUsdc);
            double offsetValue =
                _selectedFeeCards.Sum(card => FilterHelper.ParseNumeric(card.CardDetailData?.InsuredValue));
            double cardValue = FilterHelper.ParseNumeric(data.CardDetailData?.InsuredValue);

            if (offsetValue + cardValue > feeRequired)
            {
                UIManager.Instance.ShowToast(
                    LanguageManager.Localized(LanguageManager.StringTableId.HomeScene, "CLAIM_EXCEEDS_FEE", "This card exceeds the remaining fee."),
                    ToastMessage.ToastType.Error);
                return;
            }
        }

        tile.SetChecked(nowChecked);

        if (nowChecked) _selectedFeeCards.Add(data);
        else _selectedFeeCards.RemoveAll(card => card.TokenId == data.TokenId);

        SetFeeCards(_selectedFeeCards);
        RecomputeFeeSummary();
    }

    /// <summary>
    /// Fee (PvpClaimState.FeeUsdc, fixed per match) minus Offset (sum of the cards currently
    /// checked/mirrored into the fee list) — Total is clamped at 0 since over-covering the fee
    /// with cards doesn't refund USDC. _feeText doubles as ScrollFee's running-total header, the
    /// same role NumFMVTag/FMVText plays for ScrollFMV.
    /// </summary>
    private void RecomputeFeeSummary()
    {
        double feeRequired = FilterHelper.ParseNumeric(_pendingClaim?.FeeUsdc);
        double offsetValue =
            _selectedFeeCards.Sum(card => FilterHelper.ParseNumeric(card.CardDetailData?.InsuredValue));
        double total = Math.Max(0, feeRequired - offsetValue);

        // Offset is displayed as a negative only once it's actually covering something (offsetValue
        // is always >= 0, a sum of InsuredValue) — "-$0" at zero would read wrong.
        string offsetText = offsetValue > 0
            ? $"-${NumberFormat.Shorten((decimal)offsetValue)}"
            : $"${NumberFormat.Shorten(0m)}";

        if (_amountFeeText != null) _amountFeeText.text = $"${NumberFormat.Shorten((decimal)feeRequired)}";
        if (_amountOffsetText != null) _amountOffsetText.text = offsetText;
        if (_amountTotalText != null) _amountTotalText.text = $"${NumberFormat.Shorten((decimal)total)}";
        if (_feeText != null) _feeText.text = offsetText;

        // Offered cards cover part of the fee, USDC balance covers the rest — only a real problem
        // if the two combined still fall short of feeRequired. Gated on UsdcBalanceKnown: if the
        // last balance fetch failed, UsdcBalance is stale/0 rather than a confirmed reading, and
        // flagging "insufficient" off that would be a false positive (see GameManager
        // .FetchAndCacheUsdcBalance / ClaimPopup.FetchUsdcBalanceAsync).
        bool balanceKnown = GameManager.HasInstance && GameManager.Instance.UsdcBalanceKnown;
        double usdcBalance = balanceKnown ? GameManager.Instance.UsdcBalance : 0;
        _insufficientFunds = balanceKnown && offsetValue + usdcBalance < feeRequired;
        if (_balanceText != null)
            _balanceText.text = balanceKnown
                ? LanguageManager.Localized(LanguageManager.StringTableId.HomeScene, "BALANCE_DISPLAY",
                    $"Your balance: {NumberFormat.Shorten((decimal)usdcBalance)} USDC", NumberFormat.Shorten((decimal)usdcBalance))
                : LanguageManager.Localized(LanguageManager.StringTableId.HomeScene, "BALANCE_DISPLAY", "Your balance: -- USDC", "--");
        if (_insuffText != null) _insuffText.gameObject.SetActive(_insufficientFunds);
        if (_confirmButton != null) _confirmButton.interactable = !_insufficientFunds;
    }

    private void HandleConfirmClicked()
    {
        if (_pendingClaim == null || _insufficientFunds) return;
        PrepareClaimAsync(_pendingClaim).Forget();
    }

    /// <summary>
    /// POST /pvp/matches/{matchId}/claims (or POST /pve/games/{gameAddress}/claims when
    /// _pendingClaimIsPve — data.MatchId is really that game's GameAddress, see
    /// ClaimPopup.ToPvpShape), then the matching ContractManager.SubmitClaimGameAsync overload to
    /// sign + broadcast the unsigned claim_game instruction(s) it returns. Doesn't touch the list
    /// row's Claim/Processing display itself — ClaimPopup.TrackClaimUntilCompleteAsync is the only
    /// thing that ever updates that, off a fresh PvpClaimState, once OnClaimSubmitted hands it the
    /// matchId (+ ClaimPopup's own _pveMatchIds membership check) to start tracking against
    /// either GET /pvp/matches/{matchId}/claim or GET /pve/games/{gameAddress}/claim as
    /// appropriate. Only closes this view on success — a failure at either step leaves it open
    /// over the same match/game so the user can retry Confirm without having to re-open it from
    /// the list.
    /// </summary>
    private async UniTaskVoid PrepareClaimAsync(PvpClaimState data)
    {
        UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.HomeScene, "PREPARING_CLAIM", "Preparing claim..."),
            maxShowSeconds: PopupLoading.ExtendedMaxShowSeconds);

        bool isPve = _pendingClaimIsPve;

        try
        {
            ChainSubmitResult result;
            try
            {
                var offsetMints = _selectedFeeCards.Select(card => card.TokenId).ToList();
                var idempotencyKey = Guid.NewGuid().ToString();

                if (isPve)
                {
                    var request = new PvePrepareClaimRequest { IdempotencyKey = idempotencyKey, OffsetMints = offsetMints };
                    GameLog.Log($"[ClaimDetailViewUI] POST /pve/games/{data.MatchId}/claims — " +
                                $"offsetMints={request.OffsetMints.Count}, idempotencyKey={request.IdempotencyKey}.");
                    var pveResponse = await RestService.PreparePveClaim(
                        NetworkManager.Instance.BaseUrl, GameManager.Instance.GetAccessToken(), data.MatchId, request);
                    GameLog.Log(
                        $"[ClaimDetailViewUI] POST /pve/games/{data.MatchId}/claims <- {JsonConvert.SerializeObject(pveResponse)}");
                    result = await ContractManager.Instance.SubmitClaimGameAsync(pveResponse);
                }
                else
                {
                    var request = new PvpPrepareClaimRequest { IdempotencyKey = idempotencyKey, OffsetMints = offsetMints };
                    GameLog.Log($"[ClaimDetailViewUI] POST /pvp/matches/{data.MatchId}/claims — " +
                                $"offsetMints={request.OffsetMints.Count}, idempotencyKey={request.IdempotencyKey}.");
                    var pvpResponse = await RestService.PrepareClaim(
                        NetworkManager.Instance.BaseUrl, GameManager.Instance.GetAccessToken(), data.MatchId, request);
                    GameLog.Log(
                        $"[ClaimDetailViewUI] POST /pvp/matches/{data.MatchId}/claims <- {JsonConvert.SerializeObject(pvpResponse)}");
                    result = await ContractManager.Instance.SubmitClaimGameAsync(pvpResponse);
                }
            }
            catch (ApiException e)
            {
                // The raw response body is server JSON, not player copy — logged, not shown.
                GameLog.LogError($"[ClaimDetailViewUI] PrepareClaim failed for match {data.MatchId}: {e.Message} {e.ResponseBody}");
                ShowClaimFailedPopup(() => PrepareClaimAsync(data).Forget());
                return;
            }
            catch (Exception e)
            {
                GameLog.LogError(
                    $"[ClaimDetailViewUI] claim_game submission threw unexpectedly for match {data.MatchId}: {e}");
                await TryCancelClaimAsync(data.MatchId, isPve);
                ShowClaimFailedPopup(onRetry: null);
                return;
            }

            if (!result.Success)
            {
                // Which stage failed is diagnostic detail for the log; the player gets the one
                // localized claim-failed message either way.
                var message = result.FailureStage switch
                {
                    TransferFailureStage.Build => "Claim failed while preparing the transaction.",
                    TransferFailureStage.Send => "Claim failed while sending the transaction.",
                    _ => $"Claim failed: {result.ErrorMessage}",
                };
                GameLog.LogWarning($"[ClaimDetailViewUI] {message}");
                await TryCancelClaimAsync(data.MatchId, isPve);
                ShowClaimFailedPopup(() => PrepareClaimAsync(data).Forget());
                return;
            }

            GameLog.Log($"[ClaimDetailViewUI] claim_game tx submitted for match {data.MatchId}: {result.Signature}");

            // The tx already landed on-chain at this point (SubmitClaimGameAsync's Success implies
            // Web3.Wallet.SignAndSendTransaction reached Commitment.Confirmed), but the backend's
            // own claim-state projector (PENDING → COMPLETED) is still catching up — that's
            // ClaimPopup's job to track against the row, not this review screen's, so hand off via
            // OnClaimSubmitted and close immediately rather than sitting on a "Confirming..."
            // spinner here.
            UIManager.Instance.ShowToast(LanguageManager.Localized(LanguageManager.StringTableId.HomeScene, "CLAIM_SUBMITTED", "Claim submitted"), ToastMessage.ToastType.Success);
            // Rake (if any) was just paid out of the winner's USDC — refresh the cached balance so
            // the next match reviewed in this same ClaimPopup session (and CardBarUI's chip) don't
            // read the pre-claim amount. Fire-and-forget: this view is closing regardless of outcome.
            if (GameManager.HasInstance) GameManager.Instance.FetchAndCacheUsdcBalance().Forget();
            OnClaimSubmitted?.Invoke(data.MatchId);
            Hide();
        }
        catch (Exception e)
        {
            GameLog.LogError($"[ClaimDetailViewUI] PrepareClaimAsync threw unexpectedly for match {data.MatchId}: {e}");
            ShowClaimFailedPopup(onRetry: null);
        }
        finally
        {
            UIManager.Instance.HideLoading();
        }
    }

    /// <summary>Every PrepareClaimAsync failure popup — Message's CLAIM_FAILED copy/title, with a
    /// Retry button when onRetry is given (a retry can plausibly succeed) or just OK when not (an
    /// unexpected exception, where retrying the same path would likely throw again).</summary>
    private static void ShowClaimFailedPopup(Action onRetry)
    {
        string message = LanguageManager.Localized(LanguageManager.StringTableId.Message, "CLAIM_FAILED",
            "We couldn't complete your claim. Please try again.");
        string title = LanguageManager.Localized(LanguageManager.StringTableId.Message, "CLAIM_FAILED_TITLE", "Claim Failed");

        if (onRetry != null)
            UIManager.Instance.ShowPopupConfirm(message, title: title,
                confirmText: LanguageManager.Localized(LanguageManager.StringTableId.Common, "RETRY", "Retry"),
                onConfirm: onRetry);
        else
            UIManager.Instance.ShowPopupConfirm(message, title: title,
                confirmText: LanguageManager.Localized(LanguageManager.StringTableId.Common, "OK", "OK"));
    }

    /// <summary>
    /// Best-effort POST /pvp/matches/{matchId}/claims/cancel (or POST
    /// /pve/games/{gameAddress}/claims/cancel when isPve), called once PrepareClaim has already
    /// put a PENDING claim on the server but the on-chain claim_game leg then fails or is
    /// declined — without this, that orphaned PENDING claim would block a retry (server returns
    /// 409 CLAIM_ALREADY_PROGRESSED/CLAIM_NOT_PENDING/requires waiting out claimDeadline for a
    /// still-PENDING claim — see Pvp/PveCancelClaimResponse's doc comments) even though nothing
    /// ever landed on-chain. Not called when PrepareClaim itself fails (ClaimDetailViewUI.cs's
    /// ApiException catch above), since no claim was created in that case. Swallows its own
    /// failure — this is cleanup alongside a claim failure the user is already being shown; a
    /// cancel-side error shouldn't replace or block that popup.
    /// </summary>
    private async UniTask TryCancelClaimAsync(string matchId, bool isPve)
    {
        try
        {
            if (isPve)
            {
                GameLog.Log($"[ClaimDetailViewUI] POST /pve/games/{matchId}/claims/cancel — abandoning stale claim...");
                var response = await RestService.CancelPveClaim(NetworkManager.Instance.BaseUrl,
                    GameManager.Instance.GetAccessToken(), matchId);
                GameLog.Log(
                    $"[ClaimDetailViewUI] POST /pve/games/{matchId}/claims/cancel <- {JsonConvert.SerializeObject(response)}");
            }
            else
            {
                GameLog.Log($"[ClaimDetailViewUI] POST /pvp/matches/{matchId}/claims/cancel — abandoning stale claim...");
                var response = await RestService.CancelClaim(NetworkManager.Instance.BaseUrl,
                    GameManager.Instance.GetAccessToken(), matchId);
                GameLog.Log(
                    $"[ClaimDetailViewUI] POST /pvp/matches/{matchId}/claims/cancel <- {JsonConvert.SerializeObject(response)}");
            }
        }
        catch (Exception e)
        {
            GameLog.LogWarning($"[ClaimDetailViewUI] CancelClaim failed for match {matchId}: {e.Message}");
        }
    }
}