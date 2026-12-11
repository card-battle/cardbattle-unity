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
/// Group2 of QuickTableViewUI's PvE wizard (see that class's own doc comment for the two-step
/// summary) — a 1:1 duplicate of JoinTableView.prefab's own hierarchy (GroupOnTable >
/// GroupHost/GroupJoin, GroupMain, BottomBar), so this step both reviews Group1's House picks
/// (GroupHost — _houseSelectedSlots/_houseTableAmountText/_houseStakedAmountText, a read-only
/// summary fed by QuickTableGroup1UI.OnHouseCardToggled through the coordinator) and lets this
/// player pick their own cards (GroupJoin — TabsRow + _myBagView/_myWalletView, same
/// HandleCardToggled/HandleWalletCardToggled/HandleSelectedSlotClicked mechanic and BagManager
/// deposit/withdraw wiring as JoinTableViewUI), then submits via Play.
///
/// _userWinProbText/_houseWinProbText are each side's share of the combined stake — same pure
/// client-side percentage split as JoinTableViewUI's own _hostRateText/_myRateText (RefreshRates),
/// no pve:quote round-trip: RefreshWinRates recomputes off both sides' current SumInsuredValue
/// totals every time either changes (RefreshMyAmounts/RefreshHouseAmounts).
///
/// Submit sends pve:create (action="prepare"); on "prepared", ProcessPreparedCreateAsync mirrors
/// JoinTableViewUI.ProcessPreparedJoinTableAsync but builds/signs/sends quick_play via
/// ContractManager.SubmitQuickPlayAsync instead of SubmitJoinGameAsync — no host account (the
/// House side is CollectorPda.HouseMarker, baked into the instruction builder). pve:create's
/// documented error example has no "type" field at all (see PveCreateResponse's own doc comment) —
/// HandlePveCreateResponse checks Code != null as the error case, same ambiguity
/// JoinTableViewUI's PvP sibling doesn't have to deal with (pvp:join-table always tags its errors).
///
/// Scope boundary: pve:game's {type:"joined"} only updates the loading message (this player's
/// quick_play attestation landed on-chain, but the round hasn't started yet) — OnPveMatchJoined
/// (the coordinator passes it straight through) doesn't fire until {type:"eos_committed"},
/// mirroring JoinTableViewUI.HandleTableUpdate's own "joined"-then-"eos_committed" sequencing for
/// PvP's pvp:table-update (see HandlePveGameEvent). It does emit pve:game's owner-only subscribe
/// itself, on "joined" — see that case for why it can't wait for GameScene/PveMatchManager to ask.
///
/// Activate()/Deactivate() — not Unity's own OnEnable/OnDisable — are what actually wire/unwire
/// this class's subscriptions, called explicitly by QuickTableViewUI's own OnEnable/OnDisable.
/// See QuickTableGroup1UI's own class doc comment for why: this GameObject gets disabled every
/// time the wizard steps back to Group1, which must not tear down BagManager/VaultManager
/// subscriptions that need to survive the whole popup's lifetime, not just this step's.
/// </summary>
public class QuickTableGroup2UI : MonoBehaviour
{
    [SerializeField] private TabView _tabView;
    [SerializeField] private TableCardViewUI _myBagView;
    [SerializeField] private TableCardViewUI _myWalletView;

    // Popup-scoped overlay for _myWalletView's own Add to Desk deposit flow — see
    // TableCardViewUI.HandleBagDeposit's doc comment for why this isn't _myWalletView's own field.
    // Null-safe if left unassigned.
    [SerializeField] private TransferProgressContentUI _transferProgressUI;

    // interactable gated in RefreshMyAmounts on at least one filled _selectedCardSlots AND at
    // least one filled _houseSelectedSlots — QuickTableGroup1UI's own NextButton already requires
    // a filled House slot before this screen is reachable, but RefreshHouseAmounts (fed by
    // OnHouseCardToggled) can still bring that count back to zero without leaving this screen, so
    // Play stays gated on both counts rather than trusting Group1's gate alone.
    [SerializeField] private Button _playButton;

    // Steps back to Group1 without touching the House selection (HandleBackClicked) — unlike
    // Group1's own Back, which exits the whole popup.
    [SerializeField] private Button _backButton;

    [SerializeField] private TextMeshProUGUI _houseTableAmountText;
    [SerializeField] private TextMeshProUGUI _houseStakedAmountText;
    [SerializeField] private AvatarRect _houseAvatarRect;

    [SerializeField] private TextMeshProUGUI _myTableAmountText;
    [SerializeField] private TextMeshProUGUI _myStakedAmountText;

    [SerializeField] private TextMeshProUGUI _userWinProbText;
    [SerializeField] private TextMeshProUGUI _houseWinProbText;

    private const int MaxSelectedCards = 8;

    // House vault's confirmed locks, combined here from QuickTableGroup1UI's own
    // OnHouseCardToggled (relayed by the coordinator) — mirrors _selectedCardSlots below
    // exactly, just fed by QuickTableGroup1UI.OnHouseCardToggled instead of TableCardViewUI's
    // Bag/Wallet split.
    [SerializeField] private CardTileBase[] _houseSelectedSlots = new CardTileBase[MaxSelectedCards];
    private readonly CardTileData[] _houseSelectedCardData = new CardTileData[MaxSelectedCards];

    // This player's own contribution slots — identical role to JoinTableViewUI's own field.
    [SerializeField] private CardTileBase[] _selectedCardSlots = new CardTileBase[MaxSelectedCards];
    [SerializeField] private float _scaleReduce = 0.36f;
    private readonly CardTileData[] _selectedCardData = new CardTileData[MaxSelectedCards];

    // Exactly what HandlePlayClicked last sent in PveCreateRequest. Fallback only: "prepared"
    // echoes the saved mint lists back, and those are what the oracle signature covers.
    private List<PublicKey> _pendingUserCardMints;
    private List<PublicKey> _pendingHouseCardMints;

    // True once this open's own bag:state response has come back — see
    // JoinTableViewUI._activeOperationRefreshed's own doc comment for the full reasoning
    // (identical here, just for this popup's own _myWalletView instance).
    private bool _activeOperationRefreshed;

    // Latched from the Play tap until the create attempt reaches a terminal outcome (read through
    // IsSubmitStillPending, which also expires a request or a post-send confirmation that never
    // got an answer — see SubmitAttempt for which phases expire and why signing never does) — while set,
    // HandleHouseCardToggled ignores the coordinator's relay, so a pve:vault push landing
    // mid-submit can't empty the House review out from under an in-flight quick_play.
    // QuickTableGroup1UI.ReconcileHouseSelection diffs the *whole* vault on every OnVaultUpdated
    // and fans a release out as one HandleHouseCardToggled(false) per mint, so a single
    // server-side release-all (soft-lock TTL lapsing, the last socket disconnecting during the
    // wallet's own signing hand-off, an explicit cancel) would otherwise clear all 8 slots in one
    // frame — disabling Play and zeroing the win rates — with no error shown to explain it.
    // Deliberately display-only: the mints actually being submitted were already snapshotted into
    // _pendingUserCardMints/_pendingHouseCardMints at tap time, and whether those locks really
    // still hold is pve:create's own call to make — a rejection comes back through
    // HandlePveCreateResponse's error branch, which clears both sides *with* a toast.
    //   Requesting: prepare emitted, no pve:create/pve:error back yet — can end silently (the
    //     gateway's rate-limit/lock guards reject with neither), so it expires by clock.
    //   Signing: ends through ProcessPreparedCreateAsync's own outcomes; never expires.
    //   Confirming: tx sent, waiting on pve:game "joined"/"eos_committed" — expires too (see
    //     ConfirmTimeoutAsync). It used to have no end at all: a push lost to a socket drop right
    //     after the send left Play refusing every tap for the rest of the visit.
    private readonly SubmitAttempt _attempt = new(PopupLoading.ExtendedMaxShowSeconds);

    // Bumped per confirm window so a timeout armed for an earlier one (superseded by "joined"
    // restarting the window, or a newer attempt) can't end a later one.
    private int _confirmWaitId;

    /// <summary>Group1's current House picks — the source of truth HandleHouseCardToggled's relay
    /// normally mirrors one toggle at a time. Set by the coordinator (same wiring shape as
    /// QuickTableGroup1UI.CanSelectMore).</summary>
    public Func<IReadOnlyList<CardTileData>> HouseSelectionSource { get; set; }

    // Set when a House toggle arrived while an attempt pinned this display (see
    // HandleHouseCardToggled). Group1 records each lock/release as delivered either way and never
    // re-sends it, so those toggles are gone — once the attempt is over the display is rebuilt
    // from HouseSelectionSource instead (ResyncHouseIfPending).
    private bool _houseResyncPending;

    /// <summary>Fired once pve:game's {type:"eos_committed"} push lands (not the earlier {type:"joined"}, which only means this player's quick_play attestation landed on-chain — see HandlePveGameEvent) — carries the internal gameId plus the client-clock-anchored deadline (see HandlePveGameEvent's own eos_committed case), mirroring JoinTableViewUI.HandleTableUpdate's pvp:table-update "eos_committed" case exactly. The coordinator (QuickTableViewUI) passes this straight through as its own event of the same name.</summary>
    public event Action<string, DateTime?> OnPveMatchJoined;

    /// <summary>BackButton — steps back to Group1 to let the player review/adjust their House picks, deliberately leaving those locks in place (unlike Group1's own Back, which exits the whole popup). This player's own GroupJoin picks are cleared first (see HandleBackClicked) — the House side survives the step back, this player's own side doesn't.</summary>
    public event Action OnBackClicked;

    /// <summary>Fired when a filled _houseSelectedSlots is tapped (see HandleHouseSelectedSlotClicked) — the coordinator relays this up so QuickPlayUI can open CardDetailUI off it, same "read-only slot opens detail" convention as JoinTableViewUI.OnCardClicked/LobbySceneUI.HandleCardClicked.</summary>
    public event Action<CardTileData> OnCardClicked;

    // TabsRow's Inspector-wired Tab list order — same convention as JoinTableViewUI (index 0 =
    // TableBagView, index 1 = WalletBagView, regardless of what the tab buttons are labeled).
    private const int BagTabIndex = 0;
    private const int WalletTabIndex = 1;

    /// <summary>Same one-time-per-lifetime avatar setup as QuickTableGroup1UI's own Awake — _houseAvatarRect always shows the dedicated House sprite (this side is never a real player), so it only needs setting once, not on every Activate.</summary>
    private void Awake()
    {
        if (_houseAvatarRect != null) _houseAvatarRect.SetAvatarHouse();
    }

    /// <summary>Called by QuickTableViewUI.OnEnable — see class doc comment for why this isn't Unity's own OnEnable. Also kicks off the SOL-balance-then-wallet-assets refetch (formerly owned by QuickTableViewUI itself) since it's really this screen's own concern — GroupJoin's _myWalletView is the only thing here that needs fresh wallet data, Group1's House vault picking doesn't touch the wallet at all. onWalletRefetchFailed mirrors RefetchSolBalanceThenWalletAssetsAsync's own onClose param — QuickTableViewUI passes its own Hide, since this class has no reference to the whole popup's Hide() itself.</summary>
    public void Activate(Action onWalletRefetchFailed = null)
    {
        if (GameManager.HasInstance)
            GameManager.Instance.RefetchSolBalanceThenWalletAssetsAsync(onWalletRefetchFailed).Forget();

        _activeOperationRefreshed = false;
        EndSubmit();
        BagManager.Instance.OnActiveOperationRefreshed += HandleActiveOperationRefreshed;
        if (_tabView != null) _tabView.OnTabChanged += HandleTabChanged;

        BagManager.Instance.OnBagWithdraw += HandleBagWithdraw;
        if (_myWalletView != null) BagManager.Instance.OnBagDeposit += HandleWalletBagDeposit;

        BagManager.Instance.ResubscribeBagState();

        if (_playButton != null) _playButton.onClick.AddListener(HandlePlayClicked);
        if (_backButton != null) _backButton.onClick.AddListener(HandleBackClicked);
        if (_myBagView != null)
        {
            _myBagView.OnCardToggled += HandleCardToggled;
            _myBagView.OnAddCardClicked += HandleBagAddCardClicked;
            _myBagView.CanSelectMore = _ => HasFreeSlot();
        }

        if (_myWalletView != null)
        {
            _myWalletView.OnCardToggled += HandleWalletCardToggled;
            _myWalletView.CanSelectMore = _ => HasFreeSlot();
            _myWalletView.OnDepositSucceeded += HandleWalletDepositSucceeded;
        }

        VaultManager.Instance.OnCreateResponse += HandlePveCreateResponse;
        VaultManager.Instance.OnGameEvent += HandlePveGameEvent;
        VaultManager.Instance.OnError += HandlePveErrorWhileSubmitting;

        if (_selectedCardSlots != null)
        {
            foreach (var slot in _selectedCardSlots)
            {
                if (slot != null) slot.OnClicked += HandleSelectedSlotClicked;
            }
        }

        if (_houseSelectedSlots != null)
        {
            foreach (var slot in _houseSelectedSlots)
            {
                if (slot != null) slot.OnClicked += HandleHouseSelectedSlotClicked;
            }
        }

        if (_tabView != null) _tabView.SelectTab(BagTabIndex);
    }

    /// <summary>Called by QuickTableViewUI.OnDisable — see class doc comment for why this isn't Unity's own OnDisable.</summary>
    public void Deactivate()
    {
        EndSubmit();

        if (BagManager.HasInstance)
        {
            BagManager.Instance.OnBagWithdraw -= HandleBagWithdraw;
            if (_myWalletView != null) BagManager.Instance.OnBagDeposit -= HandleWalletBagDeposit;
        }

        if (_playButton != null) _playButton.onClick.RemoveListener(HandlePlayClicked);
        if (_backButton != null) _backButton.onClick.RemoveListener(HandleBackClicked);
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

        VaultManager.Instance.OnCreateResponse -= HandlePveCreateResponse;
        VaultManager.Instance.OnGameEvent -= HandlePveGameEvent;
        VaultManager.Instance.OnError -= HandlePveErrorWhileSubmitting;

        if (_selectedCardSlots != null)
        {
            foreach (var slot in _selectedCardSlots)
            {
                if (slot != null) slot.OnClicked -= HandleSelectedSlotClicked;
            }
        }

        if (_houseSelectedSlots != null)
        {
            foreach (var slot in _houseSelectedSlots)
            {
                if (slot != null) slot.OnClicked -= HandleHouseSelectedSlotClicked;
            }
        }

        if (_tabView != null) _tabView.OnTabChanged -= HandleTabChanged;

        if (BagManager.HasInstance) BagManager.Instance.OnActiveOperationRefreshed -= HandleActiveOperationRefreshed;
    }

    /// <summary>Resets this player's own GroupJoin slots/source-view selection state, and — unless clearHouseSelection is false — the House review side too. QuickTableViewUI calls this on every OnEnable (Group1.ResetSelections(false) is what actually cancels the House side's locks, this only clears the local display) — the popup opening is now its only caller with clearHouseSelection left at true. A failed create attempt deliberately doesn't reset anything: those picks are still held server-side (a preparation pins them, and pve:card-lock's own TTL holds them otherwise), so wiping them would cost the player a re-pick of both sides for a retry the backend is still holding the slot for; the display instead stays put and follows whatever pve:vault actually reports next. HandleBackClicked passes false: House locks survive a mere step-back-to-Group1 (see its own doc comment), so wiping this class's own _houseSelectedCardData here would desync it from VaultManager's still-live locks until the next lock/release toggle happened to re-fire HandleHouseCardToggled.</summary>
    public void ResetSelections(bool clearHouseSelection = true)
    {
        ClearSelectedCardData(_selectedCardSlots, _selectedCardData);
        if (clearHouseSelection) ClearSelectedCardData(_houseSelectedSlots, _houseSelectedCardData);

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

        RefreshMyAmounts();
        RefreshHouseAmounts();
    }

    /// <summary>Available-and-not-already-full House slot check — QuickTableViewUI wires this straight onto QuickTableGroup1UI.CanSelectMore, since the 8-slot cap is tracked against this class's own confirmed-picks array.</summary>
    public bool HasFreeHouseSlot()
    {
        // Group1 asks this before every new lock — a display still stale from a pinned attempt
        // would otherwise refuse picks ("Selection limit reached") with nothing actually selected.
        ResyncHouseIfPending();
        return FindSlotIndex(_houseSelectedSlots, _houseSelectedCardData, null) >= 0;
    }

    /// <summary>QuickTableGroup1UI.OnHouseCardToggled (relayed by the coordinator) — fires only once a lock/release is actually confirmed (see QuickTableGroup1UI's own doc comment), so this just mirrors HandleCardToggled's slot-filling against the House side's own array. Not applied while IsSubmitStillPending() (see _attempt's own comment): between the Play tap and the create attempt's terminal outcome, this display must stay pinned to what's actually being signed, whatever pve:vault broadcasts in the meantime — a toggle arriving then marks the display for a rebuild from Group1's picks once the attempt is over (see ResyncHouseIfPending).</summary>
    public void HandleHouseCardToggled(CardTileData data, bool isSelected)
    {
        if (data == null) return;

        if (IsSubmitStillPending())
        {
            _houseResyncPending = true;
            return;
        }

        // Group1 applies a toggle to its own picks before relaying it, so a rebuild from its
        // current selection already includes this one.
        if (ResyncHouseIfPending()) return;

        ApplyHouseToggle(data, isSelected);
    }

    /// <summary>Rebuilds the House review from HouseSelectionSource if toggles were dropped while an
    /// attempt pinned it, and nothing pins it any more. True if it rebuilt.</summary>
    private bool ResyncHouseIfPending()
    {
        if (!_houseResyncPending || IsSubmitStillPending() || HouseSelectionSource == null) return false;
        _houseResyncPending = false;

        ClearSelectedCardData(_houseSelectedSlots, _houseSelectedCardData);
        var selection = HouseSelectionSource();
        if (selection != null)
        {
            foreach (var card in selection)
            {
                if (card != null) ApplyHouseToggle(card, true);
            }
        }

        RefreshHouseAmounts();
        return true;
    }

    private void ApplyHouseToggle(CardTileData data, bool isSelected)
    {
        int index = FindSlotIndex(_houseSelectedSlots, _houseSelectedCardData, isSelected ? null : data);
        if (index < 0) return;

        _houseSelectedCardData[index] = isSelected ? data : null;

        var slot = _houseSelectedSlots[index];
        if (!isSelected) slot.ReleaseImage();
        slot.gameObject.SetActive(isSelected);
        if (isSelected)
        {
            slot.SetData(data, _scaleReduce);
            slot.ShowBorderExtra(true);
        }

        RefreshHouseAmounts();
    }

    /// <summary>See JoinTableViewUI.HandleActiveOperationRefreshed's own doc comment — identical reasoning, just for this popup's own _myWalletView.</summary>
    private void HandleActiveOperationRefreshed()
    {
        if (BagManager.HasInstance) BagManager.Instance.OnActiveOperationRefreshed -= HandleActiveOperationRefreshed;
        _activeOperationRefreshed = true;
        if (_tabView != null && _tabView.CurrentIndex == WalletTabIndex) PromptActiveOperationOnce();
    }

    private void HandleTabChanged(int index)
    {
        if (index == WalletTabIndex && _activeOperationRefreshed) PromptActiveOperationOnce();
    }

    private void PromptActiveOperationOnce()
    {
        if (_tabView != null) _tabView.OnTabChanged -= HandleTabChanged;
        TransferSubmitFlow.TryPromptActiveOperation();
    }

    private void HandleBagWithdraw(BagWithdrawResponse payload) =>
        TransferSubmitFlow.HandleBagWithdrawResponse(
            payload, "QuickTableGroup2UI", transferProgressUI: null,
            onFailure: null, onSuccess: null);

    private void HandleWalletBagDeposit(BagDepositResponse payload) =>
        _myWalletView.HandleBagDeposit(payload, _transferProgressUI);

    private static void SetOptionalText(TextMeshProUGUI label, string text)
    {
        if (label == null) return;

        bool has = !string.IsNullOrEmpty(text);
        label.gameObject.SetActive(has);
        if (has) label.text = text;
    }

    /// <summary>Shared by both sides' slot arrays — releases each occupied slot's image (see CardTileBase.ReleaseImage) so its ImageCache reference doesn't leak, same reasoning as JoinTableViewUI.ClearSelectedCardData.</summary>
    private static void ClearSelectedCardData(CardTileBase[] slots, CardTileData[] data)
    {
        if (slots == null) return;

        for (int i = 0; i < slots.Length; i++)
        {
            var slot = slots[i];
            if (slot != null && data[i] != null) slot.ReleaseImage();

            data[i] = null;

            if (slot != null) slot.gameObject.SetActive(false);
        }
    }

    private void RefreshMyAmounts()
    {
        int count = CountFilled(_selectedCardData);

        SetOptionalText(_myTableAmountText,
            LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "ON_TABLE_COUNT",
                $"On table ({count}/{MaxSelectedCards})", count, MaxSelectedCards));
        SetOptionalText(_myStakedAmountText,
            LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "AMOUNT_STAKED",
                $"${NumberFormat.Shorten((decimal)SumInsuredValue(_selectedCardData))} Staked",
                $"${NumberFormat.Shorten((decimal)SumInsuredValue(_selectedCardData))}"));
        RefreshPlayInteractable();
        RefreshWinRates();
    }

    private void RefreshHouseAmounts()
    {
        int count = CountFilled(_houseSelectedCardData);
        SetOptionalText(_houseTableAmountText,
            LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "ON_TABLE_COUNT",
                $"On table ({count}/{MaxSelectedCards})", count, MaxSelectedCards));
        SetOptionalText(_houseStakedAmountText,
            LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "AMOUNT_STAKED",
                $"${NumberFormat.Shorten((decimal)SumInsuredValue(_houseSelectedCardData))} Staked",
                $"${NumberFormat.Shorten((decimal)SumInsuredValue(_houseSelectedCardData))}"));
        RefreshPlayInteractable();
        RefreshWinRates();
    }

    /// <summary>Play requires at least one filled slot on both sides — see _playButton's own field doc comment for why the House side must be re-checked here too, not just gated once by Group1's NextButton. Called from both RefreshMyAmounts and RefreshHouseAmounts, since either side's count can change independently (this player's own picks vs. QuickTableGroup1UI's OnHouseCardToggled relay).</summary>
    private void RefreshPlayInteractable()
    {
        if (_playButton == null) return;
        _playButton.interactable = CountFilled(_selectedCardData) > 0 && CountFilled(_houseSelectedCardData) > 0;
    }

    private void EndSubmit()
    {
        _attempt.End();
        ResyncHouseIfPending();
    }

    // Waiting for a server answer (request, or post-send confirmation) expires with the loading
    // overlay (ExtendedMaxShowSeconds) so a silent rejection or lost push can't strand the popup.
    // The sign phase has no clock: a fresh prepare while the wallet still holds package #1 would
    // supersede it server-side and orphan tx #1.
    private bool IsSubmitStillPending() => _attempt.IsBusy;

    /// <summary>Starts (or restarts, on "joined") the post-send confirmation window.</summary>
    private void BeginConfirmWait()
    {
        _attempt.Enter(SubmitAttempt.Phase.Confirming);
        ConfirmTimeoutAsync(++_confirmWaitId).Forget();
    }

    /// <summary>
    /// The confirmation push never came within the window: unlatch so Play works again, drop the
    /// overlay, and say so rather than leaving a dead button. A late "eos_committed" still hands
    /// off (HandlePveGameEvent isn't gated on the latch). Deliberately no recovery re-subscribe to
    /// pve:game here: with no active match the server answers pve:error GAME_NOT_FOUND, which
    /// QuickTableViewUI.HandlePveError would toast as raw server text over this message. A match
    /// that did land is still resumable from Home's QuickPlay probe (HomeSceneUI).
    /// </summary>
    private async UniTaskVoid ConfirmTimeoutAsync(int waitId)
    {
        bool cancelled = await UniTask.Delay(TimeSpan.FromSeconds(PopupLoading.ExtendedMaxShowSeconds),
            cancellationToken: this.GetCancellationTokenOnDestroy()).SuppressCancellationThrow();
        if (cancelled || waitId != _confirmWaitId || _attempt.Current != SubmitAttempt.Phase.Confirming) return;

        GameLog.LogWarning($"[QuickTableGroup2UI] No {SocketEvents.PveGame} joined/eos_committed within " +
                           $"{PopupLoading.ExtendedMaxShowSeconds}s of the quick_play tx — unlatching.");
        EndSubmit();
        UIManager.Instance.HideLoading();
        UIManager.Instance.ShowToast(LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene,
            "QUICK_PLAY_CONFIRM_TIMEOUT", "Your game is taking longer than expected to confirm. Please check again shortly."),
            ToastMessage.ToastType.Error);
    }

    private static int CountFilled(CardTileData[] data)
    {
        int count = 0;
        foreach (var card in data)
            if (card != null)
                count++;
        return count;
    }

    private static double SumInsuredValue(CardTileData[] data)
    {
        double total = 0;
        foreach (var card in data)
        {
            if (card == null) continue;
            if (double.TryParse(card.CardDetailData?.InsuredValue, NumberStyles.Any, CultureInfo.InvariantCulture,
                    out var value))
                total += value;
        }

        return total;
    }

    /// <summary>_userWinProbText/_houseWinProbText are each side's share of the combined stake (userStake/(userStake+houseStake), houseStake/(userStake+houseStake)) as a percentage — same pure math as JoinTableViewUI.RefreshRates, no pve:quote round-trip. Recomputed every time either side's total changes (RefreshMyAmounts/RefreshHouseAmounts), not on a server response. Both sit at 0% (not hidden — see SetOptionalText) if neither side has staked anything yet, same as JoinTableViewUI's own "empty pot" case.</summary>
    private void RefreshWinRates()
    {
        double userStake = SumInsuredValue(_selectedCardData);
        double houseStake = SumInsuredValue(_houseSelectedCardData);
        double combined = userStake + houseStake;
        double userRate = combined > 0 ? userStake / combined * 100.0 : 0;
        double houseRate = combined > 0 ? houseStake / combined * 100.0 : 0;

        SetOptionalText(_userWinProbText, $"{userRate.ToString("0.##", CultureInfo.InvariantCulture)}%");
        SetOptionalText(_houseWinProbText, $"{houseRate.ToString("0.##", CultureInfo.InvariantCulture)}%");
    }

    private static List<string> CollectMints(CardTileData[] data)
    {
        var mints = new List<string>();
        foreach (var card in data)
            if (card != null && !string.IsNullOrEmpty(card.TokenId))
                mints.Add(card.TokenId);
        return mints;
    }

    private int FindSlotIndex(CardTileBase[] slots, CardTileData[] data, CardTileData match)
    {
        if (slots == null) return -1;

        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i] != null && data[i] == match) return i;
        }

        return -1;
    }

    private bool HasFreeSlot() => FindSlotIndex(_selectedCardSlots, _selectedCardData, null) >= 0;

    /// <summary>Combines both _myBagView's and _myWalletView's selections into GroupJoin's fixed slots — identical to JoinTableViewUI.HandleCardToggled, just without its $ req-max gate (pve:create has no dollar band, only the slot-count cap TableCardViewUI.CanSelectMore already enforces).</summary>
    private void HandleCardToggled(CardTileData data, bool isSelected)
    {
        if (data == null) return;

        int index = FindSlotIndex(_selectedCardSlots, _selectedCardData, isSelected ? null : data);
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

        RefreshMyAmounts();
    }

    private void HandleWalletCardToggled(CardTileData data, bool isSelected)
    {
        HandleCardToggled(data, isSelected);
        if (isSelected) _myBagView?.AdoptCommittedCard(data);
    }

    private void HandleSelectedSlotClicked(CardTileData data)
    {
        if (data == null) return;

        _myBagView?.DeselectCard(data);
        _myWalletView?.DeselectCard(data);
    }

    /// <summary>_houseSelectedSlots is a read-only review of Group1's own picks (see class doc comment) — tapping one just surfaces its CardTileData via OnCardClicked, same "tap a read-only slot to inspect it" convention as JoinTableViewUI's own _hostCardSlots/HandleHostCardClicked. To actually change the House side, step back to Group1 (that's the only place a lock/release is emitted for it) — this deliberately doesn't call EmitPveCardRelease itself.</summary>
    private void HandleHouseSelectedSlotClicked(CardTileData data)
    {
        if (data == null) return;
        OnCardClicked?.Invoke(data);
    }

    private void HandleBagAddCardClicked() => _tabView?.SelectTab(WalletTabIndex);

    private void HandleWalletDepositSucceeded() => _tabView?.SelectTab(BagTabIndex);

    /// <summary>Steps back to Group1 to let the player review/adjust their House picks, deliberately leaving those locks (and this class's own House review display, via ResetSelections(clearHouseSelection: false)) in place — unlike Group1's own Back, which exits the whole popup. This player's own GroupJoin picks (_selectedCardData/_myBagView/_myWalletView) are local-only, no lock to preserve, so those are cleared same as a fresh popup open.</summary>
    private void HandleBackClicked()
    {
        // The wallet still holds a prepared package: stepping back would let the player release
        // House cards (or leave, cancelling every lock) while that tx is out for signing. The
        // loading overlay normally blocks this, but it auto-hides on a slow wallet.
        if (_attempt.Current == SubmitAttempt.Phase.Signing)
        {
            GameLog.Log("[QuickTableGroup2UI] Back tapped while a quick_play tx is out for signing — ignored.");
            return;
        }

        // An attempt whose server wait outlived its window is over; clear it so the House review
        // follows Group1's locks again. A live sign phase is left untouched.
        if (_attempt.Current != SubmitAttempt.Phase.None && !IsSubmitStillPending()) EndSubmit();
        ResetSelections(clearHouseSelection: false);
        OnBackClicked?.Invoke();
    }

    /// <summary>Sends pve:create action="prepare" with both sides' currently selected mints — mirrors JoinTableViewUI.HandleJoinClicked/CreateTableViewUI.HandleCreateTableClicked. Always "prepare": a still-open preparation is superseded server-side, so there is no client-side resume to route through.</summary>
    private void HandlePlayClicked()
    {
        if (IsSubmitStillPending())
        {
            GameLog.Log("[QuickTableGroup2UI] Play tapped while a create attempt is in flight — ignored.");
            return;
        }

        var userMints = CollectMints(_selectedCardData);
        var houseMints = CollectMints(_houseSelectedCardData);

        if (userMints.Count == 0 || houseMints.Count == 0)
        {
            GameLog.LogWarning(
                "[QuickTableGroup2UI] Play clicked without a card on each side — not sending pve:create.");
            return;
        }

        if (!NetworkManager.HasInstance)
        {
            GameLog.LogWarning("[QuickTableGroup2UI] No NetworkManager — cannot send pve:create.");
            return;
        }

        _pendingUserCardMints = userMints.ConvertAll(mint => new PublicKey(mint));
        _pendingHouseCardMints = houseMints.ConvertAll(mint => new PublicKey(mint));
        // Only arm the guard if the prepare can actually leave: offline, Emit drops it (and raises
        // the usual network-lost feedback), no answer will ever come, and an armed Requesting
        // would refuse every tap for up to a full timeout window after the connection returns.
        if (NetworkManager.Instance.IsConnected) _attempt.Begin();

        UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene,
            "LOADING_CREATING_GAME", "Creating game..."),
            maxShowSeconds: PopupLoading.ExtendedMaxShowSeconds);

        GameLog.Log(
            $"[QuickTableGroup2UI] {SocketEvents.PveCreate} -> prepare, userMints=[{string.Join(",", userMints)}], houseMints=[{string.Join(",", houseMints)}]");
        PveSocketClient.EmitPveCreatePrepare(userMints, houseMints);
    }

    /// <summary>pve:create's response — "prepared" hands off to ProcessPreparedCreateAsync; the documented error shape has no "type" at all (see class doc comment), so Code != null is the error check instead.</summary>
    private void HandlePveCreateResponse(PveCreateResponse response)
    {
        GameLog.Log($"[QuickTableGroup2UI] {SocketEvents.PveCreate} <- {JsonConvert.SerializeObject(response)}");

        if (response?.Type == "prepared")
        {
            // A package nobody is waiting for (the request expired, or the popup was reset) must
            // not be signed: the server may already have superseded it for a newer attempt.
            if (!_attempt.IsAwaiting(SubmitAttempt.Phase.Requesting))
            {
                GameLog.LogWarning($"[QuickTableGroup2UI] {SocketEvents.PveCreate} prepared arrived with no attempt waiting (preparationId={response.PreparationId}) — ignored.");
                UIManager.Instance.HideLoading();
                return;
            }
            _attempt.Enter(SubmitAttempt.Phase.Signing);
            // The oracle signature covers the mints the server saved, in the order of its FMV
            // lists — sign exactly those. Both sides come from one source or the tap-time snapshot.
            var userMints = ToPublicKeys(response.UserMints, response.UserFmvs);
            var houseMints = ToPublicKeys(response.HouseMints, response.HouseFmvs);
            if (userMints == null || houseMints == null)
            {
                userMints = _pendingUserCardMints;
                houseMints = _pendingHouseCardMints;
            }
            ProcessPreparedCreateAsync(response, userMints, houseMints, _attempt.Id).Forget();
            return;
        }

        if (!string.IsNullOrEmpty(response?.Code))
        {
            GameLog.LogWarning(
                $"[QuickTableGroup2UI] {SocketEvents.PveCreate} error: {response.Code} {response.Message}");

            // Only a request still waiting on its answer can be failed by this. A late error for an
            // earlier, already-expired request must not end a newer attempt that's mid-sign (Play
            // would then send a second prepare while the wallet still holds the first package).
            if (_attempt.Current != SubmitAttempt.Phase.Requesting) return;

            UIManager.Instance.HideLoading();
            // Localized copy only — the server's own message is English and technical (logged above):
            // the code's own message if there is one (e.g. ACTIVE_QUICK_PLAY_EXISTS), else the
            // generic start failure.
            UIManager.Instance.ShowToast(ServerErrorMessages.For(response.Code)
                ?? LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene,
                    "QUICK_PLAY_START_FAILED", "Unable to start Quick Play."), ToastMessage.ToastType.Error);
            EndSubmit();
        }
    }

    // Null when the list is missing, unparsable, or out of step with its FMV list — the on-chain
    // program pairs remaining_accounts[i] with fmvs[i], so a count mismatch must not be signed.
    private static List<PublicKey> ToPublicKeys(List<string> mints, List<string> fmvs)
    {
        if (mints == null || mints.Count == 0 || fmvs == null || fmvs.Count != mints.Count) return null;
        try
        {
            return mints.ConvertAll(mint => new PublicKey(mint));
        }
        catch (Exception e)
        {
            GameLog.LogWarning($"[QuickTableGroup2UI] pve:create returned an unparsable mint list ({e.Message}) — using the tap-time selection instead.");
            return null;
        }
    }

    /// <summary>pve:error while a prepare is awaiting its answer — pve:create's rejections arrive here, not as a PveCreateResponse with a Code. Unlatches without touching either selection; QuickTableViewUI owns surfacing the error and hiding the overlay.</summary>
    private void HandlePveErrorWhileSubmitting(PveErrorPayload error)
    {
        // Only the request phase can fail through pve:error. Once "prepared" is in, the server has
        // answered; any later pve:error (a card-lock from Group1, say) is not this attempt's.
        if (_attempt.Current != SubmitAttempt.Phase.Requesting) return;

        GameLog.LogWarning($"[QuickTableGroup2UI] {SocketEvents.PveError} landed mid-submit ({error?.Code}).");
        EndSubmit();
    }

    /// <summary>pve:game's push — "joined" and "eos_committed" are the only cases this popup reacts to (see class doc comment's scope boundary for why it doesn't also subscribe to the realtime countdown/elimination/result that would follow "eos_committed"). Mirrors JoinTableViewUI.HandleTableUpdate's own "joined" (show the EOS-wait loading message) then "eos_committed" (hide loading, hand off) sequencing — just against pve:game's Type values instead of pvp:table-update's Change values.</summary>
    private void HandlePveGameEvent(PveGameEvent evt)
    {
        GameLog.Log($"[QuickTableGroup2UI] {SocketEvents.PveGame} <- {JsonConvert.SerializeObject(evt)}");

        switch (evt?.Type)
        {
            case "joined":
                // Progress, not the end: restart the confirm window for the EOS wait that follows
                // (only if this popup is actually mid-attempt — a "joined" can also land here
                // after the latch already timed out, and must not re-latch Play).
                if (_attempt.Current == SubmitAttempt.Phase.Confirming) BeginConfirmWait();
                UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene,
                    "LOADING_EOS_COMMIT", "Waiting for EOS commit confirmation"),
                    maxShowSeconds: PopupLoading.ExtendedMaxShowSeconds);

                // Subscribe here, not in GameScene — this is the point the wire contract actually
                // names ("Chain confirms GameJoined ... Client then emits pve:game
                // {action:"subscribe"}", see Docs/unity-socket-connection.md's PvE flow). The
                // subscribe carries no id (owner-only since PR #90): the server resolves the
                // caller's *active* match from this socket's own JWT, so it has to be asked while
                // the match is still active and on the socket that owns it. Waiting for
                // PveMatchManager to ask from GameScene instead put the whole popup teardown, the
                // "Game" Addressables preload and a scene switch in between — long enough on a
                // WebGL client that the lookup came back GAME_NOT_FOUND and the battle screen
                // never got a single push. Joining the pve-game:{gameId} room is server-side
                // state, so membership (and therefore the countdown/elimination/result pushes)
                // survives both that load and this class's own Off() teardown; PveMatchManager's
                // own subscribe then just re-asserts what's already true.
                GameLog.Log($"[QuickTableGroup2UI] {SocketEvents.PveGame} -> subscribe (gameId={evt.GameId})");
                PveSocketClient.EmitPveGameSubscribe();
                break;
            case "state":
                // The subscribe just above gets exactly one response, and this is it (PR #90
                // removed the separate {type:"subscribed"} ack — see PveMatchManager's own doc
                // comment). This popup has no UI of its own to render a full match snapshot onto,
                // but GameScene's battle screen does — hand it to PveMatchManager (survives the
                // scene transition ahead) so it's there to replay the instant that screen starts
                // listening, instead of being read here and thrown away.
                PveMatchManager.Instance.CaptureEarlyState(evt);
                break;
            case "eos_committed":
                EndSubmit();
                UIManager.Instance.HideLoading();
                // Anchor the deadline to the client's own clock (UtcNow + relative offset) rather
                // than parsing the server's absolute StartsAt string, same clock-drift reasoning
                // as JoinTableViewUI.HandleTableUpdate's own pvp:table-update "eos_committed" case.
                // TryParse, not Parse: the overlay is already hidden, so a throw would skip
                // OnPveMatchJoined and strand the player — an unparseable StartsAt just means no
                // countdown anchor (null), same as when the server sends none at all.
                DateTime? startsAt = null;
                if (evt.SecondsRemaining.HasValue)
                    startsAt = DateTime.UtcNow.AddSeconds(evt.SecondsRemaining.Value);
                else if (evt.StartsAt != null)
                {
                    if (DateTime.TryParse(evt.StartsAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
                        startsAt = parsed;
                    else
                        GameLog.LogWarning($"[QuickTableGroup2UI] eos_committed carried an unparseable startsAt '{evt.StartsAt}' — no countdown anchor.");
                }
                OnPveMatchJoined?.Invoke(evt.GameId, startsAt);
                break;
            case "voided":
                // Reaches the personal room too (pve.gateway.ts handleVoided), so a game voided
                // right after join lands here rather than in a GameScene that never opens.
                UIManager.Instance.HideLoading();
                UIManager.Instance.ShowToast(LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene,
                    "QUICK_PLAY_VOIDED", "This match was voided — your cards have been returned."),
                    ToastMessage.ToastType.Error);
                EndSubmit();
                break;
        }
    }

    /// <summary>Shows the "Unable to Start Quick Play" popup from LanguageManager's Message_Strings table (QUICK_PLAY_FAILED* keys) — falls back to a plain hardcoded copy if the key isn't available, same pattern as JoinTableViewUI.ShowJoinTableFailedPopup.</summary>
    private static void ShowQuickPlayFailedPopup()
    {
        UIManager.Instance.ShowPopupConfirm(
            LanguageManager.Localized(LanguageManager.StringTableId.Message, "QUICK_PLAY_FAILED",
                "We couldn't start Quick Play. Please try again."),
            confirmText: LanguageManager.Localized(LanguageManager.StringTableId.Common, "TRY_AGAIN", "Try Again"),
            title: LanguageManager.Localized(LanguageManager.StringTableId.Message, "QUICK_PLAY_FAILED_TITLE",
                "Unable to Start Quick Play"));
    }

    /// <summary>Runs pve:create's "prepared" response through ContractManager.SubmitQuickPlayAsync and reacts to the outcome — mirrors JoinTableViewUI.ProcessPreparedJoinTableAsync, just with no host wallet to look up (PvE has no second player). On success the loading screen stays up (message updated) and the attempt moves to Confirming — the hand-off happens on pve:game's "eos_committed" (see HandlePveGameEvent), which QuickPlayUI answers by loading GameScene; nothing hides this popup itself.</summary>
    private async UniTaskVoid ProcessPreparedCreateAsync(PveCreateResponse response,
        List<PublicKey> userCardMints, List<PublicKey> houseCardMints, int attemptId)
    {
        ChainSubmitResult result;
        try
        {
            result = await ContractManager.Instance.SubmitQuickPlayAsync(
                response, Web3.Account.PublicKey, userCardMints, houseCardMints);
        }
        catch (Exception e)
        {
            UIManager.Instance.HideLoading();
            GameLog.LogError($"[QuickTableGroup2UI] Quick Play submission threw unexpectedly: {e}");
            ShowQuickPlayFailedPopup();
            _attempt.End(attemptId); // by id — see SubmitAttempt.Id
            ResyncHouseIfPending();
            return;
        }

        if (!result.Success)
        {
            UIManager.Instance.HideLoading();
            var message = result.FailureStage switch
            {
                TransferFailureStage.Build => LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene,
                    "QUICK_PLAY_TX_BUILD_FAILED", "Quick Play failed while preparing the transaction."),
                TransferFailureStage.Send => LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene,
                    "QUICK_PLAY_TX_SEND_FAILED", "Quick Play failed while sending the transaction."),
                // Rejected (incl. the player declining in the wallet): the reason is the wallet's or
                // RPC's own English text, so the player gets the localized start-failed copy and
                // the reason goes to the log instead of into QUICK_PLAY_TX_ERROR's {0}.
                _ => LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene,
                    "QUICK_PLAY_START_FAILED", "Unable to start Quick Play."),
            };
            GameLog.LogWarning($"[QuickTableGroup2UI] {message} (stage={result.FailureStage}, reason={result.ErrorMessage})");
            UIManager.Instance.ShowToast(message, ToastMessage.ToastType.Error);
            _attempt.End(attemptId); // by id — see SubmitAttempt.Id
            ResyncHouseIfPending();
            return;
        }

        GameLog.Log($"[QuickTableGroup2UI] quick_play tx submitted: {result.Signature}");
        // Only if nothing has ended the attempt while the send was confirming — "eos_committed"
        // or "voided" can land before SubmitQuickPlayAsync returns, and Deactivate can run too.
        // The overlay goes with it: if "eos_committed" already landed, re-showing it here would
        // sit over the GameScene load until something else hides it.
        if (!_attempt.Is(attemptId, SubmitAttempt.Phase.Signing)) return;
        BeginConfirmWait();
        UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene,
            "LOADING_CONFIRMING_GAME", "Confirming your game..."),
            maxShowSeconds: PopupLoading.ExtendedMaxShowSeconds);
    }
}