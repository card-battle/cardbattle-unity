using System;
using System.Collections.Generic;
using System.Globalization;
using Cysharp.Threading.Tasks;
using Newtonsoft.Json;
using Solana.Unity.SDK;
using Solana.Unity.Wallet;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using AGame.Core;

/// <summary>
/// Join Table popup — wired against JoinTableView.prefab's own hierarchy, which splits what
/// CreateTableViewUI keeps as a single GroupOnTable into two mirrored halves under its own
/// GroupOnTable: GroupHost (the table's already-placed host group — name/avatar, table/staked
/// amount, 8 read-only card slots) and GroupJoin (this player's own contribution — required
/// amount, table/staked amount, and the same 8-slot selection mechanic CreateTableViewUI uses).
/// TabsRow + TableBagView/WalletBagView feed GroupJoin's slots exactly like CreateTableViewUI's
/// MyBagTab/MyWalletTab feed its GroupOnTable — see TableCardViewUI's class doc comment for the
/// Bag/Wallet split. As with CreateTableViewUI, WalletBagView never fills GroupJoin straight off
/// a tap — its Add to Desk button runs a self-contained bag:deposit flow first, pushing whatever
/// of the batch bag:state actually confirms as available onto GroupJoin itself (see
/// TableCardViewUI.CommitConfirmedDeposits) rather than right after signing succeeds. This class
/// owns forwarding BagManager.OnBagDeposit/OnBagWithdraw (see OnEnable/OnDisable) — OnBagDeposit
/// via HandleWalletBagDeposit straight to _myWalletView.HandleBagDeposit (the only one of its two
/// TableCardViewUI children that ever sends a deposit; kept public for exactly this), alongside
/// this popup's own _transferProgressUI (popup-scoped, not _myWalletView's own field — see
/// TableCardViewUI.HandleBagDeposit's doc comment), OnBagWithdraw to this popup's own
/// HandleBagWithdraw (this popup has no withdraw UI of its own — only relevant for a withdraw
/// resumed via TryPromptActiveOperation below). Scoped to OnEnable/OnDisable rather than
/// TableCardViewUI's old Awake/OnDestroy specifically so CreateTableViewUI's sibling instance —
/// always present in LobbyScene.unity per LobbySceneUI's fixed references, just toggled via
/// Show/Hide — doesn't also react to a response meant for whichever popup is actually open. Also
/// prompts Resume/Cancel once this popup's own bag:state response has come back AND _myWalletView
/// is the active tab (see HandleActiveOperationRefreshed/HandleTabChanged) if a deposit/withdraw is
/// already in flight elsewhere (see TransferSubmitFlow.TryPromptActiveOperation, shared with
/// PocketPopup/CreateTableViewUI) — a leftover deposit is only actionable from _myWalletView, so
/// prompting while BagTab shows would be premature. WalletBagView's own Add to Desk has no guard of
/// its own against starting a second, conflicting bag:deposit.
///
/// Join sends pvp:join-table (action="prepare") with GroupJoin's selected card mints, then on
/// "prepared" hands off to ProcessPreparedJoinTableAsync to build/sign/send join_game via
/// ContractManager.SubmitJoinGameAsync — mirrors CreateTableViewUI's pvp:create-table flow
/// exactly (see HandleJoinClicked/HandlePvpJoinTableResponse/ProcessPreparedJoinTableAsync).
/// This view doesn't own any data fetch — Show(LobbyTableData) populates GroupHost's name/avatar
/// (avatar the same way LobbyTableUI's _p1AvatarRect does, off data.P1AvatarUrl)/amount texts
/// from whatever LobbyMainUI already fetched (see Show's own doc comment for why the amount
/// texts double up) and its 8 read-only card slots from data.P1Cards (see RefreshHostCardSlots,
/// mirrors LobbyTableUI's own card stack), but BottomBar's rate panels still have no confirmed
/// source and are left for a parent to wire up once one exists (see socket-events.xlsx).
///
/// TabsRow's two TabButtons are named MyBagTab/MyTablesTab in the prefab, but their wired
/// TabView content is actually TableBagView then WalletBagView — same placeholder-naming
/// mismatch CreateTableViewUI's doc comment calls out for its own tabs — so the tab indices
/// below are named by what they actually show, not by the button labels.
/// </summary>
public class JoinTableViewUI : MonoBehaviour
{
    [SerializeField] private TabView _tabView;
    [SerializeField] private TableCardViewUI _myBagView;
    [SerializeField] private TableCardViewUI _myWalletView;

    // TransferProgressContent.prefab's controller — this popup's own modal overlay (see its class
    // doc comment), passed to _myWalletView.HandleBagDeposit rather than held as that view's own
    // field, since it's popup-scoped (sits over the whole popup, not just _myWalletView's tab).
    // Null-safe if left unassigned.
    [SerializeField] private TransferProgressContentUI _transferProgressUI;

    // Prefab GameObject is named "CreateTableButton" — leftover from this prefab being built
    // off a copy of CreateTableView.prefab; it's this popup's Join action.
    [SerializeField] private Button _joinButton;
    [SerializeField] private Button _backButton;

    [SerializeField] private AvatarRect _hostAvatar;
    [SerializeField] private TextMeshProUGUI _hostNameText;
    [SerializeField] private TextMeshProUGUI _hostNameText2;

    [SerializeField] private TextMeshProUGUI _hostTableAmountText;
    [SerializeField] private TextMeshProUGUI _hostStakedAmountText;

    [SerializeField] private TextMeshProUGUI _reqText;
    [SerializeField] private TextMeshProUGUI _joinTableAmountText;
    [SerializeField] private TextMeshProUGUI _joinStakedAmountText;

    [SerializeField] private TextMeshProUGUI _myRateText;
    [SerializeField] private TextMeshProUGUI _hostRateText;

    // GroupHost's fixed 8 slots showing the host's already-placed cards — display-only
    // (nothing here ever selects/toggles them), populated by Show/RefreshHostCardSlots off
    // data.P1Cards. Kept as a plain array rather than pooled for the same reason as
    // _selectedCardSlots below: the table only ever shows up to this many cards at once.
    private const int MaxSelectedCards = 8;
    [SerializeField] private CardTileBase[] _hostCardSlots = new CardTileBase[MaxSelectedCards];

    // GroupJoin's fixed 8 card slots (this player's own contribution) — mirrors
    // CreateTableViewUI's GroupOnTable slots exactly (same TableCardViewUI-driven
    // check/uncheck mechanic via _myBagView/_myWalletView).
    // _selectedCardData[i] mirrors whatever _selectedCardSlots[i] is currently showing
    // (null = that slot is empty/hidden).
    [SerializeField] private CardTileBase[] _selectedCardSlots = new CardTileBase[MaxSelectedCards];
    [SerializeField] private float _scaleReduce = 0.36f;
    private readonly CardTileData[] _selectedCardData = new CardTileData[MaxSelectedCards];

    // The table being joined, passed in via Show(data) — kept for HandleJoinClicked (needs
    // TableId to send pvp:join-table, and P1WalletDisplay — the host's full wallet address,
    // not shortened — to build join_game's host account) and so GroupHost's fields can be
    // repopulated if this view is ever refreshed without a full re-Show.
    private LobbyTableData _hostData;

    // Host's MaxValuePct band ceiling in $ (see ComputeReqMaxAmount), cached in Show so
    // CanSelectMoreForJoin doesn't recompute it on every candidate TableCardViewUI.
    // HandleQuickPickClicked considers. Floored to an int (a fractional MaxValuePct from the
    // server — see PvpTableState.MaxValuePct's own doc comment — must not round the ceiling UP,
    // or a join that's actually over the true band could still pass this check). int.MaxValue
    // (never caps) if the table push didn't carry a MaxValuePct.
    private int _reqMaxAmount = int.MaxValue;

    // Host's MinValuePct band floor in $ (mirrors _reqMaxAmount), cached in Show so
    // HandleJoinClicked doesn't recompute it. Ceiled to an int for the same reason
    // _reqMaxAmount floors — must not round the floor DOWN, or a join that's actually under the
    // true band could still pass this check. 0 (never floors) if the table push didn't carry a
    // MinValuePct.
    private int _reqMinAmount;

    // Live sum of _selectedCardData's InsuredValue, kept in step with RefreshJoinAmounts's own
    // local total — CanSelectMoreForJoin reads this instead of resumming every check.
    private double _joinStakeTotal;

    // Exactly what HandleJoinClicked last sent in PvpJoinTableRequest — the "prepared"
    // response doesn't echo the card mints back, so ProcessPreparedJoinTableAsync needs them
    // captured at send time to rebuild join_game (mirrors CreateTableViewUI's
    // _pendingHostCardMints).
    private List<PublicKey> _pendingJoinerCardMints;

    // Join button's double-submit guard — see SubmitAttempt. Covers the whole join, through
    // "Confirming your seat…" and the EOS wait (Confirming), not just the prepare: the loading
    // overlay auto-hides after ExtendedMaxShowSeconds with Join still tappable underneath.
    private readonly SubmitAttempt _attempt = new(PopupLoading.ExtendedMaxShowSeconds);

    // True once this open's own bag:state response has come back (see HandleActiveOperationRefreshed)
    // — BagManager.ActiveOperation can't be trusted before that arrives. Gates the Resume/Cancel
    // prompt alongside _tabView's own CurrentIndex, since a leftover deposit is only actionable from
    // _myWalletView (see HandleActiveOperationRefreshed/HandleTabChanged), not while BagTab shows.
    private bool _activeOperationRefreshed;

    /// <summary>GroupJoin's current 8 slots, index-aligned with _selectedCardSlots — null entries are empty slots. Read by whoever ends up submitting the join-table request once that contract is confirmed.</summary>
    public IReadOnlyList<CardTileData> SelectedCardData => _selectedCardData;

    /// <summary>Fired once pvp:table-update's "joined" broadcast confirms this player's join_game attestation succeeded on-chain — carries the LobbyTableData (MatchId now filled in) GameScene needs to subscribe to game:state. LobbySceneUI owns the actual scene transition (mirrors CreateTableViewUI.OnTableCreated's shape).</summary>
    public event Action<LobbyTableData> OnMatchJoined;

    /// <summary>Fired when any of GroupHost's or GroupJoin's read-only card slots is tapped, with that slot's own CardTileData — LobbySceneUI opens CardDetailUI off it, same handler it already uses for LobbyMainUI.OnCardClicked. Both _hostCardSlots and _selectedCardSlots are read-only reviews on tap (see HandleHostCardClicked/HandleSelectedSlotClicked); to actually remove a card from GroupJoin, uncheck it from its source grid/tab instead.</summary>
    public event Action<CardTileData> OnCardClicked;

    // TabsRow's Inspector-wired Tab list order — index 0's content is TableBagView, index 1's
    // is WalletBagView (see class doc comment for why this doesn't match the button names).
    private const int BagTabIndex = 0;
    private const int WalletTabIndex = 1;

    private void OnEnable()
    {
        if (GameManager.HasInstance) GameManager.Instance.RefetchSolBalanceThenWalletAssetsAsync(Hide).Forget();

        // Wait for this specific resubscribe's own response (see HandleActiveOperationRefreshed)
        // before checking for a leftover in-progress operation — ActiveOperation can't reflect it
        // yet at the instant ResubscribeBagState fires, since that response hasn't arrived. The
        // actual Resume/Cancel prompt is deferred further still, until _myWalletView is the active
        // tab (see HandleActiveOperationRefreshed/HandleTabChanged) — a leftover deposit is only
        // ever started from there, so prompting while BagTab shows would be premature.
        _activeOperationRefreshed = false;
        BagManager.Instance.OnActiveOperationRefreshed += HandleActiveOperationRefreshed;
        if (_tabView != null) _tabView.OnTabChanged += HandleTabChanged;

        // Only while this popup is actually open — neither _myBagView nor _myWalletView ever
        // starts a withdraw themselves (this popup only ever deposits), so the only reason to
        // hear bag:withdraw at all is a withdraw resumed via TryPromptActiveOperation's Resume
        // button while this popup is the one showing that prompt (see HandleBagWithdraw).
        // OnBagDeposit instead forwards straight to _myWalletView.HandleBagDeposit — the only one
        // of its two TableCardViewUI children that ever sends a deposit. Both scoped to
        // OnEnable/OnDisable (rather than Awake/OnDestroy, which is what TableCardViewUI itself
        // used to subscribe with) so CreateTableViewUI's sibling instance — always present in
        // LobbyScene.unity per LobbySceneUI's fixed references, just toggled via Show/Hide —
        // doesn't also react to a response meant for whichever popup is actually open.
        BagManager.Instance.OnBagWithdraw += HandleBagWithdraw;
        if (_myWalletView != null) BagManager.Instance.OnBagDeposit += HandleWalletBagDeposit;
        if (_transferProgressUI != null) _transferProgressUI.OnCardQueueStateChanged += HandleQueueStateChanged;

        // Self-instantiates BagManager on first open (see its class doc comment) and (re)sends
        // bag:state's subscribe every time this popup opens, keeping _myBagView's data fresh.
        BagManager.Instance.ResubscribeBagState();

        ClearAllSelections();

        if (_backButton != null) _backButton.onClick.AddListener(HandleBackClicked);
        if (_joinButton != null) _joinButton.onClick.AddListener(HandleJoinClicked);
        if (_myBagView != null)
        {
            _myBagView.OnCardToggled += HandleCardToggled;
            _myBagView.OnAddCardClicked += HandleBagAddCardClicked;
            _myBagView.CanSelectMore = CanSelectMoreForJoin;
        }

        if (_myWalletView != null)
        {
            _myWalletView.OnCardToggled += HandleWalletCardToggled;
            _myWalletView.CanSelectMore = CanSelectMoreForJoin;
            _myWalletView.OnDepositSucceeded += HandleWalletDepositSucceeded;
        }

        if (_selectedCardSlots != null)
        {
            foreach (var slot in _selectedCardSlots)
            {
                if (slot != null) slot.OnClicked += HandleSelectedSlotClicked;
            }
        }

        if (_hostCardSlots != null)
        {
            foreach (var slot in _hostCardSlots)
            {
                if (slot != null) slot.OnClicked += HandleHostCardClicked;
            }
        }

        if (_tabView != null) _tabView.SelectTab(BagTabIndex);

        LobbyManager.Instance.OnJoinTableResponse += HandlePvpJoinTableResponse;
        LobbyManager.Instance.OnStandupResponse += HandleStandupResponse;
        LobbyManager.Instance.OnPvpError += HandlePvpError;
        LobbyManager.Instance.OnTableUpdate += HandleTableUpdate;
    }

    private void OnDisable()
    {
        if (BagManager.HasInstance)
        {
            BagManager.Instance.OnBagWithdraw -= HandleBagWithdraw;
            if (_myWalletView != null) BagManager.Instance.OnBagDeposit -= HandleWalletBagDeposit;
        }

        if (_transferProgressUI != null) _transferProgressUI.OnCardQueueStateChanged -= HandleQueueStateChanged;

        LobbyManager.Instance.OnJoinTableResponse -= HandlePvpJoinTableResponse;

        // Abandoned with the popup: a late "prepared" is ignored rather than prompting the wallet.
        _attempt.End();
        LobbyManager.Instance.OnStandupResponse -= HandleStandupResponse;
        LobbyManager.Instance.OnPvpError -= HandlePvpError;
        LobbyManager.Instance.OnTableUpdate -= HandleTableUpdate;

        if (_backButton != null) _backButton.onClick.RemoveListener(HandleBackClicked);
        if (_joinButton != null) _joinButton.onClick.RemoveListener(HandleJoinClicked);
        if (_myBagView != null)
        {
            _myBagView.OnCardToggled -= HandleCardToggled;
            _myBagView.OnAddCardClicked -= HandleBagAddCardClicked;
            _myBagView.CanSelectMore = null;
        }

        if (_myWalletView != null)
        {
            _myWalletView.OnCardToggled -= HandleWalletCardToggled;
            _myWalletView.CanSelectMore = null;
            _myWalletView.OnDepositSucceeded -= HandleWalletDepositSucceeded;
        }

        if (_selectedCardSlots != null)
        {
            foreach (var slot in _selectedCardSlots)
            {
                if (slot != null) slot.OnClicked -= HandleSelectedSlotClicked;
            }
        }

        if (_hostCardSlots != null)
        {
            foreach (var slot in _hostCardSlots)
            {
                if (slot != null) slot.OnClicked -= HandleHostCardClicked;
            }
        }

        if (_tabView != null) _tabView.OnTabChanged -= HandleTabChanged;

        // Covers the response never arriving before the popup closed again — otherwise this
        // would still fire (and prompt) later while hidden, or double-subscribe on the next open.
        if (BagManager.HasInstance) BagManager.Instance.OnActiveOperationRefreshed -= HandleActiveOperationRefreshed;
    }

    /// <summary>Fires on this open's own first bag:state response (see OnEnable) — unsubscribes
    /// itself so a later, unrelated bag:state push while this popup stays open doesn't re-check for
    /// an operation the player already knows about (e.g. one started via _myWalletView's own Add to
    /// Desk button). Only marks _activeOperationRefreshed; doesn't prompt directly (see
    /// HandleTabChanged) unless _myWalletView is already the active tab by the time this arrives
    /// (e.g. the player switched tabs before this round trip finished), in which case there's no
    /// later tab switch left to trigger it.</summary>
    private void HandleActiveOperationRefreshed()
    {
        if (BagManager.HasInstance) BagManager.Instance.OnActiveOperationRefreshed -= HandleActiveOperationRefreshed;
        _activeOperationRefreshed = true;
        if (_tabView != null && _tabView.CurrentIndex == WalletTabIndex) PromptActiveOperationOnce();
    }

    /// <summary>TabView.OnTabChanged — prompts the moment _myWalletView first becomes the active
    /// tab, but only once this open's own bag:state response has actually come back (see
    /// _activeOperationRefreshed); a tab switch before that arrives is a no-op here, left for
    /// HandleActiveOperationRefreshed's own check to catch instead.</summary>
    private void HandleTabChanged(int index)
    {
        if (index == WalletTabIndex && _activeOperationRefreshed) PromptActiveOperationOnce();
    }

    /// <summary>Shared tail of HandleActiveOperationRefreshed/HandleTabChanged — unsubscribes from
    /// OnTabChanged (this only ever prompts once per open) before showing TryPromptActiveOperation's
    /// Resume/Cancel confirm.</summary>
    private void PromptActiveOperationOnce()
    {
        if (_tabView != null) _tabView.OnTabChanged -= HandleTabChanged;
        TransferSubmitFlow.TryPromptActiveOperation();
    }

    /// <summary>bag:withdraw's response, only ever relevant here for a withdraw resumed via
    /// TryPromptActiveOperation's Resume button while this popup is open (see OnEnable) — this
    /// popup has no withdraw UI/selection of its own, so there's nothing to show progress against
    /// or reconcile on success/failure beyond what TransferSubmitFlow.HandleBagWithdrawResponse
    /// already does (cancel-emit on any skipped/failed item, error popup on an unexpected
    /// exception).</summary>
    private void HandleBagWithdraw(BagWithdrawResponse payload) =>
        TransferSubmitFlow.HandleBagWithdrawResponse(
            payload, "JoinTableViewUI", transferProgressUI: null,
            onFailure: null, onSuccess: null);

    /// <summary>OnBagDeposit's actual subscribed method — a plain method reference (rather than a
    /// lambda) so OnDisable can unsubscribe the exact same delegate. Just forwards to
    /// _myWalletView.HandleBagDeposit along with this popup's own _transferProgressUI, since that
    /// overlay is popup-scoped, not _myWalletView's own field (see TableCardViewUI.HandleBagDeposit's
    /// doc comment).</summary>
    private void HandleWalletBagDeposit(BagDepositResponse payload) =>
        _myWalletView.HandleBagDeposit(payload, _transferProgressUI);

    /// <summary>_transferProgressUI's own submit-progress badge (Queued/Waiting/Finalizing/
    /// Failed/Cancelled) has no CardDataCache push behind it — without this, whichever of
    /// _myBagView/_myWalletView is showing the card behind this popup's own overlay wouldn't pick
    /// up those transient states until some unrelated refresh happened to fire.</summary>
    private void HandleQueueStateChanged(CardTileData _)
    {
        _myBagView?.SetData();
        _myWalletView?.SetData();
    }

    /// <summary>Shows the popup and populates GroupHost's name/avatar/amount/card fields from data (see class doc comment — BottomBar's rate panels still have no confirmed source, so they're left as whatever the prefab shows by default). _hostStakedAmountText is P1 (the host)'s own card values summed (see LobbyTableData.P1BetAmountText). GroupJoin's own _joinTableAmountText/_joinStakedAmountText aren't set from data at all — they track this player's own live selection instead (see RefreshJoinAmounts), which OnEnable's ClearAllSelections already reset to empty before Show ever runs.</summary>
    public void Show(LobbyTableData data)
    {
        _hostData = data;
        gameObject.SetActive(true);

        if (data == null) return;

        if (_hostNameText != null) _hostNameText.text = StringFormat.ShortenWallet(data.P1WalletDisplay);
        if (_hostNameText2 != null) _hostNameText2.text = StringFormat.ShortenWallet(data.P1WalletDisplay);
        if (_hostAvatar != null) _hostAvatar.SetAvatar(data.P1AvatarUrl);
        SetOptionalText(_hostTableAmountText, LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "ON_TABLE_COUNT", $"On table ({data.P1Cards.Count}/8)", data.P1Cards.Count, 8));
        SetOptionalText(_hostStakedAmountText, LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "AMOUNT_STAKED", $"${NumberFormat.Shorten(data.P1BetAmountText)} Staked", $"${NumberFormat.Shorten(data.P1BetAmountText)}"));
        _reqMaxAmount = ComputeReqMaxAmount(data);
        _reqMinAmount = ComputeReqMinAmount(data);
        SetOptionalText(_reqText, BuildReqText(data));
        RefreshHostCardSlots(data.P1Cards);
        RefreshJoinAmounts(); // re-derive _hostRateText/_myRateText off the now-current _hostData, in case Show is called again while already active (OnEnable's ClearAllSelections won't refire then)
    }

    /// <summary>data.MaxValuePct is a % of the host's own staked amount (P1BetAmountText), not a standalone dollar figure — this is that $ ceiling, floored to an int (never rounds the ceiling up — see _reqMaxAmount's own doc comment). int.MaxValue (never caps) if MaxValuePct is missing from the table push.</summary>
    private static int ComputeReqMaxAmount(LobbyTableData data) =>
        data.MaxValuePct.HasValue
            ? (int)Math.Floor(FilterHelper.ParseNumeric(data.P1BetAmountText) * data.MaxValuePct.Value / 100.0)
            : int.MaxValue;

    /// <summary>Mirrors ComputeReqMaxAmount for the floor instead of the ceiling, rounded up instead of down (never rounds the floor down — see _reqMinAmount's own doc comment). 0 (never floors) if MinValuePct is missing from the table push.</summary>
    private static int ComputeReqMinAmount(LobbyTableData data) =>
        data.MinValuePct.HasValue
            ? (int)Math.Ceiling(FilterHelper.ParseNumeric(data.P1BetAmountText) * data.MinValuePct.Value / 100.0)
            : 0;

    /// <summary>"Reqs: $min - $max" — see ComputeReqMaxAmount/ComputeReqMinAmount for why these aren't standalone dollar figures. Null (hides _reqText) if either pct is missing from the table push.</summary>
    private static string BuildReqText(LobbyTableData data)
    {
        if (data.MinValuePct == null || data.MaxValuePct == null) return null;

        int min = ComputeReqMinAmount(data);
        int max = ComputeReqMaxAmount(data);
        string minText = NumberFormat.Shorten(min);
        string maxText = NumberFormat.Shorten(max);
        return LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "REQS_RANGE", $"Reqs: ${minText} - ${maxText}", minText, maxText);
    }

    /// <summary>Populates GroupHost's fixed 8 slots from data.P1Cards — display-only (nothing here ever selects/toggles them). Shows the first min(P1Cards.Count, 8) slots and disables (releasing image first) any left over from a previous Show, mirroring LobbyTableUI.RefreshCardStack.</summary>
    private void RefreshHostCardSlots(List<CardTileData> cards)
    {
        if (_hostCardSlots == null) return;

        int visibleCount = Math.Min(cards?.Count ?? 0, _hostCardSlots.Length);
        for (int i = 0; i < _hostCardSlots.Length; i++)
        {
            var slot = _hostCardSlots[i];
            if (slot == null) continue;

            bool visible = i < visibleCount;
            slot.gameObject.SetActive(visible);
            if (visible)
            {
                slot.SetData(cards[i], _scaleReduce);
                slot.ShowBorderExtra(true);
            }
            else slot.ReleaseImage();
        }
    }

    public void Hide() => gameObject.SetActive(false);

    private static void SetOptionalText(TextMeshProUGUI label, string text)
    {
        if (label == null) return;

        bool has = !string.IsNullOrEmpty(text);
        label.gameObject.SetActive(has);
        if (has) label.text = text;
    }

    /// <summary>Resets GroupJoin's slots plus both source tabs' own checkbox state — mirrors CreateTableViewUI.ClearAllSelections. Called on every OnEnable and after a failed/errored join attempt so a retry starts clean.</summary>
    private void ClearAllSelections()
    {
        ClearSelectedCardData();
        if (_myBagView != null)
        {
            _myBagView.ClearSelection();
            _myBagView.ResetFilters();
        }

        if (_myWalletView != null)
        {
            _myWalletView.ClearSelection();
            _myWalletView.ResetFilters();
        }
    }

    /// <summary>Resets GroupJoin's fixed slots to empty — called on every OnEnable (i.e. every time the popup opens) so a selection left over from the last time it was open doesn't carry into the next one. Releases each occupied slot's image first (see CardTileBase.ReleaseImage) so its ImageCache reference doesn't leak — deactivating the GameObject alone doesn't release it.</summary>
    private void ClearSelectedCardData()
    {
        if (_selectedCardSlots == null) return;

        for (int i = 0; i < _selectedCardSlots.Length; i++)
        {
            var slot = _selectedCardSlots[i];
            if (slot != null && _selectedCardData[i] != null) slot.ReleaseImage();

            _selectedCardData[i] = null;

            if (slot != null) slot.gameObject.SetActive(false);
        }

        RefreshJoinAmounts();
    }

    /// <summary>Recomputes _joinTableAmountText/_joinStakedAmountText from _selectedCardData's current fill — called after every change to it (HandleCardToggled, ClearSelectedCardData) so both live-track exactly what this player has picked so far, rather than a snapshot taken at Show time. Sums InsuredValue the same permissive way as LobbyTableData.SumInsuredValue (unparseable/missing values count as 0).</summary>
    private void RefreshJoinAmounts()
    {
        int count = 0;
        double total = 0;

        foreach (var card in _selectedCardData)
        {
            if (card == null) continue;

            count++;
            if (double.TryParse(card.CardDetailData?.InsuredValue, NumberStyles.Any, CultureInfo.InvariantCulture,
                    out var value))
                total += value;
        }

        _joinStakeTotal = total;
        SetOptionalText(_joinTableAmountText, LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "ON_TABLE_COUNT", $"On table ({count}/{MaxSelectedCards})", count, MaxSelectedCards));
        SetOptionalText(_joinStakedAmountText, LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "AMOUNT_STAKED", $"${NumberFormat.Shorten((decimal)total)} Staked", $"${NumberFormat.Shorten((decimal)total)}"));
        RefreshRates(total);
        if (_joinButton != null) _joinButton.interactable = count > 0;
    }

    /// <summary>_hostRateText/_myRateText are each side's share of the combined pot (hostStake/(hostStake+myStake), myStake/(hostStake+myStake)) as a percentage — recomputed every time myStake changes (i.e. every card toggle, via RefreshJoinAmounts), not just once at Show. Both blank out at 0% (not 50/50) if neither side has staked anything yet, since an empty pot has no meaningful split.</summary>
    private void RefreshRates(double myStake)
    {
        double hostStake = FilterHelper.ParseNumeric(_hostData?.P1BetAmountText);
        double combined = hostStake + myStake;
        double hostRate = combined > 0 ? hostStake / combined * 100.0 : 0;
        double myRate = combined > 0 ? myStake / combined * 100.0 : 0;

        SetOptionalText(_hostRateText, $"{hostRate.ToString("0.##", CultureInfo.InvariantCulture)}%");
        SetOptionalText(_myRateText, $"{myRate.ToString("0.##", CultureInfo.InvariantCulture)}%");
    }

    /// <summary>First wired slot index whose _selectedCardData entry equals match (null to find an empty slot, a card reference to find the slot holding it) — -1 if none. Shared by HandleCardToggled and HasFreeSlot so both search the same way.</summary>
    private int FindSlotIndex(CardTileData match)
    {
        if (_selectedCardSlots == null) return -1;

        for (int i = 0; i < _selectedCardSlots.Length; i++)
        {
            if (_selectedCardSlots[i] != null && _selectedCardData[i] == match) return i;
        }

        return -1;
    }

    /// <summary>Whether GroupJoin has room for one more card — passed to TableCardViewUI.CanSelectMore on both _myBagView/_myWalletView so a tap that would exceed MaxSelectedCards never checks the tile in the first place, instead of silently accepting the tap and dropping it here.</summary>
    private bool HasFreeSlot() => FindSlotIndex(null) >= 0;

    /// <summary>CanSelectMore for both _myBagView/_myWalletView — gates every candidate TableCardViewUI.HandleQuickPickClicked/CommitConfirmedDeposits considers (checked immediately before each pick lands, cheapest-InsuredValue-first for quick pick) the same way: room in GroupJoin's 8 slots (HasFreeSlot) AND adding this specific candidate's own InsuredValue to the running total wouldn't exceed the host's req max (_reqMaxAmount) — not just whatever the total already was before this candidate, so a quick-pick pass (or a batch of confirmed deposits) can't land a card that pushes the total past _reqMaxAmount.</summary>
    private bool CanSelectMoreForJoin(CardTileData candidate) =>
        HasFreeSlot() && _joinStakeTotal + FilterHelper.ParseNumeric(candidate?.CardDetailData?.InsuredValue) <=
        _reqMaxAmount;

    /// <summary>Combines both _myBagView's and _myWalletView's selections into GroupJoin's fixed slots: a check fills the first empty (and wired) slot, an uncheck clears only the slot that card was occupying — other slots keep their position, so unchecking one card never shifts the rest (unlike a plain List.Remove compaction). TableCardViewUI.CanSelectMore (see HasFreeSlot) is what actually stops the 9th+ card from getting checked; the index<0 guard below is just defense in depth. On uncheck, releases the slot's image (see CardTileBase.ReleaseImage) before deactivating it so its ImageCache reference doesn't leak. Also refreshes _joinTableAmountText/_joinStakedAmountText (see RefreshJoinAmounts) so both live-track this player's selection on every check/uncheck.</summary>
    private void HandleCardToggled(CardTileData data, bool isSelected)
    {
        if (data == null) return;

        int index = FindSlotIndex(isSelected ? null : data);
        if (index < 0) return;

        _selectedCardData[index] = isSelected ? data : null;

        var slot = _selectedCardSlots[index];
        if (!isSelected) slot.ReleaseImage();
        slot.gameObject.SetActive(isSelected);
        if (isSelected)
        {
            slot.SetData(data, _scaleReduce);
            slot.ShowBorderExtra(true);
        }

        RefreshJoinAmounts();
    }

    /// <summary>_myWalletView's own OnCardToggled — same slot-filling as HandleCardToggled, plus telling _myBagView to adopt a freshly-confirmed deposit (see TableCardViewUI.AdoptCommittedCard's own doc comment for why _myBagView needs to know) so that same card's tile there renders checked instead of available-and-unchecked once it shows up in BagCardData too.</summary>
    private void HandleWalletCardToggled(CardTileData data, bool isSelected)
    {
        HandleCardToggled(data, isSelected);
        if (isSelected) _myBagView?.AdoptCommittedCard(data);
    }

    /// <summary>GroupJoin slot tap — read-only review of the current selection, same "tap a read-only slot to inspect it" convention as CreateTableViewUI.HandleSelectedSlotClicked/QuickTableGroup1UI/QuickTableGroup2UI.HandleHouseSelectedSlotClicked. To actually remove a card from the join, uncheck it from whichever of _myBagView/_myWalletView tab it's showing checked on instead — this deliberately doesn't call DeselectCard itself anymore.</summary>
    private void HandleSelectedSlotClicked(CardTileData data)
    {
        if (data == null) return;

        OnCardClicked?.Invoke(data);
    }

    private void HandleHostCardClicked(CardTileData data) => OnCardClicked?.Invoke(data);

    /// <summary>Bag's NoCard panel Add Card button — jumps to the Wallet tab so the user can pick cards from there.</summary>
    private void HandleBagAddCardClicked() => _tabView?.SelectTab(WalletTabIndex);

    /// <summary>_myWalletView.OnDepositSucceeded — a Wallet-tab deposit just signed/sent successfully, so jump back to the Bag tab where the deposited cards will actually show up once bag:state confirms them.</summary>
    private void HandleWalletDepositSucceeded() => _tabView?.SelectTab(BagTabIndex);

    /// <summary>
    /// Releases the seat pvp:sitdown reserved on this table (reserved by LobbySceneUI before this
    /// popup was ever shown — see its HandleJoinClicked/HandleSitdownResponse) by sending
    /// pvp:standup and waiting for its actual response (see HandleStandupResponse) before hiding,
    /// rather than hiding immediately. _hostData.TableId is the same table id that sitdown
    /// reserved (Show is only ever called off a successful sitdown response), so there's nothing
    /// left to track beyond what Show already populated. Falls back to hiding immediately if
    /// there's no table to release a seat on, or no NetworkManager to send pvp:standup through.
    /// </summary>
    private void HandleBackClicked()
    {
        if (_hostData == null || string.IsNullOrEmpty(_hostData.TableId))
        {
            Hide();
            return;
        }

        if (!NetworkManager.HasInstance)
        {
            GameLog.LogWarning("[JoinTableViewUI] No NetworkManager — cannot send pvp:standup.");
            Hide();
            return;
        }

        GameLog.Log($"[JoinTableViewUI] {SocketEvents.PvpStandup} -> tableId={_hostData.TableId}");
        UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "LOADING_LEAVING_TABLE", "Leaving table..."));
        RoomTableSocketClient.EmitPvpStandup(_hostData.TableId);
    }

    /// <summary>pvp:standup's response to the release request fired from HandleBackClicked — hides loading and closes this popup once this actually arrives, regardless of its content (the user already asked to leave; there's no seat left to reopen the popup against either way).</summary>
    private void HandleStandupResponse(PvpSitdownResponse response)
    {
        UIManager.Instance.HideLoading();
        Hide();
    }

    /// <summary>Sends pvp:join-table action="prepare" with GroupJoin's currently selected card mints — mirrors CreateTableViewUI.HandleCreateTableClicked.</summary>
    private void HandleJoinClicked()
    {
        if (_attempt.IsBusy)
        {
            GameLog.Log($"[JoinTableViewUI] Join tapped while an attempt is still {_attempt.Current} — ignored.");
            return;
        }

        if (_hostData == null || string.IsNullOrEmpty(_hostData.TableId))
        {
            GameLog.LogWarning("[JoinTableViewUI] Join clicked with no host table data — not sending pvp:join-table.");
            return;
        }

        var cardMints = new List<string>();
        foreach (var data in _selectedCardData)
        {
            if (data != null && !string.IsNullOrEmpty(data.TokenId)) cardMints.Add(data.TokenId);
        }

        if (cardMints.Count == 0)
        {
            GameLog.LogWarning(
                "[JoinTableViewUI] Join Table clicked with no cards selected — not sending pvp:join-table.");
            return;
        }

        if (_joinStakeTotal < _reqMinAmount)
        {
            UIManager.Instance.ShowToast(LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "STAKED_VALUE_TOO_LOW", "Staked value too low."), ToastMessage.ToastType.Error);
            return;
        }

        if (_joinStakeTotal > _reqMaxAmount)
        {
            UIManager.Instance.ShowToast(LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "STAKED_VALUE_TOO_HIGH", "Staked value too high."), ToastMessage.ToastType.Error);
            return;
        }

        if (!NetworkManager.HasInstance)
        {
            GameLog.LogWarning("[JoinTableViewUI] No NetworkManager — cannot send pvp:join-table.");
            return;
        }

        string clientRequestId = Guid.NewGuid().ToString();
        _pendingJoinerCardMints = cardMints.ConvertAll(mint => new PublicKey(mint));

        GameLog.Log(
            $"[JoinTableViewUI] {SocketEvents.PvpJoinTable} -> prepare, clientRequestId={clientRequestId}, " +
            $"tableId={_hostData.TableId}, cardMints=[{string.Join(",", cardMints)}]");
        UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "LOADING_JOINING_TABLE", "Joining table..."),
            maxShowSeconds: PopupLoading.ExtendedMaxShowSeconds);
        // Only arm the guard if the prepare can actually leave: offline, Emit drops it (and raises
        // the usual network-lost feedback), no answer will ever come, and an armed Requesting
        // would refuse every tap for up to a full timeout window after the connection returns.
        if (NetworkManager.Instance.IsConnected) _attempt.Begin();
        RoomTableSocketClient.EmitPvpJoinTablePrepare(clientRequestId, _hostData.TableId, cardMints);
    }

    /// <summary>
    /// pvp:join-table's response to the prepare action fired from HandleJoinClicked — mirrors
    /// CreateTableViewUI.HandlePvpCreateTableResponse. "prepared" hands off to
    /// ProcessPreparedJoinTableAsync to build/sign/send join_game; "error"/"eos_commit_blocked"
    /// clear every selection so the user retries from a clean slate. "confirmed" (webhook
    /// GameJoined landed, status="awaiting_eos_commit") just keeps the loading screen up — the
    /// popup itself only actually closes and hands off to GameScene once pvp:table-update's
    /// "joined" broadcast arrives (see HandleTableUpdate), since that's what carries the
    /// table/match ids GameScene needs and it's the same signal LobbyMainUI's table list uses.
    /// </summary>
    private void HandlePvpJoinTableResponse(PvpJoinTableResponse response)
    {
        GameLog.Log($"[JoinTableViewUI] {SocketEvents.PvpJoinTable} <- {JsonConvert.SerializeObject(response)}");

        switch (response?.Type)
        {
            case "prepared":
                // A package nobody is waiting for (the request timed out, or the popup closed)
                // must not be signed — the player may already have sent a newer prepare.
                if (!_attempt.IsAwaiting(SubmitAttempt.Phase.Requesting))
                {
                    GameLog.LogWarning($"[JoinTableViewUI] {SocketEvents.PvpJoinTable} prepared arrived with no attempt waiting (preparationId={response.PreparationId}) — ignored.");
                    return;
                }
                _attempt.Enter(SubmitAttempt.Phase.Signing);
                ProcessPreparedJoinTableAsync(response, _pendingJoinerCardMints, _attempt.Id).Forget();
                break;
            case "confirmed":
                GameLog.Log(
                    $"[JoinTableViewUI] {SocketEvents.PvpJoinTable} confirmed: status={response.Status}, matchId={response.MatchId}");
                break;
            case "error":
                _attempt.End();
                UIManager.Instance.HideLoading();
                GameLog.LogWarning(
                    $"[JoinTableViewUI] {SocketEvents.PvpJoinTable} error: {response.Code} {response.Message}");
                ClearAllSelections();
                // Nothing else listens for this response (LobbySceneUI only handles pvp:error), so
                // without it the overlay vanishes and the picked cards clear with no word why.
                ShowJoinTableFailedPopup(ServerErrorMessages.For(response.Code));
                break;
            case "eos_commit_blocked":
                _attempt.End();
                UIManager.Instance.HideLoading();
                GameLog.LogWarning(
                    $"[JoinTableViewUI] {SocketEvents.PvpJoinTable} eos_commit_blocked: {response.Reason}");
                UIManager.Instance.ShowToast(LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "TABLE_STAKE_MISMATCH", "This table's stake no longer matches on-chain — please try again."), ToastMessage.ToastType.Error);
                ClearAllSelections();
                break;
            default:
                _attempt.End();
                UIManager.Instance.HideLoading();
                Hide();
                break;
        }
    }

    /// <summary>
    /// LobbyManager.OnPvpError passthrough — some rejections tied to this popup's own in-flight
    /// pvp:join-table prepare (e.g. VALUE_RANGE_VIOLATION, "Joiner FMV is above the frozen
    /// maximum") arrive on this shared channel instead of on pvp:join-table's own response, so
    /// HandlePvpJoinTableResponse's "error"/"eos_commit_blocked" cases never see them — without
    /// this, GroupJoin's selection would keep showing whatever the user picked even though the
    /// server already rejected it, with no path back to a clean retry short of closing and
    /// reopening the popup. LobbySceneUI.HandlePvpError already hides loading and surfaces the
    /// message; this only needs to clear the now-stale selection, same as those two response
    /// cases do. Ignored if error names a different table than the one currently shown —
    /// error.TableId is optional, so when it's absent there's no way to tell, and reacting
    /// anyway is safer than risking a genuinely-related failure going unhandled.
    /// </summary>
    private void HandlePvpError(PvpErrorPayload error)
    {
        if (_hostData == null || error == null) return;
        if (!string.IsNullOrEmpty(error?.TableId) && error.TableId != _hostData.TableId) return;
        // A rejection of this table's prepare ends the attempt, so Join can be tapped again right
        // away instead of being refused until the request's own timeout.
        if (_attempt.Current == SubmitAttempt.Phase.Requesting) _attempt.End();
        if (error.Code == "NOT_SEATED")
        {
            Hide();
            return;
        }

        ClearAllSelections();
    }

    /// <summary>
    /// LobbyManager.OnTableUpdate passthrough. Two changes matter here, both scoped to the
    /// table this popup is currently showing (evt.Table?.TableId == _hostData.TableId) AND to
    /// this specific player's own attempt (IsForMyWallet — another P2 candidate's
    /// sitdown/standup/join on the same table shouldn't touch this popup):
    ///   - "joined": this player's own join_game attestation just succeeded (the lobby-room
    ///     broadcast that lands alongside pvp:join-table's own "confirmed" — see
    ///     HandlePvpJoinTableResponse) — carries the table/match ids GameScene needs, so close
    ///     up and hand off via OnMatchJoined for LobbySceneUI to actually switch scenes.
    ///   - "standup": the seat got released by something other than this popup's own Back
    ///     button (HandleBackClicked's own pvp:standup already hides via HandleStandupResponse
    ///     — that broadcast is tagged Reason=="USER_CANCEL" server-side, skipped here so a
    ///     deliberate exit doesn't also get a bogus warning popup). Covers the seat's own TTL
    ///     lapsing (SITDOWN_TIMEOUT — see PvpSeat's 300s TTL) and any other forced release
    ///     (JOIN_TIMEOUT, HOST_LOSE, etc.) — all of them mean this join attempt is dead, so the
    ///     popup can't stay open on a seat that no longer exists.
    /// </summary>
    private void HandleTableUpdate(PvpTableUpdateEvent evt)
    {
        if (evt == null || evt.Table == null || evt.Table.TableId != _hostData.TableId) return;

        switch (evt.Change)
        {
            case "joined" when !IsForMyWallet(evt):
                return;
            case "joined":
                // Progress, not the end: restart the confirm window for the EOS wait that follows.
                _attempt.Enter(SubmitAttempt.Phase.Confirming);
                UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "LOADING_EOS_COMMIT", "Waiting for EOS commit confirmation"),
                    maxShowSeconds: PopupLoading.ExtendedMaxShowSeconds);
                break;
            case "eos_committed" when !IsForMyWallet(evt):
                return;
            case "eos_committed":
                _attempt.End();
                UIManager.Instance.HideLoading();
                Hide();
                _hostData.MatchId = evt.Table.MatchId;
                // Anchor the deadline to the client's own clock (UtcNow + relative offset) rather
                // than parsing the server's absolute StartsAt string — GameSceneUI later computes
                // "seconds remaining" as StartsAt - DateTime.UtcNow using the client's clock, so an
                // absolute server timestamp would be off by however much client/server clocks drift.
                // Anchoring to SecondsRemaining only bakes in one-way network latency instead.
                if (evt.SecondsRemaining.HasValue)
                    _hostData.StartsAt = DateTime.UtcNow.AddSeconds(evt.SecondsRemaining.Value);
                // TryParse, not Parse: the popup is already hidden by this point, so a throw here
                // would skip OnMatchJoined and strand the player with no scene change. An
                // unparseable StartsAt just means no countdown anchor — the match still starts.
                else if (evt.StartsAt != null)
                {
                    if (DateTime.TryParse(evt.StartsAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var startsAt))
                        _hostData.StartsAt = startsAt;
                    else
                        GameLog.LogWarning($"[JoinTableViewUI] eos_committed carried an unparseable startsAt '{evt.StartsAt}' — no countdown anchor.");
                }
                OnMatchJoined?.Invoke(_hostData);
                return;
            case "standup" when evt.Reason != "USER_CANCEL":
            {
                _attempt.End();
                UIManager.Instance.HideLoading();
                string message = evt.Reason == "SITDOWN_TIMEOUT"
                    ? LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "SEAT_RESERVATION_EXPIRED", "Your seat reservation expired — please try joining again.")
                    : LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "NO_LONGER_SEATED", "You're no longer seated at this table.");
                UIManager.Instance.ShowToast(message, ToastMessage.ToastType.Error);
                Hide();
                break;
            }
        }
    }

    /// <summary>True if evt names the local wallet as P1, P2, or the seat holder — same three-way check as LobbyTableData.IsMyWallet's own IsMine computation, just against this push's own P1/P2/Seat instead of a cached LobbyTableData. Checks both evt.Table.Seat and the top-level evt.Seat (see PvpTableUpdateEvent.Seat's own doc comment — the two are distinct, and a "standup" push may already have cleared table.Seat by the time it carries the wallet that just stood up).</summary>
    private static bool IsForMyWallet(PvpTableUpdateEvent evt)
    {
        string myWallet = GameManager.HasInstance ? GameManager.Instance.UserProfile?.WalletAddress : null;
        return LobbyTableData.IsMyWallet(evt.Table?.P1?.WalletAddress, myWallet) ||
               LobbyTableData.IsMyWallet(evt.Table?.P2?.WalletAddress, myWallet) ||
               LobbyTableData.IsMyWallet(evt.Table?.Seat?.WalletAddress, myWallet) ||
               LobbyTableData.IsMyWallet(evt.Seat?.WalletAddress, myWallet);
    }

    /// <summary>
    /// Runs pvp:join-table's "prepared" response through ContractManager.SubmitJoinGameAsync
    /// and reacts to the outcome — mirrors CreateTableViewUI.ProcessPreparedCreateTableAsync.
    /// host comes from _hostData.P1WalletDisplay, which holds the table's full host wallet
    /// address (see LobbyTableData's doc comment — not shortened); joinerCardMints is exactly
    /// what HandleJoinClicked sent in the request, captured at send time, since the response
    /// doesn't echo it back. On success the loading screen stays up (message updated) instead
    /// of closing here — the popup only actually closes once pvp:table-update's "joined"
    /// broadcast confirms the join server-side (see HandleTableUpdate); this is only "sent",
    /// not "confirmed".
    /// </summary>
    /// <summary>Shows the "Unable to Join Table" popup from LanguageManager's Message_Strings table (JOIN_TABLE_FAILED* keys) — falls back to a plain hardcoded copy if the key isn't available, same pattern as LoginSceneUI.HandleLoginError.</summary>
    /// <param name="message">A more specific localized line for the popup body (e.g.
    /// ServerErrorMessages.For of a rejected response's code) — the generic JOIN_TABLE_FAILED copy when null.</param>
    private static void ShowJoinTableFailedPopup(string message = null)
    {
        UIManager.Instance.ShowPopupConfirm(
            message ?? LanguageManager.Localized(LanguageManager.StringTableId.Message, "JOIN_TABLE_FAILED", "Join table failed unexpectedly."),
            confirmText: LanguageManager.Localized(LanguageManager.StringTableId.Common, "TRY_AGAIN", "Try Again"),
            title: LanguageManager.Localized(LanguageManager.StringTableId.Message, "JOIN_TABLE_FAILED_TITLE", "Join Table Error"));
    }

    /// <param name="attemptId">The SubmitAttempt this run belongs to — every End/re-arm below goes
    /// through it so a run that finishes after a newer attempt began can't touch that one.</param>
    private async UniTaskVoid ProcessPreparedJoinTableAsync(PvpJoinTableResponse response,
        List<PublicKey> joinerCardMints, int attemptId)
    {
        if (_hostData == null || string.IsNullOrEmpty(_hostData.P1WalletDisplay))
        {
            _attempt.End(attemptId);
            UIManager.Instance.HideLoading();
            GameLog.LogError("[JoinTableViewUI] Missing host wallet address — cannot build join_game.");
            ShowJoinTableFailedPopup();
            ClearAllSelections();
            return;
        }

        ChainSubmitResult result;
        try
        {
            result = await ContractManager.Instance.SubmitJoinGameAsync(
                response, Web3.Account.PublicKey, new PublicKey(_hostData.P1WalletDisplay), joinerCardMints);
        }
        catch (Exception e)
        {
            _attempt.End(attemptId);
            UIManager.Instance.HideLoading();
            GameLog.LogError($"[JoinTableViewUI] Join table submission threw unexpectedly: {e}");
            ShowJoinTableFailedPopup();
            ClearAllSelections();
            return;
        }

        if (!result.Success)
        {
            _attempt.End(attemptId);
            UIManager.Instance.HideLoading();
            var message = result.FailureStage switch
            {
                TransferFailureStage.Build => LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "JOIN_TABLE_TX_BUILD_FAILED", "Join table failed while preparing the transaction."),
                TransferFailureStage.Send => LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "JOIN_TABLE_TX_SEND_FAILED", "Join table failed while sending the transaction."),
                // Rejected (incl. the player declining in the wallet): the reason is the wallet's or
                // RPC's own English text — logged below, not inserted into the toast.
                _ => LanguageManager.Localized(LanguageManager.StringTableId.Message, "JOIN_TABLE_FAILED",
                    "We couldn't join this table. Please try again."),
            };
            GameLog.LogWarning($"[JoinTableViewUI] {message} (stage={result.FailureStage}, reason={result.ErrorMessage})");
            UIManager.Instance.ShowToast(message, ToastMessage.ToastType.Error);
            ClearAllSelections();
            return;
        }

        GameLog.Log($"[JoinTableViewUI] join_game tx submitted: {result.Signature}");
        // Sent: now waiting on pvp:table-update "joined" / "eos_committed" (HandleTableUpdate) —
        // unless one already landed while SubmitJoinGameAsync was still confirming: "joined"
        // moved the attempt to Confirming itself, and "eos_committed"/"standup" ended it (and
        // hid the popup), so re-entering here would re-latch a finished attempt.
        if (_attempt.Is(attemptId, SubmitAttempt.Phase.Signing)) _attempt.Enter(SubmitAttempt.Phase.Confirming);
        UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "LOADING_CONFIRMING_SEAT", "Confirming your seat..."),
            maxShowSeconds: PopupLoading.ExtendedMaxShowSeconds);
    }
}