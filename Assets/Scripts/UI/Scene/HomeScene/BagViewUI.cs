using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// "Bag" tab content — sort/collection dropdowns + Add Cards/Withdraw buttons, on top of
/// PocketViewUI's shared card grid. Card data comes from CardDataCache.BagCardData (see
/// GetCardData override below) — not CardDataCache.WalletCardData, which is WalletViewUI's.
///
/// Add Cards still opens PocketPopup's ProcessPocketViewUI overlay in Deposit mode (PocketPopup
/// owns wiring OnAddCardsClicked to that popup — see its HandleAddCardsClicked), since picking
/// wallet cards to add to the bag has nothing to do with this tab's own grid. Withdraw is handled
/// entirely in-place instead (see _mode/HandleWithdrawClicked below) — tapping it toggles this
/// tab's own grid into Withdrawing mode (checkboxes on, tapping a bag card selects it, the base's
/// Back button swapped for a Cancel that drops back to Default instead of closing the popup —
/// see SetMode) rather than opening a separate picker popup; tapping it again submits whatever's
/// selected. Tapping a card while in Default mode still opens CardDetailUI (PocketViewUI's
/// default OnTileClicked).
/// </summary>
public class BagViewUI : PocketViewUI
{
    private enum Mode
    {
        Default,
        Withdrawing,
    }

    [SerializeField] private Button _depositButton;
    [SerializeField] private Button _withdrawButton;

    // Swapped in for _withdrawButton once a withdraw comes back with 1+ Failed/Cancelled cards
    // (see HandleTransferOutcome) — shown instead of, never alongside, _withdrawButton. Its
    // onClick is literally SubmitWithdraw (no separate handler): by the time it's visible,
    // _selectedCards has already been narrowed down to just those unresolved cards, so "Retry" is
    // the same action as "Confirm", just over a different _selectedCards — mirrors
    // ProcessPocketViewUI's own _confirmButton/_retryButton split.
    [SerializeField] private Button _retryButton;

    // Shown instead of the base's _backButton while Withdrawing (see SetMode) — Back closes the
    // whole popup, which makes no sense mid-pick, so Cancel takes its place and just drops back
    // to Default/browsing instead (see HandleCancelClicked).
    [SerializeField] private Button _cancelButton;

    // TransferProgressContent.prefab's controller — same richer stand-in for UIManager's generic
    // loading spinner that ProcessPocketViewUI/TableCardViewUI use while a submit is in flight
    // (see HandleBagWithdraw/TransferSubmitFlow). Null-safe if left unassigned.
    [SerializeField] private TransferProgressContentUI _transferProgressUI;

    // "Cards selected: N" — same wording/role as ProcessPocketViewUI's own _currentSelectedText,
    // just only ever shown while actively picking (see UpdateSelectionUI).
    [SerializeField] private TextMeshProUGUI _currentSelectedText;

    /// <summary>Fires when Add Cards is clicked — PocketPopup opens ProcessPocketViewUI in Deposit mode.</summary>
    public event Action OnAddCardsClicked;

    /// <summary>Fires from HandleTransferOutcome the moment a withdraw comes back with 1+ cards left over for retry — PocketPopup listens to this to switch its own tab to Bag, since _retryButton/the narrowed selection are otherwise silently sitting on this tab whether or not the player's currently looking at it (mirrors ProcessPocketViewUI.HandleTransferOutcome forcing its own _root active, just via TabView instead since this is a tab, not a standalone popup).</summary>
    public event Action OnRetryNeeded;

    // Bag cards tapped while _mode is Withdrawing. Membership tracked by reference (no
    // CardTileData.Equals override — see its class doc comment).
    private readonly List<CardTileData> _selectedCards = new();

    private Mode _mode = Mode.Default;

    // True once a withdraw comes back with unresolved (Failed/Cancelled) cards still in
    // _selectedCards (see HandleTransferOutcome) — swaps in _retryButton for _withdrawButton
    // until the next tile tap or SetMode resets it (see UpdateSelectionUI).
    private bool _showRetry;

    // True only from the moment SubmitWithdraw actually emits a create request until that
    // request's response is handled (see HandleBagWithdraw) — lets HandleBagWithdraw tell "this
    // response answers my own request" apart from "this is some other operation's resume,
    // forwarded here anyway since PocketPopup forwards every OnBagWithdraw regardless of who's
    // waiting on it" (see PocketPopup's class doc comment). A resume never sets this
    // (TransferSubmitFlow.ResumeWithdraw doesn't go through SubmitWithdraw at all), so it stays
    // false for one and this view's own selection/retry state is left untouched.
    private bool _awaitingSubmitResponse;

    /// <summary>Only while actively picking cards to withdraw — Default mode just browses, same as WalletViewUI.</summary>
    protected override bool ShowCheckboxes => _mode == Mode.Withdrawing;

    /// <summary>This tab's cards live in CardDataCache.BagCardData, not the base's WalletCardData.</summary>
    protected override List<CardTileData> GetCardData() => CardDataCache.Instance.BagCardData ?? EmptyCardList;

    protected override void Awake()
    {
        base.Awake();
        if (_depositButton != null) _depositButton.onClick.AddListener(HandleAddCardsClicked);
        if (_withdrawButton != null) _withdrawButton.onClick.AddListener(HandleWithdrawClicked);
        if (_retryButton != null) _retryButton.onClick.AddListener(SubmitWithdraw);
        if (_cancelButton != null) _cancelButton.onClick.AddListener(HandleCancelClicked);

        CardDataCache.Instance.OnBagCardDataChanged += HandleCardDataChanged;
        if (_transferProgressUI != null) _transferProgressUI.OnCardQueueStateChanged += HandleQueueStateChanged;
    }

    protected override void OnDestroy()
    {
        base.OnDestroy();
        if (_depositButton != null) _depositButton.onClick.RemoveListener(HandleAddCardsClicked);
        if (_withdrawButton != null) _withdrawButton.onClick.RemoveListener(HandleWithdrawClicked);
        if (_retryButton != null) _retryButton.onClick.RemoveListener(SubmitWithdraw);
        if (_cancelButton != null) _cancelButton.onClick.RemoveListener(HandleCancelClicked);
        if (CardDataCache.HasInstance) CardDataCache.Instance.OnBagCardDataChanged -= HandleCardDataChanged;
        if (_transferProgressUI != null) _transferProgressUI.OnCardQueueStateChanged -= HandleQueueStateChanged;
    }

    private void HandleAddCardsClicked() => OnAddCardsClicked?.Invoke();

    /// <summary>Default mode enters Withdrawing; Withdrawing mode submits whatever's currently selected (see SubmitWithdraw) — the same button doubles as both, since _withdrawButton is only ever visible in one of those two states (Withdrawing's own retry state swaps in _retryButton instead — see UpdateSelectionUI).</summary>
    private void HandleWithdrawClicked()
    {
        if (TransferSubmitFlow.TryPromptActiveOperation()) return;
        if (_mode == Mode.Default) SetMode(Mode.Withdrawing);
        else SubmitWithdraw();
    }

    /// <summary>Switches mode and resets whatever selection/retry state belonged to the previous one — used both to enter Withdrawing (HandleWithdrawClicked) and to leave it, without submitting, back to Default (HandleCancelClicked, and once a withdraw fully succeeds — see HandleTransferOutcome). Hides Add Cards and the base's Back button while Withdrawing (picking cards to add at the same time makes no sense, and Back would close the whole popup mid-pick) in favor of _cancelButton, which takes over "leave without submitting" instead.</summary>
    private void SetMode(Mode mode)
    {
        _mode = mode;
        _selectedCards.Clear();
        _showRetry = false;
        bool isDefault = mode == Mode.Default;
        if (_depositButton != null) _depositButton.gameObject.SetActive(isDefault);
        if (_backButton != null) _backButton.gameObject.SetActive(isDefault);
        if (_cancelButton != null) _cancelButton.gameObject.SetActive(!isDefault);
        UpdateSelectionUI();
        SetData();
    }

    /// <summary>Back to Default (browsing) with no selection or pending Retry — PocketPopup.Show
    /// calls this on every fresh open, since closing the popup mid-pick (scrim tap) never goes
    /// through HandleCancelClicked and would otherwise reopen still in Withdrawing mode with the old
    /// selections checked. No-op when already in that state. An in-flight withdraw is unaffected:
    /// its response still reaches HandleTransferOutcome, which rebuilds retry state from its own
    /// unresolved list rather than from _selectedCards.</summary>
    public void ResetMode()
    {
        if (_mode != Mode.Default || _showRetry || _selectedCards.Count > 0) SetMode(Mode.Default);
    }

    /// <summary>_cancelButton's own click — only ever visible/interactable while Withdrawing (see SetMode), so this always means "stop picking cards to withdraw" rather than closing the popup.</summary>
    private void HandleCancelClicked() => SetMode(Mode.Default);

    protected override bool IsCardChecked(CardTileData data) => _mode == Mode.Withdrawing && _selectedCards.Contains(data);

    /// <summary>RebuildCardGrid calls this when a Collection filter (or the card leaving the bag entirely) drops a checked card out of view — without this, _selectedCards would keep a reference nothing on screen shows as checked anymore.</summary>
    protected override void OnCardDeselected(CardTileData data)
    {
        if (_mode == Mode.Withdrawing && _selectedCards.Remove(data)) UpdateSelectionUI();
    }

    /// <summary>Default mode keeps the base behavior (open CardDetailUI). Withdrawing mode toggles the tile's checkbox instead — ignored for cards whose bag Status isn't "available" (null counts as available), e.g. a card mid-deposit/withdraw or already in_table can't be picked, same guard ProcessPocketViewUI/TableCardViewUI use. Any tap clears _showRetry back to normal picking (swapping _retryButton back out for _withdrawButton — see UpdateSelectionUI), since the player is hand-picking again rather than resubmitting HandleTransferOutcome's narrowed batch as-is.</summary>
    protected override void OnTileClicked(CardTile tile, CardTileData data)
    {
        if (_mode != Mode.Withdrawing)
        {
            base.OnTileClicked(tile, data);
            return;
        }

        if (tile == null || data == null) return;
        if (!string.IsNullOrEmpty(data.Status) && data.Status != "available") return;

        bool isChecked = !tile.IsChecked;
        tile.SetChecked(isChecked);

        if (isChecked) _selectedCards.Add(data);
        else _selectedCards.Remove(data);

        _showRetry = false;
        UpdateSelectionUI();
    }

    /// <summary>
    /// Shows _retryButton instead of _withdrawButton while _showRetry is set (see
    /// HandleTransferOutcome) — never both at once, mirrors ProcessPocketViewUI's own
    /// UpdateSelectionUI. Also gates _withdrawButton's interactable so it can't fire with nothing
    /// selected while Withdrawing (Default mode, entering Withdrawing, is always interactable),
    /// and shows/updates _currentSelectedText ("Cards selected: N") only while Withdrawing —
    /// Default mode is just browsing, nothing to count.
    /// </summary>
    private void UpdateSelectionUI()
    {
        bool withdrawing = _mode == Mode.Withdrawing;

        if (_withdrawButton != null)
        {
            _withdrawButton.gameObject.SetActive(!_showRetry);
            _withdrawButton.interactable = !withdrawing || _selectedCards.Count > 0;
        }

        if (_retryButton != null) _retryButton.gameObject.SetActive(_showRetry);

        if (_currentSelectedText != null)
        {
            _currentSelectedText.gameObject.SetActive(withdrawing);
            _currentSelectedText.text = LanguageManager.Localized(LanguageManager.StringTableId.HomeScene, "CARDS_SELECTED", $"Cards selected: {_selectedCards.Count}", _selectedCards.Count);
        }
    }

    /// <summary>Sends every currently selected bag card through bag:withdraw — mirrors ProcessPocketViewUI.HandleConfirmClicked's Withdraw branch. The actual build/sign/send happens once bag:withdraw answers "prepared" (see HandleBagWithdraw/TransferSubmitFlow); this only fires the request and shows loading.</summary>
    private void SubmitWithdraw()
    {
        if (_selectedCards.Count == 0) return;

        if (GameManager.HasInstance && GameManager.Instance.SolBalance < _selectedCards.Count * GameManager.Instance.SolTransfer)
        {
            UIManager.Instance.ShowToast(LanguageManager.Localized(LanguageManager.StringTableId.Message, "INSUFFICIENT_SOL_BALANCE", "User does not have enough SOL balance."), ToastMessage.ToastType.Error);
            return;
        }

        if (TransferSubmitFlow.TryPromptActiveOperation())
        {
            // Bail back to Default (mirrors HandleCancelClicked) instead of leaving this
            // blocked selection sitting checked in Withdrawing mode.
            SetMode(Mode.Default);
            return;
        }

        var mints = _selectedCards.Select(card => card.TokenId).ToList();
        _awaitingSubmitResponse = true;
        UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.Common, "WITHDRAWING", "Withdrawing..."));
        BagSocketClient.EmitBagWithdrawCreate(mints);
    }

    /// <summary>bag:withdraw's response to SubmitWithdraw's create call (or to TransferSubmitFlow's own cancel when a submitted item never got signed) — public since PocketPopup owns the actual BagManager.OnBagWithdraw subscription and forwards payloads here (see PocketPopup.Awake) rather than this view subscribing itself. Only reacts locally (HandleTransferOutcome) if _awaitingSubmitResponse says this response actually answers this view's own request (see its own doc comment); otherwise it's some other operation's resume forwarded here by PocketPopup regardless, and this view has no selection/retry state of its own to react to it with. Delegates to TransferSubmitFlow.HandleBagWithdrawResponse (shared with ProcessPocketViewUI — see that helper's own doc comment) for the actual submit/cancel work either way.</summary>
    public void HandleBagWithdraw(BagWithdrawResponse payload)
    {
        bool mine = _awaitingSubmitResponse;
        _awaitingSubmitResponse = false;

        TransferSubmitFlow.HandleBagWithdrawResponse(
            payload, "BagViewUI", _transferProgressUI,
            onFailure: mine ? (Action<List<CardTileData>>)HandleTransferOutcome : null,
            onSuccess: mine ? (Action<List<CardTileData>>)HandleTransferOutcome : null);
    }

    /// <summary>
    /// Shared onFailure/onSuccess for HandleBagWithdraw. unresolvedCards is whatever's still
    /// Failed/Cancelled after a partial success, or the whole original batch after a hard
    /// Build/Send/Rejected failure (always non-empty either way, since SubmitWithdraw never
    /// submits an empty _selectedCards). 1+ unresolved cards narrows _selectedCards down to just
    /// those, swaps in _retryButton (see UpdateSelectionUI), and fires OnRetryNeeded so PocketPopup
    /// switches to this tab even if the player was looking at Wallet when the response arrived;
    /// zero means everything went through — back to Default/browsing.
    /// </summary>
    private void HandleTransferOutcome(List<CardTileData> unresolvedCards)
    {
        if (unresolvedCards.Count == 0)
        {
            SetMode(Mode.Default);
            return;
        }

        _selectedCards.Clear();
        _selectedCards.AddRange(unresolvedCards);
        _showRetry = true;
        UpdateSelectionUI();
        SetData();
        OnRetryNeeded?.Invoke();
    }

    /// <summary>bag:state's data now arrives via BagManager -> CardDataCache.SetBagCardData regardless of whether this tab is open — refresh reactively (same pattern WalletViewUI uses for OnWalletCardDataChanged) instead of relying on a caller to call SetData() manually.</summary>
    private void HandleCardDataChanged(List<CardTileData> _) => SetData();

    /// <summary>_transferProgressUI's own submit-progress badge (Queued/Waiting/Finalizing/
    /// Failed/Cancelled) has no CardDataCache push behind it, unlike HandleCardDataChanged above
    /// — without this, this tab's grid (sitting behind the overlay) wouldn't pick up those
    /// transient states until some unrelated refresh happened to fire.</summary>
    private void HandleQueueStateChanged(CardTileData _) => SetData();
}
