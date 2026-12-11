using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NativeWebSocket;
using Newtonsoft.Json;
using Solana.Unity.SDK;
using UnityEngine;
using Random = UnityEngine.Random;
using WebSocket = NativeWebSocket.WebSocket;
using WebSocketState = NativeWebSocket.WebSocketState;

// ReSharper disable once CheckNamespace

public class LocalAssociationScenario : IDisposable
{
    /// <summary>Named so the "the dial budget is far tighter than this" invariant can be checked
    /// against the REAL number instead of a hand-copied one. Covers everything up to key exchange;
    /// past it <see cref="ApprovalTimeoutMilliseconds"/> replaces it on the same CTS.</summary>
    internal const int OverallTimeoutMilliseconds = 30_000;

    /// <summary>LOCAL PATCH (see PATCHES.md #106). Budget for the APPROVAL phase only, re-armed on
    /// the same CTS after key exchange: the 30s above is the MWA spec's TRANSPORT number, and a
    /// signature must outlive it. Capped by the blockhash the caller took before opening the wallet.</summary>
    internal const int ApprovalTimeoutMilliseconds = 90_000;

    /// <summary>Same 3s as <c>PhantomDeepLink.WalletReturnSettleMilliseconds</c> (private there),
    /// for the same reason: long enough that a resume followed by a callback is not read as a
    /// back-out, short enough that a real back-out does not sit out the approval budget.</summary>
    internal const int ApprovalReturnSettleMilliseconds = 3_000;

    private readonly TimeSpan _overallTimeout = TimeSpan.FromMilliseconds(OverallTimeoutMilliseconds);
    private readonly TimeSpan _keyExchangeTimeout = TimeSpan.FromSeconds(20);

    private readonly AndroidJavaObject _currentActivity = GetCurrentActivity();
    private readonly int _port = RandomPort();
    private readonly MobileWalletAdapterSession _session = new();
    private readonly string _targetPackage;
    private IWebSocket _webSocket;
    private MobileWalletAdapterClient _client;


    private bool _isConnecting;

    // Volatile: written on the association worker thread, read every frame by the approval
    // return-watcher coroutine on the main one — a hoisted read there would never exit the loop.
    private volatile bool _disposed;

    private TaskCompletionSource<bool> _wsConnected;
    private TaskCompletionSource<Response<object>> _responseTcs;
    private TaskCompletionSource<Response<object>> _tcs;
    private CancellationToken _cancellationToken;
    private volatile CancellationTokenSource _runCts;
    private bool _seenFocusLossAfterLaunch;
    private bool _focusReturnedBeforeConnect;
    private volatile bool _keyExchangeDone;
    private volatile bool _returnedWithoutAnswer;
    private volatile WalletReturnWatcher _approvalWatcher;

    public LocalAssociationScenario(string targetPackage = null)
    {
        _targetPackage = targetPackage;
    }

    private static AndroidJavaObject GetCurrentActivity()
    {
        var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
        return unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
    }

    public async Task<Response<object>> StartAndExecute(List<Action<IAdapterOperations>> actions,
        CancellationToken ct = default)
    {
        if (actions == null || actions.Count == 0)
            throw new ArgumentException("Actions required");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _runCts = cts;
        _runCts.CancelAfter(_overallTimeout);

        _cancellationToken = _runCts.Token;
        _tcs = new TaskCompletionSource<Response<object>>();
        _seenFocusLossAfterLaunch = false;
        _focusReturnedBeforeConnect = false;
        _keyExchangeDone = false;
        _returnedWithoutAnswer = false;
        Application.focusChanged += OnApplicationFocusChanged;
        // Main thread and play mode only, so it cannot be done from the worker below; without it
        // AppPauseBridge.Run is a documented no-op and the approval simply has no return-watcher.
        AppPauseBridge.Ensure();

        StartActivityForAssociation(_session.AssociationToken, _port);

        Debug.Log("[MWA] Waiting for websocket connection");
        await Task.Run(async () =>
        {
            try
            {
                Debug.Log("[MWA Connect Thread] Started");
                _isConnecting = true;
            
                await ConnectWithBackoffAsync();

                Debug.Log("[MWA Connect Thread] Completed");
                _isConnecting = false;

                var helloReq = _session.CreateHelloReq();
                await _webSocket.Send(helloReq);

                Debug.Log("[MWA] Hello sent. Waiting for pubkey...");

                await WaitForKeyExchangeAsync(cts.Token);

                Debug.Log("[MWA] Pubkey received, session is encrypted");

                // A 30s expiry DURING key exchange leaves the CTS already cancelled, where
                // CancelAfter is a silent no-op — throw here so the generic branch reports the
                // real cause instead of blaming an approval window that never opened.
                cts.Token.ThrowIfCancellationRequested();

                // The dial is over; from here the user is reading the wallet's own screen.
                // CancelAfter on the same CTS REPLACES the 30s timer rather than adding to it.
                _keyExchangeDone = true;
                _runCts.CancelAfter(ApprovalTimeoutMilliseconds);
                ArmApprovalReturnWatch();

                var lastResponse = await ExecuteAfterKeyExchange(actions, InvokeActionAsync);

                _tcs.TrySetResult(lastResponse ?? new Response<object>());
            }
            catch (OperationCanceledException)
            {
                // Four distinct reads of the SAME cancellation, because "the wallet never opened",
                // "the user walked away" and "nobody answered in 90s" are three different bug
                // reports — a single "Timeout or cancelled" line made them indistinguishable.
                var msg = _focusReturnedBeforeConnect
                    ? "Association aborted: returned to app before wallet websocket connected"
                    : _keyExchangeDone && _returnedWithoutAnswer
                        ? "Returned to app without answering the wallet"
                        : _keyExchangeDone
                            ? "Wallet did not answer within the approval window"
                            : "Timeout or cancelled";
                _tcs.TrySetResult(new Response<object>
                {
                    Error = new Response<object>.ResponseError
                    {
                        Message = msg,
                        // Both sentinels mean the USER walked away, which ContractManager (:213,
                        // :342) and WalletConnect (:280) already treat as a cancel. Only the 90s
                        // expiry stays at 0: nobody declined it, so a cancel code would lie.
                        Code = _focusReturnedBeforeConnect
                            ? MwaErrorCodes.ChooserAborted
                            : _keyExchangeDone && _returnedWithoutAnswer
                                ? MwaErrorCodes.SessionClosed
                                : 0,
                    }
                });
            }
            catch (Exception ex)
            {
                Debug.Log($"[MWA] Association failed: {ex}");
                _tcs.TrySetException(ex);
            }
            finally
            {
                await CleanupAsync();
            }
        }, _runCts.Token);
        
        return await _tcs.Task;
    }

    /// <summary>Runs the action queue once the session is encrypted. Side effects are passed in
    /// because the class cannot be built in the Editor.</summary>
    internal static async Task<Response<object>> ExecuteAfterKeyExchange(
        IEnumerable<Action<IAdapterOperations>> actions,
        Func<Action<IAdapterOperations>, Task<Response<object>>> invokeAsync)
    {
        var queue = new Queue<Action<IAdapterOperations>>(actions);
        Response<object> lastResponse = null;

        while (queue.Count > 0)
        {
            lastResponse = await invokeAsync(queue.Dequeue());

            // Stop instead of firing the signing action into a session that was never
            // authorized. Keeping lastResponse as the FIRST real failure lets RunPrivileged
            // classify the true error source, not the last action's downstream error.
            if (ShouldStopAfter(lastResponse)) break;
        }

        return lastResponse;
    }

    private async Task<Response<object>> InvokeActionAsync(Action<IAdapterOperations> action)
    {
        _responseTcs = new TaskCompletionSource<Response<object>>();

        Debug.Log($"[MWA] Invoking action {action.Method.Name}");
        action.Invoke(_client);

        var response = await AwaitWithCancellation(_responseTcs.Task, _cancellationToken);
        _responseTcs = null;

        _cancellationToken.ThrowIfCancellationRequested();
        return response;
    }

    /// <summary>Whether the action queue in <see cref="StartAndExecute"/> must stop after the
    /// response that just arrived. Extracted from the loop so the decision is unit-testable: the
    /// class cannot be constructed in the Editor (its fields need a live Android activity).</summary>
    internal static bool ShouldStopAfter(Response<object> lastResponse)
        => lastResponse is { Failed: true };

    /// <summary>LOCAL PATCH (see PATCHES.md #106). Armed only past key exchange — the dial phase has
    /// its own focus abort. Seeded with a pause because the wallet ALREADY holds the screen here, and
    /// the watcher only arms its settle window on a resume it has seen leave for the wallet.</summary>
    private void ArmApprovalReturnWatch()
    {
        var watcher = new WalletReturnWatcher(ApprovalReturnSettleMilliseconds / 1000d);
        watcher.OnPauseChanged(true);
        _approvalWatcher = watcher;
        AppPauseBridge.PauseChanged += OnAppPauseChanged;
        AppPauseBridge.Run(WatchApprovalReturn());
    }

    // Pause, not focus: the wallet's biometric prompt and the notification shade take focus
    // without backgrounding us, and reading those as "pressed Back" cost real signatures.
    private void OnAppPauseChanged(bool paused)
    {
        _approvalWatcher?.OnPauseChanged(paused);
        Debug.Log($"[MWA] app {(paused ? "paused" : "resumed")} while an approval is in flight.");
    }

    /// <summary>The settle window, on the frame loop. No frames run while Android holds the app in
    /// the background, so it cannot elapse while the player is still inside the wallet.</summary>
    private IEnumerator WatchApprovalReturn()
    {
        while (!_disposed && _runCts != null)
        {
            yield return null;

            var watcher = _approvalWatcher;
            if (watcher == null) yield break;
            if (!watcher.Tick(Time.unscaledDeltaTime)) continue;

            // Back in the foreground with the wallet screen gone and nothing signed: sitting out
            // the rest of the approval budget would be 90s of a spinner nobody can answer.
            var pending = _responseTcs;
            if (pending != null && !pending.Task.IsCompleted)
            {
                _returnedWithoutAnswer = true;
                Debug.LogWarning("[MWA] Returned to the app without answering the wallet; aborting.");
                _runCts?.Cancel();
            }
            yield break;
        }
    }

    private void OnApplicationFocusChanged(bool hasFocus)
    {
        if (!hasFocus)
        {
            _seenFocusLossAfterLaunch = true;
            return;
        }

        if (!_seenFocusLossAfterLaunch)
        {
            return;
        }

        if (_isConnecting && (_webSocket == null || _webSocket.State != WebSocketState.Open))
        {
            _focusReturnedBeforeConnect = true;
            Debug.LogWarning("[MWA] Focus returned before WS connected; aborting association attempt early.");
            _runCts?.Cancel();
        }
    }

    private static int RandomPort()
    {
        return Random.Range(WebSocketsTransportContract.WebsocketsLocalPortMin,
            WebSocketsTransportContract.WebsocketsLocalPortMax + 1);
    }

    private static IWebSocket CreateWebSocket(int port)
    {
        var webSocketUri = WebSocketsTransportContract.WebsocketsLocalScheme + "://" +
                           WebSocketsTransportContract.WebsocketsLocalHost + ":" + port +
                           WebSocketsTransportContract.WebsocketsLocalPath;
        
        Debug.Log($"[MWA] Websocket created with URI {webSocketUri}");
        return WebSocket.Create(webSocketUri, WebSocketsTransportContract.WebsocketsProtocol);
    }

    private void StartActivityForAssociation(string associationToken, int port)
    {
        var intent = LocalAssociationIntentCreator.CreateAssociationIntent(
            associationToken, port, _targetPackage);

        var url = LocalAssociationIntentCreator.AssociationUrl(associationToken, port);

        // Untargeted only as a fail-soft (the scan found nothing): Android then draws its own
        // resolver, which is the one case P12 cannot pre-empt. Every real pick arrives targeted.
        if (string.IsNullOrEmpty(_targetPackage))
        {
            Debug.LogWarning($"{WalletLog.Open} MWA association intent is UNTARGETED — " +
                             $"the OS decides which wallet opens. url={WalletLog.RedactUrl(url)}");
        }
        else
        {
            Debug.Log($"{WalletLog.Open} MWA association intent → package={_targetPackage} " +
                      $"url={WalletLog.RedactUrl(url)}");
        }

        _currentActivity.Call("startActivityForResult", intent, 0);
    }

    /// <summary>LOCAL PATCH (see PATCHES.md "P16"). The DIAL phase's own budget, deliberately much
    /// tighter than <c>_overallTimeout</c> and applied NOWHERE else: a wallet that declares
    /// solana-wallet: without implementing MWA (Backpack) burned 84s of retries, while an approval
    /// the user is still reading must never be cut off by a wall clock.</summary>
    internal const int DialBudgetMilliseconds = 10_000;

    /// <summary>Pure half of the budget check, so the cut-off is testable off device.</summary>
    internal static bool DialBudgetExhausted(double elapsedMilliseconds)
        => elapsedMilliseconds >= DialBudgetMilliseconds;

    private async Task ConnectWithBackoffAsync()
    {
        const int maxAttempts = 12;
        const int delayStart = 400;
        const int delayCap = 3000;

        var attempt = 0;
        var delayMs = delayStart;
        // Counted from before the settle delay: the budget is "how long the wallet stayed silent",
        // and that silence starts the moment the association intent went out.
        var dialStart = DateTime.UtcNow;

        // Short delay to give wallet time to start websocket
        await Task.Delay(500, _cancellationToken);

        do
        {
            var startTime = DateTime.UtcNow;
            attempt++;

            if (await AttemptWebSocketConnectAsync(attempt))
                return;

            if (DialBudgetExhausted((DateTime.UtcNow - dialStart).TotalMilliseconds))
                throw WalletNeverAnsweredException(attempt);

            var duration = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;
            if (duration < delayMs)
                await Task.Delay(delayMs - duration, _cancellationToken);

            delayMs = Math.Min(delayMs * 2, delayCap);

        } while (_webSocket is not { State: WebSocketState.Open } &&
                 !_cancellationToken.IsCancellationRequested && attempt < maxAttempts);

        throw new TimeoutException("[MWA] WebSocket connect timed out after max attempts");
    }

    // Carries the sentinel code so the app layer can tell "this wallet is unreachable, ask again"
    // apart from a user cancel — the message itself is logcat-grade, the popup text is the app's.
    private MwaRpcException WalletNeverAnsweredException(int attempts)
        => new(MwaErrorCodes.WalletNeverAnswered,
            $"[MWA] {_targetPackage ?? "the wallet"} opened but never connected back within " +
            $"{DialBudgetMilliseconds / 1000}s ({attempts} attempt(s)) — it does not implement " +
            "Mobile Wallet Adapter local association.");

    private async Task<bool> AttemptWebSocketConnectAsync(int attempt)
    {
        if (_webSocket != null)
        {
            _webSocket.OnOpen -= OnWsOpen;
            _webSocket.OnError -= OnWsError;
            _webSocket.OnClose -= OnWsClose;
            _webSocket.OnMessage -= OnWsMessage;
            _webSocket = null;
        }

        _webSocket = CreateWebSocket(_port);
        _webSocket.OnOpen += OnWsOpen;
        _webSocket.OnError += OnWsError;
        _webSocket.OnClose += OnWsClose;
        _webSocket.OnMessage += OnWsMessage;

        _wsConnected = new TaskCompletionSource<bool>();

        Debug.Log($"[MWA] Connect attempt {attempt}, state: {_webSocket.State}");
        _webSocket.Connect();

        var success = await AwaitWithCancellation(_wsConnected.Task, _cancellationToken);
        Debug.Log($"[MWA] Connect attempt {attempt} result, state: {_webSocket.State}");
        return success;
    }

    private void OnWsOpen()
    {
        Debug.Log("[MWA] WS Opened");

        if (_isConnecting)
        {
            _wsConnected.TrySetResult(true);
        }
    }

    private void OnWsClose(WebSocketCloseCode closeCode)
    {
        Debug.Log($"[MWA] WS Closed: {closeCode}");

        if (_isConnecting)
        {
            _wsConnected?.TrySetResult(false);
            return;
        }

        if (closeCode == WebSocketCloseCode.Normal)
            return;

        var exc = new MwaRpcException(MwaErrorCodes.SessionClosed, $"[MWA] WS closed unexpectedly: {closeCode}");
        _responseTcs?.TrySetException(exc);
        _tcs?.TrySetException(exc);
    }

    private void OnWsError(string message)
    {
        if (_isConnecting)
        {
            _wsConnected?.TrySetResult(false);
        }
        else
        {
            var exc = new MwaRpcException(MwaErrorCodes.SessionClosed, $"[MWA] WS error: {message}");
            _responseTcs?.TrySetException(exc);
            _tcs?.TrySetException(exc);
        }
    }

    private void OnWsMessage(byte[] bytes)
    {
        try
        {
            // First message expected: raw pubkey for ECDH
            if (_client == null)
            {
                _session.GenerateSessionEcdhSecret(bytes);
                var messageSender = new MobileWalletAdapterWebSocket(_webSocket, _session);
                _client = new MobileWalletAdapterClient(messageSender);

                Debug.Log("[MWA] Key exchange complete → encrypted session ready");
            }
            // All other should be encrypted messages
            else
            {
                var decrypted = _session.DecryptSessionPayload(bytes);
                var json = System.Text.Encoding.UTF8.GetString(decrypted);
                _client.Receive(json);

                Debug.Log($"[MWA] Received encrypted message");

                var response = JsonConvert.DeserializeObject<Response<object>>(json);
                _responseTcs.TrySetResult(response);
            }
        }
        catch (Exception ex)
        {
            Debug.Log($"[MWA] Message handler error: {ex}");
            _responseTcs?.TrySetException(ex);
            _tcs?.TrySetException(ex);
            _wsConnected?.TrySetException(ex);
        }
    }

    private static async Task<T> AwaitWithCancellation<T>(Task<T> task, CancellationToken ct)
    {
        var cancelTcs = new TaskCompletionSource<bool>();
        using (ct.Register(() => cancelTcs.TrySetResult(true)))
        {
            if (await Task.WhenAny(task, cancelTcs.Task) != task)
                throw new OperationCanceledException(ct);
        }
        return await task;
    }

    private Task WaitForKeyExchangeAsync(CancellationToken ct)
    {
        return Task.Run(async () =>
        {
            var start = DateTime.UtcNow;
            while (_client == null)
            {
                if (ct.IsCancellationRequested || DateTime.UtcNow - start > _keyExchangeTimeout)
                    throw new TimeoutException("[MWA] Key exchange timed out");

                await Task.Delay(200, ct);
            }
        }, ct);
    }

    private async Task CleanupAsync()
    {
        Application.focusChanged -= OnApplicationFocusChanged;
        // Idempotent: -= on a handler that was never added is a no-op, and nulling the watcher is
        // also what stops WatchApprovalReturn on its next frame.
        AppPauseBridge.PauseChanged -= OnAppPauseChanged;
        _approvalWatcher = null;

        // IWebSocket exposes only a code-less Close(), i.e. the library's normal closure —
        // structural, not a convention. An abnormal close after key exchange is what the wallet
        // would surface to the user as a connection error.
        if (_webSocket is { State: WebSocketState.Open })
            await _webSocket.Close();

        if (_webSocket != null)
        {
            _webSocket.OnOpen -= OnWsOpen;
            _webSocket.OnMessage -= OnWsMessage;
            _webSocket.OnError -= OnWsError;
            _webSocket.OnClose -= OnWsClose;
            _webSocket = null;
        }
        
        _client = null;
        _runCts = null;
        _disposed = true;
    }

    void IDisposable.Dispose()
    {
        if (_disposed) return;
        _ = CleanupAsync();
    }
}
