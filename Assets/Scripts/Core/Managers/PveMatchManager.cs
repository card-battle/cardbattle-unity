using System;
using Newtonsoft.Json;
using AGame.Core;

/// <summary>
/// Owns the PvE in-match socket concern — pve:game's subscribe/unsubscribe contract once a Quick
/// Play match has actually joined on-chain — mirrors MatchManager's shape for the PvP equivalent.
///
/// Plain AGame.Core.Singleton (not SingletonMono), same reasoning as MatchManager/VaultManager:
/// only ever used while a PvE battle screen is open, so no MonoBehaviour/DontDestroyOnLoad object
/// is needed. Initialize()/Shutdown() are explicit instance methods guarded by _started, called
/// from whichever script owns entering/leaving the PvE battle screen (mirrors
/// GameScene.Start()/OnDestroy()'s MatchManager calls) — not some UI component's Awake().
///
/// Unlike MatchManager (game:state keys subscribe by tableId/gameId), pve:game's own
/// PveGameSubscribeRequest takes no id at all — subscribe is owner-only (PR #90), the server
/// resolves the caller's own active match from their JWT, so this class sends a bare {action} on
/// both subscribe and unsubscribe. gameId is still required by Initialize() (as the signal a
/// match is actually ready to subscribe to), and kept in sync with whatever pve:game's own pushes
/// carry afterward, in case a caller needs it (e.g. for logging/telemetry parity with
/// MatchManager). Subscribing no longer gets a separate {type:"subscribed"} ack (PR #90 removed
/// it) — the subscribe response IS a {type:"state"} full snapshot, which HandlePveGame's own
/// generic "any push with a GameId updates _gameId" handling already covers with no special-casing
/// needed here.
///
/// pve:error is NOT listened to here — unlike game:error (game:state's own dedicated error
/// channel), every pve:* handler including pve:game shares the one pve:error channel VaultManager
/// already owns; a PvE battle-screen coordinator should subscribe VaultManager.OnError itself
/// while active (see QuickTableViewUI.HandlePveError for the established toast pattern), not
/// duplicate that listening here.
/// </summary>
public class PveMatchManager : Singleton<PveMatchManager>
{
    private string _gameId;
    private bool _started;

    /// <summary>Latest pve:game snapshot (type=="state") — a PveBattleUI-equivalent consumer can read this directly instead of owning its own copy, mirroring MatchManager.LatestState. Typed as the raw PveGameEvent itself since a "state" push's Status/Phase/UserCardsRaw/etc. are flattened onto that class directly (no separate snapshot type — see its doc comment).</summary>
    public PveGameEvent LatestState { get; private set; }

    /// <summary>
    /// Lets a caller that subscribed to pve:game before this class did (QuickTableGroup2UI's own
    /// early subscribe, sent the moment "joined" lands — see its HandlePveGameEvent doc comment)
    /// hand over the {type:"state"} snapshot that subscribe provokes, instead of it being read and
    /// discarded with nowhere durable to land. This Singleton outlives the QuickPlayScene→GameScene
    /// transition (see class doc comment), so a snapshot captured here survives it; Initialize()
    /// replays it the moment a PveBattleUI-equivalent consumer starts listening, so the battle
    /// screen has data to render immediately even if GameScene's own subscribe (issued fresh by
    /// Initialize(), on a lag of a popup teardown + Addressables preload + scene load behind this
    /// one) comes back GAME_NOT_FOUND because the match already reached a terminal state in that
    /// gap. Ignored once a real match is _started here: that means Initialize() already ran and
    /// HandlePveGame is the live, authoritative source for LatestState — a late/stray early-state
    /// call at that point would only overwrite it with a stale snapshot.
    /// </summary>
    public void CaptureEarlyState(PveGameEvent evt)
    {
        if (_started || evt?.Type != "state" || string.IsNullOrEmpty(evt.GameId)) return;

        GameLog.Log($"[PveMatchManager] Captured an early {SocketEvents.PveGame} state snapshot (gameId={evt.GameId}) ahead of Initialize().");
        _gameId = evt.GameId;
        LatestState = evt;
    }

    /// <summary>The internal id this session was Initialize()'d with, kept in sync with whatever pve:game's own pushes carry afterward.</summary>
    public string GameId => _gameId;

    /// <summary>Raw passthrough for every pve:game push — PveGameEvent multiplexes 8 payload shapes onto one event name, so subscribers must branch on Type themselves (see PveGameEvent's doc comment).</summary>
    public event Action<PveGameEvent> OnPveGameEvent;

    /// <summary>Wires the pve:game listener and sends its subscribe. No-ops if already started or if gameId is missing.</summary>
    public void Initialize(string gameId)
    {
        // Every early-out below logs. This is the one link between "GameScene started a PvE match"
        // and "pve:game data arrives", and it used to fail completely silently — a battle screen
        // with no data looked identical whether the subscribe was skipped, deferred, or answered
        // with an error nobody was listening for.
        //
        // Checked before the stale-session branch below, not after: a call with no gameId has
        // nothing to subscribe to either way, and must not be read as "a different match than the
        // live one" and tear that live one down.
        if (string.IsNullOrEmpty(gameId))
        {
            GameLog.LogWarning($"[PveMatchManager] Initialize called with no gameId — {SocketEvents.PveGame} not subscribed.");
            return;
        }

        if (_started)
        {
            if (_gameId == gameId)
            {
                GameLog.Log($"[PveMatchManager] Initialize({gameId}) — already subscribed to this match, nothing to do.");
                return;
            }

            // A previous match's screen never ran StopMatch (GameScene.OnDestroy can't reach a
            // PveBattleUI that Unity already destroyed — destruction order within an unloading
            // scene isn't defined, and a destroyed component compares equal to null, so that
            // call is silently skipped). This Singleton outlives the scene, so _started would
            // stay true forever and every later match would be ignored here and show an empty
            // battle screen. Tear the stale session down and subscribe to the real one instead.
            GameLog.LogWarning(
                $"[PveMatchManager] Initialize({gameId}) found a stale session for gameId={_gameId} — shutting it down and re-subscribing.");
            Shutdown();
        }

        _gameId = gameId;

        if (!NetworkManager.HasInstance)
        {
            GameLog.LogWarning("[PveMatchManager] No NetworkManager — match data unavailable.");
            return;
        }

        _started = true;
        PveSocketClient.OnPveGame(HandlePveGame);

        // A snapshot CaptureEarlyState already stashed for this exact match — deliver it to
        // whoever just subscribed above (PveBattleUI's own StartMatch always subscribes
        // OnPveGameEvent before calling Initialize) right away, before the fresh subscribe below
        // even goes out. See CaptureEarlyState's own doc comment for why this exists.
        if (LatestState != null && LatestState.GameId == gameId)
        {
            GameLog.Log($"[PveMatchManager] Initialize({gameId}) — replaying the early state snapshot captured before this match started.");
            OnPveGameEvent?.Invoke(LatestState);
        }

        // RegisterSubscription only emits right away when the socket is connected at this exact
        // moment (see its own doc comment) — otherwise the subscribe is merely stored and waits
        // for the next OnConnected replay, which on a slow/backgrounded client can be a long time
        // or never. Both cases are logged so a data-less battle screen says which one it was.
        bool connected = NetworkManager.Instance.IsConnected;
        if (!connected)
            GameLog.LogWarning(
                $"[PveMatchManager] Socket not connected while starting gameId={gameId} — {SocketEvents.PveGame} subscribe deferred to the next reconnect.");

        NetworkManager.Instance.RegisterSubscription(SocketEvents.PveGame, () =>
        {
            GameLog.Log($"[PveMatchManager] {SocketEvents.PveGame} -> subscribe (gameId={_gameId})");
            PveSocketClient.EmitPveGameSubscribe();
        });
    }

    /// <summary>Tears down pve:game's subscribe/unsubscribe contract (an explicit unsubscribe emit, not just dropping the resubscribe-on-reconnect registration), then clears the cached snapshot/ids so a stale one from this match doesn't leak into the next. No-ops if never started.</summary>
    public void Shutdown()
    {
        if (!_started) return;
        _started = false;

        GameLog.Log($"[PveMatchManager] Shutdown — unsubscribing {SocketEvents.PveGame} (gameId={_gameId}).");

        if (NetworkManager.HasInstance)
        {
            NetworkManager.Instance.UnregisterSubscription(SocketEvents.PveGame);
            PveSocketClient.EmitPveGameUnsubscribe();
            NetworkManager.Instance.Off(SocketEvents.PveGame);
        }

        _gameId = null;
        LatestState = null;
    }

    private void HandlePveGame(PveGameEvent evt)
    {
        GameLog.Log($"[PveMatchManager] {SocketEvents.PveGame} <- {JsonConvert.SerializeObject(evt)}");

        if (!string.IsNullOrEmpty(evt?.GameId)) _gameId = evt.GameId;
        if (evt?.Type == "state") LatestState = evt;

        OnPveGameEvent?.Invoke(evt);
    }
}
