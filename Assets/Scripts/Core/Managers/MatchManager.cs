using System;
using Newtonsoft.Json;
using AGame.Core;
using UnityEngine;

/// <summary>
/// Owns every Game-scene socket concern — the PvP Match / Gameplay group (PvpMatchSocketClient's
/// game:state subscribe/unsubscribe contract and game:error listening) — mirrors LobbyManager's
/// shape for the Lobby-scene equivalent group.
///
/// Plain AGame.Core.Singleton (not SingletonMono), same reasoning as LobbyManager: everything here
/// is exclusively used while actively in a match, so no MonoBehaviour/DontDestroyOnLoad object is
/// needed. Initialize()/Shutdown() are explicit instance methods instead of constructor-time setup,
/// guarded by _started so a second Initialize() after a Shutdown() (i.e. a second match) correctly
/// re-subscribes even though it's the same underlying instance. Unlike pvp:join-room, game:state's
/// subscribe/unsubscribe is scoped to a specific gameId, so Initialize takes one and Shutdown
/// unsubscribes that same id. Called from whichever scene/flow owns entering/leaving a live match
/// (see LobbyScene.Start()/OnDestroy()'s equivalent LobbyManager calls) — the reliable
/// scene-lifecycle hook, not some UI component's Awake().
/// </summary>
public class MatchManager : Singleton<MatchManager>
{
    private LobbyTableData _table;

    private string _tableId;
    private string _gameId;
    private bool _started;

    /// <summary>Latest game:state snapshot (type=="state") — GameSceneUI reads this directly instead of owning its own copy, mirroring LobbyManager.Tables. Typed as the raw GameStateEvent itself since a "state" push's Mode/Status/Players/etc. are flattened onto that class directly (no separate snapshot type — see its doc comment).</summary>
    public GameStateEvent LatestState { get; private set; }

    /// <summary>The LobbyTableData/tableId/gameId this session was Initialize()'d with — available synchronously from GameScene.Start(), before game:state's first "state" push.</summary>
    public LobbyTableData Table => _table;

    public string TableId => _tableId;

    public string GameId => _gameId;

    /// <summary>Raw passthrough for every game:state push — GameS1tateEvent multiplexes 6 payload shapes onto one event name, so subscribers must branch on Type themselves (see GameStateEvent's doc comment).</summary>
    public event Action<GameStateEvent> OnGameStateEvent;

    /// <summary>Passthrough for game:error — see PvpMatchSocketClient.OnGameError.</summary>
    public event Action<PvpErrorPayload> OnGameError;

    /// <summary>Fired once Initialize() has successfully wired the game:state subscription, carrying the same LobbyTableData it was called with — lets GameSceneUI populate the pre-match board synchronously instead of waiting on game:state's first (async, possibly-never-arriving) "state" push.</summary>
    public event Action<LobbyTableData> OnInitialized;

    /// <summary>Wires the Game-scene socket listeners and sends game:state's subscribe for gameId. A call naming a different table than the one currently subscribed tears the stale one down first (see below); re-calling for the same table no-ops.</summary>
    public void Initialize(LobbyTableData table)
    {
        string incomingTableId = table?.TableId;
        // Same order as PveMatchManager: nothing to subscribe to, and an empty id must not be read
        // as "a different match" and tear the live session down below.
        if (string.IsNullOrEmpty(incomingTableId))
        {
            GameLog.LogWarning($"[MatchManager] Initialize called with no tableId — {SocketEvents.GameState} not subscribed.");
            return;
        }

        if (_started)
        {
            if (_tableId == incomingTableId)
            {
                GameLog.Log($"[MatchManager] Initialize({incomingTableId}) — already subscribed to this match, nothing to do.");
                return;
            }

            // A previous match's screen never ran StopMatch (GameScene.OnDestroy can't reach a
            // PvpBattleUI that Unity already destroyed — destruction order within an unloading
            // scene isn't defined, and a destroyed component compares equal to null, so that call
            // is silently skipped). This Singleton outlives the scene, so _started would stay true
            // forever: every later match would return here without wiring anything or firing
            // OnInitialized, leaving an empty battle screen, while the dead match's
            // RegisterSubscription kept replaying its own subscribe on every reconnect. Same
            // failure PveMatchManager.Initialize guards against — see its own comment.
            GameLog.LogWarning(
                $"[MatchManager] Initialize({incomingTableId}) found a stale session for tableId={_tableId} — shutting it down and re-subscribing.");
            Shutdown();
        }

        _table = table;
        _tableId = table?.TableId;
        _gameId = table?.MatchId;

        OnInitialized?.Invoke(table);

        if (!NetworkManager.HasInstance)
        {
            GameLog.LogWarning("[MatchManager] No NetworkManager — match data unavailable.");
            return;
        }

        _started = true;
        PvpMatchSocketClient.OnGameState(HandleGameState);

        // RegisterSubscription only emits right away when the socket is connected at this exact
        // moment (see its own doc comment) — otherwise the subscribe waits for the next
        // OnConnected replay. Logged either way, so a data-less battle screen says which it was.
        if (!NetworkManager.Instance.IsConnected)
            GameLog.LogWarning(
                $"[MatchManager] Socket not connected while starting tableId={_tableId} — {SocketEvents.GameState} subscribe deferred to the next reconnect.");

        NetworkManager.Instance.RegisterSubscription(SocketEvents.GameState, () =>
        {
            GameLog.Log($"[MatchManager] {SocketEvents.GameState} -> subscribe (tableId={_tableId})");
            PvpMatchSocketClient.EmitGameStateSubscribe(_tableId);
        });
        PvpMatchSocketClient.OnGameError(HandleGameError);
    }

    /// <summary>Tears down game:state's subscribe/unsubscribe contract (an explicit unsubscribe emit, not just dropping the resubscribe-on-reconnect registration) and stops listening on game:error, then clears the cached snapshot so a stale one from this match doesn't leak into the next. No-ops if never started.</summary>
    public void Shutdown()
    {
        if (!_started) return;
        _started = false;

        GameLog.Log($"[MatchManager] Shutdown — unsubscribing {SocketEvents.GameState} (tableId={_tableId}, gameId={_gameId}).");

        if (NetworkManager.HasInstance)
        {
            NetworkManager.Instance.UnregisterSubscription(SocketEvents.GameState);
            // The room game:state actually joined is the one Initialize() subscribed with -
            // _tableId (see its own doc comment: GameScene.Start() only ever has the table id,
            // never the real game id, at subscribe time) - and that never changes mid-match, so
            // unsubscribe has to name that same room. _gameId (tracked in HandleGameState below)
            // is informational only, learned from later push payloads; passing it here would
            // target a room this socket was never actually a member of, silently leaving the
            // real subscription behind.
            PvpMatchSocketClient.EmitGameStateUnsubscribe(_tableId);
            NetworkManager.Instance.Off(SocketEvents.GameState);
            NetworkManager.Instance.Off(SocketEvents.GameError);
        }

        _gameId = null;
        LatestState = null;
    }

    private void HandleGameState(GameStateEvent evt)
    {
        GameLog.Log($"[MatchManager] {SocketEvents.GameState} <- {JsonConvert.SerializeObject(evt)}");

        // Every Type except "unsubscribed" carries the real gameId (see GameStateEvent's own doc
        // comment) — Initialize() only ever has _tableId to subscribe with (see its own doc
        // comment), so this is the sole place _gameId ever gets populated, mirroring
        // PveMatchManager.HandlePveGame's identical "any push with a GameId updates _gameId".
        // Informational only (logging, the public GameId property) — the game:state room itself
        // stays keyed by _tableId for the whole match, see Shutdown's own comment.
        if (!string.IsNullOrEmpty(evt?.GameId)) _gameId = evt.GameId;

        if (evt?.Type == "state") LatestState = evt;

        OnGameStateEvent?.Invoke(evt);
    }

    private void HandleGameError(PvpErrorPayload error)
    {
        GameLog.LogError($"[MatchManager] {SocketEvents.GameError} <- {JsonConvert.SerializeObject(error)}");
        OnGameError?.Invoke(error);
    }
}