using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

/// <summary>
/// ProcessPocketView.prefab's controller — a standalone "pick cards" popup (own Scrim + root,
/// not a PocketPopup tab), reusing PocketViewUI's shared grid/pool/sort/collection-filter
/// machinery. Only ever opened in Deposit mode now: WalletViewUI's Deposit button and
/// BagViewUI's Add Cards button (same mode — both mean "pick wallet cards to add to the bag").
/// Withdraw mode/ProcessMode.Withdraw and everything under it (HandleBagWithdraw, GetCardData's
/// Withdraw branch, etc.) are kept in this file but are dead code — BagViewUI's own Withdraw
/// button handles withdrawing entirely in-place on its own tab now (see BagViewUI's class doc
/// comment) instead of opening this popup, and PocketPopup (which owns the actual bag:deposit/
/// bag:withdraw subscriptions — see its own class doc comment) never forwards a withdraw payload
/// here, so nothing in this class reacts to a withdraw response anymore. Resuming an operation
/// (ResumeDeposit/ResumeWithdraw) moved to
/// TransferSubmitFlow — it's just a loading message + resume emit, nothing view-specific about
/// it, so every caller (PocketPopup, CreateTableViewUI, JoinTableViewUI) calls that directly now
/// instead of going through this class.
///
/// The only subclass that overrides ShowCheckboxes to true — every tile here always shows its
/// Check/CheckNone pair and every tap toggles it (see OnTileClicked), where BagViewUI/
/// WalletViewUI just browse (tap opens CardDetailUI, no checkboxes at all, no Cancel/Confirm).
/// Its own Cancel/Confirm buttons + "Selected N Cards" text live here rather than on the
/// shared base, since this is the only view that needs them now that Add Cards/Deposit both open
/// this popup instead of switching BagViewUI/WalletViewUI into a selecting mode of their own.
///
/// Confirm wires Deposit mode to bag:deposit (BagSocketClient.EmitBagDepositCreate +
/// BagManager.OnBagDeposit) — PocketPopup owns the actual OnBagDeposit subscription (for its own
/// whole lifetime, in its own Awake/OnDestroy, not just while the popup is shown, since
/// BagManager's passthrough events have no server-side subscription to avoid double-paying for —
/// see BagManager's class doc comment) and forwards every payload straight to HandleBagDeposit
/// below, kept public for exactly that. HandleBagDeposit delegates to TransferSubmitFlow (shared with
/// TableCardViewUI's own deposit flow — see that class' doc comment for why), which owns the
/// "prepared" response's actual build→sign→send work (via
/// ContractManager.Instance.SubmitDepositAsync, UI-agnostic, reusable) and firing
/// EmitBagDepositCancel(operation.Id) whenever an item never got submitted so it isn't left stuck
/// "pending" server-side — this class only supplies its own loading state/popup teardown as
/// callbacks.
///
/// Reactively refreshes off CardDataCache.OnWalletCardDataChanged/OnBagCardDataChanged (see
/// HandleWalletCardDataChanged/HandleBagCardDataChanged), mirroring WalletViewUI/BagViewUI's own
/// same-named handlers, rather than only ever calling SetData() at fixed points (Show/
/// HandleTransferOutcome) — this popup can stay open across an entire deposit/withdraw's
/// async lifecycle, e.g. bag:state's optimistic "operation_started" push pulling a card out of
/// the list the instant the operation is created, followed later by an "operation_cancelled" push
/// putting it back once a failure is cancelled (see TransferSubmitFlow) — without this, that
/// restore would leave the card missing from this popup's own grid indefinitely even though
/// CardDataCache itself was already correct again underneath it.
/// </summary>
public class ProcessPocketViewUI : PocketViewUI
{
    /// <summary>Which of CardDataCache's two lists this popup is picking from — set by Show(), read by GetCardData/HandleConfirmClicked.</summary>
    public enum ProcessMode
    {
        Deposit,
        Withdraw,
    }

    [SerializeField] private GameObject _root;
    [SerializeField] private Button _scrimButton;
    [SerializeField] private TextMeshProUGUI _currentSelectedText;
    [SerializeField] private Button _confirmButton;

    // Swapped in for _confirmButton once a deposit/withdraw comes back with 1+ Failed/Cancelled
    // cards (see HandleTransferSucceeded) — shown instead of, never alongside, _confirmButton.
    // Its onClick is literally HandleConfirmClicked (no separate handler): by the time it's
    // visible, _selectedCards has already been narrowed down to just those unresolved cards, so
    // "Confirm" and "Retry" are the same action, just over a different _selectedCards.
    [SerializeField] private Button _retryButton;

    // TransferProgressContent.prefab's controller — richer stand-in for UIManager's generic
    // loading spinner while a deposit/withdraw's sign/send call is in flight, see
    // HandleConfirmClicked/HandleBagDeposit/HandleBagWithdraw and TransferSubmitFlow.
    [SerializeField] private TransferProgressContentUI _transferProgressUI;

    // Pages this view's grid instead of scrolling it — see GetVisibleCards. Its own _pageSize
    // should match however many tiles the prefab's (non-scrolling) grid actually has room for.
    [SerializeField] private PageNavigator _pager;

    // Cards tapped while this popup is open — cleared on every Show() and on Cancel. Membership
    // tracked by reference (no CardTileData.Equals override — see its class doc comment).
    private readonly List<CardTileData> _selectedCards = new();

    private ProcessMode _mode = ProcessMode.Deposit;

    // True once a deposit/withdraw comes back with unresolved (Failed/Cancelled) cards still in
    // _selectedCards — swaps _confirmButton for _retryButton (see UpdateSelectionUI) until the
    // next Show() resets it back to normal picking.
    private bool _showRetry;

    // HandleTransferOutcome's own onFullySucceeded, held onto for the duration of a retry
    // (_showRetry) instead of just being dropped — a partial deposit (some cards already landed
    // in the bag, others left over for retry) still deserves OnDepositSucceeded firing if the
    // player backs out of retrying the rest instead of tapping Retry (see HandleBackClicked). Null
    // for withdraw and for a fully-failed deposit (HandleBagDeposit's onFailure passes null here
    // to begin with), so invoking it unconditionally on Back is always safe. Cleared by Show() and
    // once actually invoked, so it never fires more than once for the same outcome.
    private Action _pendingFullySucceeded;

    // True only from the moment HandleConfirmClicked actually emits a create request until that
    // request's response is handled (see HandleBagDeposit/HandleBagWithdraw) — lets those
    // handlers tell "this response answers my own request" apart from "this is some other
    // operation's resume, forwarded here anyway since PocketPopup forwards every OnBagDeposit
    // regardless of who's waiting on it" (see PocketPopup's class doc comment). A resume never
    // sets this (TransferSubmitFlow.ResumeDeposit/ResumeWithdraw don't go through
    // HandleConfirmClicked at all), so it stays false for one and this view's own
    // selection/retry/reopen state is left untouched.
    private bool _awaitingSubmitResponse;

    /// <summary>Always true — see class doc comment.</summary>
    protected override bool ShowCheckboxes => true;

    /// <summary>Fires once a deposit's sign/send actually succeeds (see HandleBagDeposit/TransferSubmitFlow) — PocketPopup listens to this to switch its background tab over to Bag, since that's where the just-deposited cards will show up.</summary>
    public event Action OnDepositSucceeded;

    /// <summary>Forwards _transferProgressUI.OnCardQueueStateChanged (see HandleQueueStateChanged
    /// below, which already reacts to it for this view's own grid) — PocketPopup listens to this
    /// to also refresh WalletViewUI's grid, since a deposit's Wallet-card candidates live on the
    /// same CardDataCache.WalletCardData instances WalletViewUI renders, but that tab has no
    /// reference to this popup of its own (see WalletViewUI's class doc comment) to subscribe
    /// directly.</summary>
    public event Action<CardTileData> OnCardQueueStateChanged;

    protected override void Awake()
    {
        base.Awake();
        if (_scrimButton != null) _scrimButton.onClick.AddListener(Hide);
        if (_confirmButton != null) _confirmButton.onClick.AddListener(HandleConfirmClicked);
        if (_retryButton != null) _retryButton.onClick.AddListener(HandleConfirmClicked);
        if (_pager != null) _pager.OnPageChanged += SetData;
        CardDataCache.Instance.OnWalletCardDataChanged += HandleWalletCardDataChanged;
        CardDataCache.Instance.OnBagCardDataChanged += HandleBagCardDataChanged;
        if (_transferProgressUI != null) _transferProgressUI.OnCardQueueStateChanged += HandleQueueStateChanged;
    }

    protected override void OnDestroy()
    {
        base.OnDestroy();
        if (_scrimButton != null) _scrimButton.onClick.RemoveListener(Hide);
        if (_confirmButton != null) _confirmButton.onClick.RemoveListener(HandleConfirmClicked);
        if (_retryButton != null) _retryButton.onClick.RemoveListener(HandleConfirmClicked);
        if (_pager != null) _pager.OnPageChanged -= SetData;

        if (CardDataCache.HasInstance)
        {
            CardDataCache.Instance.OnWalletCardDataChanged -= HandleWalletCardDataChanged;
            CardDataCache.Instance.OnBagCardDataChanged -= HandleBagCardDataChanged;
        }
        if (_transferProgressUI != null) _transferProgressUI.OnCardQueueStateChanged -= HandleQueueStateChanged;
    }

    /// <summary>Deposit mode picks from the wallet (candidates to add to the bag); Withdraw mode picks from the bag itself (candidates to remove) — same two lists BagViewUI/WalletViewUI's own GetCardData read. Drops any card whose bag Status is "in_table" via FilterHelper.ExcludeInTable (already staked on a table, so not a withdraw candidate) — a no-op for Deposit mode, since a wallet card's only possible non-null status is "pending_deposit" (see CardDataCache.SetBagCardData), never "in_table".</summary>
    protected override List<CardTileData> GetCardData()
    {
        var source = _mode == ProcessMode.Withdraw
            ? CardDataCache.Instance.BagCardData
            : CardDataCache.Instance.WalletCardData;
        return FilterHelper.ExcludeInTable(source) ?? EmptyCardList;
    }

    /// <summary>Re-renders reactively while actually browsing the wallet (Deposit mode) — mirrors WalletViewUI.HandleCardDataChanged/TableCardViewUI.HandleWalletCardDataChanged. See class doc comment for why this popup needs it (an async push can restore/change the list while it's still open).</summary>
    private void HandleWalletCardDataChanged(List<CardTileData> _)
    {
        if (_mode == ProcessMode.Deposit) SetData();
    }

    /// <summary>Same as HandleWalletCardDataChanged but for BagCardData/Withdraw mode — mirrors BagViewUI.HandleCardDataChanged/TableCardViewUI.HandleBagCardDataChanged.</summary>
    private void HandleBagCardDataChanged(List<CardTileData> _)
    {
        if (_mode == ProcessMode.Withdraw) SetData();
    }

    /// <summary>_transferProgressUI's own submit-progress badge (Queued/Waiting/Finalizing/
    /// Failed/Cancelled) has no CardDataCache push behind it, unlike HandleWalletCardDataChanged/
    /// HandleBagCardDataChanged above — without this, this grid (sitting behind the overlay
    /// during a submit) wouldn't pick up those transient states until some unrelated refresh
    /// happened to fire.</summary>
    private void HandleQueueStateChanged(CardTileData data)
    {
        SetData();
        OnCardQueueStateChanged?.Invoke(data);
    }

    /// <summary>Windows RefreshCardGrid's full filtered/sorted list down to _pager's current page instead of scrolling through all of it. No-ops (renders everything) if _pager isn't wired.</summary>
    protected override List<CardTileData> GetVisibleCards(List<CardTileData> cards)
    {
        if (_pager == null) return cards;

        var (start, count) = _pager.Paginate(cards.Count);
        return cards.GetRange(start, count);
    }

    /// <summary>A sort change re-orders the same result set — back to page 1 rather than keeping whatever page index happened to be selected under the old order.</summary>
    protected override void HandleSortChanged(int index)
    {
        _pager?.ResetPage();
        base.HandleSortChanged(index);
    }

    /// <summary>A category change alters the result set/page count entirely — back to page 1, same reasoning as HandleSortChanged.</summary>
    protected override void HandleCategoryChanged(int index)
    {
        _pager?.ResetPage();
        base.HandleCategoryChanged(index);
    }

    protected override bool IsCardChecked(CardTileData data) => _selectedCards.Contains(data);

    /// <summary>RebuildCardGrid calls this when a Collection filter drops a checked card out of view entirely — without this, _selectedCards would keep a reference nothing on screen shows as checked anymore.</summary>
    protected override void OnCardDeselected(CardTileData data)
    {
        if (_selectedCards.Remove(data)) UpdateSelectionUI(_selectedCards.Count);
    }

    /// <summary>Every tap toggles the checkbox — this view has no browse mode to fall back to (contrast the base's default OnTileClicked, which opens CardDetailUI). Ignored for cards whose bag:state Status isn't "available" (null counts as available — see CardTileData.Status) — e.g. a card mid-deposit/withdraw or already in_table/invalid can't be picked. Any tap here means the player is hand-picking again rather than resubmitting HandleTransferOutcome's narrowed batch as-is, so it also clears _showRetry back to normal Confirm-button picking (see UpdateSelectionUI).</summary>
    protected override void OnTileClicked(CardTile tile, CardTileData data)
    {
        if (tile == null) return;
        if (data != null && !string.IsNullOrEmpty(data.Status) && data.Status != "available") return;

        bool isChecked = !tile.IsChecked;
        tile.SetChecked(isChecked);

        if (isChecked) _selectedCards.Add(data);
        else _selectedCards.Remove(data);

        _showRetry = false;
        UpdateSelectionUI(_selectedCards.Count);
    }

    /// <summary>Sets which list this popup is picking from, resets filters/selection left over from the last time it was open (same reasoning as PocketPopup.Show for its own tabs), then shows and populates the grid.</summary>
    public void Show(ProcessMode mode)
    {
        if (_root == null) return;

        _mode = mode;
        ResetFilters();
        _selectedCards.Clear();
        _showRetry = false;
        _pendingFullySucceeded = null;
        _pager?.ResetPage();
        UpdateSelectionUI(0);
        _root.SetActive(true);
        SetData();
    }

    public void Hide()
    {
        if (_root != null) _root.SetActive(false);
    }

    /// <summary>
    /// Always shows "Selected {n} Cards" while this popup is open. Shows _retryButton instead of
    /// _confirmButton while _showRetry is set (see HandleTransferOutcome) — never both at once.
    /// </summary>
    private void UpdateSelectionUI(int count)
    {
        if (_currentSelectedText != null)
        {
            _currentSelectedText.gameObject.SetActive(true);
            _currentSelectedText.text = LanguageManager.Localized(LanguageManager.StringTableId.HomeScene, "CARDS_SELECTED", $"Cards selected: {count}", count);
        }

        if (_confirmButton != null)
        {
            _confirmButton.gameObject.SetActive(!_showRetry);
            _confirmButton.interactable = count > 0;
        }

        if (_retryButton != null) _retryButton.gameObject.SetActive(_showRetry);
    }

    /// <summary>Fires OnBackClicked (base's default, nothing else listens to it here) then closes the popup — Back is this view's "leave without retrying whatever's still unresolved" action. If a deposit came back with 1+ cards left over for retry (_showRetry, see HandleTransferOutcome), backing out instead of tapping Retry still invokes whatever HandleTransferOutcome held onto (_pendingFullySucceeded) — a partial success (some cards already landed in the bag) deserves OnDepositSucceeded firing even if the player never retries the rest.</summary>
    protected override void HandleBackClicked()
    {
        if (_showRetry)
        {
            _pendingFullySucceeded?.Invoke();
            _pendingFullySucceeded = null;
        }

        base.HandleBackClicked();
        Hide();
    }

    private void HandleConfirmClicked()
    {
        if (_selectedCards.Count == 0) return;

        if (GameManager.HasInstance && GameManager.Instance.SolBalance < _selectedCards.Count * GameManager.Instance.SolTransfer)
        {
            UIManager.Instance.ShowToast(LanguageManager.Localized(LanguageManager.StringTableId.Message, "INSUFFICIENT_SOL_BALANCE", "User does not have enough SOL balance."), ToastMessage.ToastType.Error);
            return;
        }

        if (TransferSubmitFlow.TryPromptActiveOperation())
        {
            // Mirrors HandleTransferOutcome's own zero-unresolved-cards reset, plus SetData()
            // since (unlike that path) nothing else will refresh this popup's tiles back to
            // unchecked — no CardDataCache push is coming for a submit that never happened.
            _selectedCards.Clear();
            _showRetry = false;
            _pendingFullySucceeded = null;
            UpdateSelectionUI(0);
            SetData();
            return;
        }

        var mints = _selectedCards.Select(card => card.TokenId).ToList();
        _awaitingSubmitResponse = true;

        if (_mode == ProcessMode.Withdraw)
        {
            UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.Common, "WITHDRAWING", "Withdrawing..."));
            BagSocketClient.EmitBagWithdrawCreate(mints);
        }
        else
        {
            UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.Common, "DEPOSITING", "Depositing..."));
            BagSocketClient.EmitBagDepositCreate(mints);
        }
    }

    /// <summary>
    /// bag:deposit's response to the create action fired from HandleConfirmClicked, or to the
    /// cancel action TransferSubmitFlow fires on itself when a submitted item never got signed —
    /// either way, any payload reaching here is our own request's answer. Hides this popup the
    /// moment the "prepared" response arrives and real submission is about to start (so only
    /// _transferProgressUI's overlay is on screen while it's actually submitting) —
    /// HandleTransferOutcome reopens it, but only if 1+ cards still need a retry. Gated on
    /// payload.Type == "prepared" specifically (not every dispatch of this handler) since our own
    /// EmitBagDepositCancel call further down this pipeline (see TransferSubmitFlow) earns its own
    /// later "cancelled" ack here — hiding unconditionally would re-hide a popup HandleTransferOutcome
    /// had already legitimately reopened for retry by the time that ack arrives. Delegates to
    /// TransferSubmitFlow.HandleBagDepositResponse (shared with TableCardViewUI.HandleBagDeposit —
    /// see that helper's own doc comment) for everything but this view's own teardown, which is
    /// all four callbacks below cover — only wired at all if _awaitingSubmitResponse says this
    /// response actually answers this view's own request (see its own doc comment); otherwise it's
    /// some other operation's resume forwarded here by PocketPopup regardless, and this view has
    /// no selection/retry state of its own to react to it with.
    /// </summary>
    public void HandleBagDeposit(BagDepositResponse payload)
    {
        if (payload?.Type == "prepared") Hide();

        bool mine = _awaitingSubmitResponse;
        _awaitingSubmitResponse = false;

        TransferSubmitFlow.HandleBagDepositResponse(
            payload, "ProcessPocketViewUI", _transferProgressUI,
            onErrorCleanup: null,
            onFailure: mine ? (allCards => HandleTransferOutcome(allCards, onFullySucceeded: null)) : null,
            onAnySkipped: null,
            onSuccess: mine ? (unresolvedCards => HandleTransferOutcome(unresolvedCards, () => OnDepositSucceeded?.Invoke())) : null);
    }

    /// <summary>
    /// Shared onFailure/onSuccess handling for HandleBagDeposit/HandleBagWithdraw. onSuccess only
    /// hands back whatever came back Failed/Cancelled (see TransferProgressContentUI.
    /// WaitForConfirmAsync) — possibly none, if everything went through. onFailure hands back the
    /// whole original batch instead (a hard Build/Send/Rejected error aborts everything, so every
    /// card in it is unresolved, not just whichever one item actually broke) — always non-empty,
    /// since HandleConfirmClicked never submits an empty _selectedCards. Either way, 1+ unresolved
    /// cards reopens this popup (HandleBagDeposit/HandleBagWithdraw already hid it before this
    /// outcome was known) and narrows _selectedCards down to exactly those, swapping
    /// _confirmButton for _retryButton (see UpdateSelectionUI) so the player can resubmit just
    /// them — _retryButton's onClick is HandleConfirmClicked itself, which by then is submitting
    /// this narrowed _selectedCards, not the original pick. onFullySucceeded itself is stashed in
    /// _pendingFullySucceeded rather than dropped here — see HandleBackClicked, which invokes it if
    /// the player backs out instead of retrying (a partial deposit success still deserves
    /// OnDepositSucceeded). Zero unresolved cards means every card went through cleanly: the popup
    /// stays hidden, and this just clears the selection and fires onFullySucceeded directly
    /// (OnDepositSucceeded for a successful deposit; null for withdraw and for either mode's
    /// failure path).
    /// </summary>
    private void HandleTransferOutcome(List<CardTileData> unresolvedCards, Action onFullySucceeded)
    {
        if (unresolvedCards.Count > 0)
        {
            _selectedCards.Clear();
            _selectedCards.AddRange(unresolvedCards);
            _showRetry = true;
            _pendingFullySucceeded = onFullySucceeded;
            if (_root != null) _root.SetActive(true);
            UpdateSelectionUI(_selectedCards.Count);
            SetData();
            return;
        }

        _selectedCards.Clear();
        _showRetry = false;
        _pendingFullySucceeded = null;
        UpdateSelectionUI(0);
        onFullySucceeded?.Invoke();
    }
}
