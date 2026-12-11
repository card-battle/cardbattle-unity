using System;
using System.Collections.Generic;
using System.Linq;
using AGame.Core;
using Cysharp.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Serialization;
using UnityEngine.UI;

/// <summary>
/// Common base for PocketPopup's tab contents (BagViewUI, WalletViewUI) and for
/// ProcessPocketViewUI (a standalone popup, not a PocketPopup tab, but built on the same
/// grid/pool/sort/collection-filter machinery). PocketPopup calls SetData() on whichever tab
/// becomes active (TabView.OnTabChanged), instead of each view refreshing itself off its own
/// OnEnable.
///
/// Fields below are protected, not private: subclasses need direct access to wire their own
/// listeners/data, but nothing outside this hierarchy (e.g. PocketPopup) should reach into
/// them — that's the whole point of pulling them up here instead of leaving them public.
///
/// Card-tile pooling (_cardTilePrefab/_cardGridContent -> _tilePool) and Back button wiring
/// live here since every subclass shares the fields, even though only BagViewUI currently
/// populates a grid — WalletViewUI simply leaves _cardTilePrefab/_cardGridContent unassigned,
/// so the pool never gets created and the default SetData's RebuildCardGrid no-ops for it.
/// Cancel/Confirm/"Selected N Cards" live on ProcessPocketViewUI itself instead, since it's the
/// only subclass that needs them (see ShowCheckboxes below) — BagViewUI/WalletViewUI just
/// browse; picking cards to deposit/withdraw happens in that popup now, not in either tab.
///
/// Wired in Awake/OnDestroy, not OnEnable/OnDisable: this tab's GameObject gets SetActive'd
/// on/off every time TabView switches tabs or PocketPopup reopens, and Awake/OnDestroy only
/// run once per instance, so listeners don't need re-adding on every show (same reasoning as
/// CardTile's pooled-instance wiring). Subclasses overriding Awake/OnDestroy must call
/// base.Awake()/base.OnDestroy() to keep this wiring.
///
/// _cardViewText/_usdcText are both derived straight off RefreshCardGrid's own filtered/sorted
/// result (see UpdateSummaryLabels) — not GetCardData()'s raw list — so picking a specific
/// Collection filter shows that collection's own count and combined InsuredValue rather than
/// the whole tab's. _usdcText no longer reflects an actual USDC balance — it's repurposed as a
/// card-value total, same as CardBarUI's "USDC" chip. GameManager.UsdcBalance/
/// FetchAndCacheUsdcBalance/OnUsdcBalanceChanged have no reader left after this (HomeScene.Start's
/// call is commented out, not removed) — this class no longer subscribes to them.
/// </summary>
public abstract class PocketViewUI : MonoBehaviour
{
    [SerializeField] protected TextMeshProUGUI _cardViewText;
    [SerializeField] protected TextMeshProUGUI _usdcText;
    [SerializeField] protected TMP_Dropdown _sortDropdown;

    [SerializeField] protected TMP_Dropdown _categoryDropdown;
    [SerializeField] protected Transform _cardGridContent;
    [SerializeField] protected GameObject _cardTilePrefab;
    [SerializeField] protected Button _backButton;

    [Tooltip("Shown instead of the card grid whenever the currently filtered/sorted card count is 0.")]
    [SerializeField] protected GameObject _emptyCard;

    [SerializeField] private float _scaleReduce = 0.974f;

    // Pool of card tiles reused across shows instead of Destroy/Instantiate churn — same
    // approach as MyCardPopup._tilePool, just parented under a grid instead of a row. Only
    // ever populated if a subclass actually assigns _cardTilePrefab/_cardGridContent.
    private ObjectPool<CardTile> _tilePool;
    private readonly List<CardTile> _activeTiles = new List<CardTile>();

    // What RebuildCardGrid last actually rendered, paired with each card's Version at that
    // moment — compared against on every call so a tab switch/reopen that didn't change
    // CardDataCache.WalletCardData doesn't pay for a pointless Release/Get churn across every
    // tile. Version (not DeepEqual) is what detects a genuine content change here: since
    // CardTileData.ReuseOrUpdate mutates a reused instance in place rather than replacing it,
    // by the time anything could DeepEqual-compare "before" vs "after" the mutation has
    // already happened — ReferenceEquals would trivially (and wrongly) say nothing changed.
    private List<(CardTileData Card, int Version)> _lastCards;

    /// <summary>Fires when this tab's Back button is clicked — PocketPopup listens to this on both tabs and closes itself (see PocketPopup.Start).</summary>
    public event Action OnBackClicked;

    /// <summary>Fires when a card tile in this tab's grid is tapped — PocketPopup listens to this on both tabs to open CardDetailUI (see PocketPopup.HandleCardTileClicked).</summary>
    public event Action<CardTileData> OnCardTileClicked;

    /// <summary>Whether tiles in this view show their Check/CheckNone checkbox pair at all — false by default (BagViewUI/WalletViewUI just browse, tapping a tile opens CardDetailUI). ProcessPocketViewUI overrides to true: it's exclusively a card-picker, every tile there always shows a checkbox and every tap toggles it instead. Fixed per view (no in-place browse/select toggle exists anymore), so this is a property, not a mutable state.</summary>
    protected virtual bool ShowCheckboxes => false;

    /// <summary>Called by PocketPopup when this tab becomes the active one — refresh whatever this view displays. Default refreshes the card grid; override for anything else (e.g. balance display).</summary>
    protected virtual void Awake()
    {
        var cardTilePrefab = _cardTilePrefab != null ? _cardTilePrefab.GetComponent<CardTile>() : null;
        if (cardTilePrefab != null && _cardGridContent != null)
            _tilePool = new ObjectPool<CardTile>(cardTilePrefab, 0, _cardGridContent);

        if (_backButton != null) _backButton.onClick.AddListener(HandleBackClicked);
        if (_sortDropdown != null) _sortDropdown.onValueChanged.AddListener(HandleSortChanged);
        if (_categoryDropdown != null) _categoryDropdown.onValueChanged.AddListener(HandleCategoryChanged);
        FilterHelper.PopulateSortDropdown(_sortDropdown);
        FilterHelper.PopulateCategoryDropdown(_categoryDropdown, GetCardData());
    }

    // The sort/category dropdown labels are translated once, in Awake — but this view lives for
    // the whole Home visit, while MenuPopup's language picker (Home-only) can switch the locale in
    // the meantime. Relabeling on every enable covers the normal case (the switch happens while
    // PocketPopup is closed, so this is disabled then and re-enables on the next open); the
    // OnLocaleChanged subscription covers a switch while it's actually on screen.
    protected virtual void OnEnable()
    {
        FilterHelper.RelocalizeDropdownLabels(_sortDropdown, _categoryDropdown);
        if (LanguageManager.HasInstance) LanguageManager.Instance.OnLocaleChanged += HandleLocaleChanged;
    }

    protected virtual void OnDisable()
    {
        if (LanguageManager.HasInstance) LanguageManager.Instance.OnLocaleChanged -= HandleLocaleChanged;
    }

    private void HandleLocaleChanged(Locale _) => RelocalizeAfterLocaleChangeAsync().Forget();

    /// <summary>Preloads Common for the new locale first — the synchronous Localized lookup returns
    /// the English fallback while that table is still loading (same as CardBarUI's own handler).</summary>
    private async UniTaskVoid RelocalizeAfterLocaleChangeAsync()
    {
        await LanguageManager.Instance.PreloadTablesAsync(LanguageManager.StringTableId.Common);
        if (this != null && isActiveAndEnabled) FilterHelper.RelocalizeDropdownLabels(_sortDropdown, _categoryDropdown);
    }

    protected virtual void OnDestroy()
    {
        if (_backButton != null) _backButton.onClick.RemoveListener(HandleBackClicked);
        if (_sortDropdown != null) _sortDropdown.onValueChanged.RemoveListener(HandleSortChanged);
        if (_categoryDropdown != null) _categoryDropdown.onValueChanged.RemoveListener(HandleCategoryChanged);
    }

    // Shared, never mutated — avoids allocating a fresh empty list every time a tab has no
    // card data yet, instead of each subclass keeping its own copy of the same fallback.
    protected static readonly List<CardTileData> EmptyCardList = new List<CardTileData>();

    /// <summary>Card data source for this tab — WalletViewUI's default. BagViewUI overrides to read CardDataCache.BagCardData instead.</summary>
    protected virtual List<CardTileData> GetCardData() => CardDataCache.Instance.WalletCardData ?? EmptyCardList;

    public virtual void SetData()
    {
        RefreshCardGrid(GetCardData());
    }

    /// <summary>Fires OnBackClicked by default — override to add tab-specific behavior first, but call base.HandleBackClicked() (or fire OnBackClicked yourself) to keep PocketPopup closing on Back.</summary>
    protected virtual void HandleBackClicked()
    {
        OnBackClicked?.Invoke();
    }

    /// <summary>Resets sort/category dropdowns to their default (index 0) selection — called by PocketPopup.Show so reopening the popup doesn't carry over a stale sort/filter from the previous time it was open. Uses the normal .value setter (not SetValueWithoutNotify): if either dropdown wasn't already at 0, that fires HandleSortChanged/HandleCategoryChanged too, so the grid actually re-sorts/re-filters back to default instead of just the dropdown label resetting.</summary>
    public void ResetFilters()
    {
        if (_sortDropdown != null) _sortDropdown.value = 0;
        if (_categoryDropdown != null) _categoryDropdown.value = 0;
    }

    /// <summary>0 = newest first (Year), 1 = Insured Value low to high, 2 = Insured Value high to low — see RefreshCardGrid. Override only if a tab needs different behavior; both current tabs re-sort GetCardData() as-is.</summary>
    protected virtual void HandleSortChanged(int index)
    {
        RefreshCardGrid(GetCardData());
    }

    /// <summary>0 = All, n = the nth distinct category found in GetCardData() — see RefreshCardGrid/FilterHelper.FilterByCategory/PopulateCategoryDropdown. Override only if a tab needs different behavior; both current tabs re-filter GetCardData() as-is.</summary>
    protected virtual void HandleCategoryChanged(int index)
    {
        RefreshCardGrid(GetCardData());
    }

    private void HandleTileClicked(CardTileData data)
    {
        // Reference-equality match against _activeTiles' cached CardTileData — reliable here
        // since this fires synchronously off the same object CardTile.SetData was last given
        // (see CardTile.Data), never a separately-fetched copy.
        var tile = _activeTiles.Find(t => t.Data == data);
        OnTileClicked(tile, data);
    }

    /// <summary>
    /// Called whenever a tile in this tab's grid is tapped. Default forwards to
    /// OnCardTileClicked (PocketPopup listens to this, to open CardDetailUI) — override to
    /// intercept instead, e.g. ProcessPocketViewUI toggling a checkbox rather than opening the
    /// detail view. tile is the CardTile that fired the click (null only if _activeTiles
    /// somehow didn't contain a match, which shouldn't normally happen).
    /// </summary>
    protected virtual void OnTileClicked(CardTile tile, CardTileData data)
    {
        OnCardTileClicked?.Invoke(data);
    }

    /// <summary>
    /// Filters cards to the category selected in _categoryDropdown (index 0 = "All", index
    /// n = whatever category name _categoryDropdown's own option n currently shows — see
    /// FilterHelper.FilterByCategory; read off the dropdown itself rather than re-derived from
    /// cards, since cards can be a different/later snapshot than whatever PopulateCategoryDropdown
    /// built the dropdown's options from back in Awake), sorts the result per
    /// _sortDropdown's convention (0 = newest first by Year, 1 = Insured Value low to high, 2
    /// = Insured Value high to low), mirrors the result into _cardViewText/_usdcText (see
    /// UpdateSummaryLabels — both reflect the Category filter, e.g. picking a specific
    /// category shows that category's own count/value, not the whole tab's), and rebuilds
    /// the grid with it. This is what SetData/HandleSortChanged/HandleCategoryChanged should
    /// call instead of RebuildCardGrid directly, so changing one dropdown doesn't silently drop
    /// whatever the other one was set to. Never mutates cards itself — filtering/sorting both
    /// work on copies, so the caller's own list (e.g. CardDataCache.WalletCardData) is never
    /// reordered or trimmed out from under anything else reading it.
    /// </summary>
    protected void RefreshCardGrid(List<CardTileData> cards)
    {
        var filtered = FilterHelper.FilterByCategory(cards, _categoryDropdown);

        int sortIndex = _sortDropdown != null ? _sortDropdown.value : 0;
        var sorted = FilterHelper.SortCards(filtered, sortIndex);

        if (_emptyCard != null) _emptyCard.SetActive(sorted.Count == 0);

        UpdateSummaryLabels(sorted);
        RebuildCardGrid(sorted);
    }

    /// <summary>_cardViewText = the currently filtered/sorted list's count; _usdcText = that same list's combined CardDetailData.InsuredValue (this tab's own card total, not an actual USDC balance — same repurposing as CardBarUI's chip, see its class doc comment). Sort never changes either number (it only reorders); only the Collection filter does.</summary>
    private void UpdateSummaryLabels(List<CardTileData> cards)
    {
        if (_cardViewText != null) _cardViewText.text = LanguageManager.Localized(LanguageManager.StringTableId.Common, "CARD_COUNT", $"{cards.Count} Card", cards.Count);

        if (_usdcText != null)
        {
            double totalValue = 0;
            foreach (var card in cards)
                totalValue += FilterHelper.ParseNumeric(card?.CardDetailData?.InsuredValue);
            _usdcText.text = NumberFormat.Shorten((decimal)totalValue);
        }
    }

    /// <summary>Whether data is currently selected — false by default (BagViewUI/WalletViewUI never override this; ShowCheckboxes false means it's never even consulted for them). ProcessPocketViewUI overrides to query its own _selectedCards list, so RebuildCardGrid can keep a tile's checked visual tied to the card's identity instead of whatever tile index it happens to land on after a sort/filter reorder.</summary>
    protected virtual bool IsCardChecked(CardTileData data) => false;

    /// <summary>Called when RebuildCardGrid finds a previously-tracked, currently-checked card that's no longer anywhere in the freshly filtered/sorted list (e.g. a Collection filter now excludes it) — override to drop it from the subclass's own selection list and refresh any "Selected N Cards" display. Not called for cards that are still present but merely moved position; those keep their selection via IsCardChecked instead.</summary>
    protected virtual void OnCardDeselected(CardTileData data) { }

    // Full filtered/sorted list from the previous RebuildCardGrid call — compared against on
    // every call purely to detect a checked card dropping out of the results entirely (see
    // OnCardDeselected above). Deliberately separate from _lastCards: that one tracks what's
    // actually rendered, which GetVisibleCards can window down to a single page for
    // ProcessPocketViewUI, and paging away from a card is not the same as it disappearing from
    // the filtered/sorted results.
    private List<CardTileData> _lastFullCards;

    /// <summary>Which of RefreshCardGrid's filtered/sorted cards actually get rendered as tiles — default is all of them (BagViewUI/WalletViewUI scroll through the full list). ProcessPocketViewUI overrides this to return only the current page's slice instead of scrolling. Runs after the dropped-card check above, so a paginated subclass windowing the list down doesn't get its off-page cards misread as filtered out.</summary>
    protected virtual List<CardTileData> GetVisibleCards(List<CardTileData> cards) => cards;

    protected void RebuildCardGrid(List<CardTileData> cards)
    {
        if (_tilePool == null) return;

        // A sort/filter change can drop a checked card out of the results entirely
        // (Collection filter now excludes it) without it ever going through
        // HandleTileClicked — tell the subclass so its own selection list doesn't go
        // stale. Cards that are still present just moved position, handled below via
        // IsCardChecked instead of being treated as deselected.
        if (_lastFullCards != null)
        {
            var stillPresent = new HashSet<CardTileData>(cards);
            foreach (var previous in _lastFullCards)
            {
                if (previous != null && !stillPresent.Contains(previous) && IsCardChecked(previous))
                    OnCardDeselected(previous);
            }
        }

        _lastFullCards = cards;
        var visible = GetVisibleCards(cards);

        // Reuse already-active tiles in place (SetData directly) instead of releasing
        // everything back to the pool and re-Get()ing — releasing unconditionally would
        // release+re-download every tile's image even for cards that didn't actually change
        // (visible flicker), and doubles pool churn for no reason. Only the count delta
        // touches the pool: extra cards pull from it, excess tiles from a shorter new list
        // go back to it.
        int i = 0;
        for (; i < visible.Count && i < _activeTiles.Count; i++)
        {
            // Same reference and same Version as last render means this exact card hasn't
            // changed since it was last drawn — skip SetData (which unconditionally
            // releases/re-fetches the image) entirely. A different reference at this index
            // (reordered) or a bumped Version (ReuseOrUpdate mutated it in place) both need
            // a fresh SetData call.
            bool unchanged = _lastCards != null && i < _lastCards.Count
                && _lastCards[i].Card == visible[i]
                && (visible[i] == null || visible[i].Version == _lastCards[i].Version);
            if (!unchanged)
                _activeTiles[i].SetData(visible[i], _scaleReduce);

            // Set explicitly every time (not just when SetData ran) — a sort/filter reorder
            // can land a still-selected card on a tile that didn't need a SetData call, or
            // move it off one that did; either way the checkmark should follow the card's
            // own selection state, not whatever the tile happened to show before. SetCheckVisible
            // likewise needs re-applying on every pass, not just when a tile is first pulled from
            // the pool (the second loop below) — BagViewUI flips ShowCheckboxes at runtime
            // (Default vs Withdrawing) without any of its tiles ever leaving _activeTiles, so a
            // reused tile here would otherwise keep whatever checkbox visibility it had the last
            // time it was actually Get() from the pool.
            _activeTiles[i].SetCheckVisible(ShowCheckboxes);
            _activeTiles[i].SetChecked(ShowCheckboxes && IsCardChecked(visible[i]));
            _activeTiles[i].SetState(visible[i]?.Status, visible[i]?.QueueState ?? CardTileQueueState.None);
        }

        for (; i < visible.Count; i++)
        {
            var tile = _tilePool.Get();
            tile.transform.SetAsLastSibling();
            // Defensive unsubscribe-then-subscribe: a pooled tile may already carry this
            // listener from a previous Get() (Release doesn't unsubscribe it), so this
            // guards against a double-fired OnCardTileClicked without needing pool hooks.
            tile.OnClicked -= HandleTileClicked;
            tile.OnClicked += HandleTileClicked;
            tile.SetData(visible[i], _scaleReduce);
            tile.SetCheckVisible(ShowCheckboxes);
            tile.SetChecked(ShowCheckboxes && IsCardChecked(visible[i]));
            tile.SetState(visible[i]?.Status, visible[i]?.QueueState ?? CardTileQueueState.None);
            _activeTiles.Add(tile);
        }

        // (ImageCache LRU eviction).
        for (int j = _activeTiles.Count - 1; j >= visible.Count; j--)
        {
            _activeTiles[j].ReleaseImage();
            _tilePool.Release(_activeTiles[j]);
            _activeTiles.RemoveAt(j);
        }

        _lastCards = visible.Select(c => (c, c?.Version ?? 0)).ToList();
    }
}