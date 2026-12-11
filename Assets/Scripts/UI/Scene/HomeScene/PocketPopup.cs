using System;
using AGame.Core;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// "Cards Bag" full-screen popup shell — title bar + scrim/back — opened from MyCardPopup's
/// preview row. The actual content (sort/collection dropdowns, card grid, Add Cards/
/// Withdraw, and any wallet-balance content) now lives in BagViewUI/WalletViewUI, switched
/// via a TabView under _root, not owned by this script directly.
///
/// Also owns wiring _walletViewUI's Deposit and _bagViewUI's Add Cards buttons to
/// _processPocketViewUI (ProcessPocketView.prefab's own standalone popup, overlaid on top of
/// this one) — those two buttons used to switch their own tab into a Selecting state, but
/// now just fire an event this class listens for and opens ProcessPocketViewUI in Deposit mode
/// instead (see HandleDepositClicked/HandleAddCardsClicked). BagViewUI's own Withdraw button is
/// no longer routed through here at all — it's handled entirely in-place on that tab's own grid
/// (see BagViewUI's class doc comment).
///
/// Doesn't own any bag:state subscribe/resubscribe wiring itself — BagManager subscribes once for
/// the whole app session and writes into CardDataCache.BagCardData, which _bagViewUI refreshes
/// off reactively (see BagViewUI's own CardDataCache.OnBagCardDataChanged subscription). It does
/// own forwarding BagManager.OnBagDeposit/OnBagWithdraw to _processPocketViewUI/_bagViewUI (see
/// Awake/OnDestroy) — those two views' own HandleBagDeposit/HandleBagWithdraw are public exactly
/// so this class can call them directly instead of each view subscribing itself, for the same
/// reason CreateTableViewUI/JoinTableViewUI own their own bag:withdraw forwarding: one place per
/// popup owning "who reacts to this Bag socket domain's responses," mirroring how this class
/// already owns gating Deposit/Add Cards through TransferSubmitFlow.TryPromptActiveOperation
/// (shared with CreateTableViewUI/JoinTableViewUI, since all three sit on top of the same Bag
/// socket domain): an in-progress operation offers Resume/Cancel instead of opening a new pick.
/// Also calls that same check once this popup's own bag:state response comes back on open, right
/// after _root actually activates (see ShowAsync/AwaitBagStateResponseAsync) — not the instant
/// the response lands — so a leftover operation surfaces as soon as the popup itself is visible,
/// instead of waiting for the player to tap Deposit/Add Cards, but never before then.
/// </summary>
public class PocketPopup : MonoBehaviour
{
    [SerializeField] private GameObject _root;
    [SerializeField] private Button _scrimButton;
    [SerializeField] private TabView _tabView;
    [SerializeField] private WalletViewUI _walletViewUI;
    [SerializeField] private BagViewUI _bagViewUI;
    [SerializeField] private CardDetailUI _cardDetailUI;
    [SerializeField] private ProcessPocketViewUI _processPocketViewUI;
    [SerializeField] private PocketViewUI[] _tabViews;

    // Matches _bagViewUI's position in the Inspector-wired Tab list — CardBagUI.Show(1) opens
    // straight onto this tab, and HandleDepositSucceeded jumps here once a deposit signs
    // successfully (see its own doc comment).
    private const int BagTabIndex = 1;

    // Guards against a second Show() re-entering ShowAsync (and double-subscribing
    // _pendingBagStateHandler) while a previous open is still loading — see Show/ShowAsync.
    private bool _showInFlight;

    // Bumped by Show()/Hide()/OnDestroy so an in-flight ShowAsync run can tell Hide()/teardown
    // cancelled it while it was awaiting (see ShowAsync's token check) and bail out instead of
    // reactivating _root after the fact.
    private int _showToken;

    // The bag:state response handler ShowAsync is currently awaiting (see AwaitBagStateResponseAsync),
    // if any — kept here (rather than a purely local closure) so Hide/OnDestroy can unsubscribe it
    // even if it never fires (e.g. the popup closes again while still loading).
    private Action _pendingBagStateHandler;

    // The UniTaskCompletionSource backing the wait above — resolved directly by
    // CancelPendingBagStateWait even when the handler never fires, so a mid-load Hide()/teardown
    // can't leave ShowAsync's "await bagStateResponse" hanging forever (which would otherwise also
    // strand _showInFlight stuck true, permanently no-oping every later Show()).
    private UniTaskCompletionSource _pendingBagStateTcs;

    /// <summary>How long ShowAsync waits for bag:state before giving up on this open — under the
    /// loading overlay's own 30s auto-hide, so the overlay is never gone while the wait lingers.</summary>
    private const float BagStateTimeoutSeconds = 15f;

    private void Awake()
    {
        if (_scrimButton != null) _scrimButton.onClick.AddListener(Hide);
        if (_tabView != null) _tabView.OnTabChanged += OnTabChange;
        if (_walletViewUI != null) _walletViewUI.OnDepositClicked += HandleDepositClicked;
        if (_bagViewUI != null) _bagViewUI.OnAddCardsClicked += HandleAddCardsClicked;
        if (_bagViewUI != null) _bagViewUI.OnRetryNeeded += HandleBagRetryNeeded;

        if (_processPocketViewUI != null)
        {
            _processPocketViewUI.OnDepositSucceeded += HandleDepositSucceeded;
            _processPocketViewUI.OnCardQueueStateChanged += HandleQueueStateChanged;
            BagManager.Instance.OnBagDeposit += _processPocketViewUI.HandleBagDeposit;
        }

        if (_bagViewUI != null) BagManager.Instance.OnBagWithdraw += _bagViewUI.HandleBagWithdraw;

        // CardDetailUI's own single-card Deposit/Withdraw button fires its create request and
        // closes without subscribing to BagManager.OnBagDeposit/OnBagWithdraw itself — the two
        // subscriptions above already run TransferSubmitFlow's actual submission for every
        // response system-wide (regardless of who sent it), so CardDetailUI's own response is
        // already covered by one of those. A second subscription here would double-process it —
        // signing/sending the transaction twice and racing two enumerations of the same shared
        // response list (see CardDetailUI.HandleTransferClicked's own doc comment).

        if (_tabViews == null) return;
        foreach (var view in _tabViews)
        {
            if (view == null) continue;
            view.OnBackClicked += Hide;
            view.OnCardTileClicked += HandleCardTileClicked;
        }
    }

    /// <summary>
    /// Waits for this open's own data (SOL balance + wallet assets, plus bag:state's first
    /// response to this open's own ResubscribeBagState) before _root actually activates — see
    /// AwaitBagStateResponseAsync's own doc comment for why bag:state needs a dedicated await
    /// instead of just being fire-and-forget like it used to be. Moved out of OnEnable (which used
    /// to run this the instant _root activated) since _root activating is now the last step, not
    /// the first — same "reveal only once the data behind it is ready" shape as
    /// ClaimPopup/HistoryPopup's own RenderRows. TransferSubmitFlow.TryPromptActiveOperation is
    /// checked only after _root.SetActive(true) below, not as soon as bagStateResponse resolves —
    /// that response can land while RefetchSolBalanceThenWalletAssetsAsync is still pending (a
    /// socket response arrives independently of whatever this coroutine is currently awaiting), so
    /// checking it earlier could pop the Resume/Cancel dialog before this popup itself is visible.
    /// </summary>
    private async UniTaskVoid ShowAsync(int tab, int token)
    {
        try
        {
            var bagStateResponse = AwaitBagStateResponseAsync();

            // Self-instantiates BagManager on first open (see its class doc comment) and (re)sends
            // bag:state's subscribe every time this popup opens, so _bagViewUI's data is fresh even
            // if this is the very first bag-consuming popup opened this session.
            BagManager.Instance.ResubscribeBagState();

            if (GameManager.HasInstance) await GameManager.Instance.RefetchSolBalanceThenWalletAssetsAsync(Hide);

            // RefetchSolBalanceThenWalletAssetsAsync's own loading overlay (and the wallet-assets
            // fetch it chains into) closes the instant that settles — but bagStateResponse above
            // can still be pending (a real bag:state socket round trip, independent of whatever
            // this coroutine was awaiting), and this popup isn't ready to open yet either way.
            // Without covering this span too, the loading spinner disappears and the screen sits
            // with nothing on it — looking stuck — for however long that round trip takes, right
            // up until _root activates below. Re-shown here (harmless if bagStateResponse already
            // resolved while the fetch above was still running — at worst a one-frame flash) since
            // UIManager's loading overlay doesn't stack/reference-count, so whichever caller hides
            // it wins regardless of who else still wants it up.
            if (UIManager.HasInstance) UIManager.Instance.ShowLoadingLogo();
            // Raced against a timeout: bag:state is a fire-and-forget emit, so if its response
            // never lands (socket down or stalled) nothing else would ever end this wait — the
            // popup could never open again this session (_showInFlight stuck true), and the
            // subscription's replay on reconnect would pop it open out of nowhere later.
            int winner = await UniTask.WhenAny(bagStateResponse,
                UniTask.Delay(System.TimeSpan.FromSeconds(BagStateTimeoutSeconds)));
            if (UIManager.HasInstance) UIManager.Instance.HideLoading();

            if (winner != 0)
            {
                GameLog.LogWarning($"[PocketPopup] No bag:state response within {BagStateTimeoutSeconds}s — not opening.");
                CancelPendingBagStateWait(); // unsubscribe, so a late response can't open it later
                if (token == _showToken && UIManager.HasInstance)
                    UIManager.Instance.ShowToast(
                        LanguageManager.Localized(LanguageManager.StringTableId.Message, "GENERIC_SERVER_FAILED",
                            "Something went wrong. Please try again."), ToastMessage.ToastType.Error);
                return;
            }

            // Cancelled by Hide()/OnDestroy while the awaits above were in flight (e.g. the player
            // closed this popup, or RefetchSolBalanceThenWalletAssetsAsync's own failure path
            // invoked Hide as its onClose) — CancelPendingBagStateWait resolves bagStateResponse in
            // that case specifically so this doesn't hang forever, but resuming here must still not
            // reactivate _root now that whatever cancelled this open has already run.
            if (_root == null || token != _showToken) return;
            _root.SetActive(true);
            if (_tabView != null) _tabView.SelectTab(tab);

            // Only check for a leftover in-progress operation once _root is actually visible —
            // not the instant bagStateResponse resolves above, since that can land while this
            // await is still behind RefetchSolBalanceThenWalletAssetsAsync (a socket response
            // arrives independently of whatever this coroutine happens to be awaiting) and would
            // otherwise pop TryPromptActiveOperation's Resume/Cancel dialog before the popup
            // itself has finished opening.
            TransferSubmitFlow.TryPromptActiveOperation();
        }
        finally
        {
            _showInFlight = false;
        }
    }

    /// <summary>
    /// Awaits this open's own first bag:state response (ResubscribeBagState is a fire-and-forget
    /// emit, not an awaitable request/response) — ActiveOperation can't reflect it yet at the
    /// instant ResubscribeBagState fires, since the response hasn't arrived (this popup's very
    /// first open this session is guaranteed not to have one yet). See ShowAsync for what runs
    /// once this resolves.
    /// </summary>
    private UniTask AwaitBagStateResponseAsync()
    {
        var tcs = new UniTaskCompletionSource();
        _pendingBagStateTcs = tcs;

        _pendingBagStateHandler = () =>
        {
            if (BagManager.HasInstance) BagManager.Instance.OnActiveOperationRefreshed -= _pendingBagStateHandler;
            _pendingBagStateHandler = null;
            _pendingBagStateTcs = null;
            tcs.TrySetResult();
        };
        BagManager.Instance.OnActiveOperationRefreshed += _pendingBagStateHandler;

        return tcs.Task;
    }

    /// <summary>Unsubscribes ShowAsync's in-flight bag:state handler, if any, and resolves its
    /// UniTaskCompletionSource directly — covers the response never arriving before the popup
    /// closed again (either mid-load, via Hide, or via a scene teardown, via OnDestroy), so it
    /// doesn't fire (and prompt) later while hidden/destroyed, doesn't double-subscribe on the
    /// next open, and — critically — doesn't leave ShowAsync's "await bagStateResponse" hanging
    /// forever on a handler that will never fire again (see ShowAsync's own doc comment).</summary>
    private void CancelPendingBagStateWait()
    {
        if (_pendingBagStateHandler != null)
        {
            if (BagManager.HasInstance) BagManager.Instance.OnActiveOperationRefreshed -= _pendingBagStateHandler;
            _pendingBagStateHandler = null;
        }

        _pendingBagStateTcs?.TrySetResult();
        _pendingBagStateTcs = null;
    }

    private void OnDestroy()
    {
        _showToken++;
        CancelPendingBagStateWait();

        if (_scrimButton != null) _scrimButton.onClick.RemoveListener(Hide);
        if (_tabView != null) _tabView.OnTabChanged -= OnTabChange;
        if (_walletViewUI != null) _walletViewUI.OnDepositClicked -= HandleDepositClicked;
        if (_bagViewUI != null) _bagViewUI.OnAddCardsClicked -= HandleAddCardsClicked;
        if (_bagViewUI != null) _bagViewUI.OnRetryNeeded -= HandleBagRetryNeeded;

        if (_processPocketViewUI != null)
        {
            _processPocketViewUI.OnDepositSucceeded -= HandleDepositSucceeded;
            _processPocketViewUI.OnCardQueueStateChanged -= HandleQueueStateChanged;
        }

        if (BagManager.HasInstance)
        {
            if (_processPocketViewUI != null) BagManager.Instance.OnBagDeposit -= _processPocketViewUI.HandleBagDeposit;
            if (_bagViewUI != null) BagManager.Instance.OnBagWithdraw -= _bagViewUI.HandleBagWithdraw;
        }

        if (_tabViews == null) return;
        foreach (var view in _tabViews)
        {
            if (view == null) continue;
            view.OnBackClicked -= Hide;
            view.OnCardTileClicked -= HandleCardTileClicked;
        }
    }

    /// <summary>WalletViewUI's Deposit button — pick wallet cards to add to the bag.</summary>
    private void HandleDepositClicked() => OpenPickerOrConfirmActiveOperation(ProcessPocketViewUI.ProcessMode.Deposit);

    /// <summary>BagViewUI's Add Cards button — same flow/mode as Deposit, just triggered from the Bag tab instead of the Wallet tab.</summary>
    private void HandleAddCardsClicked() => OpenPickerOrConfirmActiveOperation(ProcessPocketViewUI.ProcessMode.Deposit);

    /// <summary>
    /// If BagManager.ActiveOperation is already running, block opening a new pick and offer
    /// Resume/Cancel instead (see TransferSubmitFlow.TryPromptActiveOperation). Otherwise opens
    /// the normal picker.
    /// </summary>
    private void OpenPickerOrConfirmActiveOperation(ProcessPocketViewUI.ProcessMode mode)
    {
        if (TransferSubmitFlow.TryPromptActiveOperation()) return;

        _processPocketViewUI?.Show(mode);
    }

    /// <summary>ProcessPocketViewUI.OnDepositSucceeded — a deposit just signed/sent successfully, so switch this popup's background tab to Bag (Wallet's Deposit and Bag's own Add Cards buttons both funnel through here) ahead of the deposited cards actually landing in CardDataCache.BagCardData.</summary>
    private void HandleDepositSucceeded()
    {
        if (_tabView != null) _tabView.SelectTab(BagTabIndex);
    }

    /// <summary>ProcessPocketViewUI.OnCardQueueStateChanged — forwarded from its own
    /// _transferProgressUI. WalletViewUI has no reference to that popup of its own (see its class
    /// doc comment), so this is what tells its grid to re-render whatever deposit-in-progress
    /// badge just changed, mirroring how BagViewUI/ProcessPocketViewUI each already refresh
    /// themselves off their own _transferProgressUI.OnCardQueueStateChanged directly.</summary>
    private void HandleQueueStateChanged(CardTileData _) => _walletViewUI?.SetData();

    /// <summary>BagViewUI.OnRetryNeeded — a withdraw came back with 1+ cards still needing a retry, so switch to Bag the same way HandleDepositSucceeded does, in case the player was on the Wallet tab when the response arrived (BagManager.OnBagWithdraw forwards to _bagViewUI regardless of which tab is active — see class doc comment). SelectTab no-ops if Bag is already the active tab.</summary>
    private void HandleBagRetryNeeded()
    {
        if (_tabView != null) _tabView.SelectTab(BagTabIndex);
    }

    public void Show(int tab)
    {
        if (_root == null) return;

        // Already open — just reselect the tab instead of redoing the whole open sequence
        // (SetActive(true) on an already-active _root is likewise a no-op, so this matches that
        // same "no-op if already open" shape from before ShowAsync existed).
        if (_root.activeSelf)
        {
            if (_tabView != null) _tabView.SelectTab(tab);
            return;
        }

        // A previous Show() is still loading — let it finish rather than double-subscribing
        // AwaitBagStateResponseAsync's handler.
        if (_showInFlight) return;

        // Reset before SelectTab (not after) so the tab that SelectTab activates reads
        // the already-reset dropdown value in SetData's single pass, instead of sorting
        // once with the stale value then immediately re-sorting via HandleSortChanged.
        if (_tabViews != null)
        {
            foreach (var view in _tabViews)
            {
                if (view != null) view.ResetFilters();
            }
        }

        if (_bagViewUI != null) _bagViewUI.ResetMode();

        _showInFlight = true;
        ShowAsync(tab, ++_showToken).Forget();
    }

    public void Hide()
    {
        // Bump _showToken so an in-flight ShowAsync (see its own doc comment) knows this open was
        // cancelled and won't reactivate _root once it resumes, and resolve/unsubscribe its
        // bag:state wait so it doesn't hang forever if the response was still pending. Also covers
        // closing while ShowAsync is still loading (_root not active yet) — OnDisable would never
        // fire from SetActive(false) below in that case, since there'd be no active->inactive
        // transition to trigger it.
        _showToken++;
        CancelPendingBagStateWait();
        if (_root != null) _root.SetActive(false);
    }

    private void OnTabChange(int index)
    {
        if (_tabViews == null || index < 0 || index >= _tabViews.Length) return;
        var view = _tabViews[index];
        if (view != null) view.SetData();
    }

    private void HandleCardTileClicked(CardTileData data)
    {
        OnShowCardDetail(true, data);
    }

    public void OnShowCardDetail(bool show, CardTileData cardTile = null)
    {
        if (_cardDetailUI == null) return;

        if (show)
        {
            // showTransferButton: true — every card CardDetailUI shows via this popup comes from
            // _walletViewUI/_bagViewUI's own grids, so it always has a ListType and a sensible
            // Deposit/Withdraw action (see CardDetailUI.SetData). LobbySceneUI/GameSceneUI's own
            // CardDetailUI.Show calls leave it at the default false.
            _cardDetailUI.Show(cardTile, true);
        }
        else
        {
            _cardDetailUI.Hide();
        }
    }
}