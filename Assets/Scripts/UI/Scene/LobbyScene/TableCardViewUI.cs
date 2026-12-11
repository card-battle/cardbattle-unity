using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.UI;
using AGame.Core;

/// <summary>
/// Card picker for CreateTableView's tab content (see CardTile's class doc comment, which
/// names this exact use case) — a pooled, horizontally-scrolling list of CardTile rows
/// with their Check/CheckNone pair enabled, so tapping a card toggles its checkbox instead
/// of the PocketViewUI-style "open detail" behavior. Bag mode fires OnCardToggled straight
/// off the tap (immediate commit to the shared desk — see CreateTableViewUI.HandleCardToggled) —
/// only Bag cards can actually be staked (create_table/join_game write to each mint's on-chain
/// BagCard PDA, never a wallet token account), so a Wallet card can only reach the shared desk
/// once it's actually a Bag card. Wallet mode instead only stages the tap locally, and
/// _addToDeskButton sends that staged batch through bag:deposit (see HandleAddToDeskClicked/
/// HandleBagDeposit/ProcessPreparedDepositAsync — mirrors ProcessPocketViewUI's own Deposit flow
/// almost exactly, just without a popup to close); once that deposit actually succeeds,
/// CommitConfirmedDeposits pushes whatever of the batch bag:state actually confirms as available
/// straight onto the shared desk itself (see _committedCards) rather than making the user switch
/// to the Bag tab and re-pick it once CardDataCache's next push reflects the move.
///
/// Owns its own data source rather than taking it from a caller: _mode picks which of
/// CardDataCache's two lists this instance reads (Bag = BagCardData, mirrors BagViewUI;
/// Wallet = WalletCardData, mirrors WalletViewUI). CreateTableView.prefab embeds two
/// instances of this same prefab under CreateTableViewUI's MyBagTab/MyWalletTab, one set
/// to each mode. SetData() re-pulls the current mode's list and rebuilds the pool — called
/// on OnEnable (so switching tabs refreshes automatically) and by SetMode. Wallet mode
/// additionally re-pulls on CardDataCache.OnWalletCardDataChanged (same push
/// WalletViewUI/CardBarUI use); Bag mode does the same off CardDataCache.OnBagCardDataChanged
/// (same push BagViewUI uses) — see HandleBagCardDataChanged.
///
/// QuickPick auto-selects unselected cards cheapest InsuredValue first until full/out of room
/// (see HandleQuickPickClicked), scoped to whatever the Category dropdown currently filters
/// to. Sort/Category dropdowns use the same FilterHelper convention as PocketViewUI's
/// RefreshCardGrid (0 = newest first/Year, 1 = Insured Value low to high, 2 = Insured Value
/// high to low; category index 0 = All, n = the nth distinct category found in this instance's
/// own GetCardData() — see GetFilteredCardData/SetData/FilterHelper.PopulateCategoryDropdown).
///
/// SetData keeps a card's selection tied to its own identity across a refresh rather than
/// to whatever tile/index it lands on — a card still present after the pull (even if it
/// moved position, e.g. something ahead of it left the wallet/bag) keeps its checked state;
/// a card that's gone entirely gets dropped from _selectedCards via DropSelection instead of
/// silently going stale (mirrors PocketViewUI.RebuildCardGrid's IsCardChecked/OnCardDeselected
/// split, just inlined here since there's no subclass to hand the selection list off to).
/// </summary>
public class TableCardViewUI : MonoBehaviour
{
    public enum CardSource
    {
        Bag,
        Wallet
    }

    [SerializeField] private CardSource _mode = CardSource.Bag;

    [SerializeField] private Transform _cardContent;
    [SerializeField] private CardTile _cardTilePrefab;

    [SerializeField] private Button _quickPickButton;
    [SerializeField] private Button _addToDeskButton;
    [SerializeField] private TMP_Dropdown _sortDropdown;

    [SerializeField]
    private TMP_Dropdown _categoryDropdown;

    // HasCard (CardView + QuickPick/Sort/Collection) vs NoCard (empty state + its own Add
    // Card button) — mutually exclusive, toggled by SetData based on whether the current
    // mode's card list is empty. See TableBagView.prefab's HasCard/NoCard siblings.
    [SerializeField] private GameObject _hasCardPanel;
    [SerializeField] private GameObject _noCardPanel;
    [SerializeField] private GameObject _noCardPanel2;
    [SerializeField] private Button _addCardButton;
    [SerializeField] private Button _showCCButton;

    [SerializeField] private float _scaleReduce = 0.653f;

    private ObjectPool<CardTile> _tilePool;
    private readonly List<CardTile> _activeTiles = new();
    private readonly List<CardTileData> _selectedCards = new();

    // Wallet-only: subset of _selectedCards that a bag:state-confirmed deposit has actually
    // pushed onto the shared desk (see CommitConfirmedDeposits) — Bag mode never populates this,
    // since every one of its _selectedCards entries is already committed the instant it's
    // checked (see HandleTileClicked). Kept in _selectedCards too (not removed once committed)
    // so the tile stays visually checked and DropSelection doesn't treat a later CardDataCache
    // refresh (the card actually leaving WalletCardData) as the user un-staging it.
    private readonly HashSet<CardTileData> _committedCards = new();

    // Exactly what HandleAddToDeskClicked last sent to bag:deposit, still waiting on bag:state to
    // confirm each mint as available — bag:deposit's own response doesn't echo the request back,
    // so CommitConfirmedDeposits needs this snapshot (captured at send time, same reasoning as
    // CreateTableViewUI's _pendingHostCardMints) rather than re-reading _selectedCards, which may
    // have picked up new taps while the request was in flight. Entries are removed as
    // CommitConfirmedDeposits confirms them (see HandleBagCardDataChanged) or as
    // DropPendingDeposit/DropSkippedPendingDeposits drop one the user walked away from or that
    // failed/was declined — never reset wholesale, since a still-pending mint should keep being
    // checked against every later push regardless of what else happens to this view's own
    // selection in the meantime.
    private List<CardTileData> _pendingDepositCards;

    // True only between HandleAddToDeskClicked's own bag:deposit create and the first response
    // to it — what HandleBagDeposit's "mine" means. Deliberately NOT _pendingDepositCards != null:
    // that list is never reset (see above), so after this view's first deposit it would read
    // "mine" forever, handing every later forwarded bag:deposit (another view's, or a resume
    // started elsewhere) this view's callbacks — whose onSuccess fires OnDepositSucceeded and
    // yanks the parent popup to its Bag tab. Same shape as BagViewUI's _awaitingSubmitResponse.
    private bool _awaitingDepositResponse;

    // What SetData last actually rendered, paired with each card's Version at that moment —
    // compared against on every SetData so a no-op refresh (e.g. OnEnable on a tab switch, or
    // a wallet-data push that didn't change this mode's list) doesn't pay for a pointless
    // release/re-fetch of every tile's image. Version (not DeepEqual) is what detects a
    // genuine content change: CardTileData.ReuseOrUpdate mutates a reused instance in place
    // rather than replacing it, so comparing "before" vs "after" via DeepEqual would trivially
    // (and wrongly) say nothing changed via its ReferenceEquals fast path — see
    // PocketViewUI.RebuildCardGrid's _lastCards for the same reasoning.
    private List<(CardTileData Card, int Version)> _lastCards;

    /// <summary>Drops data from _pendingDepositCards if it's still waiting on a bag:state confirmation — called from every path where the user explicitly unstages a card (HandleTileClicked unchecking, ClearSelection, DeselectCard) so CommitConfirmedDeposits (which no longer consults _selectedCards — see its own doc comment) has an explicit "user walked away" signal instead of an implicit one. No-op if _pendingDepositCards is unset or doesn't contain data.</summary>
    private void DropPendingDeposit(CardTileData data) => _pendingDepositCards?.Remove(data);

    /// <summary>Fires when the NoCard panel's Add Card button is clicked — CreateTableViewUI listens on its Bag-mode instance to switch the popup over to the Wallet tab, since that's where cards actually come from.</summary>
    public event Action OnAddCardClicked;

    /// <summary>Fires once per check/uncheck with just that one card and its new state, so a parent combining multiple TableCardViewUI instances (e.g. CreateTableViewUI's Bag+Wallet tabs) can apply a precise add/remove instead of having to diff two snapshots.</summary>
    public event Action<CardTileData, bool> OnCardToggled;

    /// <summary>Wallet-only: fires once HandleAddToDeskClicked's deposit actually signs/sends successfully (see ProcessPreparedDepositAsync) — a parent (CreateTableViewUI/JoinTableViewUI) listens to this to jump its TabView back to the Bag tab, mirroring ProcessPocketViewUI.OnDepositSucceeded.</summary>
    public event Action OnDepositSucceeded;

    /// <summary>Gates whether a specific candidate card can reach the shared desk — set by a parent combining multiple TableCardViewUI instances into one shared cap (e.g. CreateTableViewUI's 8 GroupOnTable slots, shared across Bag+Wallet, or JoinTableViewUI's slot+$ cap). Takes the candidate itself (not just a slot-count check) so an implementation can factor in that specific card's own value — e.g. JoinTableViewUI.CanSelectMoreForJoin rejects a candidate whose InsuredValue would push the running total past the host's req max, not just whatever the total already was before this card. Null (the default, e.g. standalone use) means no cap. Never consulted for unchecking — removing a card is always allowed. Bag mode checks it per-tap (immediate commit) and in HandleQuickPickClicked (before each pick lands); Wallet mode checks it once per card in CommitConfirmedDeposits, after bag:state actually confirms the deposit.</summary>
    public Func<CardTileData, bool> CanSelectMore;

    /// <summary>Unchecks every currently visible tile and clears the selection — fires OnCardToggled(_, false) for every card that actually reached the shared desk (Bag mode: all of _selectedCards, committed the instant they're checked; Wallet mode: only _committedCards, i.e. cards a completed deposit already pushed there — merely-staged-not-yet-deposited cards were never announced, so they're dropped silently). Call when a parent needs this tab's checkboxes reset outside of a normal SetData rebuild (e.g. on popup open).</summary>
    public void ClearSelection()
    {
        if (_selectedCards.Count == 0 && _committedCards.Count == 0) return;

        foreach (var tile in _activeTiles)
            tile.SetChecked(false);

        if (_mode == CardSource.Bag)
        {
            foreach (var card in _selectedCards) OnCardToggled?.Invoke(card, false);
        }
        else
        {
            // Any not-yet-committed card in _selectedCards is still waiting on a bag:state
            // confirmation — the user clearing everything here counts as walking away from it
            // (see DropPendingDeposit's own doc comment).
            foreach (var card in _selectedCards) DropPendingDeposit(card);
            foreach (var card in _committedCards) OnCardToggled?.Invoke(card, false);
        }

        _selectedCards.Clear();
        _committedCards.Clear();
    }

    /// <summary>Resets sort/category dropdowns to their default (index 0) selection and refreshes — mirrors PocketViewUI.ResetFilters. Called by CreateTableViewUI/JoinTableViewUI's ClearAllSelections so reopening the popup doesn't carry over a stale sort/filter from the previous time it was open. Uses the normal .value setter (not SetValueWithoutNotify): if either dropdown wasn't already at 0, that fires HandleSortChanged/HandleCategoryChanged too, so the grid actually re-sorts/re-filters back to default instead of just the dropdown label resetting.</summary>
    public void ResetFilters()
    {
        if (_sortDropdown != null) _sortDropdown.value = 0;
        if (_categoryDropdown != null) _categoryDropdown.value = 0;
    }

    /// <summary>Publicly clears a single card's selection (and its Wallet-mode desk commitment, if any) without requiring a tap on this view's own tile — used by CreateTableViewUI so clicking a GroupOnTable slot directly can also uncheck the tile it came from. No-ops if data isn't currently selected/committed in this view, so a parent can safely call this on every TableCardViewUI it owns without knowing which one actually holds the card. Updates the active tile's checkbox immediately if it's currently rendered, mirroring HandleTileClicked's own visual update.</summary>
    public void DeselectCard(CardTileData data)
    {
        if (data == null) return;

        bool wasSelected = _selectedCards.Remove(data);
        bool wasCommitted = _committedCards.Remove(data);
        if (!wasSelected && !wasCommitted) return;

        // Not yet committed but was selected means it's still waiting on a bag:state
        // confirmation — this direct uncheck counts as walking away from it (see
        // DropPendingDeposit's own doc comment).
        if (!wasCommitted) DropPendingDeposit(data);

        var tile = _activeTiles.Find(t => t.Data == data);
        if (tile != null) tile.SetChecked(false);

        if (_mode == CardSource.Bag || wasCommitted) OnCardToggled?.Invoke(data, false);
    }

    /// <summary>
    /// Marks data as selected on this (Bag-mode) instance without a tap — called by a parent
    /// (e.g. CreateTableViewUI/JoinTableViewUI's HandleCardToggled) the moment a sibling
    /// Wallet-mode instance's CommitConfirmedDeposits pushes a confirmed deposit onto the shared
    /// desk. That commit happens on the Wallet instance's own _committedCards (see
    /// CommitConfirmedDeposits), but by then the same CardTileData is also the one this Bag
    /// instance's own BagCardData/SetData just started rendering (MapBagCards/Merge reuse the
    /// same instance by TokenId) — without this, that tile would render available-and-unchecked
    /// here despite already sitting on the desk, and tapping it would grab a second slot for the
    /// same card instead of releasing the one it already occupies. No-ops for a Wallet-mode
    /// instance, or if data is null/already selected/not currently rendered as a tile (SetData's
    /// own reactive refresh will pick up the checked state once the tile exists).
    /// </summary>
    public void AdoptCommittedCard(CardTileData data)
    {
        if (data == null || _mode != CardSource.Bag || _selectedCards.Contains(data)) return;

        _selectedCards.Add(data);
        var tile = _activeTiles.Find(t => t.Data == data);
        if (tile != null) tile.SetChecked(true);
    }

    private void Awake()
    {
        if (_cardTilePrefab != null && _cardContent != null)
            _tilePool = new ObjectPool<CardTile>(_cardTilePrefab, 0, _cardContent);
        if (_quickPickButton != null)
        {
            _quickPickButton.gameObject.SetActive(_mode == CardSource.Bag);
            _quickPickButton.onClick.AddListener(HandleQuickPickClicked);
        }

        if (_addToDeskButton != null)
        {
            _addToDeskButton.gameObject.SetActive(_mode == CardSource.Wallet);
            _addToDeskButton.onClick.AddListener(HandleAddToDeskClicked);
        }

        if (_addCardButton != null) _addCardButton.onClick.AddListener(HandleAddCardClicked);
        if (_showCCButton != null) _showCCButton.onClick.AddListener(HandleShowCCClicked);
        if (_sortDropdown != null) _sortDropdown.onValueChanged.AddListener(HandleSortChanged);
        if (_categoryDropdown != null) _categoryDropdown.onValueChanged.AddListener(HandleCategoryChanged);
        FilterHelper.PopulateSortDropdown(_sortDropdown);
        FilterHelper.PopulateCategoryDropdown(_categoryDropdown, GetCardData());
        if (CardDataCache.HasInstance) CardDataCache.Instance.OnWalletCardDataChanged += HandleWalletCardDataChanged;
        if (CardDataCache.HasInstance) CardDataCache.Instance.OnBagCardDataChanged += HandleBagCardDataChanged;
    }

    private void OnEnable()
    {
        SetData();
    }

    private void OnDestroy()
    {
        if (_quickPickButton != null) _quickPickButton.onClick.RemoveListener(HandleQuickPickClicked);
        if (_addToDeskButton != null) _addToDeskButton.onClick.RemoveListener(HandleAddToDeskClicked);
        if (_addCardButton != null) _addCardButton.onClick.RemoveListener(HandleAddCardClicked);
        if (_showCCButton != null) _showCCButton.onClick.RemoveListener(HandleShowCCClicked);
        if (_sortDropdown != null) _sortDropdown.onValueChanged.RemoveListener(HandleSortChanged);
        if (_categoryDropdown != null) _categoryDropdown.onValueChanged.RemoveListener(HandleCategoryChanged);
        if (CardDataCache.HasInstance) CardDataCache.Instance.OnWalletCardDataChanged -= HandleWalletCardDataChanged;
        if (CardDataCache.HasInstance) CardDataCache.Instance.OnBagCardDataChanged -= HandleBagCardDataChanged;
    }

    /// <summary>Switches which of CardDataCache's lists this instance reads and immediately re-pulls it — call if a single instance is ever repurposed between Bag/Wallet at runtime (the CreateTableView.prefab setup instead uses two fixed-mode instances, one per tab).</summary>
    public void SetMode(CardSource mode)
    {
        _mode = mode;
        SetData();
    }

    // Shared, never mutated — avoids allocating a fresh empty list every time this mode has
    // no card data yet (mirrors PocketViewUI.EmptyCardList).
    private static readonly List<CardTileData> EmptyCardList = new();

    /// <summary>Re-pulls _mode's current list from CardDataCache, filters it to _categoryDropdown's selected category, and sorts it per _sortDropdown (see FilterHelper) before rebuilding the tile pool — no-ops entirely if the resulting list is unchanged since the last call (see _lastCards), reuses already-active tiles in place for the cards that didn't change so an unrelated single-card update doesn't re-fetch every image, and keeps each card's checked state tied to its own identity rather than its tile/index (see class doc comment).</summary>
    public void SetData()
    {
        if (_tilePool == null || _cardContent == null) return;

        int sortIndex = _sortDropdown != null ? _sortDropdown.value : 0;
        var cards = FilterHelper.SortCards(GetFilteredCardData(), sortIndex);

        if (_lastCards != null && CardListUnchanged(_lastCards, cards)) return;

        // A card can disappear from the pulled list entirely (e.g. it left the wallet/bag)
        // without ever going through HandleTileClicked — drop its selection here before
        // anything else, checked against the *whole* new list (not any one tile/index), so
        // a card that merely shifted position isn't mistaken for one that's actually gone
        // (same reasoning as PocketViewUI.RebuildCardGrid's stillPresent pass). Checked
        // against the UNFILTERED list: a card the category filter merely hides hasn't gone
        // anywhere — dropping it would take a Bag card off the shared desk (DropSelection fires
        // OnCardToggled false) just because the player looked at another category.
        // Walks the selection itself rather than _lastCards (the filtered list last drawn), so a
        // selected card the filter is currently hiding is still dropped if it really leaves.
        if (_lastCards != null)
        {
            var stillPresent = new HashSet<CardTileData>(GetCardData() ?? EmptyCardList);
            foreach (var selected in _selectedCards.ToList()) // copy: DropSelection removes
            {
                if (selected != null && !stillPresent.Contains(selected))
                    DropSelection(selected);
            }
        }

        int i = 0;
        for (; i < cards.Count && i < _activeTiles.Count; i++)
        {
            // Same reference and same Version as last render means this exact card hasn't
            // changed since it was last drawn — skip SetData (which unconditionally
            // releases/re-fetches the image and resets checked state) entirely. A different
            // reference at this index or a bumped Version (ReuseOrUpdate mutated it in place)
            // both need a fresh SetData call.
            bool unchanged = _lastCards != null && i < _lastCards.Count
                                                && _lastCards[i].Card == cards[i]
                                                && (cards[i] == null || cards[i].Version == _lastCards[i].Version);
            if (!unchanged)
                _activeTiles[i].SetData(cards[i], _scaleReduce);

            // Set explicitly every time (not just when SetData ran) — a card that shifted
            // position (something ahead of it in the list left the wallet/bag) should keep
            // its checked state tied to its own identity, not to whichever tile it lands on.
            _activeTiles[i].SetChecked(_selectedCards.Contains(cards[i]));
            // Re-applied per refresh (not just at pool Get time) for the same reason as
            // SetChecked above — SetMode can flip _mode while these tiles stay active.
            _activeTiles[i].SetPickVisible(_mode == CardSource.Bag);
            _activeTiles[i].SetState(cards[i]?.Status, cards[i]?.QueueState ?? CardTileQueueState.None);
        }

        for (; i < cards.Count; i++)
        {
            var tile = _tilePool.Get();
            tile.transform.SetParent(_cardContent, false);
            // Defensive unsubscribe-then-subscribe: a pooled tile may already carry this
            // listener from a previous Get() (Release doesn't unsubscribe it) — same
            // reasoning as PocketViewUI.RebuildCardGrid.
            tile.OnClicked -= HandleTileClicked;
            tile.OnClicked += HandleTileClicked;
            tile.SetCheckVisible(true);
            // Bag-mode tiles show the "Pick me" prompt instead of the plain empty circle while
            // unchecked (see CardTile.SetPickVisible) — a Bag card is the one thing here that can
            // actually be staked straight onto the shared desk by tapping it. Wallet-mode tiles
            // keep the plain circle: a tap there only stages a deposit, it doesn't pick anything.
            tile.SetPickVisible(_mode == CardSource.Bag);
            tile.SetData(cards[i], _scaleReduce);
            tile.SetChecked(_selectedCards.Contains(cards[i]));
            tile.SetState(cards[i]?.Status, cards[i]?.QueueState ?? CardTileQueueState.None);
            _activeTiles.Add(tile);
        }

        for (int j = _activeTiles.Count - 1; j >= cards.Count; j--)
        {
            _activeTiles[j].OnClicked -= HandleTileClicked;
            _activeTiles[j].ReleaseImage();
            _tilePool.Release(_activeTiles[j]);
            _activeTiles.RemoveAt(j);
        }

        // Off the UNFILTERED list: _hasCardPanel holds the Sort/Category dropdowns themselves, so
        // basing this on the filtered result would swap in the "no cards" panel whenever just the
        // selected category ran empty (its last card staked/withdrawn) — hiding the one control
        // that gets the player back to "All". A category with nothing in it shows an empty grid.
        bool hasCards = (GetCardData()?.Count ?? 0) > 0;
        if (_hasCardPanel != null) _hasCardPanel.SetActive(hasCards);
        if (_noCardPanel != null) _noCardPanel.SetActive(!hasCards && _mode == CardSource.Bag);
        if (_noCardPanel2 != null) _noCardPanel2.SetActive(!hasCards &&_mode == CardSource.Wallet);
        if (_addCardButton != null) _addCardButton.gameObject.SetActive(_mode == CardSource.Bag);

        _lastCards = cards.Select(c => (c, c?.Version ?? 0)).ToList();
    }

    /// <summary>Removes data from the selection (if it was in it) and, for Bag mode, notifies via OnCardToggled so the shared desk drops it too — used when SetData is dropping a tile whose card is no longer in the freshly-pulled list, as opposed to a manual uncheck (HandleTileClicked) or a full ClearSelection.</summary>
    private void DropSelection(CardTileData data)
    {
        if (data == null || !_selectedCards.Remove(data)) return;
        if (_mode == CardSource.Bag) OnCardToggled?.Invoke(data, false);
    }

    /// <summary>Same-count, same-order, reference+Version comparison — used up front so a fully-unchanged refresh (e.g. a redundant OnEnable) skips rebuilding entirely, including the selection clear/event below. See _lastCards for why this is reference+Version rather than DeepEqual.</summary>
    private static bool CardListUnchanged(List<(CardTileData Card, int Version)> last, List<CardTileData> current)
    {
        if (last.Count != current.Count) return false;
        for (int i = 0; i < last.Count; i++)
        {
            if (last[i].Card != current[i]) return false;
            if (current[i] != null && current[i].Version != last[i].Version) return false;
        }

        return true;
    }

    /// <summary>Drops any card whose bag Status is "in_table" via FilterHelper.ExcludeInTable — it's already staked on some table (this one or another), so it has no business being offered as a pickable candidate here. Everything else (available/pending_deposit/pending_withdraw/invalid/null, Wallet cards which never carry a status) still passes through untouched; HandleTileClicked's own guard still blocks tapping those.</summary>
    private List<CardTileData> GetCardData()
    {
        if (!CardDataCache.HasInstance) return null;
        var source = _mode == CardSource.Wallet
            ? CardDataCache.Instance.WalletCardData
            : CardDataCache.Instance.BagCardData;
        return FilterHelper.ExcludeInTable(source);
    }

    /// <summary>GetCardData() filtered to _categoryDropdown's currently selected category (see FilterHelper.FilterByCategory) — shared by SetData (which sorts this further) and HandleQuickPickClicked (which picks from whatever category is currently filtered to, not the unfiltered full list).</summary>
    private List<CardTileData> GetFilteredCardData()
    {
        return FilterHelper.FilterByCategory(GetCardData() ?? EmptyCardList, _categoryDropdown);
    }

    private void HandleWalletCardDataChanged(List<CardTileData> _)
    {
        if (_mode == CardSource.Wallet) SetData();
    }

    private void HandleBagCardDataChanged(List<CardTileData> bagCards)
    {
        if (_mode == CardSource.Bag) SetData();
        CommitConfirmedDeposits(bagCards);
    }

    /// <summary>in_table cards are already dropped from the list itself (see GetCardData), so any card still reaching here just isn't available yet (pending_deposit/pending_withdraw/invalid) — a tap on one of those is ignored, same guard ProcessPocketViewUI.OnTileClicked uses. Null/empty/"available" all count as available, mirroring CardTile.SetState(string)'s own fallback-to-Available parsing. Wallet cards are usually unstatused (null), but a card mid-deposit keeps its "pending_deposit" status while still sitting on WalletCardData (see SetBagCardData) — this guard is what actually blocks re-tapping one of those in Wallet mode, same as any other non-available card.</summary>
    private void HandleTileClicked(CardTileData data)
    {
        var tile = _activeTiles.Find(t => t.Data == data);
        if (tile == null) return;
        if (data != null && !string.IsNullOrEmpty(data.Status) && data.Status != "available") return;

        bool isChecked = !tile.IsChecked;

        if (_mode == CardSource.Bag)
        {
            // if (isChecked && CanSelectMore != null && !CanSelectMore(data))      //manual user click no block, let user freely select
            // {
            //     GameLog.Log("[TableCardViewUI] Selection limit reached — ignoring tap.");
            //     return;
            // }

            tile.SetChecked(isChecked);

            if (isChecked) _selectedCards.Add(data);
            else _selectedCards.Remove(data);

            OnCardToggled?.Invoke(data, isChecked);
            return;
        }

        // Wallet: checking only stages the card locally as a deposit candidate — it never
        // reaches the shared desk from here (see class doc comment), so there's no
        // CanSelectMore check and no OnCardToggled either way.
        tile.SetChecked(isChecked);

        if (isChecked)
        {
            _selectedCards.Add(data);
        }
        else
        {
            _selectedCards.Remove(data);
            // Still waiting on a bag:state confirmation means this direct uncheck is the
            // user walking away from it (see DropPendingDeposit's own doc comment).
            DropPendingDeposit(data);
        }
    }

    /// <summary>Auto-checks not-yet-selected, available cards cheapest InsuredValue first until either every eligible card is selected or CanSelectMore says there's no more room (e.g. GroupOnTable's shared 8 slots) — drives selection the same way a manual tap does (SetChecked + _selectedCards.Add + OnCardToggled) so CreateTableViewUI's combined slot tracking stays in sync. Bag-only (see _quickPickButton's Awake wiring), so this always commits immediately rather than staging. Scoped to GetFilteredCardData() (whatever collection is currently filtered to) rather than the unfiltered full list. Filters out non-available cards itself (same check as HandleTileClicked's guard) since it sets/commits selection directly rather than going through that guard.</summary>
    private void HandleQuickPickClicked()
    {
        var candidates = GetFilteredCardData()
            .Where(card => card != null && !_selectedCards.Contains(card) &&
                           (string.IsNullOrEmpty(card.Status) || card.Status == "available"))
            .OrderBy(card => FilterHelper.ParseNumeric(card.CardDetailData?.InsuredValue));

        foreach (var data in candidates)
        {
            if (CanSelectMore != null && !CanSelectMore(data))
            {
                GameLog.Log("[TableCardViewUI] Quick pick stopped — no more room.");
                break;
            }

            var tile = _activeTiles.Find(t => t.Data == data);
            if (tile == null) continue;

            tile.SetChecked(true);
            _selectedCards.Add(data);
            OnCardToggled?.Invoke(data, true);
        }
    }

    private void HandleAddCardClicked() => OnAddCardClicked?.Invoke();

    /// <summary>Opens ServerConfig's "CollectorCrypt" entry (per-environment URL, same lookup pattern as GameManager.InviteDeeplinkBaseUrl's "Deeplink" entry) — no-ops if GameManager or the entry itself isn't available.</summary>
    private void HandleShowCCClicked()
    {
        if (!GameManager.HasInstance) return;

        string url = GameManager.Instance.EnvironmentConfig?.Get("CollectorCrypt");
        if (!string.IsNullOrEmpty(url)) Application.OpenURL(url);
    }

    /// <summary>Sends every currently-staged Wallet card through bag:deposit — mirrors ProcessPocketViewUI.HandleConfirmClicked's Deposit-mode branch exactly, just reading _selectedCards instead of its own selection list. Snapshots _selectedCards into _pendingDepositCards first (see its own doc comment) since CommitConfirmedDeposits needs to know exactly this batch once bag:state confirms it. The actual build/sign/send happens once bag:deposit answers "prepared" (see HandleBagDeposit/ProcessPreparedDepositAsync); this only fires the request and shows loading.</summary>
    private void HandleAddToDeskClicked()
    {
        if (_selectedCards.Count == 0) return;

        if (!NetworkManager.HasInstance)
        {
            GameLog.LogWarning("[TableCardViewUI] No NetworkManager — cannot send bag:deposit.");
            return;
        }

        if (TransferSubmitFlow.TryPromptActiveOperation())
        {
            // Only the not-yet-committed part of this click's selection was ever staged for
            // this deposit attempt — _committedCards already reached the shared desk via an
            // earlier successful deposit and has nothing to do with this blocked click.
            foreach (var card in _selectedCards.Where(c => !_committedCards.Contains(c)).ToList())
                DeselectCard(card);
            return;
        }

        _pendingDepositCards = new List<CardTileData>(_selectedCards);
        var mints = _pendingDepositCards.Select(card => card.TokenId).ToList();
        // Offline, the create below is dropped and no response will come — leaving this set
        // would hand the next unrelated bag:deposit this view's callbacks.
        _awaitingDepositResponse = NetworkManager.Instance.IsConnected;

        GameLog.Log($"[TableCardViewUI] {SocketEvents.BagDeposit} -> create, cardMints=[{string.Join(",", mints)}]");
        UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.Common, "DEPOSITING", "Depositing..."));
        BagSocketClient.EmitBagDepositCreate(mints);
    }

    /// <summary>
    /// bag:deposit's response to the create action fired from HandleAddToDeskClicked — public
    /// since the parent popup (CreateTableViewUI/JoinTableViewUI) owns the actual
    /// BagManager.OnBagDeposit subscription and forwards payloads straight to whichever of its two
    /// TableCardViewUI children is the Wallet-mode one (see that popup's own class doc comment),
    /// rather than this class subscribing itself — the Bag-mode sibling is never forwarded to at
    /// all, so there's no need to also gate on _mode here. transferProgressUI is the popup's own
    /// overlay (see its class doc comment), passed in rather than held as this view's own field
    /// since it's popup-scoped, not view-scoped.
    ///
    /// This popup forwards every OnBagDeposit it gets regardless of who's actually waiting on it
    /// (e.g. a deposit resumed via TransferSubmitFlow.TryPromptActiveOperation, started
    /// elsewhere) — mine (_awaitingDepositResponse — only true between this instance's own
    /// HandleAddToDeskClicked and the first response to that request) tells those two cases apart. Either way
    /// TransferSubmitFlow.HandleBagDepositResponse still runs (mirrors ProcessPocketViewUI.
    /// HandleBagDeposit's own "mine" split) — the sign/send step has to happen regardless of who
    /// started it, or a resume picked up here would never actually submit anything. Only mine gates
    /// the four callbacks below, which are this view's own state, not the submit itself:
    /// onErrorCleanup/onFailure both drop whatever never got submitted from _pendingDepositCards (an exception, a hard
    /// Build/Send/Rejected failure, or the create request itself being rejected all mean the same
    /// thing here — nothing further will ever confirm those mints via bag:state, so there's no
    /// reason to keep waiting on them); onAnySkipped drops just the individually-declined mints
    /// when the rest of the batch still succeeded. Success here only means the sign/send step went
    /// through, not that the deposit is actually confirmed on-chain — per SubmitDepositAsync's own
    /// doc comment, "the per-card confirmed state arrives later via bag:state's update push" — so
    /// unlike ProcessPocketViewUI this doesn't commit anything to the shared desk itself;
    /// _pendingDepositCards stays set, and CommitConfirmedDeposits (off HandleBagCardDataChanged,
    /// i.e. CardDataCache.OnBagCardDataChanged) is what actually reacts once bag:state confirms
    /// each mint as available.
    /// </summary>
    public void HandleBagDeposit(BagDepositResponse payload, TransferProgressContentUI transferProgressUI)
    {
        if (payload == null) return;

        bool mine = _awaitingDepositResponse;
        _awaitingDepositResponse = false;

        TransferSubmitFlow.HandleBagDepositResponse(
            payload, "TableCardViewUI", transferProgressUI,
            onErrorCleanup: mine ? () => DropSkippedPendingDeposits(_pendingDepositCards?.Select(card => card.TokenId).ToList()) : null,
            onFailure: mine ? (_ => DropSkippedPendingDeposits(payload.Operation?.Items?.Select(item => item.Mint))) : null,
            onAnySkipped: mine ? DropSkippedPendingDeposits : null,
            onSuccess: mine ? (_ => OnDepositSucceeded?.Invoke()) : null);
    }

    /// <summary>
    /// Immediately drops any _pendingDepositCards entry whose mint is in mints — these were never
    /// actually submitted on-chain (declined sign prompt, or never reached because an earlier
    /// item in the same batch hit a real Build/Send/Rejected failure), so no future bag:state
    /// push will ever confirm them as available; there's no reason to keep checking for them on
    /// every push indefinitely (see CommitConfirmedDeposits). Unstages (unchecks, drops from
    /// _selectedCards) rather than leaving them checked with no path to ever landing on the
    /// shared desk.
    /// </summary>
    private void DropSkippedPendingDeposits(IEnumerable<string> mints)
    {
        if (_pendingDepositCards == null || _pendingDepositCards.Count == 0 || mints == null) return;

        var skipped = new HashSet<string>(mints);
        if (skipped.Count == 0) return;

        for (int i = _pendingDepositCards.Count - 1; i >= 0; i--)
        {
            var card = _pendingDepositCards[i];
            if (card == null || !skipped.Contains(card.TokenId)) continue;

            _pendingDepositCards.RemoveAt(i);

            if (!_selectedCards.Remove(card)) continue;
            var tile = _activeTiles.Find(t => t.Data == card);
            if (tile != null) tile.SetChecked(false);
        }
    }

    /// <summary>
    /// Checks bag:state's freshly-pushed BagCardData (see HandleBagCardDataChanged) against
    /// _pendingDepositCards — the batch HandleAddToDeskClicked sent to bag:deposit — and pushes
    /// onto the shared desk whatever of it has actually landed there with an available status
    /// (null/empty/"available", same convention as HandleTileClicked's own guard), re-checking
    /// CanSelectMore before each in captured order so a slot filled earlier in this same batch is
    /// accounted for. Matches by TokenId rather than trusting CardDataCache's instance-reuse
    /// behavior (see MapBagCards) to hold for every caller. A card not yet confirmed here is left
    /// in _pendingDepositCards for the next push to check again. Does NOT gate on
    /// _selectedCards still containing the card — a depositing card stays on WalletCardData with
    /// its "pending_deposit" status while in flight (see CardDataCache.SetBagCardData) and
    /// only actually leaves it once this same push confirms "available", at which point SetData's
    /// own cleanup (DropSelection) removes it from _selectedCards as a side effect of the
    /// deposit's own progress — that's indistinguishable from a real user walk-away if checked
    /// here, and would always lose since it fires on every successful deposit. "User walked
    /// away" is instead handled explicitly at the point of user action —
    /// see HandleTileClicked/ClearSelection/DeselectCard each dropping the card from
    /// _pendingDepositCards directly when unstaging one that's still pending. Whatever doesn't
    /// fit once CanSelectMore says there's no more room is unstaged instead (unchecked, dropped
    /// from _selectedCards) rather than left committed with no room — it's still sitting in the
    /// bag, just not on this table, so picking it up again means the Bag tab once room frees up.
    /// </summary>
    private void CommitConfirmedDeposits(List<CardTileData> bagCards)
    {
        if (_pendingDepositCards == null || _pendingDepositCards.Count == 0) return;

        var availableMints = new HashSet<string>((bagCards ?? EmptyCardList)
            .Where(card => card != null && (string.IsNullOrEmpty(card.Status) || card.Status == "available"))
            .Select(card => card.TokenId));

        for (int i = _pendingDepositCards.Count - 1; i >= 0; i--)
        {
            var card = _pendingDepositCards[i];
            if (card == null || !availableMints.Contains(card.TokenId)) continue;

            _pendingDepositCards.RemoveAt(i);

            if (CanSelectMore != null && !CanSelectMore(card))
            {
                _selectedCards.Remove(card);
                var tile = _activeTiles.Find(t => t.Data == card);
                if (tile != null) tile.SetChecked(false);
                continue;
            }

            _committedCards.Add(card);
            OnCardToggled?.Invoke(card, true);
        }
    }

    /// <summary>0 = newest first (Year), 1 = Insured Value low to high, 2 = Insured Value high to low — see SetData/FilterHelper.SortCards.</summary>
    private void HandleSortChanged(int index) => SetData();

    /// <summary>0 = All, n = the nth distinct category found in this instance's own GetCardData() — see SetData/FilterHelper.FilterByCategory.</summary>
    private void HandleCategoryChanged(int index) => SetData();
}