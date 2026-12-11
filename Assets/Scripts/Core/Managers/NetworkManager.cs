using System;
using System.Collections.Generic;
using AGame.ContentPipeline;
using Newtonsoft.Json;
using UnityEngine;
using AGame.Core;
using MagitharSocketIO.Runtime;
using MagitharSocketIO.Transport;

/// <summary>
/// Persistent Socket.IO client wrapper. The backend documented in Docs/PostmanDoc speaks
/// Socket.IO, not a raw TCP/WebSocket stream, so this wraps a Socket.IO client instance rather
/// than talking sockets directly.
///
/// Backed by com.magithar.socketio-unity (vendored under Packages/) on every platform. It's
/// tick-driven (no Task/async-based transport, no background threads for the WebGL half — see
/// its EngineIOClient/UnityTickDriver) rather than wrapping System.Net.WebSockets.ClientWebSocket
/// directly the way com.itisnajim.socketiounity (formerly used here for non-WebGL platforms) did —
/// that library never connects under WebGL/IL2CPP (a real OS socket Emscripten's sandbox
/// disallows; confirmed, unresolved upstream issue itisnajim/SocketIOUnity#102), so it's no longer
/// used at all. Non-WebGL platforms (Editor/Android/iOS) get a ClientWebSocket-backed transport
/// written for this project (DesktopWebSocketTransport, in the vendored package) instead of
/// upstream Magithar's own desktop transport — see TransportFactoryHelper.CreateDefault's doc
/// comment for why. It also marshals every event onto the main thread itself
/// (UnityMainThreadDispatcher / UnityTickDriver).
///
/// This is intentionally protocol-agnostic beyond the transport: On()/Emit() hand you the raw
/// JSON payload string of a named event. Parsing/routing by message shape belongs in a separate
/// dispatcher layer built on top of this, not in NetworkManager itself. See
/// Assets/Scripts/Network/Services/SocketEvents.cs for the documented event names.
///
/// For events that need a "subscribe" message re-sent after every reconnect (not just the first
/// Connect()), use RegisterSubscription instead of emitting once in OnEnable — see its doc
/// comment.
///
/// The target URL comes from a shared ServerEnvironmentConfig asset (see
/// Assets/Scripts/Network/Services/ServerEnvironmentConfig.cs) rather than its own
/// Local/Dev/Production fields, since WalletConnect's REST auth calls need to hit the same
/// server — one asset, one Environment dropdown, both readers.
/// </summary>
public class NetworkManager : SingletonMono<NetworkManager>
{
    [Header("Reconnect")] [SerializeField] private int _reconnectionAttempts = 3;

    [Tooltip("Per-attempt connect timeout, in seconds. There's deliberately no exposed " +
        "reconnection-delay setting: MagitharSocketIO's ReconnectConfig already applies its own " +
        "exponential backoff (initialDelay/multiplier/maxDelay) between attempts.")]
    [SerializeField] private int _connectionTimeoutSeconds = 5;

    public event Action OnConnected;
    public event Action<string> OnDisconnected; // reason
    public event Action<string> OnConnectionError; // error message
    public event Action<int> OnReconnectAttempt; // attempt number
    /// <summary>An Emit was dropped — or a RegisterSubscription's immediate subscribe had to be
    /// deferred to the next reconnect — because the socket wasn't connected while a session is
    /// supposed to be live (not before the first Connect(), not after a deliberate Disconnect()
    /// like logout/quit). Arg is the event name (or subscription key). UIManager turns this into
    /// the NETWORK_LOST popup so a player action during the auto-reconnect window isn't silently
    /// lost. Cleanup emits that are meaningless offline use EmitIfConnected instead and never
    /// raise this.</summary>
    public event Action<string> OnEmitDropped;

    // Shared with WalletConnect — both read the same asset off GameManager instead of each
    // holding their own field, so there's only one place to assign it (see GameManager.EnvironmentConfig).
    private ServerConfig _config => GameManager.Instance.EnvironmentConfig;

    public bool IsConnected => _socket != null && _socket.IsConnected;

    /// <summary>True while OnDisconnected is firing from a deliberate Disconnect() call (e.g.
    /// MenuPopup's logout, or OnApplicationQuit) rather than an actual dropped connection.</summary>
    public bool IsIntentionalDisconnect => _intentionalDisconnect;
    public ServerConfig.Environment Environment => _config.ActiveEnvironment;
    public string BaseUrl => _config.Get("ServerUrl");
    public string AvatarUrl => _config.Get("AvatarUrl");

    private SocketIOClient _socket;
    // The auth token baked into _socket's root-namespace CONNECT packet at construction — see
    // EnsureSocket's doc comment for why this can't just be mutated on an existing instance.
    private string _socketAuthToken;
    // Every On() registration made so far, keyed by event name — replayed onto a freshly (re)built
    // _socket (EnsureSocket), and consulted by Off() since Off(name, handler) needs the exact
    // delegate reference rather than a bulk Off(name).
    private readonly Dictionary<string, List<Action<string>>> _handlers = new();

    private string _authToken;
    private bool _intentionalDisconnect;
    private bool _isConnecting;
    private bool _connectRequested;
    // Whether the socket has reached OnConnected at least once since the last public Connect().
    // Until then (LoginScene's initial connect) any socket error is reported as OnConnectionError
    // straight away, so login fails fast instead of waiting out the whole reconnect backoff.
    // After that, a transient error is left to the library's own auto-reconnect and only its
    // "gave up" transition (OnStateChanged → Disconnected) is reported — otherwise a heartbeat
    // timeout or a single failed reconnect attempt would surface as "connection lost" (UIManager's
    // NETWORK_LOST popup) for a blip the library recovers from a second later.
    private bool _hasConnectedSinceConnect;

    // Keyed (conventionally by event name) resubscribe actions for RegisterSubscription —
    // see that method's doc comment.
    private readonly Dictionary<string, Action> _subscriptions = new Dictionary<string, Action>();

    protected override void Awake()
    {
        base.Awake();

        OnConnected += ReplaySubscriptions;

        if (_config == null)
        {
            GameLog.LogError("[NetworkManager] No ServerConfig assigned — cannot resolve a base URL.");
        }
    }

    protected override void OnApplicationQuit()
    {
        base.OnApplicationQuit();
        Disconnect("Application quit");
    }

    protected override void OnDestroy()
    {
        DestroySocket();
        base.OnDestroy();
    }

    /// <summary>
    /// Handing off to an external wallet app (e.g. to sign a Solana tx — see ContractManager.
    /// SubmitDepositAsync/SubmitWithdrawAsync) can background this app long enough for the OS to
    /// sever the WebSocket. The socket library's own Reconnection logic can't notice that while
    /// everything is suspended, so without this the socket would only start reconnecting once
    /// something happens to run after resume — in practice, whatever the next dropped Emit is.
    /// Nudging Connect() here (a no-op if already connected) closes that gap instead.
    /// </summary>
    private void OnApplicationPause(bool pauseStatus)
    {
        if (!pauseStatus) ReconnectIfNeeded();
    }

    private void OnApplicationFocus(bool hasFocus)
    {
        if (hasFocus) ReconnectIfNeeded();
    }

    private void ReconnectIfNeeded()
    {
        // _connectRequested: on Android, GameActivity's own startup sequence fires
        // APP_CMD_RESUME/APP_CMD_GAINED_FOCUS (hence Unity's OnApplicationPause(false)/
        // OnApplicationFocus(true)) during normal cold-boot, before LoginScene ever calls
        // Connect() with a real auth token. Without this guard, that fired a "phantom" no-token
        // Connect() here; LoginScene's real Connect() shortly after then collided with it (see
        // _isConnecting below) and could leave the socket wedged forever. There is nothing to
        // resume if nothing has asked to connect yet.
        //
        // _isConnecting: also skip while a connect attempt is already in flight. Calling Connect()
        // again mid-attempt tears down and restarts the library's internal background retry loop,
        // which can leave the socket wedged with neither OnConnected nor OnConnectionError ever
        // firing again. That stranded LoginScene on "Connecting to server..." forever whenever
        // OnApplicationPause/OnApplicationFocus fired (both commonly fire together on resume)
        // while a Connect() was still pending.
        //
        // State != Disconnected: _isConnecting alone isn't enough — before the first OnConnected,
        // newSocket.OnError clears it on every failed attempt while the library's own
        // ReconnectController may still be retrying, so also defer to the library's state and
        // only step in once it has actually given up.
        if (!_connectRequested || _intentionalDisconnect || IsConnected || _isConnecting || _socket == null) return;
        if (_socket.State != ConnectionState.Disconnected) return;
        GameLog.Log("[NetworkManager] Socket disconnected — reconnecting.");
        _isConnecting = true;
        _socket.Connect(BaseUrl);
    }

    // ---------------- Public API ----------------

    /// <summary>
    /// Restarts a connection the library has given up on (its auto-reconnect is exhausted and it
    /// won't retry by itself) — e.g. UIManager's NETWORK_LOST "Try Again" button. No-op if
    /// connected, already (re)connecting, never connected in the first place, or deliberately
    /// disconnected; see ReconnectIfNeeded for the guards.
    /// </summary>
    public void Reconnect() => ReconnectIfNeeded();

    /// <summary>
    /// Sets the bearer token used to authenticate the Socket.IO connection. Must be called
    /// before Connect() — the docs show this coming from a wallet-signature login step, not
    /// something NetworkManager itself obtains.
    /// </summary>
    public void SetAuthToken(string token)
    {
        _authToken = token;
        // No socket mutation here — EnsureSocket() (called from Connect()) rebuilds the socket
        // from scratch whenever _authToken differs from what's currently baked in.
    }

    /// <summary>
    /// Connects using the currently selected environment's URL (see SetEnvironment),
    /// unless an explicit baseUrl override is passed (e.g. for QA pointing at a
    /// one-off custom server).
    /// </summary>
    public void Connect(string authToken = null)
    {
        if (authToken != null) _authToken = authToken;

        _intentionalDisconnect = false;
        _connectRequested = true;
        _hasConnectedSinceConnect = false;

        EnsureSocket();
        // MagitharSocketIO's Connect(url) has no "already connected" guard — calling it again
        // would flip State to Connecting and get stuck there forever, since the already-open
        // engine's own Connect() early-returns without ever re-firing OnOpen. Guard here instead;
        // this is the same case ReconnectIfNeeded needs (a resume nudge with an unchanged token).
        if (IsConnected)
        {
            _hasConnectedSinceConnect = true;
            return;
        }
        _isConnecting = true;
        _socket.Connect(BaseUrl);
    }

    public void Disconnect(string reason = "Manual disconnect")
    {
        _intentionalDisconnect = true;
        _connectRequested = false;
        _isConnecting = false;
        _socket?.Disconnect();
        OnDisconnected?.Invoke(reason);
    }

    /// <summary>Emits a named event with a raw JSON object payload (e.g. "{\"deskId\":\"...\"}").</summary>
    public void Emit(string eventName, string jsonPayload = "{}")
    {
        if (!IsConnected)
        {
            GameLog.LogWarning($"[NetworkManager] Emit('{eventName}') called while not connected; message dropped.");
            if (_connectRequested && !_intentionalDisconnect) OnEmitDropped?.Invoke(eventName);
            return;
        }

        // JRaw embeds the pre-built JSON text verbatim instead of re-encoding it as a string
        // literal — Emit(object) would otherwise double-quote an already-JSON payload.
        _socket.Emit(eventName, new Newtonsoft.Json.Linq.JRaw(jsonPayload));
    }

    /// <summary>
    /// Registers a listener for a named event; callback receives the raw JSON
    /// payload string of the event's first argument (or "{}" if it has none).
    /// Safe to call before Connect() — the registration is buffered and replayed once the socket
    /// is (re)built on first Connect() — see EnsureSocket.
    /// </summary>
    public void On(string eventName, Action<string> callback)
    {
        if (!_handlers.TryGetValue(eventName, out var list))
        {
            list = new List<Action<string>>();
            _handlers[eventName] = list;
        }
        list.Add(callback);
        _socket?.On(eventName, callback);
    }

    /// <summary>Removes every listener registered for eventName (not just the most recent one).</summary>
    public void Off(string eventName)
    {
        if (_handlers.TryGetValue(eventName, out var list))
        {
            if (_socket != null)
                foreach (var handler in list) _socket.Off(eventName, handler);
            list.Clear();
        }
    }

    /// <summary>
    /// Registers a resubscribe action for an event that needs a "subscribe" message
    /// re-sent after every (re)connect — e.g. ChatSocketClient.EmitGlobalChatSubscribe.
    /// The socket library's own reconnection (see EnsureSocket's ReconnectConfig) re-fires
    /// OnConnected on every reconnect, not just the first Connect(), but a component that
    /// only emits its subscribe once in OnEnable would otherwise never resubscribe after
    /// a dropped connection recovers. Callers register once (conventionally keyed by the
    /// event name) instead of listening for OnConnected themselves: invoked immediately if
    /// already connected (unless invokeImmediately is false — for a caller that already
    /// drives its own initial subscribe elsewhere and only wants the reconnect replay, e.g.
    /// BagManager, which fires its first subscribe from HomeScene.Start() instead), then
    /// automatically replayed on every later OnConnected — including reconnects while some
    /// other scene is active, since this lives on the persistent NetworkManager singleton,
    /// not a scene object — until UnregisterSubscription is called with the same key (do
    /// this in OnDisable/OnDestroy to avoid resubscribing a component that's gone away).
    /// </summary>
    public void RegisterSubscription(string key, Action resubscribe, bool invokeImmediately = true)
    {
        _subscriptions[key] = resubscribe;
        if (invokeImmediately && IsConnected) resubscribe();
        // Deferred to the next OnConnected rather than dropped, but the screen that asked is still
        // left without its data until then — report it like a dropped Emit so entering e.g. the
        // Lobby while offline surfaces NETWORK_LOST instead of an empty table list with no
        // feedback. Arg is the subscription key.
        else if (invokeImmediately && _connectRequested && !_intentionalDisconnect) OnEmitDropped?.Invoke(key);
    }

    public void UnregisterSubscription(string key) => _subscriptions.Remove(key);

    /// <summary>Serializes payload to JSON and emits it. See Assets/Scripts/Network/Models/*SocketModels.cs for the typed shapes.</summary>
    public void Emit<T>(string eventName, T payload) => Emit(eventName, JsonConvert.SerializeObject(payload));

    /// <summary>
    /// Emit, but a silent no-op while not connected — no warning, no OnEmitDropped. For cleanup
    /// messages that have nothing left to do offline: server-side subscriptions/rooms/locks are
    /// tied to the socket connection (or expire on their own), so an unsubscribe sent from scene
    /// teardown while disconnected would otherwise pop NETWORK_LOST over the next scene for a
    /// message that didn't need to arrive.
    /// </summary>
    public void EmitIfConnected<T>(string eventName, T payload)
    {
        if (IsConnected) Emit(eventName, payload);
    }

    /// <summary>
    /// Registers a listener that deserializes the event's JSON payload into T before
    /// invoking callback. Deserialization failures are logged and swallowed rather than
    /// thrown, since this runs inside a Socket.IO callback with no caller to catch it.
    /// </summary>
    public void On<T>(string eventName, Action<T> callback)
    {
        On(eventName, json =>
        {
            T data;
            try
            {
                data = JsonConvert.DeserializeObject<T>(json);
            }
            catch (Exception e)
            {
                GameLog.LogError(
                    $"[NetworkManager] Failed to deserialize '{eventName}' as {typeof(T).Name}: {e.Message}\nPayload: {json}");
                return;
            }

            callback(data);
        });
    }

    // ---------------- internals ----------------

    /// <summary>Re-emits every registered subscription's action; fires on every OnConnected, including reconnects.</summary>
    private void ReplaySubscriptions()
    {
        foreach (var resubscribe in _subscriptions.Values) resubscribe();
    }

    /// <summary>
    /// Builds (or rebuilds, if _authToken has changed since the last build — e.g. a re-login
    /// with a different wallet) the MagitharSocketIO SocketIOClient backing this socket. Deferred
    /// out of Awake() and re-checked on every Connect() instead of built once: the root ("/")
    /// namespace auth is baked in at SocketIOClient construction and can't be changed afterwards
    /// (see the LOCAL PATCH in the vendored package's SocketIOClient.cs), so a token change can
    /// only take effect via a fresh instance.
    /// </summary>
    private void EnsureSocket()
    {
        if (_socket != null && _socketAuthToken == _authToken) return;

        if (_socket != null)
        {
            try { _socket.Shutdown(); } catch { /* ignore */ }
        }

        _socketAuthToken = _authToken;
        object auth = string.IsNullOrEmpty(_authToken) ? null : new { token = _authToken };
        var newSocket = new SocketIOClient(TransportFactoryHelper.CreateDefault(), auth)
        {
            ReconnectConfig = new ReconnectConfig
            {
                connectTimeoutMs = _connectionTimeoutSeconds * 1000,
                maxAttempts = _reconnectionAttempts,
                autoReconnect = true,
            }
        };

        // Guard every handler against firing for a socket that's no longer _socket: Shutdown()
        // on the old instance doesn't stop it from raising events later — its transport can queue
        // OnOpen/OnClose/OnError onto UnityMainThreadDispatcher from a background-thread
        // continuation that was already in flight when Shutdown() ran, bypassing the Tick-gated
        // Dispatch() path Shutdown() actually unregisters from. Without this check, a stale close
        // notification for the torn-down socket could still surface a spurious OnDisconnected/
        // OnConnectionError here after this rebuild already swapped in newSocket.
        newSocket.OnConnected += () =>
        {
            if (_socket != newSocket) return;
            _isConnecting = false;
            _hasConnectedSinceConnect = true;
            OnConnected?.Invoke();
        };
        newSocket.OnDisconnected += () =>
        {
            if (_socket != newSocket) return;
            if (!_intentionalDisconnect) OnDisconnected?.Invoke("Disconnected");
        };
        newSocket.OnError += error =>
        {
            if (_socket != newSocket) return;
            if (_hasConnectedSinceConnect)
            {
                // Not reported: the library is (or is about to be) auto-reconnecting — see
                // _hasConnectedSinceConnect. _isConnecting is left alone too; the Disconnected
                // branch below clears it if the library actually gives up.
                GameLog.LogWarning($"[NetworkManager] Socket error (auto-reconnect will handle it): {error.Message}");
                return;
            }
            _isConnecting = false;
            OnConnectionError?.Invoke(error.Message);
        };
        // MagitharSocketIO has no per-attempt reconnect-attempt event, only this coarser state
        // signal — approximate OnReconnectAttempt(1) on every reconnect episode, and treat a
        // return to Disconnected without an intentional Disconnect() call as the "gave up
        // retrying" signal (the only way that transition happens otherwise — see
        // ReconnectController.HandleReconnectExhausted in the vendored package).
        newSocket.OnStateChanged += state =>
        {
            if (_socket != newSocket) return;
            if (state == ConnectionState.Reconnecting)
            {
                OnReconnectAttempt?.Invoke(1);
            }
            else if (state == ConnectionState.Disconnected && !_intentionalDisconnect)
            {
                _isConnecting = false;
                OnConnectionError?.Invoke($"Failed to connect network");
            }
        };

        // Replay every On() registration made so far (including ones made before this instance
        // existed at all) onto the freshly built socket.
        foreach (var kvp in _handlers)
            foreach (var handler in kvp.Value)
                newSocket.On(kvp.Key, handler);

        _socket = newSocket;
    }

    private void DestroySocket()
    {
        if (_socket == null) return;

        try
        {
            _socket.Disconnect();
        }
        catch
        {
            /* ignore */
        }

        try
        {
            _socket.Dispose();
        }
        catch
        {
            /* ignore */
        }

        _socket = null;
    }
}
