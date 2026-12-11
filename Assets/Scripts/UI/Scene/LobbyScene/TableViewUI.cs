using System;
using System.Collections.Generic;
using UnityEngine;
using AGame.Core;

/// <summary>
/// One TabView tab's content in LobbyMainUI — a pooled, scrollable list of LobbyTable
/// rows (mirrors PocketViewUI's card-grid pooling, minus the tab-specific chrome:
/// Sort/Back/Create Table live on LobbyMainUI itself, shared across tabs rather than
/// duplicated per view).
///
/// LobbyMainUI owns the socket subscription/table cache and calls SetData whenever the
/// underlying table list changes — not only on tab switch, since tables push-update
/// live via pvp:table-update regardless of which tab is currently visible, and a tab
/// switch must never reveal stale data.
/// </summary>
public class TableViewUI : MonoBehaviour
{
    [SerializeField] private Transform _content;
    [SerializeField] private LobbyTableUI _lobbyTablePrefab;

    private ObjectPool<LobbyTableUI> _tilePool;
    private readonly List<LobbyTableUI> _activeTiles = new();

    /// <summary>Fires when any active row's Join is clicked, with that row's table data — LobbyMainUI forwards it up further.</summary>
    public event Action<LobbyTableData> OnJoinClicked;

    /// <summary>Fires when any active row is tapped (see LobbyTableUI.OnTableClicked) — LobbyMainUI forwards it up further.</summary>
    public event Action<LobbyTableData> OnTableClicked;

    /// <summary>Fires when any active row's card slot is tapped (see LobbyTableUI.OnCardClicked) — LobbyMainUI forwards it up further to open CardDetailUI.</summary>
    public event Action<CardTileData> OnCardClicked;

    private void Awake()
    {
        if (_lobbyTablePrefab != null && _content != null)
            _tilePool = new ObjectPool<LobbyTableUI>(_lobbyTablePrefab, 0, _content);
    }

    public void SetData(List<LobbyTableData> data)
    {
        if (_tilePool == null || _content == null) return;

        int count = data?.Count ?? 0;

        // Rows are reused in place, not released and re-fetched: this runs on every table push,
        // and ReleaseImages clears each slot's texture before the re-fetch lands, so rebuilding
        // from scratch blinked every card image on the list whenever any one table changed.
        // LobbyTableUI.SetData fully re-renders a reused row (and releases slots it hides), and
        // an unchanged card URL skips its reload (CardTileBase.ApplyUrl).
        for (int i = 0; i < count && i < _activeTiles.Count; i++)
            _activeTiles[i].SetData(data[i]);

        for (int j = _activeTiles.Count - 1; j >= count; j--)
        {
            var tile = _activeTiles[j];
            tile.OnJoinClicked -= HandleTileJoinClicked;
            tile.OnTableClicked -= HandleTileTableClicked;
            tile.OnCardClicked -= HandleTileCardClicked;
            tile.ReleaseImages();
            _tilePool.Release(tile);
            _activeTiles.RemoveAt(j);
        }

        for (int i = _activeTiles.Count; i < count; i++)
        {
            var entry = data[i];
            var tile = _tilePool.Get();
            tile.transform.SetParent(_content, false);
            tile.transform.SetAsLastSibling();
            // Defensive unsubscribe-then-subscribe: a pooled tile may already carry this
            // listener from a previous Get() — same reasoning as TableCardViewUI.SetData.
            tile.OnJoinClicked -= HandleTileJoinClicked;
            tile.OnJoinClicked += HandleTileJoinClicked;
            tile.OnTableClicked -= HandleTileTableClicked;
            tile.OnTableClicked += HandleTileTableClicked;
            tile.OnCardClicked -= HandleTileCardClicked;
            tile.OnCardClicked += HandleTileCardClicked;
            tile.SetData(entry);
            _activeTiles.Add(tile);
        }
    }

    private void HandleTileJoinClicked(LobbyTableData data) => OnJoinClicked?.Invoke(data);
    private void HandleTileTableClicked(LobbyTableData data) => OnTableClicked?.Invoke(data);
    private void HandleTileCardClicked(CardTileData data) => OnCardClicked?.Invoke(data);
}
