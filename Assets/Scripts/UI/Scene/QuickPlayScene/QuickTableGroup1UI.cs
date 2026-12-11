using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using AGame.Core;
using TMPro;

/// <summary>
/// Group1 of QuickTableViewUI's PvE wizard (see that class's own doc comment for the two-step
/// summary) — the House vault picking step: the browsable/lockable pve:vault grid (formerly its
/// own PveVaultCardViewUI component, folded in here since nothing else ever used it) plus the
/// Pack1/2/3 quick-select tabs, both rendered through the one RefreshPackContainer/_packContainer
/// (QuickTableView.prefab only has one Scroll View on this screen).
///
/// RefreshPackContainer's candidate list (ResolveCandidateCards) is every vault card, or, when a
/// Pack tab is selected, just that pack's own mints resolved against the vault — either way every
/// candidate renders as a tile, locked or not (mirrors TableCardViewUI's pooled CardTile grid,
/// same Check/CheckNone toggle mechanic, but sourced from VaultManager.Cards instead of
/// CardDataCache). Lock state rides on CardTileData.Lock/LockByMe (set by
/// VaultManager.ToCardTileData) and drives CardTile.ShowLock()/SetChecked in ApplyCardToTile —
/// this player's own locked cards additionally get echoed onto _houseSelectedSlots by
/// ReconcileHouseSelection, which every RefreshPackContainer pass runs against the *whole* of
/// VaultManager.Cards (not just the current pack tab's own candidate list), so a mint that's
/// since scrolled out of view still gets its preview slot cleared once released.
///
/// Each check/uncheck round-trips through pve:card-lock instead of committing locally:
/// HandleTileClicked only ever emits EmitPveCardLock/EmitPveCardRelease — the tile's actual
/// checked state (and OnHouseCardToggled, via ReconcileHouseSelection) is applied once
/// VaultManager.OnVaultUpdated confirms it, not optimistically on tap. pve:card-lock's own ack
/// (VaultManager.OnCardLockAck) deliberately isn't listened to here even though it names the
/// affected mint directly — pve:vault always pushes a paired "update" delta for the exact same
/// change, so reacting to OnVaultUpdated alone already covers it without a second, redundant
/// reaction to the same server-side change.
///
/// pve:vault's own subscribe/unsubscribe contract, card/pack cache, and every pve:* listener
/// (card-lock/error included) live in VaultManager, not here (mirrors LobbyManager owning
/// pvp:join-room/pvp:table-update/etc. instead of LobbyMainUI/JoinTableViewUI) — this class only
/// reads VaultManager.Cards/Packs and reacts to its OnVaultUpdated passthrough event (not
/// OnCardLockAck, see above, and not OnError either — a rejected lock/release has no confirmed
/// way to correlate back to a specific mint, since PveErrorPayload's Details shape doesn't
/// reliably support that, so QuickTableViewUI owns showing pve:error as a generic toast instead
/// of this class trying to react to it per-tile), but still emits pve:card-lock directly
/// (EmitPveCardLock/EmitPveCardRelease/EmitPveCardLockCancel), same as JoinTableViewUI emits
/// pvp:sitdown itself despite LobbyManager owning that event's listening.
///
/// Also mirrors its own live preview of the confirmed picks via _houseSelectedSlots — same
/// fixed 8-slot CardTileBase grid shape as QuickTableGroup2UI's own copy (QuickTableView.prefab
/// has one such grid on each screen: this one on Group1's own GroupHost, mirroring JoinTableView's
/// GroupHost review section) — so the player sees their House picks accumulate without needing to
/// advance to Group2 first. QuickTableGroup2UI keeps its own independent copy (fed by
/// QuickTableViewUI relaying this class's OnHouseCardToggled) since that screen still needs the
/// same review for RefreshWinRates/Play; this class updates its own directly off the vault grid's
/// own toggle instead of round-tripping through the coordinator. Tapping a filled preview slot
/// opens CardDetailUI off its CardTileData (HandleSelectedSlotClicked, via OnCardClicked) rather
/// than releasing the lock — same "read-only slot opens detail" convention as
/// QuickTableGroup2UI.HandleHouseSelectedSlotClicked/JoinTableViewUI's own _hostCardSlots; to
/// actually release a House pick, tap it (still checked/Locked) in the main grid above instead.
///
/// Activate()/Deactivate() — not Unity's own OnEnable/OnDisable — are what actually wire/unwire
/// this class's subscriptions, called explicitly by QuickTableViewUI's own OnEnable/OnDisable.
/// This matters because ShowGroup2() disables this GameObject (_group1.SetActive(false)) every
/// time the wizard merely advances a step, which would otherwise tear down (and, worse, via
/// ResetSelections' lock release, actively cancel) this step's state on every "Next" tap instead
/// of only on the whole popup's real close.
/// </summary>
public class QuickTableGroup1UI : MonoBehaviour
{
    private const int MaxSelectedCards = 8;

    [SerializeField] private GameObject _hasCardPanel;
    [SerializeField] private GameObject _noCardPanel;
    [SerializeField] private float _scaleReduce = 0.97f;

    // Live preview of this screen's own confirmed House picks — mirrors QuickTableGroup2UI's
    // own _houseSelectedSlots exactly (FindSlotIndex/SetData/ReleaseImage shape), just updated
    // directly in ApplyHouseCardToggle instead of off a relayed event. See class doc comment.
    // _houseTableAmountText/_houseStakedAmountText mirror QuickTableGroup2UI's own fields of the
    // same name too (RefreshHouseAmounts below is the same "On table (n/8)"/"$x Staked" format).
    [SerializeField] private TextMeshProUGUI _houseTableAmountText;
    [SerializeField] private TextMeshProUGUI _houseStakedAmountText;
    [SerializeField] private AvatarRect _houseAvatarRect;
    [SerializeField] private CardTileBase[] _houseSelectedSlots = new CardTileBase[MaxSelectedCards];
    [SerializeField] private float _houseSelectedScaleReduce = 0.36f;
    private readonly CardTileData[] _houseSelectedCardData = new CardTileData[MaxSelectedCards];

    // One PveVaultPack quick-select tab per fixed slot (Pack1/2/3 in the prefab, each a
    // TabButton — same on/off-state selectable tab component TabsRow's own tabs use) — not yet
    // wired to any click handler beyond narrowing RefreshPackContainer's own candidate list:
    // tapping one should presumably lock every mint in that pack's MintList in one go (subject
    // to the same 8-slot cap CanSelectMore already enforces), but that behavior isn't
    // implemented yet.
    [SerializeField] private TabButton[] _packButtons = new TabButton[3];

    // Content container for the grid below — QuickTableView.prefab only has the one Scroll View
    // on this screen.
    [SerializeField] private Transform _packContainer;

    [SerializeField] private CardTile _cardTilePrefab;

    // NextButton advances the wizard to Group2; BackButton exits the whole popup (unlike
    // Group2's own Back, which only steps back to here) — see QuickTableViewUI's own
    // HandleGroup1Next/HandleGroup1Back for what each actually does. NextButton.interactable is
    // gated in RefreshHouseAmounts on at least one filled _houseSelectedSlots. Group2's own
    // _playButton still re-checks both sides (see QuickTableGroup2UI.RefreshPlayInteractable),
    // since the House side can change after Group2 is showing.
    [SerializeField] private Button _nextButton;
    [SerializeField] private Button _backButton;

    private ObjectPool<CardTile> _tilePool;
    private readonly List<CardTile> _activeTiles = new();
    private readonly Dictionary<string, CardTileData> _tileDataByMint = new();

    // Mints VaultManager.Cards last told us this player has locked — tracked so
    // ReconcileHouseSelection can diff against that source of truth on every OnVaultUpdated and
    // only fire ApplyHouseCardToggle for an actual transition, instead of listening to
    // pve:card-lock's own ack directly (see class doc comment for why that's redundant).
    private readonly HashSet<string> _lockedByMeMints = new();

    // Defaults to the first pack tab (RefreshPackContainer's candidate list is that pack's own
    // mints) — -1 still means "no pack tab selected" (full vault) for ResolveCandidateCards'
    // own out-of-range guard, e.g. once packs.Count is 0 before VaultManager's first snapshot.
    private int _currentPackIndex = 0;

    /// <summary>Fires once a lock/release is actually confirmed by a VaultManager.Cards update naming this player as the locker (see ReconcileHouseSelection) — not on tap, see class doc comment. QuickTableViewUI wires this straight into QuickTableGroup2UI.HandleHouseCardToggled — see class doc comment for why the confirmed-picks display lives there instead of here.</summary>
    public event Action<CardTileData, bool> OnHouseCardToggled;

    /// <summary>This screen's current confirmed House picks (null entries are empty slots) — what
    /// QuickTableGroup2UI rebuilds its own copy from after an attempt pinned it (see its
    /// ResyncHouseIfPending), since toggles dropped meanwhile are never re-sent.</summary>
    public IReadOnlyList<CardTileData> HouseSelection => _houseSelectedCardData;

    // Set once the match is confirmed (pve:game "eos_committed" — see MarkHandedOff). The picked
    // House cards now belong to that game, so leaving (the scene switch to GameScene disables this
    // popup) must not send pve:card-lock cancel for them the way abandoning the pick does.
    private bool _handedOff;

    /// <summary>The match these House picks were submitted for is confirmed — Deactivate stops
    /// releasing their locks. Called by QuickTableViewUI off QuickTableGroup2UI.OnPveMatchJoined;
    /// reset on the next Activate.</summary>
    public void MarkHandedOff() => _handedOff = true;

    /// <summary>Fired when a filled _houseSelectedSlots is tapped (see HandleSelectedSlotClicked) — QuickTableViewUI relays this up so QuickPlayUI can open CardDetailUI off it, same relay shape as QuickTableGroup2UI.OnCardClicked.</summary>
    public event Action<CardTileData> OnCardClicked;

    /// <summary>NextButton — advances the wizard to Group2 (nothing to submit yet, that's Group2's own Play button).</summary>
    public event Action OnNextClicked;

    /// <summary>BackButton — exits the whole popup, unlike Group2's own Back (which only steps back to here).</summary>
    public event Action OnBackClicked;

    /// <summary>Gates whether a specific candidate card can be locked — QuickTableViewUI sets this to QuickTableGroup2UI.HasFreeHouseSlot, since the 8-slot cap is tracked against Group2's own confirmed-picks array. Null means no cap. Never consulted for a release.</summary>
    public Func<CardTileData, bool> CanSelectMore;

    /// <summary>Builds _tilePool and wires each _packButtons tab's Setup callback once, same convention as TabView.Awake (Button.Setup(_ => SelectTab(index)) with a per-iteration captured index). Awake (not Activate) is fine here — it only ever runs once per GameObject lifetime, unlike OnEnable/OnDisable which fire on every Group1/Group2 SetActive toggle (see class doc comment).</summary>
    private void Awake()
    {
        if (_houseAvatarRect != null) _houseAvatarRect.SetAvatarHouse();

        if (_cardTilePrefab != null && _packContainer != null)
            _tilePool = new ObjectPool<CardTile>(_cardTilePrefab, 0, _packContainer);

        if (_packButtons != null)
        {
            for (int i = 0; i < _packButtons.Length; i++)
            {
                var index = i; // captured per-iteration, same reasoning as TabView.Awake
                if (_packButtons[i] != null) _packButtons[i].Setup(_ => SelectPack(index));
            }
        }
    }

    /// <summary>Called by QuickTableViewUI.OnEnable — see class doc comment for why this isn't Unity's own OnEnable.</summary>
    public void Activate()
    {
        _handedOff = false;
        VaultManager.Instance.OnVaultUpdated += RefreshPackContainer;
        VaultManager.Instance.OnCardLockAck += HandleCardLockAckLoading;
        VaultManager.Instance.OnError += HandleVaultErrorLoading;
        RefreshPackContainer();

        if (_nextButton != null) _nextButton.onClick.AddListener(HandleNextClicked);
        if (_backButton != null) _backButton.onClick.AddListener(HandleBackClicked);

        if (_houseSelectedSlots != null)
        {
            foreach (var slot in _houseSelectedSlots)
            {
                if (slot != null) slot.OnClicked += HandleSelectedSlotClicked;
            }
        }
    }

    /// <summary>Called by QuickTableViewUI.OnDisable — see class doc comment for why this isn't Unity's own OnDisable. Releases any still-held House locks (ResetSelections' releaseLocks: true — unless the match was already handed off, see MarkHandedOff) before tearing down the subscriptions, so the release's own OnHouseCardToggled(false) calls still reach QuickTableGroup2UI's display (moot for correctness — Group2 unconditionally clears its own display on the next Activate either way — but keeps the two symmetric).</summary>
    public void Deactivate()
    {
        // Not after a hand-off: those cards are committed to the game now (see _handedOff).
        ResetSelections(releaseLocks: !_handedOff);

        VaultManager.Instance.OnVaultUpdated -= RefreshPackContainer;
        VaultManager.Instance.OnCardLockAck -= HandleCardLockAckLoading;
        VaultManager.Instance.OnError -= HandleVaultErrorLoading;

        if (_nextButton != null) _nextButton.onClick.RemoveListener(HandleNextClicked);
        if (_backButton != null) _backButton.onClick.RemoveListener(HandleBackClicked);

        if (_houseSelectedSlots != null)
        {
            foreach (var slot in _houseSelectedSlots)
            {
                if (slot != null) slot.OnClicked -= HandleSelectedSlotClicked;
            }
        }
    }

    /// <summary>Resets the pack-tab selection, always clears this screen's own selected-slots preview, and, when releaseLocks, sends pve:card-lock cancel for any still-held House locks (unchecking every visible tile and raising OnHouseCardToggled(false) for each — mirrors the old PveVaultCardViewUI.ClearSelection). QuickTableViewUI passes releaseLocks: false from its own OnEnable (Deactivate already released whatever the previous visit left locked, so opening fresh has nothing left to cancel); this class's own Deactivate — i.e. the popup actually closing — is now the only caller that passes true. A failed create attempt deliberately doesn't: the House locks it was submitting are still held (pinned by the preparation, if prepare got that far), so cancelling them would throw away exactly what a retry needs. See QuickTableGroup2UI's own failure paths.</summary>
    public void ResetSelections(bool releaseLocks = true)
    {
        if (releaseLocks)
        {
            PveSocketClient.EmitPveCardLockCancel();

            foreach (var tile in _activeTiles)
            {
                if (!tile.IsChecked) continue;
                tile.SetChecked(false);
                tile.SetState(CardTileState.Available);
                ApplyHouseCardToggle(tile.Data, false);
            }

            // Apply the cancel to VaultManager's own cache right away rather than waiting on its
            // ack/delta — RefreshPackContainer below runs synchronously, and against an unpatched
            // cache it would re-check every tile and hand ReconcileHouseSelection a
            // still-LockedByMe card against the baseline cleared just below, i.e. read the release
            // as a fresh *lock* and refill the House preview a frame after this cleared it.
            VaultManager.Instance.MarkMyLocksReleasedLocally();

            // Keep in sync with the manual releases above so ReconcileHouseSelection doesn't
            // treat the eventual pve:vault "update" delta for this cancel as a fresh transition
            // and fire a redundant (harmless but pointless) second toggle for each mint.
            _lockedByMeMints.Clear();
        }

        ClearSelectedSlotDisplay();

        _currentPackIndex = 0;
        if (_packButtons != null)
        {
            for (int i = 0; i < _packButtons.Length; i++)
                _packButtons[i]?.SetOn(i == _currentPackIndex);
        }

        RefreshPackContainer();
    }

    /// <summary>Diffs VaultManager.Cards' own LockedByMe truth against _lockedByMeMints (what we last saw) and fires ApplyHouseCardToggle for anything that changed — the single reconciliation point for _houseSelectedSlots, called from RefreshPackContainer (i.e. driven off OnVaultUpdated alone; see class doc comment for why pve:card-lock's own ack isn't separately listened to). Deliberately reads the whole of VaultManager.Cards rather than just the current pack tab's own candidate list/_activeTiles, so a mint that's since scrolled out of the current tab's view still gets diffed and its preview slot cleared once released — RefreshPackContainer's own pruning keeps that mint's _tileDataByMint entry alive for exactly this reason. Each card's tile visuals (SetChecked/ShowLock) are handled separately by ApplyCardToTile, unconditionally, whenever that card actually has a rendered tile — this method only ever touches the House-picks preview and OnHouseCardToggled.</summary>
    private void ReconcileHouseSelection()
    {
        foreach (var kv in VaultManager.Instance.Cards)
        {
            bool lockedByMe = kv.Value.LockedByMe == true;
            if (lockedByMe == _lockedByMeMints.Contains(kv.Key)) continue;

            if (lockedByMe) _lockedByMeMints.Add(kv.Key);
            else _lockedByMeMints.Remove(kv.Key);

            if (!_tileDataByMint.TryGetValue(kv.Key, out var data)) continue;

            data.Lock = kv.Value.Locked == true;
            data.LockByMe = lockedByMe;
            ApplyHouseCardToggle(data, lockedByMe);
        }
    }

    /// <summary>Single entry point for a confirmed lock/release — updates this screen's own _houseSelectedSlots preview, then forwards the same toggle to OnHouseCardToggled for QuickTableGroup2UI's own copy (relayed via the coordinator).</summary>
    private void ApplyHouseCardToggle(CardTileData data, bool isSelected)
    {
        UpdateSelectedSlotDisplay(data, isSelected);
        OnHouseCardToggled?.Invoke(data, isSelected);
    }

    /// <summary>Fills/clears _houseSelectedSlots at whichever index tracks data — same slot-search-then-SetData/ReleaseImage shape as QuickTableGroup2UI.HandleHouseCardToggled, just against this class's own array.</summary>
    private void UpdateSelectedSlotDisplay(CardTileData data, bool isSelected)
    {
        if (data == null || _houseSelectedSlots == null) return;

        int index = FindSelectedSlotIndex(isSelected ? null : data);
        if (index < 0) return;

        _houseSelectedCardData[index] = isSelected ? data : null;

        var slot = _houseSelectedSlots[index];
        if (slot == null) return;

        if (!isSelected) slot.ReleaseImage();
        slot.gameObject.SetActive(isSelected);
        if (isSelected)
        {
            slot.SetData(data, _houseSelectedScaleReduce);
            slot.ShowBorderExtra(true);
        }

        RefreshHouseAmounts();
    }

    private int FindSelectedSlotIndex(CardTileData match)
    {
        for (int i = 0; i < _houseSelectedCardData.Length; i++)
        {
            if (_houseSelectedCardData[i] == match) return i;
        }

        return -1;
    }

    /// <summary>Releases every occupied slot's image (see CardTileBase.ReleaseImage) so its ImageCache reference doesn't leak, same reasoning as QuickTableGroup2UI.ClearSelectedCardData.</summary>
    private void ClearSelectedSlotDisplay()
    {
        if (_houseSelectedSlots == null) return;

        for (int i = 0; i < _houseSelectedSlots.Length; i++)
        {
            var slot = _houseSelectedSlots[i];
            if (slot != null && _houseSelectedCardData[i] != null) slot.ReleaseImage();

            _houseSelectedCardData[i] = null;

            if (slot != null) slot.gameObject.SetActive(false);
        }

        RefreshHouseAmounts();
    }

    /// <summary>Mirrors QuickTableGroup2UI.RefreshHouseAmounts (same "On table (n/8)"/"$x Staked" text, same SetOptionalText/CountFilled/SumInsuredValue shape), just against this screen's own _houseSelectedCardData instead of the relayed copy — gates _nextButton here instead of a _playButton (see that field's own doc comment for why Group2's own Play button doesn't need to re-check this side).</summary>
    private void RefreshHouseAmounts()
    {
        int count = CountFilled(_houseSelectedCardData);
        SetOptionalText(_houseTableAmountText, LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "ON_TABLE_COUNT", $"On table ({count}/{MaxSelectedCards})", count, MaxSelectedCards));
        SetOptionalText(_houseStakedAmountText, LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "AMOUNT_STAKED", $"${NumberFormat.Shorten((decimal)SumInsuredValue(_houseSelectedCardData))} Staked", $"${NumberFormat.Shorten((decimal)SumInsuredValue(_houseSelectedCardData))}"));
        if (_nextButton != null) _nextButton.interactable = count > 0;
    }

    private static void SetOptionalText(TextMeshProUGUI label, string text)
    {
        if (label == null) return;

        bool has = !string.IsNullOrEmpty(text);
        label.gameObject.SetActive(has);
        if (has) label.text = text;
    }

    private static int CountFilled(CardTileData[] data)
    {
        int count = 0;
        foreach (var card in data)
            if (card != null) count++;
        return count;
    }

    private static double SumInsuredValue(CardTileData[] data)
    {
        double total = 0;
        foreach (var card in data)
        {
            if (card == null) continue;
            if (double.TryParse(card.CardDetailData?.InsuredValue, NumberStyles.Any, CultureInfo.InvariantCulture, out var value))
                total += value;
        }
        return total;
    }

    /// <summary>_houseSelectedSlots is a read-only review of this screen's own confirmed picks — tapping one just surfaces its CardTileData via OnCardClicked, same "tap a read-only slot to inspect it" convention as QuickTableGroup2UI.HandleHouseSelectedSlotClicked/JoinTableViewUI's own _hostCardSlots. To actually release a House pick, tap it (still checked/Locked) in the main grid above instead — this deliberately doesn't call EmitPveCardRelease itself anymore.</summary>
    private void HandleSelectedSlotClicked(CardTileData data)
    {
        if (data == null) return;
        OnCardClicked?.Invoke(data);
    }

    /// <summary>Hides the pve:card-lock loading spinner (see HandleTileClicked/HandleSelectedSlotClicked) once the server actually responds — this ack is a direct reply to this socket's own request (PveCardLockAck's own doc comment), so any ack here can only be for a lock/release this player just asked for, unlike OnVaultUpdated which also fires for other players' cards.</summary>
    private void HandleCardLockAckLoading(PveCardLockAck ack)
    {
        if (UIManager.HasInstance) UIManager.Instance.HideLoading();
    }

    /// <summary>Hides the pve:card-lock loading spinner on a rejected lock/release too (e.g. CARD_ALREADY_LOCKED) — same "can't correlate to a specific mint" caveat as the class doc comment's own reasoning for not reacting to OnError per-tile, but irrelevant here since hiding the spinner doesn't need to know which mint failed.</summary>
    private void HandleVaultErrorLoading(PveErrorPayload error)
    {
        if (UIManager.HasInstance) UIManager.Instance.HideLoading();
    }

    /// <summary>Rebuilds the grid pool from ResolveCandidateCards — same reuse-tiles-in-place shape as TableCardViewUI.SetData, just without its sort/category/version-skip machinery (the vault list is small and pushed wholesale, not worth the extra bookkeeping yet).</summary>
    private void RefreshPackContainer()
    {
        if (_tilePool == null || _packContainer == null) return;

        RefreshPackButtonLabels();

        var cards = ResolveCandidateCards();

        // Prune stale entries, but keep any still locked by this player even if this pack
        // tab's own candidate list no longer includes their mint (e.g. locked while viewing
        // the full vault or a different pack, then switched away) — otherwise ReconcileHouseSelection
        // below has no CardTileData to look up for it once released, and _houseSelectedSlots
        // never clears for it.
        var candidateMints = new HashSet<string>(cards.Select(c => c.Mint));
        foreach (var mint in _tileDataByMint.Keys.Where(m => !candidateMints.Contains(m) && !_tileDataByMint[m].LockByMe).ToList())
            _tileDataByMint.Remove(mint);

        int i = 0;
        for (; i < cards.Count && i < _activeTiles.Count; i++)
        {
            ApplyCardToTile(_activeTiles[i], cards[i]);
        }

        for (; i < cards.Count; i++)
        {
            var tile = _tilePool.Get();
            tile.transform.SetParent(_packContainer, false);
            tile.OnClicked -= HandleTileClicked;
            tile.OnClicked += HandleTileClicked;
            ApplyCardToTile(tile, cards[i]);
            _activeTiles.Add(tile);
        }

        for (int j = _activeTiles.Count - 1; j >= cards.Count; j--)
        {
            _activeTiles[j].OnClicked -= HandleTileClicked;
            _activeTiles[j].ReleaseImage();
            _tilePool.Release(_activeTiles[j]);
            _activeTiles.RemoveAt(j);
        }

        // A tile pooled via _tilePool keeps whatever sibling index it had from its previous stint
        // in _packContainer (ObjectPool.Release/Get both SetParent onto the same _packContainer,
        // which is a same-parent no-op for sibling order in Unity) — so a reused tile's rendered
        // GridLayoutGroup slot can drift from its _activeTiles/cards index across repeated
        // shrink/regrow refreshes. Force it back in line every refresh rather than relying on
        // SetParent's incidental last-sibling behavior (which only applies when parent changes).
        for (int k = 0; k < _activeTiles.Count; k++)
            _activeTiles[k].transform.SetSiblingIndex(k);

        ReconcileHouseSelection();

        bool hasCards = _activeTiles.Count > 0;
        if (_hasCardPanel != null) _hasCardPanel.SetActive(hasCards);
        if (_noCardPanel != null) _noCardPanel.SetActive(!hasCards);
    }

    /// <summary>Labels each _packButtons tab from VaultManager.Packs' own Name (by index) — deactivates the GameObject for any tab past the last available pack, since the prefab's fixed 3 slots may outnumber the current active set's own Packs count.</summary>
    private void RefreshPackButtonLabels()
    {
        if (_packButtons == null) return;

        var packs = VaultManager.Instance.Packs;
        for (int i = 0; i < _packButtons.Length; i++)
        {
            var button = _packButtons[i];
            if (button == null) continue;

            bool hasPack = i < packs.Count;
            button.gameObject.SetActive(hasPack);
            if (hasPack) button.SetLabel(packs[i].Name);
        }
    }

    /// <summary>Every vault card, or (a Pack tab selected) just that pack's own mints resolved against the vault — mints not currently known (e.g. a stale pack referencing a card that's since left the vault) are silently skipped. Locked cards stay in this list either way (see class doc comment) — ApplyCardToTile is what renders lock state, not this filter.</summary>
    private List<PveVaultCard> ResolveCandidateCards()
    {
        var packs = VaultManager.Instance.Packs;
        if (_currentPackIndex < 0 || _currentPackIndex >= packs.Count)
            return VaultManager.Instance.Cards.Values.OrderBy(c => c.Mint, StringComparer.Ordinal).ToList();

        var result = new List<PveVaultCard>();
        foreach (var mint in packs[_currentPackIndex].MintList ?? new List<string>())
        {
            if (!string.IsNullOrEmpty(mint) && VaultManager.Instance.Cards.TryGetValue(mint, out var card))
                result.Add(card);
        }

        return result;
    }

    /// <summary>Reuses the same CardTileData instance across repeated refreshes for a given mint (CardTileData.ReuseOrUpdate, same convention HeliusService/SolanaNft/CardDataCache already rely on) instead of handing VaultManager.ToCardTileData's fresh instance straight to _tileDataByMint. This matters because RefreshPackContainer (and its ReconcileHouseSelection call) can run on every single lock/release (see class doc comment) — without reuse, each such pass would replace this mint's CardTileData with a new object, orphaning whatever reference _houseSelectedCardData (and QuickTableGroup2UI's relayed copy) captured at lock time and silently breaking its reference-equality lookup on release.</summary>
    private void ApplyCardToTile(CardTile tile, PveVaultCard card)
    {
        var candidate = VaultManager.ToCardTileData(card);
        _tileDataByMint.TryGetValue(card.Mint, out var previous);
        var data = CardTileData.ReuseOrUpdate(previous, candidate);
        data.Lock = candidate.Lock;
        data.LockByMe = candidate.LockByMe;
        data.LockedByName = candidate.LockedByName;
        _tileDataByMint[card.Mint] = data;

        tile.SetData(data, _scaleReduce);
        tile.SetCheckVisible(!data.Lock || data.LockByMe);
        tile.SetChecked(data.LockByMe);
        tile.ShowLock(data.Lock && !data.LockByMe, data.LockedByName);
    }

    /// <summary>Available-and-not-mine-already, i.e. tappable to lock — mirrors TableCardViewUI.HandleTileClicked's status guard, just against pve:vault's locked/lockedByMe instead of bag:state's Status string.</summary>
    private void HandleTileClicked(CardTileData data)
    {
        if (data?.TokenId == null || !VaultManager.Instance.Cards.TryGetValue(data.TokenId, out var card)) return;

        if (card.LockedByMe == true)
        {
            if (UIManager.HasInstance)
                UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "LOADING_DESELECTING_CARD", "Deselecting card..."));
            PveSocketClient.EmitPveCardRelease(card.Mint);
            return;
        }

        if (card.Locked == true)
        {
            if (UIManager.HasInstance)
                UIManager.Instance.ShowToast(LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "CARD_LOCKED_BY_OTHER_PLAYER", "This card is locked by another player."), ToastMessage.ToastType.Error);
            return;
        }

        if (CanSelectMore != null && !CanSelectMore(data))
        {
            if (UIManager.HasInstance)
                UIManager.Instance.ShowToast(LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "SELECTION_LIMIT_REACHED", "Selection limit reached."), ToastMessage.ToastType.Error);
            return;
        }

        if (UIManager.HasInstance)
            UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "LOADING_SELECTING_CARD", "Selecting card..."));
        PveSocketClient.EmitPveCardLock(card.Mint);
    }

    /// <summary>_packButtons[index]'s Setup callback (wired once in Awake) — same single-select-among-siblings shape as TabView.SelectTab, just without a per-tab Content panel to toggle (every pack tab shares the one _packContainer).</summary>
    private void SelectPack(int index)
    {
        if (_packButtons == null || index < 0 || index >= _packButtons.Length)
        {
            GameLog.LogWarning($"[QuickTableGroup1UI] SelectPack({index}) out of range.");
            return;
        }

        for (int i = 0; i < _packButtons.Length; i++)
            _packButtons[i]?.SetOn(i == index);

        _currentPackIndex = index;
        RefreshPackContainer();
    }

    private void HandleNextClicked() => OnNextClicked?.Invoke();
    private void HandleBackClicked() => OnBackClicked?.Invoke();
}