using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using AGame.Core;

/// <summary>
/// LobbyMain screen — top carousel (structural only, see CarouselPager), Open Tables /
/// My Tables tabs switched via TabView (mirrors PocketPopup's shell/TabView shape),
/// each tab's pooled table list owned by its own TableViewUI. Doesn't own any pvp:join-room/
/// pvp:table-update/pvp:error socket wiring itself — LobbyManager (a session-scoped-to-Lobby
/// singleton, started/stopped by LobbyScene.Start/OnDestroy) owns that plus the live table-list
/// cache, and this class just reads LobbyManager.Tables and reacts to OnTablesChanged.
///
/// "My Tables" is a client-side filter (does GameManager.UserProfile's wallet match
/// either seat on the table?) — no dedicated "my tables" socket filter exists in the
/// confirmed contract, see LobbyTableData.FromPvpTableState.
///
/// Unlike PocketPopup's tabs (which only refresh on tab switch, via TabView.OnTabChanged),
/// both TableViewUIs here are kept up to date on every table-list change regardless of
/// which tab is active — table data pushes live via socket independent of what the user
/// is looking at, so a tab switch must never reveal stale data.
///
/// Sort (the dropdown) only re-orders Open Tables/My Tables, not the Live/Ended carousel —
/// that's a highlight reel with no user-facing sort control — via FilterHelper.SortTables:
/// 0 = newest first (by LobbyTableData.Index, LobbyManager's recency order — see its doc
/// comment), 1 = total card value low to high, 2 = total card value high to low — see
/// RefreshLists. The carousel is still always led by the most recently updated table (also
/// via SortTables' 0 case, just without exposing a dropdown for it) rather than raw
/// dictionary-enumeration order — see RefreshCarousel.
/// _sortDropdown is a single shared control (one Sort UI, not duplicated per tab), but each
/// tab keeps its own selection rather than sharing one value — see _openSortIndex/
/// _myTablesSortIndex, HandleSortChanged (writes whichever tab is currently active) and
/// HandleTabChanged (re-displays the newly active tab's own stored value on switch, via
/// SetValueWithoutNotify so that redisplay doesn't itself trigger another sort/refresh).
/// </summary>
public class LobbyMainUI : MonoBehaviour
{
    [SerializeField] private TextMeshProUGUI _textCarouselNone;
    [SerializeField] private CarouselPager _tableCarouselPager;
    [SerializeField] private LobbyTableUI _carouselTablePrefab;

    // TabView's tab order — index 0 must be Open Tables, index 1 My Tables, matching whatever
    // the Inspector-wired Tab list on _tabView puts in that order.
    private const int OpenTablesTabIndex = 0;
    private const int MyTablesTabIndex = 1;

    [SerializeField] private TMP_Dropdown _sortDropdown;

    [SerializeField] private TabView _tabView;
    [SerializeField] private TableViewUI _openTablesView;
    [SerializeField] private TableViewUI _myTablesView;

    [SerializeField] private Button _backButton;
    [SerializeField] private Button _createTableButton;

    /// <summary>Fires when the Back button is clicked — LobbySceneUI listens to this to return to HomeScene (see LobbyScene.LoadHome), same shape as PocketViewUI.OnBackClicked.</summary>
    public event Action OnBackClicked;

    /// <summary>Fires when the Create Table button is clicked — LobbySceneUI listens to this to show CreateTableViewUI.</summary>
    public event Action OnCreateTableClicked;

    /// <summary>Fires when Join is clicked on an Open Tables row, with that row's table data — LobbySceneUI listens to this to show JoinTableViewUI. Only forwarded from _openTablesView: My Tables rows are always IsMine, so their Join button (which needs an open, not-mine seat) never shows.</summary>
    public event Action<LobbyTableData> OnJoinClicked;

    /// <summary>Fires when any tile is tapped — Open Tables, My Tables, or the carousel, any state/ownership (see LobbyTableUI.OnTableClicked) — LobbySceneUI decides what that means (e.g. opening GameScene for a live match).</summary>
    public event Action<LobbyTableData> OnTableClicked;

    /// <summary>Fires when any tile's card slot is tapped — Open Tables, My Tables, or the carousel (see LobbyTableUI.OnCardClicked) — LobbySceneUI opens CardDetailUI off it, same "tap a tile to inspect it" pattern as BattleMainUI.OnCardClicked.</summary>
    public event Action<CardTileData> OnCardClicked;

    /// <summary>Switches to the My Tables tab — called by LobbySceneUI after CreateTableViewUI's OnTableCreated fires, so the host immediately sees their new table instead of staying on Open Tables.</summary>
    public void SelectMyTablesTab() => _tabView?.SelectTab(MyTablesTabIndex);

    // Carousel tiles are pooled here (not inside CarouselPager, which doesn't know what
    // a "page" is) and parented under this GameObject while inactive/pooled — AddItem
    // reparents them into the carousel's Content once handed a live tile.
    private ObjectPool<LobbyTableUI> _carouselPool;
    private readonly List<LobbyTableUI> _activeCarouselTiles = new();

    // Per-tab sort selection — _sortDropdown itself is shared/single, but Open Tables and My
    // Tables each remember their own choice instead of both following whatever the other last
    // picked (see HandleSortChanged/HandleTabChanged).
    private int _openSortIndex;
    private int _myTablesSortIndex;

    private void Awake()
    {
        if (_carouselTablePrefab != null)
            _carouselPool = new ObjectPool<LobbyTableUI>(_carouselTablePrefab, 0, transform);
        FilterHelper.PopulateSortDropdown(_sortDropdown);
    }

    private void OnEnable()
    {
        if (_sortDropdown != null) _sortDropdown.onValueChanged.AddListener(HandleSortChanged);
        if (_backButton != null) _backButton.onClick.AddListener(HandleBackClicked);
        if (_createTableButton != null) _createTableButton.onClick.AddListener(HandleCreateTableClicked);
        if (_openTablesView != null)
        {
            _openTablesView.OnJoinClicked += HandleOpenTablesJoinClicked;
            _openTablesView.OnTableClicked += HandleTableClicked;
            _openTablesView.OnCardClicked += HandleCardClicked;
        }

        if (_myTablesView != null)
        {
            _myTablesView.OnTableClicked += HandleTableClicked;
            _myTablesView.OnCardClicked += HandleCardClicked;
        }

        if (_tabView != null)
        {
            _tabView.OnTabChanged += HandleTabChanged;
            _tabView.SelectTab(OpenTablesTabIndex);
        }

        LobbyManager.Instance.OnTablesChanged += RefreshLists;
        RefreshLists();
    }

    private void OnDisable()
    {
        if (_sortDropdown != null) _sortDropdown.onValueChanged.RemoveListener(HandleSortChanged);
        if (_backButton != null) _backButton.onClick.RemoveListener(HandleBackClicked);
        if (_createTableButton != null) _createTableButton.onClick.RemoveListener(HandleCreateTableClicked);
        if (_openTablesView != null)
        {
            _openTablesView.OnJoinClicked -= HandleOpenTablesJoinClicked;
            _openTablesView.OnTableClicked -= HandleTableClicked;
            _openTablesView.OnCardClicked -= HandleCardClicked;
        }

        if (_myTablesView != null)
        {
            _myTablesView.OnTableClicked -= HandleTableClicked;
            _myTablesView.OnCardClicked -= HandleCardClicked;
        }

        if (_tabView != null) _tabView.OnTabChanged -= HandleTabChanged;

        LobbyManager.Instance.OnTablesChanged -= RefreshLists;
    }

    private void RefreshLists()
    {
        string myWallet = GameManager.HasInstance ? GameManager.Instance.UserProfile?.WalletAddress : null;

        var carouselData = new List<LobbyTableData>();
        var openData = new List<LobbyTableData>();
        var myData = new List<LobbyTableData>();

        foreach (var table in LobbyManager.Instance.Tables.Values)
        {
            var data = LobbyTableData.FromPvpTableState(table, myWallet, LobbyManager.Instance.GetTableIndex(table?.TableId));
            // None (cancelled/closed — see LobbyTableData.ResolveUiState) is deliberately not
            // shown anywhere in the Lobby, mine or not — skip before any of carousel/open/my
            // even gets a chance to pick it up.
            if (data == null || data.State == LobbyTableUiState.None) continue;

            if (data.State == LobbyTableUiState.Live || data.State == LobbyTableUiState.Ended)
                carouselData.Add(data);
            else if ((data.State == LobbyTableUiState.Waiting || data.State == LobbyTableUiState.Preparing))
                openData.Add(data);
            if (LobbyTableData.IsMyWallet(data.P1WalletDisplay, myWallet)) myData.Add(data);
        }

        // Open Tables shows every Waiting/Preparing table regardless of owner (LobbyTableUI itself
        // hides the Join button on IsMine rows — see showOpenSeat) — Live/Ended tables move to the
        // carousel instead, not the tab list. My Tables is host-only (P1 is me), any status — unlike
        // IsMine (used elsewhere for Join-button visibility etc.), which also covers P2/Seat.
        // Each tab sorts by its own stored index (see _openSortIndex/_myTablesSortIndex), not a
        // single value shared across both.
        if (_openTablesView != null) _openTablesView.SetData(FilterHelper.SortTables(openData, _openSortIndex));
        if (_myTablesView != null) _myTablesView.SetData(FilterHelper.SortTables(myData, _myTablesSortIndex));

        // Not user-sortable (no dropdown for the carousel), but still led by the most recently
        // updated table rather than dictionary-enumeration order — reuses FilterHelper.SortTables'
        // 0 = newest-first case rather than duplicating that ordering here.
        RefreshCarousel(FilterHelper.SortTables(carouselData, 0));
    }

    /// <summary>Renders the carousel from data already filtered to Live/Ended by RefreshLists, newest-updated first — Waiting/Preparing tables belong in the tab lists, not the highlight banner.</summary>
    private void RefreshCarousel(List<LobbyTableData> data)
    {
        if (_carouselPool == null || _tableCarouselPager == null) return;

        int count = data?.Count ?? 0;

        // Pages reused in place (same reasoning as TableViewUI.SetData — a full release/re-Get
        // blinked every card image on every table push). Reused pages keep their Content sibling
        // order, and new ones are appended after them via AddItem, so page order follows data.
        for (int i = 0; i < count && i < _activeCarouselTiles.Count; i++)
            _activeCarouselTiles[i].SetData(data[i]);

        for (int j = _activeCarouselTiles.Count - 1; j >= count; j--)
        {
            var tile = _activeCarouselTiles[j];
            tile.OnTableClicked -= HandleTableClicked;
            tile.OnCardClicked -= HandleCardClicked;
            tile.ReleaseImages();
            _carouselPool.Release(tile);
            _activeCarouselTiles.RemoveAt(j);
        }

        for (int i = _activeCarouselTiles.Count; i < count; i++)
        {
            var entry = data[i];
            var tile = _carouselPool.Get();
            // Defensive unsubscribe-then-subscribe: a pooled tile may already carry this
            // listener from a previous Get() — same reasoning as TableViewUI.SetData.
            tile.OnTableClicked -= HandleTableClicked;
            tile.OnTableClicked += HandleTableClicked;
            tile.OnCardClicked -= HandleCardClicked;
            tile.OnCardClicked += HandleCardClicked;
            tile.SetData(entry);
            _tableCarouselPager.AddItem((RectTransform)tile.transform);
            _activeCarouselTiles.Add(tile);
        }

        // Keeps the player's page and the dots in sync across the rebuild (see Refresh) — this
        // runs on every OnTablesChanged, not just when the carousel first opens.
        _tableCarouselPager.Refresh();

        if (_textCarouselNone != null) _textCarouselNone.gameObject.SetActive(_activeCarouselTiles.Count == 0);
    }

    /// <summary>Records index against whichever tab is currently active (_sortDropdown is shared, but each tab keeps its own selection — see class doc comment) and re-sorts. 0 = newest first (LobbyTableData.Index), 1 = total card value low to high, 2 = total card value high to low — see FilterHelper.SortTables.</summary>
    private void HandleSortChanged(int index)
    {
        if (_tabView != null && _tabView.CurrentIndex == MyTablesTabIndex) _myTablesSortIndex = index;
        else _openSortIndex = index;

        RefreshLists();
    }

    /// <summary>Redisplays _sortDropdown's value to match the tab that just became active (SetValueWithoutNotify — this is just re-showing already-applied state, not a new user choice, so it must not itself trigger HandleSortChanged/another RefreshLists).</summary>
    private void HandleTabChanged(int index) =>
        _sortDropdown?.SetValueWithoutNotify(index == MyTablesTabIndex ? _myTablesSortIndex : _openSortIndex);

    private void HandleBackClicked() => OnBackClicked?.Invoke();

    private void HandleCreateTableClicked() => OnCreateTableClicked?.Invoke();

    private void HandleOpenTablesJoinClicked(LobbyTableData data) => OnJoinClicked?.Invoke(data);

    private void HandleTableClicked(LobbyTableData data) => OnTableClicked?.Invoke(data);
    private void HandleCardClicked(CardTileData data) => OnCardClicked?.Invoke(data);
}