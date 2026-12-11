using System;
using System.Collections.Generic;
using System.Linq;
using AGame.Core;
using Cysharp.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>Which terminal CardTileQueueState a confirmed item resolves to — Deposited for a
/// deposit, Withdrew for a withdraw. Set once via Show, not per-item, since a single
/// TransferProgressContentUI overlay only ever shows one operation (all deposit or all withdraw)
/// at a time.</summary>
public enum TransferKind
{
    Deposit,
    Withdraw,
}

/// <summary>
/// TransferProgressContent.prefab's controller — a modal overlay shown for the duration of a
/// deposit/withdraw's whole sign/send call, as a richer stand-in for UIManager's generic loading
/// spinner (see ProcessPocketViewUI.HandleConfirmClicked). The "Block" scrim's Button mirrors
/// ConfirmButton (see HandleConfirmClicked) rather than the usual scrim-tap-to-dismiss, and its
/// interactable is toggled instead of its GameObject's active state — unlike ConfirmButton, the
/// scrim must stay visible throughout as the modal backdrop.
///
/// Content is a pooled CardTile row (ObjectPool&lt;CardTile&gt;, same approach as
/// PocketViewUI's own grid, just a separate pool scoped to this overlay) rendering whichever
/// cards are being transferred. Each tile's CardTileQueueState badge tracks that specific card
/// through two phases: the submit loop itself (ReportItemStatus, wired to ContractManager) —
/// Queued (Show's default) -> Waiting (TransferItemStatus.Started) -> Finalizing (Submitted,
/// i.e. signed/sent, not yet confirmed on-chain) or Cancelled (Skipped — the user declined that
/// item's sign prompt) or Failed (a hard Build/Send/Rejected error) — and then, for whatever's
/// Finalizing, bag:state's own async confirmation (HandleBagCardDataChanged, wired to
/// CardDataCache.OnBagCardDataChanged): Deposited once that mint actually shows up in
/// BagCardData with an available status, or Withdrew once it's gone from BagCardData entirely
/// (kind-dependent — see TransferKind). TextAmount starts at "0/{total}" on Show and ticks up by
/// one per submit-loop terminal outcome (Started doesn't count, and neither does the later
/// Finalizing -> Deposited/Withdrew transition — that's just refining an already-counted
/// Submitted, not a new outcome).
///
/// ConfirmButton stays hidden until every card has reached a submit-loop terminal state
/// (ReportItemStatus' processedCount == totalCount) — see WaitForConfirmAsync, which
/// TransferSubmitFlow awaits on its success path instead of Hide()ing immediately, so the player
/// gets to see the final result before dismissing it. This doesn't wait for Finalizing cards to
/// actually confirm first (that's async and open-ended — bag:state's own push arrives whenever
/// it arrives), so it's normal for the player to dismiss while 1+ tiles are still Finalizing;
/// HandleBagCardDataChanged simply no-ops once ReleaseAllTiles has already cleared them. Tapping
/// ConfirmButton (or, if this overlay has no ConfirmButton wired, WaitForConfirmAsync being
/// called at all) hides the overlay itself and hands back every card that ended up Failed or
/// Cancelled, so the caller can decide what to do with whatever didn't make it (e.g. leave it
/// selected for a retry) instead of that information being dropped.
/// </summary>
public class TransferProgressContentUI : MonoBehaviour
{
    [SerializeField] private GameObject _root;
    [SerializeField] private Button _scrimButton;
    [SerializeField] private RectTransform _cardGridContent;
    [SerializeField] private GameObject _cardTilePrefab;
    [SerializeField] private TextMeshProUGUI _amountText;
    [SerializeField] private Button _confirmButton;
    [SerializeField] private ScrollRect _cardGridScrollRect;

    [Header("Mode title (mutually exclusive, toggled by Show's kind)")] [SerializeField]
    private GameObject _depositTitle;

    [SerializeField] private GameObject _withdrawTitle;

    [SerializeField] private float _scaleReduce = 0.97f;
    [SerializeField] private float _cardWidth = 373;
    [SerializeField] private float _cardSpace = 20f;

    private ObjectPool<CardTile> _tilePool;
    private readonly List<CardTile> _activeTiles = new();
    private readonly List<CardTileData> _failedOrCancelledCards = new();

    // Mints currently sitting at CardTileQueueState.Finalizing — submitted successfully, still
    // waiting on bag:state to actually confirm them (see HandleBagCardDataChanged). Cleared fresh
    // on every Show(); a mint still lingering here after Hide() just means HandleBagCardDataChanged
    // will no-op on it later (no tile left to update), not a leak worth guarding against.
    private readonly HashSet<string> _finalizingMints = new();

    private int _totalCount;
    private int _processedCount;
    private TransferKind _kind;
    private UniTaskCompletionSource<List<CardTileData>> _confirmTcs;

    /// <summary>Fires from ApplyQueueState every time a card's CardTileData.QueueState actually
    /// changes — lets whatever view is showing behind this overlay (BagViewUI/ProcessPocketViewUI,
    /// both of which own a reference to their own instance of this prefab) re-render live instead
    /// of only picking up the new badge the next time something else (a CardDataCache push, a tab
    /// switch) happens to refresh their grid.</summary>
    public event Action<CardTileData> OnCardQueueStateChanged;

    private void Awake()
    {
        var cardTilePrefab = _cardTilePrefab != null ? _cardTilePrefab.GetComponent<CardTile>() : null;
        if (cardTilePrefab != null && _cardGridContent != null)
            _tilePool = new ObjectPool<CardTile>(cardTilePrefab, 0, _cardGridContent);

        if (_confirmButton != null) _confirmButton.onClick.AddListener(HandleConfirmClicked);
        if (_scrimButton != null) _scrimButton.onClick.AddListener(HandleConfirmClicked);
        CardDataCache.Instance.OnBagCardDataChanged += HandleBagCardDataChanged;
    }

    /// <summary>Fallback for whatever active tiles Hide() never got a chance to release —
    /// fires whenever this component's own GameObject is deactivated for any reason (not just
    /// Hide()'s own _root.SetActive(false), which is a child panel toggle that doesn't disable
    /// this component at all), e.g. a parent popup (BagViewUI/ProcessPocketViewUI/
    /// CreateTableViewUI/JoinTableViewUI) closing or the scene tearing down while a transfer is
    /// still mid-flight (Queued/Waiting/Finalizing — before every card reached a terminal state
    /// and Hide() became reachable). Also covers OnDestroy, since Unity always runs OnDisable
    /// before OnDestroy on an active object. Without this, whatever cards were still active
    /// would keep showing their last CardTileData.QueueState indefinitely on any other view
    /// still rendering them. Also resolves a still-pending WaitForConfirmAsync (with whatever
    /// Failed/Cancelled cards were collected so far, same as a Confirm tap) — ConfirmButton is
    /// gone along with this overlay, so otherwise TransferSubmitFlow's await would never return.</summary>
    private void OnDisable()
    {
        _confirmTcs?.TrySetResult(new List<CardTileData>(_failedOrCancelledCards));
        ReleaseAllTiles();
    }

    private void OnDestroy()
    {
        if (_confirmButton != null) _confirmButton.onClick.RemoveListener(HandleConfirmClicked);
        if (_scrimButton != null) _scrimButton.onClick.RemoveListener(HandleConfirmClicked);
        if (CardDataCache.HasInstance) CardDataCache.Instance.OnBagCardDataChanged -= HandleBagCardDataChanged;
    }

    /// <summary>Shows the overlay and populates Content with one tile per card being
    /// transferred — call once per deposit/withdraw request (e.g. right before the bag:deposit/
    /// bag:withdraw emit in ProcessPocketViewUI.HandleConfirmClicked), then WaitForConfirmAsync
    /// once that call's result comes back. Every tile starts at CardTileQueueState.Queued —
    /// ReportItemStatus moves a specific one to Waiting then Finalizing/Cancelled/Failed as
    /// ContractManager's submit loop reaches it; HandleBagCardDataChanged later resolves whatever's
    /// Finalizing to Deposited/Withdrew once bag:state actually confirms it. kind picks which of
    /// those two a confirmed item resolves to — defaults to Deposit since only
    /// ProcessPocketViewUI's withdraw flow ever needs the other. Also toggles _depositTitle/
    /// _withdrawTitle so exactly one mode title is active, matching kind, and resets the card
    /// grid's scroll position back to the start (see ResetScrollPosition) so a previous
    /// transfer's scroll offset doesn't carry over into this one. ConfirmButton starts hidden and
    /// a fresh completion source is armed — see WaitForConfirmAsync.</summary>
    public void Show(List<CardTileData> cards, TransferKind kind = TransferKind.Deposit)
    {
        if (_root != null) _root.SetActive(true);
        if (_confirmButton != null) _confirmButton.gameObject.SetActive(false);
        if (_scrimButton != null) _scrimButton.interactable = false;
        // A previous batch's wait still pending (never confirmed) would otherwise hang forever
        // once its completion source is replaced below.
        _confirmTcs?.TrySetResult(new List<CardTileData>(_failedOrCancelledCards));
        _confirmTcs = new UniTaskCompletionSource<List<CardTileData>>();
        _failedOrCancelledCards.Clear();
        _finalizingMints.Clear();

        ReleaseAllTiles();
        _totalCount = cards?.Count ?? 0;
        _processedCount = 0;
        _kind = kind;

        if (_depositTitle != null) _depositTitle.SetActive(kind == TransferKind.Deposit);
        if (_withdrawTitle != null) _withdrawTitle.SetActive(kind == TransferKind.Withdraw);
        ResetScrollPosition();

        if (_tilePool != null && cards != null)
        {
            foreach (var card in cards)
            {
                var tile = _tilePool.Get();
                tile.transform.SetAsLastSibling();
                tile.SetData(card, _scaleReduce);
                // This overlay only ever shows the Queue badge (this transfer's own submit
                // progress) — SetData already reset State to Available (no badge) and Check to
                // hidden, so both are deliberately left alone rather than calling SetState(card?
                // .Status)/SetCheckVisible(true): a card mid-deposit already carries a real bag
                // Status ("pending_deposit" — see CardDataCache.SetBagCardData) by the time this
                // fires, which would otherwise show a redundant/conflicting State badge right
                // next to the Queue one.
                ApplyQueueState(tile, CardTileQueueState.Queued);
                _activeTiles.Add(tile);
            }
        }

        UpdateAmountText();
    }

    /// <summary>Wire to ContractManager.SubmitDepositAsync/SubmitWithdrawAsync's onItemProcessed —
    /// fired for every status change the submit loop reports for one item (see TransferItemStatus).
    /// Matches the tile by mint rather than list order, since the submit loop's own item order
    /// (server-assigned Position) isn't guaranteed to match whatever order Show's card list was
    /// in. Started only updates the badge (still in progress, not counted toward TextAmount yet).
    /// Every other status is terminal for the submit loop itself, so it also ticks the counter
    /// and, once every card has one, reveals ConfirmButton — Submitted specifically lands on
    /// Finalizing (not yet actually confirmed) and is tracked in _finalizingMints for
    /// HandleBagCardDataChanged to resolve later, while Skipped/Failed are stashed directly into
    /// _failedOrCancelledCards (see WaitForConfirmAsync) since those are already final.</summary>
    public void ReportItemStatus(string mint, TransferItemStatus status)
    {
        var tile = _activeTiles.Find(t => t.Data?.TokenId == mint);

        if (status == TransferItemStatus.Started)
        {
            ApplyQueueState(tile, CardTileQueueState.Waiting);
            return;
        }

        var queueState = status switch
        {
            TransferItemStatus.Submitted => CardTileQueueState.Finalizing,
            TransferItemStatus.Skipped => CardTileQueueState.Cancelled,
            _ => CardTileQueueState.Failed,
        };
        ApplyQueueState(tile, queueState);

        if (status == TransferItemStatus.Submitted)
            _finalizingMints.Add(mint);
        else if (tile != null)
            _failedOrCancelledCards.Add(tile.Data);

        _processedCount++;
        UpdateAmountText();
        if (_processedCount >= 3) //only start auto-scroll when reaching item 4 and onward
            UpdateScrollByNext();

        if (_processedCount >= _totalCount)
        {
            if (_confirmButton != null) _confirmButton.gameObject.SetActive(true);
            if (_scrimButton != null) _scrimButton.interactable = true;
        }
    }

    /// <summary>Resolves whatever's still Finalizing (see ReportItemStatus) against bag:state's
    /// latest BagCardData — Deposit kind: Deposited once that mint appears with an available
    /// status (null/empty/"available", same convention as CommitConfirmedDeposits/
    /// HandleTileClicked's own availability checks); Withdraw kind: Withdrew once it's gone from
    /// BagCardData entirely. No-ops once _finalizingMints is empty (the common case — most bag:
    /// state pushes have nothing to do with an in-flight transfer), and a mint resolving after
    /// Hide() already released this overlay's tiles just updates _finalizingMints with nothing
    /// left to visually reflect.</summary>
    private void HandleBagCardDataChanged(List<CardTileData> bagCards)
    {
        if (_finalizingMints.Count == 0) return;

        var cards = bagCards ?? new List<CardTileData>();
        var availableMints = new HashSet<string>(cards
            .Where(card => card != null && (string.IsNullOrEmpty(card.Status) || card.Status == "available"))
            .Select(card => card.TokenId));
        var presentMints = new HashSet<string>(cards.Where(card => card != null).Select(card => card.TokenId));

        foreach (var mint in _finalizingMints.ToList())
        {
            bool confirmed = _kind == TransferKind.Withdraw
                ? !presentMints.Contains(mint)
                : availableMints.Contains(mint);
            if (!confirmed) continue;

            _finalizingMints.Remove(mint);
            var tile = _activeTiles.Find(t => t.Data?.TokenId == mint);
            ApplyQueueState(tile, _kind == TransferKind.Withdraw
                ? CardTileQueueState.Withdrew
                : CardTileQueueState.Deposited);
        }
    }

    /// <summary>Sets both the tile's own visual badge and its underlying CardTileData.QueueState
    /// (see that method's doc comment) — every call site below goes through this instead of
    /// tile.SetQueueState directly, so any other view rendering this same CardTileData instance
    /// (e.g. BagViewUI's grid underneath this overlay) picks up the same badge on its next
    /// render pass, not just this overlay's own tile.</summary>
    private void ApplyQueueState(CardTile tile, CardTileQueueState state)
    {
        if (tile == null) return;
        tile.SetQueueState(state);
        var data = tile.Data;
        if (data == null) return;

        var previous = data.QueueState;
        data.SetQueueState(state);
        if (data.QueueState != previous) OnCardQueueStateChanged?.Invoke(data);
    }

    private void UpdateAmountText()
    {
        if (_amountText != null) _amountText.text = $"{_processedCount}/{_totalCount}";
    }

    private void HandleConfirmClicked()
    {
        var result = new List<CardTileData>(_failedOrCancelledCards);
        Hide();
        _confirmTcs?.TrySetResult(result);
    }

    /// <summary>Resolves once ConfirmButton is tapped (only ever shown after every card reaches a
    /// terminal state — see ReportItemStatus) with every card that ended up Failed/Cancelled, or
    /// immediately with that same (already-complete) list if this overlay has no ConfirmButton
    /// wired at all. Either way, the overlay is hidden by the time this resolves — callers (see
    /// TransferSubmitFlow) await this instead of calling Hide() themselves on the success path, so
    /// the overlay's final per-card result stays on screen until the player dismisses it rather
    /// than vanishing the instant the submit call returns.</summary>
    public UniTask<List<CardTileData>> WaitForConfirmAsync()
    {
        if (_confirmButton != null) return _confirmTcs.Task;

        var result = new List<CardTileData>(_failedOrCancelledCards);
        Hide();
        return UniTask.FromResult(result);
    }

    /// <summary>Builds the onItemProcessed callback SubmitDepositAsync/SubmitWithdrawAsync expect
    /// (see their own doc comments), bound to progressUi.ReportItemStatus — one shared factory
    /// instead of every caller (ProcessPocketViewUI, TableCardViewUI, ...) writing its own
    /// null-conditional lambda. Returns null (SubmitDepositAsync/SubmitWithdrawAsync's own
    /// "no callback" default) when progressUi is null, e.g. a view that never wired one up.</summary>
    public static Action<string, TransferItemStatus> ProgressCallback(TransferProgressContentUI progressUi) =>
        progressUi == null ? null : progressUi.ReportItemStatus;

    public void Hide()
    {
        if (_root != null) _root.SetActive(false);
        ReleaseAllTiles();
    }

    private void UpdateScrollByNext()
    {
        // Same "no ScrollRect wired" variant ResetScrollPosition tolerates.
        if (_cardGridScrollRect == null || _cardGridContent == null) return;

        Canvas.ForceUpdateCanvases();

        var viewport = _cardGridScrollRect.viewport != null
            ? _cardGridScrollRect.viewport
            : (RectTransform)_cardGridScrollRect.transform;
        float contentWidth = _cardGridContent.rect.width;
        float viewportWidth = viewport.rect.width;
        float scrollableWidth = contentWidth - viewportWidth;

        if (scrollableWidth <= 0)
        {
            _cardGridScrollRect.horizontalNormalizedPosition = 0f;
            return;
        }

        // Current scroll offset in pixels
        float currentOffsetPixels = _cardGridScrollRect.horizontalNormalizedPosition * scrollableWidth;

        // Move forward by exactly one card's worth
        float targetOffsetPixels = currentOffsetPixels + (_cardWidth + _cardSpace);

        float normalizedX = Mathf.Clamp01(targetOffsetPixels / scrollableWidth);
        _cardGridScrollRect.horizontalNormalizedPosition = normalizedX;
    }

    /// <summary>Snaps the card grid's ScrollRect back to its start (left edge — this grid only
    /// ever scrolls horizontally, see the prefab's ScrollRect.m_Horizontal/m_Vertical) so a fresh
    /// Show() doesn't keep whatever offset the player scrolled to during the previous transfer.
    /// No-ops if this prefab variant has no ScrollRect wired.</summary>
    private void ResetScrollPosition()
    {
        if (_cardGridScrollRect == null) return;
        _cardGridScrollRect.horizontalNormalizedPosition = 0f;
        _cardGridScrollRect.verticalNormalizedPosition = 1f;
    }

    /// <summary>Releases every active tile back to the pool — called both by Hide() (this
    /// overlay is done with this batch entirely) and by Show() (clearing out the previous batch
    /// before populating the next one). Either way this overlay is done tracking these cards, so
    /// each one's CardTileData.QueueState is reset back to None first (via ApplyQueueState, same
    /// as every other transition) rather than left showing a stale Queued/Finalizing/Failed/
    /// etc. badge indefinitely on whatever other view is still rendering it (see
    /// OnCardQueueStateChanged's own doc comment).</summary>
    private void ReleaseAllTiles()
    {
        if (_tilePool == null) return;

        foreach (var tile in _activeTiles)
        {
            ApplyQueueState(tile, CardTileQueueState.None);
            tile.ReleaseImage();
            _tilePool.Release(tile);
        }

        _activeTiles.Clear();
    }
}