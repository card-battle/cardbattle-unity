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
/// Create Table popup — shell structure mirrors LobbyMainUI (TabView + pooled TableViewUI
/// lists, Back/Create buttons as events/stubs) but wired against CreateTableView.prefab's own
/// hierarchy instead of LobbyMain's. Create Table now sends pvp:create-table (action="prepare")
/// with GroupOnTable's selected card mints — keepUntilHostLoses is read straight off _keepToggle,
/// minValuePct is read off GroupSettings' ScrollMin scrollbar (see ComputeMinValuePct: 0 =
/// MinValuePctRangeMin, 1 = MinValuePctRangeMax) and mirrored live into _minValueText, while
/// maxValuePct is fixed at MinValuePctRangeMax (only the ScrollMin scrollbar controls the min
/// side). pvp:create-table's response arrives via
/// LobbyManager.OnCreateTableResponse (LobbyManager owns the raw RoomTableSocketClient.On/Off
/// wiring — this class only emits via EmitPvpCreateTablePrepare and reacts to the response: shows
/// UIManager's loading popup while waiting, and on "prepared" hands the response to
/// ContractManager.SubmitCreateTableAsync to build/sign/send create_table — see
/// ProcessPreparedCreateTableAsync). Closes on success, clears every selection on "error" so a
/// retry starts clean. This view doesn't own MyTablesTab's data fetch — a parent
/// (e.g. LobbySceneUI) is expected to call SetMyTablesData once a real data source is
/// confirmed. _myBagView's data comes from CardDataCache.BagCardData, kept fresh by BagManager
/// (a session-long singleton, not owned by this popup) — _myBagView refreshes reactively off
/// CardDataCache.OnBagCardDataChanged (see TableCardViewUI), so this class has no bag:state
/// data wiring of its own. _myWalletView never feeds GroupOnTable straight off a tap (see
/// TableCardViewUI's class doc comment) — its Add to Desk button instead runs its own
/// self-contained bag:deposit flow first, pushing whatever of the batch still fits onto
/// GroupOnTable itself once that deposit actually succeeds (still via OnCardToggled, same as
/// _myBagView's own immediate-commit taps) rather than requiring a manual re-pick from
/// _myBagView. This class does own forwarding BagManager.OnBagDeposit/OnBagWithdraw (see
/// OnEnable/OnDisable) — OnBagDeposit via HandleWalletBagDeposit straight to _myWalletView.
/// HandleBagDeposit (the only one of its two TableCardViewUI children that ever sends a deposit;
/// kept public for exactly this), alongside this popup's own _transferProgressUI (popup-scoped,
/// not _myWalletView's own field — see TableCardViewUI.HandleBagDeposit's doc comment),
/// OnBagWithdraw to this popup's own HandleBagWithdraw (this popup has no withdraw UI of its own —
/// only relevant for a withdraw resumed via TryPromptActiveOperation below). Scoped to
/// OnEnable/OnDisable rather than TableCardViewUI's old Awake/OnDestroy specifically so
/// JoinTableViewUI's sibling instance — always present in LobbyScene.unity per LobbySceneUI's
/// fixed references, just toggled via Show/Hide — doesn't also react to a response meant for
/// whichever popup is actually open. Also prompts Resume/Cancel once this popup's own bag:state
/// response has come back AND _myWalletView is the active tab (see HandleActiveOperationRefreshed/
/// HandleTabChanged) if a deposit/withdraw is already in flight elsewhere (see
/// TransferSubmitFlow.TryPromptActiveOperation, shared with PocketPopup/JoinTableViewUI) — a
/// leftover deposit is only actionable from _myWalletView, so prompting while MyBagTab shows would
/// be premature. _myWalletView's
/// own Add to Desk has no guard of its own against starting a second, conflicting bag:deposit.
///
/// GroupOnTable (staked/table amount, selected-card group) doesn't have a confirmed contract yet
/// either — see Docs/PostmanDoc/Endpoint-Design.xlsx. Both TabsRow tabs (MyTablesTab/MyBagTab) point at a
/// TableViewUI + the same LobbyTable row
/// prefab as LobbyMain's Open/My Tables, which is likely placeholder art reused as a stand-in
/// list rather than confirmed real content for a "My Bag" tab — don't assume it lists tables.
/// </summary>
public class CreateTableViewUI : MonoBehaviour
{
    [SerializeField] private TabView _tabView;
    [SerializeField] private TableCardViewUI _myBagView;
    [SerializeField] private TableCardViewUI _myWalletView;

    // TransferProgressContent.prefab's controller — this popup's own modal overlay (see its class
    // doc comment), passed to _myWalletView.HandleBagDeposit rather than held as that view's own
    // field, since it's popup-scoped (sits over the whole popup, not just _myWalletView's tab).
    // Null-safe if left unassigned.
    [SerializeField] private TransferProgressContentUI _transferProgressUI;

    [SerializeField] private AvatarRect _hostAvatar;
    [SerializeField] private Toggle _keepToggle;
    [SerializeField] private Scrollbar _minScrollbar;
    [SerializeField] private TextMeshProUGUI _minValueText;

    // Prefab's GroupSettings/RequireText — previously an unwired placeholder (literal text
    // "Require"), repurposed to show the $ stake range a joiner would need to hit (see
    // UpdateRateInfoText).
    [SerializeField] private TextMeshProUGUI _rateInfoText;

    [SerializeField] private Button _createTableButton;
    [SerializeField] private GameObject _createTableButtonDisabled;
    [SerializeField] private Button _backButton;

    // InfoBtn/InfoView from the prefab — InfoView is a full-popup scrim + info panel, already
    // wired with its own Button (m_IsActive starts false in the prefab); tapping InfoBtn shows
    // it, tapping InfoView itself (anywhere) closes it again.
    [SerializeField] private Button _infoButton;
    [SerializeField] private Button _infoView;

    [SerializeField] private TextMeshProUGUI _nameText;
    [SerializeField] private TextMeshProUGUI _stakedAmountText;
    [SerializeField] private TextMeshProUGUI _tableAmountText;

    // GroupOnTable's fixed 8 card slots (see CreateTableView.prefab's GroupCardSelected) —
    // not pooled, since the table only ever shows up to this many selected cards at once.
    // _selectedCardData[i] mirrors whatever _selectedCardSlots[i] is currently showing
    // (null = that slot is empty/hidden).
    private const int MaxSelectedCards = 8;
    [SerializeField] private CardTileBase[] _selectedCardSlots = new CardTileBase[MaxSelectedCards];
    [SerializeField] private float _scaleReduce = 0.36f;
    private readonly CardTileData[] _selectedCardData = new CardTileData[MaxSelectedCards];

    // _minScrollbar's value range (0..1) maps onto minValuePct sent with pvp:create-table;
    // maxValuePct is always sent as the fixed MinValuePctRangeMax. Backed by GET /config's
    // tableMinBps/tableMaxBps (cached at GameManager.ServerConfig, bps -> pct is /100 —
    // e.g. tableMinBps:1000 -> 10, tableMaxBps:9000 -> 90, matching minValuePct/maxValuePct's
    // documented 1..100 / 1..200 ranges), falling back to the old hardcoded 50/100 if the config
    // fetch hasn't run yet (shouldn't normally happen — LoginScene's Config step runs before any
    // scene that could open this popup).
    private const float FallbackMinValuePctRangeMin = 50f;
    private const float FallbackMinValuePctRangeMax = 100f;

    private static float MinValuePctRangeMin =>
        GameManager.HasInstance && GameManager.Instance.ServerConfig?.TableMinBps is int minBps
            ? minBps / 100f
            : FallbackMinValuePctRangeMin;

    private static float MinValuePctRangeMax =>
        GameManager.HasInstance && GameManager.Instance.ServerConfig?.TableMaxBps is int maxBps
            ? maxBps / 100f
            : FallbackMinValuePctRangeMax;

    // True once this open's own bag:state response has come back (see HandleActiveOperationRefreshed)
    // — BagManager.ActiveOperation can't be trusted before that arrives. Gates the Resume/Cancel
    // prompt alongside _tabView's own CurrentIndex, since a leftover deposit is only actionable from
    // _myWalletView (see HandleActiveOperationRefreshed/HandleTabChanged), not while MyBagTab shows.
    private bool _activeOperationRefreshed;

    // Exactly what HandleCreateTableClicked last sent in PvpCreateTableRequest — the "prepared"
    // response doesn't echo these back (see PvpCreateTableResponse's doc comment), so
    // ProcessPreparedCreateTableAsync needs them captured at send time to rebuild create_table.
    private List<PublicKey> _pendingHostCardMints;

    // Create button's double-submit guard — see SubmitAttempt. The loading overlay used to be the
    // only one, and it auto-hides after ExtendedMaxShowSeconds with Create still tappable.
    private readonly SubmitAttempt _attempt = new(PopupLoading.ExtendedMaxShowSeconds);

    // GroupOnTable's current selected total/fill, cached by RefreshTableAmounts —
    // UpdateRateInfoText reads them from here instead of resumming _selectedCardData, since it
    // also needs to refire off a scrollbar-only change (HandleMinScrollbarChanged) where the
    // total itself hasn't moved.
    private double _selectedTotal;
    private bool _hasSelection;

    /// <summary>GroupOnTable's current 8 slots, index-aligned with _selectedCardSlots — null entries are empty slots. Read by whoever ends up submitting the create-table request once that contract is confirmed.</summary>
    public IReadOnlyList<CardTileData> SelectedCardData => _selectedCardData;

    // TabView's tab order — index 0 shows _myBagView (labeled "MyTablesTab" in the prefab per
    // the class doc comment's placeholder-naming callout), matching whatever the Inspector-wired
    // Tab list on _tabView puts first (mirrors LobbyMainUI's OpenTablesTabIndex).
    private const int MyBagTabIndex = 0;

    // Matches _myWalletView's position in the Inspector-wired Tab list — used to jump there
    // from _myBagView's Add Card button (see HandleBagAddCardClicked).
    private const int MyWalletTabIndex = 1;

    /// <summary>Fires when the Back button is clicked — same shape as LobbyMainUI.OnBackClicked, for whoever owns showing/hiding this popup.</summary>
    public event Action OnBackClicked;

    /// <summary>Fires once create_table's on-chain submission actually succeeds (see ProcessPreparedCreateTableAsync) — LobbySceneUI listens to this to switch LobbyMainUI over to the My Tables tab, since Hide() alone doesn't say why the popup closed.</summary>
    public event Action OnTableCreated;

    /// <summary>Fired when a filled _selectedCardSlots is tapped (see HandleSelectedSlotClicked) — LobbySceneUI relays this to the same _cardDetailUI it already opens for LobbyMainUI.OnCardClicked/JoinTableViewUI.OnCardClicked.</summary>
    public event Action<CardTileData> OnCardClicked;

    private void OnEnable()
    {
        if (GameManager.HasInstance) GameManager.Instance.RefetchSolBalanceThenWalletAssetsAsync(Hide).Forget();

        // Wait for this specific resubscribe's own response (see HandleActiveOperationRefreshed)
        // before checking for a leftover in-progress operation — ActiveOperation can't reflect it
        // yet at the instant ResubscribeBagState fires, since that response hasn't arrived. The
        // actual Resume/Cancel prompt is deferred further still, until _myWalletView is the active
        // tab (see HandleActiveOperationRefreshed/HandleTabChanged) — a leftover deposit is only
        // ever started from there, so prompting while MyBagTab shows would be premature.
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
        // used to subscribe with) so JoinTableViewUI's sibling instance — always present in
        // LobbyScene.unity per LobbySceneUI's fixed references, just toggled via Show/Hide —
        // doesn't also react to a response meant for whichever popup is actually open.
        BagManager.Instance.OnBagWithdraw += HandleBagWithdraw;
        if (_myWalletView != null) BagManager.Instance.OnBagDeposit += HandleWalletBagDeposit;
        if (_transferProgressUI != null) _transferProgressUI.OnCardQueueStateChanged += HandleQueueStateChanged;

        // Self-instantiates BagManager on first open (see its class doc comment) and (re)sends
        // bag:state's subscribe every time this popup opens, keeping _myBagView's data fresh.
        BagManager.Instance.ResubscribeBagState();

        ClearAllSelections();

        // Starts closed every open, regardless of how it was left last time (mirrors
        // ClearAllSelections' own "fresh open" reasoning).
        if (_infoView != null) _infoView.gameObject.SetActive(false);

        if (_backButton != null) _backButton.onClick.AddListener(HandleBackClicked);
        if (_infoButton != null) _infoButton.onClick.AddListener(HandleInfoClicked);
        if (_infoView != null) _infoView.onClick.AddListener(HandleInfoViewClicked);
        if (_createTableButton != null) _createTableButton.onClick.AddListener(HandleCreateTableClicked);
        if (_keepToggle != null) _keepToggle.onValueChanged.AddListener(HandleKeepToggleChanged);
        if (_minScrollbar != null) _minScrollbar.onValueChanged.AddListener(HandleMinScrollbarChanged);
        if (_myBagView != null)
        {
            _myBagView.OnCardToggled += HandleCardToggled;
            _myBagView.OnAddCardClicked += HandleBagAddCardClicked;
            _myBagView.CanSelectMore = HasFreeSlot;
        }

        if (_myWalletView != null)
        {
            _myWalletView.OnCardToggled += HandleWalletCardToggled;
            _myWalletView.CanSelectMore = HasFreeSlot;
            _myWalletView.OnDepositSucceeded += HandleWalletDepositSucceeded;
        }

        if (_selectedCardSlots != null)
        {
            foreach (var slot in _selectedCardSlots)
            {
                if (slot != null) slot.OnClicked += HandleSelectedSlotClicked;
            }
        }

        if (_tabView != null) _tabView.SelectTab(MyBagTabIndex);

        LobbyManager.Instance.OnCreateTableResponse += HandlePvpCreateTableResponse;
        LobbyManager.Instance.OnPvpError += HandlePvpError;

        // The host here is always the local player (they're the one creating the table), unlike
        // JoinTableViewUI's _hostAvatar which shows the *other* player off LobbyTableData.P1AvatarUrl
        // — so this comes straight off the cached profile instead of any per-table data.
        if (_hostAvatar != null) _hostAvatar.SetAvatar(GameManager.Instance.UserProfile?.Avatar);

        UpdateMinValueText();
        UpdateRateInfoText();
    }

    private void OnDisable()
    {
        if (BagManager.HasInstance)
        {
            BagManager.Instance.OnBagWithdraw -= HandleBagWithdraw;
            if (_myWalletView != null) BagManager.Instance.OnBagDeposit -= HandleWalletBagDeposit;
        }

        if (_transferProgressUI != null) _transferProgressUI.OnCardQueueStateChanged -= HandleQueueStateChanged;

        if (_backButton != null) _backButton.onClick.RemoveListener(HandleBackClicked);
        if (_infoButton != null) _infoButton.onClick.RemoveListener(HandleInfoClicked);
        if (_infoView != null) _infoView.onClick.RemoveListener(HandleInfoViewClicked);
        if (_createTableButton != null) _createTableButton.onClick.RemoveListener(HandleCreateTableClicked);
        if (_keepToggle != null) _keepToggle.onValueChanged.RemoveListener(HandleKeepToggleChanged);
        if (_minScrollbar != null) _minScrollbar.onValueChanged.RemoveListener(HandleMinScrollbarChanged);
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

        LobbyManager.Instance.OnCreateTableResponse -= HandlePvpCreateTableResponse;
        LobbyManager.Instance.OnPvpError -= HandlePvpError;

        // A request still waiting when the popup closes is abandoned: its late "prepared" is
        // ignored (see HandlePvpCreateTableResponse) instead of popping a wallet prompt for a
        // popup that's gone.
        _attempt.End();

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
        if (_tabView != null && _tabView.CurrentIndex == MyWalletTabIndex) PromptActiveOperationOnce();
    }

    /// <summary>TabView.OnTabChanged — prompts the moment _myWalletView first becomes the active
    /// tab, but only once this open's own bag:state response has actually come back (see
    /// _activeOperationRefreshed); a tab switch before that arrives is a no-op here, left for
    /// HandleActiveOperationRefreshed's own check to catch instead.</summary>
    private void HandleTabChanged(int index)
    {
        if (index == MyWalletTabIndex && _activeOperationRefreshed) PromptActiveOperationOnce();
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
            payload, "CreateTableViewUI", transferProgressUI: null,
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

    public void Show() => gameObject.SetActive(true);

    public void Hide() => gameObject.SetActive(false);

    /// <summary>Resets GroupOnTable's slots plus both source tabs' own checkbox state — called on every OnEnable (so a selection left over from the last time the popup was open doesn't carry into the next one) and after a pvp:create-table error (so the user starts a retry from a clean slate rather than whatever was left selected).</summary>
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

    /// <summary>Resets GroupOnTable's fixed slots to empty. Releases each occupied slot's image first (see CardTileBase.ReleaseImage) so its ImageCache reference doesn't leak — deactivating the GameObject alone doesn't release it.</summary>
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

        RefreshTableAmounts();
    }

    /// <summary>Recomputes _tableAmountText/_stakedAmountText from _selectedCardData's current fill — mirrors JoinTableViewUI.RefreshJoinAmounts, called after every change to it (HandleCardToggled, ClearSelectedCardData). Sums InsuredValue the same permissive way as LobbyTableData.SumInsuredValue (unparseable/missing values count as 0).</summary>
    private void RefreshTableAmounts()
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

        SetOptionalText(_tableAmountText, LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "ON_TABLE_COUNT", $"On table ({count}/{MaxSelectedCards})", count, MaxSelectedCards));
        SetOptionalText(_stakedAmountText, LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "AMOUNT_STAKED", $"${NumberFormat.Shorten((decimal)total)} Staked", $"${NumberFormat.Shorten((decimal)total)}"));
        bool hasSelection = count > 0;
        if (_createTableButton != null) _createTableButton.gameObject.SetActive(hasSelection);
        if (_createTableButtonDisabled != null) _createTableButtonDisabled.SetActive(!hasSelection);

        _selectedTotal = total;
        _hasSelection = hasSelection;
        UpdateRateInfoText();
    }

    private static void SetOptionalText(TextMeshProUGUI label, string text)
    {
        if (label == null) return;

        bool has = !string.IsNullOrEmpty(text);
        label.gameObject.SetActive(has);
        if (has) label.text = text;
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

    /// <summary>Whether GroupOnTable has room for one more card — passed to TableCardViewUI.CanSelectMore on both _myBagView/_myWalletView so a tap that would exceed MaxSelectedCards never checks the tile in the first place, instead of silently accepting the tap and dropping it here. GroupOnTable has no per-card $ cap (unlike JoinTableViewUI's req max), so the candidate parameter TableCardViewUI.CanSelectMore now passes is unused here — only slot count matters.</summary>
    private bool HasFreeSlot(CardTileData _) => FindSlotIndex(null) >= 0;

    /// <summary>Combines both _myBagView's and _myWalletView's selections into GroupOnTable's fixed slots: a check fills the first empty (and wired) slot, an uncheck clears only the slot that card was occupying — other slots keep their position, so unchecking one card never shifts the rest (unlike a plain List.Remove compaction). TableCardViewUI.CanSelectMore (see HasFreeSlot) is what actually stops the 9th+ card from getting checked; the index<0 guard below is just defense in depth. On uncheck, releases the slot's image (see CardTileBase.ReleaseImage) before deactivating it so its ImageCache reference doesn't leak.</summary>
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

        RefreshTableAmounts();
    }

    /// <summary>_myWalletView's own OnCardToggled — same slot-filling as HandleCardToggled, plus telling _myBagView to adopt a freshly-confirmed deposit (see TableCardViewUI.AdoptCommittedCard's own doc comment for why _myBagView needs to know) so that same card's tile there renders checked instead of available-and-unchecked once it shows up in BagCardData too.</summary>
    private void HandleWalletCardToggled(CardTileData data, bool isSelected)
    {
        HandleCardToggled(data, isSelected);
        if (isSelected) _myBagView?.AdoptCommittedCard(data);
    }

    /// <summary>GroupOnTable slot tap — read-only review of the current selection, same "tap a read-only slot to inspect it" convention as QuickTableGroup1UI.HandleSelectedSlotClicked/QuickTableGroup2UI.HandleHouseSelectedSlotClicked. To actually remove a card from the table, uncheck it from whichever of _myBagView/_myWalletView tab it's showing checked on instead — this deliberately doesn't call DeselectCard itself anymore.</summary>
    private void HandleSelectedSlotClicked(CardTileData data)
    {
        if (data == null) return;
        OnCardClicked?.Invoke(data);
    }

    /// <summary>Bag's NoCard panel Add Card button — jumps to the Wallet tab so the user can pick cards from there.</summary>
    private void HandleBagAddCardClicked() => _tabView?.SelectTab(MyWalletTabIndex);

    /// <summary>_myWalletView.OnDepositSucceeded — a Wallet-tab deposit just signed/sent successfully, so jump back to the Bag tab (index 0, despite its "MyTablesTab" name — see class doc comment) where the deposited cards will actually show up once bag:state confirms them.</summary>
    private void HandleWalletDepositSucceeded() => _tabView?.SelectTab(MyBagTabIndex);

    private void HandleBackClicked() => OnBackClicked?.Invoke();

    private void HandleInfoClicked() => _infoView?.gameObject.SetActive(true);

    private void HandleInfoViewClicked() => _infoView?.gameObject.SetActive(false);

    /// <summary>Sends pvp:create-table action="prepare" with GroupOnTable's currently selected card mints. minValuePct comes from _minScrollbar (see ComputeMinValuePct); maxValuePct is the fixed MinValuePctRangeMax (see class doc comment for why).</summary>
    private void HandleCreateTableClicked()
    {
        if (_attempt.IsBusy)
        {
            GameLog.Log($"[CreateTableViewUI] Create tapped while an attempt is still {_attempt.Current} — ignored.");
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
                "[CreateTableViewUI] Create Table clicked with no cards selected — not sending pvp:create-table.");
            return;
        }

        if (!NetworkManager.HasInstance)
        {
            GameLog.LogWarning("[CreateTableViewUI] No NetworkManager — cannot send pvp:create-table.");
            return;
        }

        string clientRequestId = Guid.NewGuid().ToString();
        bool keepUntilHostLoses = _keepToggle == null || _keepToggle.isOn;
        int minValuePct = ComputeMinValuePct();

        _pendingHostCardMints = cardMints.ConvertAll(mint => new PublicKey(mint));

        GameLog.Log(
            $"[CreateTableViewUI] {SocketEvents.PvpCreateTable} -> prepare, clientRequestId={clientRequestId}, " +
            $"cardMints=[{string.Join(",", cardMints)}], keepUntilHostLoses={keepUntilHostLoses}, " +
            $"minValuePct={minValuePct}, maxValuePct={MinValuePctRangeMax}");
        UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "LOADING_CREATING_TABLE", "Creating table..."),
            maxShowSeconds: PopupLoading.ExtendedMaxShowSeconds);
        // Only arm the guard if the prepare can actually leave: offline, Emit drops it (and raises
        // the usual network-lost feedback), no answer will ever come, and an armed Requesting
        // would refuse every tap for up to a full timeout window after the connection returns.
        if (NetworkManager.Instance.IsConnected) _attempt.Begin();
        RoomTableSocketClient.EmitPvpCreateTablePrepare(clientRequestId, cardMints, keepUntilHostLoses, minValuePct);
    }

    /// <summary>LobbyManager.OnPvpError — some prepare rejections come back on this shared
    /// channel instead of as a pvp:create-table "error" (LobbySceneUI surfaces the message and
    /// hides loading). Only ends a still-waiting request, so the player can tap Create again right
    /// away instead of being refused until the request's timeout; any other pvp:error isn't this
    /// attempt's.</summary>
    private void HandlePvpError(PvpErrorPayload error)
    {
        if (_attempt.Current == SubmitAttempt.Phase.Requesting) _attempt.End();
    }

    /// <summary>
    /// pvp:create-table's response to the prepare action fired from HandleCreateTableClicked.
    /// "prepared" hands off to ProcessPreparedCreateTableAsync to build/sign/send create_table
    /// (loading stays shown until that resolves); "error" clears every selection so the user
    /// retries from a clean slate; anything else (e.g. "confirmed", not expected straight off a
    /// prepare) just closes the popup.
    /// </summary>
    private void HandlePvpCreateTableResponse(PvpCreateTableResponse response)
    {
        GameLog.Log($"[CreateTableViewUI] {SocketEvents.PvpCreateTable} <- {JsonConvert.SerializeObject(response)}");

        switch (response?.Type)
        {
            case "prepared":
                // A package nobody is waiting for (the request timed out, or the popup closed)
                // must not be signed — the player may already have sent a newer prepare.
                if (!_attempt.IsAwaiting(SubmitAttempt.Phase.Requesting))
                {
                    GameLog.LogWarning($"[CreateTableViewUI] {SocketEvents.PvpCreateTable} prepared arrived with no attempt waiting (preparationId={response.PreparationId}) — ignored.");
                    return;
                }
                _attempt.Enter(SubmitAttempt.Phase.Signing);
                ProcessPreparedCreateTableAsync(response, _pendingHostCardMints, _attempt.Id).Forget();
                break;
            case "error":
                _attempt.End();
                UIManager.Instance.HideLoading();
                GameLog.LogWarning(
                    $"[CreateTableViewUI] {SocketEvents.PvpCreateTable} error: {response.Code} {response.Message}");
                ClearAllSelections();
                // Nothing else listens for this response (LobbySceneUI only handles pvp:error), so
                // without it the overlay vanishes and the picked cards clear with no word why.
                ShowCreateTableFailedPopup(ServerErrorMessages.For(response.Code));
                break;
            default:
                _attempt.End();
                UIManager.Instance.HideLoading();
                Hide();
                break;
        }
    }

    /// <summary>
    /// Runs pvp:create-table's "prepared" response through ContractManager.SubmitCreateTableAsync
    /// and reacts to the outcome — mirrors ProcessPreparedDepositAsync in ProcessPocketViewUI.
    /// hostCardMints is exactly what HandleCreateTableClicked sent in the request, captured at
    /// send time, since the response doesn't echo mints back (minBps/maxBps/keepAfterWin ARE
    /// echoed back on the response and ContractManager reads them from there). Unlike bag:deposit
    /// there's no cancel action for the "prepared" stage (see PvpCreateTableResponse's doc comment
    /// on resume) — a failure surfaces the error and clears every selection (same as the "error"
    /// branch in HandlePvpCreateTableResponse) so a retry starts from a clean slate rather than
    /// resending the same now-stale prepared card mints.
    /// </summary>
    /// <summary>Shows the "Unable to Create Table" popup from LanguageManager's Message_Strings table (CREATE_TABLE_FAILED* keys) — falls back to a plain hardcoded copy if the key isn't available, same pattern as LoginSceneUI.HandleLoginError/JoinTableViewUI.ShowJoinTableFailedPopup.</summary>
    /// <param name="message">A more specific localized line for the popup body (e.g.
    /// ServerErrorMessages.For of a rejected response's code) — the generic CREATE_TABLE_FAILED copy when null.</param>
    private static void ShowCreateTableFailedPopup(string message = null)
    {
        UIManager.Instance.ShowPopupConfirm(
            message ?? LanguageManager.Localized(LanguageManager.StringTableId.Message, "CREATE_TABLE_FAILED", "Create table failed unexpectedly."),
            confirmText: LanguageManager.Localized(LanguageManager.StringTableId.Common, "TRY_AGAIN", "Try Again"),
            title: LanguageManager.Localized(LanguageManager.StringTableId.Message, "CREATE_TABLE_FAILED_TITLE", "Create Table Error"));
    }

    private async UniTaskVoid ProcessPreparedCreateTableAsync(
        PvpCreateTableResponse response, List<PublicKey> hostCardMints, int attemptId)
    {
        ChainSubmitResult result;
        try
        {
            result = await ContractManager.Instance.SubmitCreateTableAsync(
                response, Web3.Account.PublicKey, hostCardMints);
        }
        catch (Exception e)
        {
            UIManager.Instance.HideLoading();
            GameLog.LogError($"[CreateTableViewUI] Create table submission threw unexpectedly: {e}");
            ShowCreateTableFailedPopup();
            ClearAllSelections();
            return;
        }
        finally
        {
            // Every outcome below is terminal for this attempt: a failure clears the selection
            // for a fresh retry, and success closes the popup. By id, so a submit that finishes
            // after the popup was reopened and tapped again can't end that newer attempt.
            _attempt.End(attemptId);
        }

        UIManager.Instance.HideLoading();

        if (!result.Success)
        {
            var message = result.FailureStage switch
            {
                TransferFailureStage.Build => LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "CREATE_TABLE_TX_BUILD_FAILED", "Create table failed while preparing the transaction."),
                TransferFailureStage.Send => LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "CREATE_TABLE_TX_SEND_FAILED", "Create table failed while sending the transaction."),
                // Rejected (incl. the player declining in the wallet): the reason is the wallet's or
                // RPC's own English text — logged below, not inserted into the toast.
                _ => LanguageManager.Localized(LanguageManager.StringTableId.Message, "CREATE_TABLE_FAILED",
                    "We couldn't create this table. Please try again."),
            };
            GameLog.LogWarning($"[CreateTableViewUI] {message} (stage={result.FailureStage}, reason={result.ErrorMessage})");
            UIManager.Instance.ShowToast(message, ToastMessage.ToastType.Error);
            ClearAllSelections();
            return;
        }

        GameLog.Log($"[CreateTableViewUI] create_table tx submitted: {result.Signature}");
        OnTableCreated?.Invoke();
        Hide();
    }

    private void HandleKeepToggleChanged(bool isOn) =>
        GameLog.Log($"[CreateTableViewUI] Keep toggle changed to {isOn} — no confirmed effect yet.");

    /// <summary>_minScrollbar's value (0..1) maps linearly onto [MinValuePctRangeMin, MinValuePctRangeMax] — the minValuePct sent with pvp:create-table. Falls back to MinValuePctRangeMin if _minScrollbar isn't wired.</summary>
    private int ComputeMinValuePct() =>
        _minScrollbar != null
            ? Mathf.RoundToInt(Mathf.Lerp(MinValuePctRangeMin, MinValuePctRangeMax, _minScrollbar.value))
            : (int)MinValuePctRangeMin;

    /// <summary>Mirrors ComputeMinValuePct into _minValueText — called on OnEnable and every _minScrollbar change so the label always reflects the value that would actually be sent.</summary>
    private void UpdateMinValueText()
    {
        if (_minValueText != null) _minValueText.text = ComputeMinValuePct().ToString();
    }

    /// <summary>Mirrors the $ stake range a joiner would need to hit against GroupOnTable's
    /// current total (_selectedTotal, cached by RefreshTableAmounts) — rate is the current
    /// scrollbar-driven ComputeMinValuePct() as a fraction (the same number _minValueText shows),
    /// min = total * rate, max = total / rate, so a rate of 1 (scrollbar at max) collapses both to
    /// the same value. Rounded to an int the same way JoinTableViewUI.ComputeReqMinAmount/
    /// ComputeReqMaxAmount are (min ceiled, max floored) so this preview never overstates the
    /// band a joiner would actually need to hit. Disabled outright while no card is selected
    /// (_hasSelection false) rather than showing a $0 - $0 range. Called both when the
    /// total/selection changes (RefreshTableAmounts) and when the rate itself changes
    /// (HandleMinScrollbarChanged, OnEnable).</summary>
    private void UpdateRateInfoText()
    {
        if (_rateInfoText == null) return;

        _rateInfoText.gameObject.SetActive(_hasSelection);
        if (!_hasSelection) return;

        float rate = ComputeMinValuePct() / 100f;
        int min = (int)Math.Ceiling(_selectedTotal * rate);
        int max = rate > 0f ? (int)Math.Floor(_selectedTotal / rate) : 0;

        string minText = NumberFormat.Shorten(min);
        string maxText = NumberFormat.Shorten(max);
        _rateInfoText.text = LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "JOIN_VALUE_RANGE_HINT",
            $"Joining table will require value between ${minText} - ${maxText}", minText, maxText);
    }

    private void HandleMinScrollbarChanged(float value)
    {
        UpdateMinValueText();
        UpdateRateInfoText();
        GameLog.Log($"[CreateTableViewUI] Min scrollbar changed to {value} -> minValuePct {ComputeMinValuePct()}.");
    }
}