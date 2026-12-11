using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using Newtonsoft.Json;
using AGame.Core;
using SceneManager = UnityEngine.SceneManagement.SceneManager;

/// <summary>
/// Owns every Lobby-scene socket concern — previously split across LobbyMainUI (pvp:join-room's
/// subscribe/unsubscribe contract, pvp:table-update/pvp:error listening, and the live table-list
/// cache itself) and CreateTableViewUI (pvp:create-table's one-shot request/response) — so
/// neither UI component wires raw NetworkManager/RoomTableSocketClient calls directly.
///
/// Plain AGame.Core.Singleton (not SingletonMono, unlike BagManager) since everything here is
/// exclusively used by Lobby-scene UI, unlike Bag data which is needed in both Home and Lobby —
/// no MonoBehaviour/DontDestroyOnLoad object is needed. Singleton&lt;T&gt; has no reset/dispose of
/// its own (its instance field is private to the generic base, inaccessible here), so this object
/// itself lives for the app's process lifetime once first touched — but its socket subscriptions
/// still need to start/stop with LobbyScene's own lifecycle (pvp:join-room in particular has a
/// real unsubscribe contract). Initialize()/Shutdown() are explicit instance methods instead of
/// constructor-time setup, guarded by _started so a second Initialize() after a Shutdown() (i.e.
/// a second Lobby visit) correctly re-subscribes even though it's the same underlying instance.
/// Called from LobbyScene.Start()/OnDestroy() — the reliable scene-lifecycle hook, not some UI
/// component's Awake() (see HomeScene.Start()'s equivalent BagManager touch for why that's
/// unreliable).
///
/// Also owns QueueJoin — the "auto pvp:sitdown into a specific table, navigating from Home to
/// Lobby first if needed" pipeline shared by DeepLinkManager (invite links) and BadgeNewGameUI
/// (HomeScene's pvp:new-game toast), so that logic lives in one place instead of each caller
/// reimplementing "wait for Lobby, wait for pvp:join-room's first sync, then decide sitdown vs
/// already-mine".
/// </summary>
public class LobbyManager : Singleton<LobbyManager>
{
    private readonly Dictionary<string, PvpTableState> _tables = new();

    /// <summary>Raw table snapshot keyed by tableId, kept live via pvp:table-update — LobbyMainUI reads this directly instead of owning its own copy.</summary>
    public IReadOnlyDictionary<string, PvpTableState> Tables => _tables;

    /// <summary>Recency order per tableId — index into pvp:join-room's state.Live then state.Waiting (live first) for the initial snapshot, then bumped to a fresh incrementing counter value whenever a pvp:table-update push for that table carries a genuine Status transition (see HandleTableUpdate), so a table that just changed status sorts as newest even if it was seen earlier. A sparse push that merges onto the existing entry without changing Status keeps its original arrival position. TableId is a random UUID with no chronological meaning, so LobbyTableData.Index (sourced from this) is what FilterHelper.SortTables' "newest first" option actually sorts by, not TableId itself.</summary>
    private readonly Dictionary<string, int> _tableOrder = new();

    private int _nextTableIndex;

    // QueueJoin's pending target — shared by DeepLinkManager (invite links) and BadgeNewGameUI
    // (HomeScene's pvp:new-game toast), both of which just want "get the player into this table"
    // without duplicating the wait-for-Lobby/wait-for-first-sync pipeline below. See QueueJoin's
    // own doc comment.
    private string _pendingJoinTableId;

    /// <summary>True while a table id is queued for join but not yet consumed — DeepLinkManager's own SceneManager.sceneLoaded hook reads this to know whether a later-reached Home/Lobby scene should retry QueueJoin for a link that arrived while some other scene (Game/Login/Bootstrap) was active.</summary>
    public bool HasPendingJoin => !string.IsNullOrEmpty(_pendingJoinTableId);

    /// <summary>See HasPendingJoin.</summary>
    public string PendingJoinTableId => _pendingJoinTableId;

    // True once this Lobby visit's pvp:join-room response has actually landed (see
    // HandleJoinRoomState) — QueueJoin only attempts TryConsumePendingJoin immediately while
    // this is true; otherwise it'd risk emitting pvp:sitdown for a table that's already the
    // player's own live match before Tables has synced enough to detect that (see
    // TryConsumePendingJoin's own doc comment). Reset on Shutdown so a stale true from a
    // previous visit doesn't let a fresh visit skip waiting for its own first sync.
    private bool _hasTableSync;

    /// <summary>Looks up a tableId's recency order (see _tableOrder) — -1 if never seen (shouldn't happen for anything currently in Tables).</summary>
    public int GetTableIndex(string tableId) =>
        !string.IsNullOrEmpty(tableId) && _tableOrder.TryGetValue(tableId, out var index) ? index : -1;

    /// <summary>Fires whenever Tables changes (pvp:join-room snapshot, pvp:table-update diff, or Shutdown's clear) — LobbyMainUI refreshes its lists off this instead of handling the raw socket payloads itself.</summary>
    public event Action OnTablesChanged;

    /// <summary>Passthrough for every pvp:table-update push, raw (Change/Table/Reason intact) — see RoomTableSocketClient.OnPvpTableUpdate/HandleTableUpdate. OnTablesChanged alone only tells a consumer the cache changed, not why; JoinTableViewUI needs the "why" (e.g. Change=="standup" — its own seat got released by something other than its own Back-button click) to react while it's open on a specific table.</summary>
    public event Action<PvpTableUpdateEvent> OnTableUpdate;

    /// <summary>Passthrough for pvp:create-table's response — see RoomTableSocketClient.OnPvpCreateTable. CreateTableViewUI keeps its own UI reaction (loading, close-on-success, clear-selection-on-error) subscribed to this.</summary>
    public event Action<PvpCreateTableResponse> OnCreateTableResponse;

    /// <summary>Passthrough for pvp:join-table's response — see RoomTableSocketClient.OnPvpJoinTable. JoinTableViewUI keeps its own UI reaction subscribed to this, mirroring OnCreateTableResponse.</summary>
    public event Action<PvpJoinTableResponse> OnJoinTableResponse;

    /// <summary>Passthrough for pvp:sitdown's response — see RoomTableSocketClient.OnPvpSitdown. LobbySceneUI keeps its own UI reaction (opening JoinTableViewUI off the returned table on "ok") subscribed to this.</summary>
    public event Action<PvpSitdownResponse> OnSitdownResponse;

    /// <summary>Passthrough for pvp:standup's response — see RoomTableSocketClient.OnPvpStandup. LobbySceneUI keeps its own UI reaction (hiding JoinTableViewUI once this actually arrives, not before) subscribed to this.</summary>
    public event Action<PvpSitdownResponse> OnStandupResponse;

    /// <summary>Passthrough for pvp:cancel-table's immediate {type:"prepared", instructions} ack — see RoomTableSocketClient.OnPvpCancelTable. Only the ack; the actual table closure still arrives as a normal pvp:table-update {change:"closed"} through OnTableUpdate/HandleTableUpdate above, once the host signs+broadcasts the ack's stop_table+release_stake instructions on-chain.</summary>
    public event Action<PvpCancelTableResponse> OnCancelTableResponse;

    /// <summary>Passthrough for pvp:error — see RoomTableSocketClient.OnPvpError/HandlePvpError. Some rejections tied to an in-flight pvp:create-table/pvp:join-table prepare (e.g. a value-range violation caught by a server-side revalidation after the initial prepare ack) arrive here instead of on that request's own response event — see PvpErrorPayload.PreparationId's doc comment. LobbySceneUI keeps its own UI reaction (hiding loading, surfacing the message) subscribed to this, since nothing else currently reacts to a pvp:error that arrives mid-flow.</summary>
    public event Action<PvpErrorPayload> OnPvpError;

    /// <summary>
    /// Fired by TryConsumePendingJoin when a queued join (DeepLinkManager's invite links,
    /// BadgeNewGameUI's pvp:new-game toast) resolves to a table the player already has a
    /// reserved-but-not-yet-joined seat on — mirrors LobbySceneUI.HandleTableClicked's own
    /// "seat holder" tap case (open JoinTableViewUI straight off the existing data, no
    /// pvp:sitdown to re-send). LobbySceneUI keeps its own UI reaction (opening JoinTableViewUI)
    /// subscribed to this, the same way it does for OnSitdownResponse's "ok" case.
    /// </summary>
    public event Action<LobbyTableData> OnPendingJoinSeatFound;

    private bool _started;

    /// <summary>Wires every Lobby socket listener and sends pvp:join-room's subscribe. No-ops if already started (idempotent, since LobbyManager itself persists across Lobby visits even though its subscriptions shouldn't).</summary>
    public void Initialize()
    {
        if (_started) return;

        if (!NetworkManager.HasInstance)
        {
            GameLog.LogWarning("[LobbyManager] No NetworkManager — lobby data unavailable.");
            return;
        }

        _started = true;

        RoomTableSocketClient.OnPvpJoinRoom(HandleJoinRoomState);
        NetworkManager.Instance.RegisterSubscription(SocketEvents.PvpJoinRoom, EmitJoinRoomSubscribe);
        RoomTableSocketClient.OnPvpTableUpdate(HandleTableUpdate);
        RoomTableSocketClient.OnPvpError(HandlePvpError);
        RoomTableSocketClient.OnPvpCreateTable(payload => OnCreateTableResponse?.Invoke(payload));
        RoomTableSocketClient.OnPvpJoinTable(payload => OnJoinTableResponse?.Invoke(payload));
        RoomTableSocketClient.OnPvpSitdown(payload => OnSitdownResponse?.Invoke(payload));
        RoomTableSocketClient.OnPvpStandup(payload => OnStandupResponse?.Invoke(payload));
        RoomTableSocketClient.OnPvpCancelTable(payload => OnCancelTableResponse?.Invoke(payload));
    }

    /// <summary>Tears down pvp:join-room's subscribe/unsubscribe contract (mirrors LobbyMainUI's old OnDisable — an explicit unsubscribe emit, not just dropping the resubscribe-on-reconnect registration) and stops listening on the plain request/response events, then clears the cached table list so a stale snapshot from this visit doesn't leak into the next one. No-ops if never started.</summary>
    public void Shutdown()
    {
        if (!_started) return;
        _started = false;

        if (NetworkManager.HasInstance)
        {
            NetworkManager.Instance.UnregisterSubscription(SocketEvents.PvpJoinRoom);
            RoomTableSocketClient.EmitPvpJoinRoomUnsubscribe();
            NetworkManager.Instance.Off(SocketEvents.PvpJoinRoom);
            NetworkManager.Instance.Off(SocketEvents.PvpTableUpdate);
            NetworkManager.Instance.Off(SocketEvents.PvpError);
            NetworkManager.Instance.Off(SocketEvents.PvpCreateTable);
            NetworkManager.Instance.Off(SocketEvents.PvpJoinTable);
            NetworkManager.Instance.Off(SocketEvents.PvpSitdown);
            NetworkManager.Instance.Off(SocketEvents.PvpStandup);
            NetworkManager.Instance.Off(SocketEvents.PvpCancelTable);
        }

        _tables.Clear();
        _tableOrder.Clear();
        _nextTableIndex = 0;
        _hasTableSync = false;
        OnTablesChanged?.Invoke();
    }

    /// <summary>
    /// Queues a table id to auto pvp:sitdown into — the shared pipeline behind both
    /// DeepLinkManager's invite-link handling and BadgeNewGameUI's pvp:new-game toast, neither
    /// of which needs to duplicate "wait for Lobby, wait for pvp:join-room's first sync, then
    /// decide sitdown vs already-mine" itself. If LobbyScene is already active and this visit's
    /// Tables has already synced once, consumes immediately; if it's active but hasn't synced
    /// yet, HandleJoinRoomState drains it the moment that response lands instead. If HomeScene is
    /// active, navigates there first (NavigateToLobby) — the eventual Lobby visit's own
    /// HandleJoinRoomState drains it same as above. Any other active scene (Game, Login,
    /// Bootstrap) just leaves it queued; the caller is responsible for retrying QueueJoin once a
    /// relevant scene is reached later (see DeepLinkManager.HandleSceneLoaded).
    /// </summary>
    public void QueueJoin(string tableId)
    {
        if (string.IsNullOrEmpty(tableId)) return;

        GameLog.Log($"[LobbyManager] Pending join queued for table {tableId}.");
        _pendingJoinTableId = tableId;

        string activeScene = SceneManager.GetActiveScene().name;
        if (activeScene == Constant.LobbyScene)
        {
            if (_hasTableSync) TryConsumePendingJoin();
        }
        else if (activeScene == Constant.HomeScene)
        {
            NavigateToLobby();
        }
    }

    /// <summary>
    /// Drains _pendingJoinTableId once Tables is known to reflect this Lobby visit's actual
    /// state (called from HandleJoinRoomState's tail, and from QueueJoin when that's already
    /// happened). A table already in Tables under the player's own wallet (P1/P2, or a bare
    /// Seat reservation) skips pvp:sitdown — re-reserving a seat that's already theirs would be
    /// pointless — and either jumps straight into GameScene (JumpIntoOwnMatch) if the match is
    /// actually live, or fires OnPendingJoinSeatFound so LobbySceneUI opens JoinTableViewUI off
    /// the existing data for a reserved-but-not-yet-joined seat (mirrors HandleTableClicked's own
    /// seat-holder tap case). Otherwise emits pvp:sitdown the normal way — LobbySceneUI is already
    /// listening for the response (its OnEnable runs before LobbyScene.Start ever does), so
    /// success/failure UI needs no special-casing here.
    /// </summary>
    private void TryConsumePendingJoin()
    {
        if (string.IsNullOrEmpty(_pendingJoinTableId)) return;

        string tableId = _pendingJoinTableId;
        _pendingJoinTableId = null;

        string myWallet = GameManager.HasInstance ? GameManager.Instance.UserProfile?.WalletAddress : null;
        if (_tables.TryGetValue(tableId, out var table))
        {
            var data = LobbyTableData.FromPvpTableState(table, myWallet, GetTableIndex(tableId));
            if (data.IsMine)
            {
                if (data.State == LobbyTableUiState.Live || LobbyTableData.IsMyWallet(data.P1WalletDisplay, myWallet) ||
                    LobbyTableData.IsMyWallet(data.P2WalletDisplay, myWallet))
                    JumpIntoOwnMatch(data);
                else
                {
                    GameLog.Log($"[LobbyManager] Pending table {tableId} is already mine (reserved seat) — opening JoinTableViewUI instead of re-sending {SocketEvents.PvpSitdown}.");
                    OnPendingJoinSeatFound?.Invoke(data);
                }
                return;
            }
        }

        GameLog.Log($"[LobbyManager] {SocketEvents.PvpSitdown} -> tableId={tableId} (pending join)");
        UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "LOADING_JOINING_TABLE", "Joining table..."));
        RoomTableSocketClient.EmitPvpSitdown(tableId);
    }

    private void JumpIntoOwnMatch(LobbyTableData data)
    {
        var lobbyScene = UnityEngine.Object.FindFirstObjectByType<LobbyScene>();
        if (lobbyScene == null)
        {
            GameLog.LogWarning("[LobbyManager] Own live table but no LobbyScene found to navigate from.");
            return;
        }

        GameLog.Log($"[LobbyManager] Pending table {data.TableId} is already mine and live — jumping into GameScene.");
        if (GameManager.HasInstance) GameManager.Instance.SetPendingMatch(data);
        lobbyScene.LoadGame().Forget();
    }

    /// <summary>Reaching Lobby isn't automatic anywhere else in the codebase (HomeScene.LoadLobby is normally only wired to the Arena button), so QueueJoin drives that navigation itself once a pending join exists while sitting on Home.</summary>
    private void NavigateToLobby()
    {
        var homeScene = UnityEngine.Object.FindFirstObjectByType<HomeScene>();
        if (homeScene == null)
        {
            GameLog.LogWarning("[LobbyManager] Pending join but no HomeScene found to navigate from.");
            return;
        }

        GameLog.Log("[LobbyManager] Pending join found on Home — auto-navigating to Lobby.");
        homeScene.LoadLobby().Forget();
    }

    /// <summary>RegisterSubscription's resubscribe action (first connect + every reconnect) — shows loading right as the request goes out, hidden once HandleJoinRoomState's response actually arrives, so entering/reconnecting to the Lobby doesn't show an empty table list for however long pvp:join-room takes to answer.</summary>
    private void EmitJoinRoomSubscribe()
    {
        UIManager.Instance.ShowLoadingLogo();
        RoomTableSocketClient.EmitPvpJoinRoomSubscribe();
    }

    private void HandleJoinRoomState(PvpJoinRoomState state)
    {
        GameLog.Log($"[LobbyManager] {SocketEvents.PvpJoinRoom} <- {JsonConvert.SerializeObject(state)}");
        UIManager.Instance.HideLoading();

        if (state == null) return;

        _tables.Clear();
        _tableOrder.Clear();
        int index = 0;
        if (state.Live != null) index = IngestTables(state.Live, index);
        if (state.Waiting != null) index = IngestTables(state.Waiting, index);

        _nextTableIndex = index;
        _hasTableSync = true;
        OnTablesChanged?.Invoke();
        TryConsumePendingJoin();
    }

    /// <summary>Shared by HandleJoinRoomState's "live" and "waiting" lists — both carry the same PvpTableState shape, just filtered server-side by lifecycle stage. Returns the next arrival-order index.</summary>
    private int IngestTables(List<PvpTableState> tables, int index)
    {
        foreach (var table in tables)
        {
            if (!string.IsNullOrEmpty(table?.TableId))
            {
                _tables[table.TableId] = table;
                _tableOrder[table.TableId] = index;
            }

            index++;
        }

        return index;
    }

    /// <summary>
    /// standup | joined | started | finished | closed | onchain-sync (see
    /// RoomTableSocketModels.cs's doc comment). Only "closed" is treated as a removal
    /// here — "finished" tables are kept so the Ended state can still render — revisit
    /// once a live event sample confirms this is the right split.
    /// </summary>
    private void HandleTableUpdate(PvpTableUpdateEvent evt)
    {
        GameLog.Log($"[LobbyManager] {SocketEvents.PvpTableUpdate} <- {JsonConvert.SerializeObject(evt)}");

        if (evt?.Table == null || string.IsNullOrEmpty(evt.Table.TableId)) return;

        if (evt.Change == "closed")
        {
            _tables.Remove(evt.Table.TableId);
            _tableOrder.Remove(evt.Table.TableId);
        }
        else
        {
            // Merge onto the existing cached entry (if any) rather than replacing it wholesale —
            // see PvpTableState.MergeFrom's own doc comment: a sparse push (e.g. "sitdown", which
            // per Docs/PostmanDoc only re-sends Seat) would otherwise blank out P1/P2/WinChance/etc.
            // from the lobby list's cached table.
            if (_tables.TryGetValue(evt.Table.TableId, out var existing))
            {
                // Bump order on a genuine status transition (e.g. open -> seated), not on every
                // sparse push that merges onto the existing entry without actually changing it —
                // see PvpTableState.Status.
                bool statusChanged = evt.Table.Status != null && existing.Status != evt.Table.Status;
                existing.MergeFrom(evt.Table);
                if (statusChanged) _tableOrder[evt.Table.TableId] = _nextTableIndex++;
            }
            else
            {
                _tables[evt.Table.TableId] = evt.Table;
                _tableOrder[evt.Table.TableId] = _nextTableIndex++;
            }
        }

        OnTablesChanged?.Invoke();
        OnTableUpdate?.Invoke(evt);
    }

    /// <summary>pvp:error — listen-only, shared shape with game:error per SocketEvents.PvpError. Always logged (covers lobby-side failures with no dedicated UI surface, e.g. a rejected subscribe) and also passed through OnPvpError for whichever UI reaction actually applies (see LobbySceneUI.HandlePvpError).</summary>
    private void HandlePvpError(PvpErrorPayload error)
    {
        GameLog.LogError($"[LobbyManager] {SocketEvents.PvpError} <- {JsonConvert.SerializeObject(error)}");
        OnPvpError?.Invoke(error);
    }
}