#if UNITY_WEBGL
using System;
using System.Runtime.InteropServices;
using AGame.Core;
using AOT;
using Cysharp.Threading.Tasks;

/// <summary>
/// WebGL-only stand-in for AGame.ContentPipeline.FirebaseMessageManager (the native Firebase SDK
/// manager used on Android/iOS/Standalone) — see FirebaseRemoteConfigWebGL.cs's doc comment for the
/// general pattern. Bridges into firebase-js-sdk's Messaging module via
/// FirebaseMessagingWebGL.jslib and the window.__firebaseMessaging* functions in
/// Assets/WebGLTemplates/TheCollector/index.html.
///
/// Nothing in this game currently calls FirebaseMessageManager at all,
/// so this exists to keep the type present/functional for WebGL, not to satisfy an existing
/// call site. Deviates from the real class's shape in two ways that aren't optional on Web:
///
/// 1. OnMessageReceived is `Action&lt;string title, string body&gt;` instead of
///    `Action&lt;FirebaseMessage&gt;` — FirebaseMessage is a native-SDK type with no WebGL
///    equivalent, and the JS SDK's payload shape doesn't map onto it either.
/// 2. Subscribe/UnsubscribeFromTopic log a warning and return immediately: Firebase's *client* Web
///    SDK has no topic-subscribe API at all (only the Admin SDK, i.e. your backend, can subscribe
///    a token to a topic) — this is a platform capability gap, not something a jslib bridge can
///    paper over. Route this through your own backend instead if WebGL needs topic pushes.
///
/// Also needs a real service worker at "/firebase-messaging-sw.js" for background (tab not
/// focused) delivery — see Assets/WebGLTemplates/TheCollector/firebase-messaging-sw.js — and a Web Push
/// VAPID key (index.html's `vapidKey` REPLACE_ME) from Firebase console -> Project settings ->
/// Cloud Messaging -> Web configuration.
/// </summary>
public class FirebaseMessageManager : SingletonMono<FirebaseMessageManager>
{
    // dynCall (used on the .jslib side to invoke these) only understands raw ints/pointers, not
    // managed strings — same reason WebGLClientWebSocket.cs's callbacks take IntPtr instead of
    // string and decode manually below, rather than declaring these as Action<int, string>.
    [DllImport("__Internal")] private static extern void FirebaseMessagingWebGL_RequestPermissionAndGetToken(
        int callbackId, Action<int, IntPtr> onSucceeded, Action<int, IntPtr> onFailed);
    [DllImport("__Internal")] private static extern void FirebaseMessagingWebGL_OnMessage(string gameObjectName);

    public string Token { get; private set; }
    public event Action<string> OnTokenReceived;
    public event Action<string, string> OnMessageReceived;

    private static readonly System.Collections.Generic.Dictionary<int, UniTaskCompletionSource<string>> PendingTokenRequests = new();
    private static int _nextCallbackId;

    // Separator for the "title<FieldSeparator>body" encoding OnMessageReceivedFromJS decodes below
    // (SendMessage only carries one string argument, and titles/bodies can legitimately contain
    // ":", "|", or newlines) — must match FirebaseMessagingWebGL.jslib's SEP constant exactly.
    private const char FieldSeparator = '\x01';

    private void Start()
    {
#if !UNITY_EDITOR
        FirebaseMessagingWebGL_OnMessage(gameObject.name);
#endif
    }

    public async UniTask RequestPermission()
    {
        var token = await FetchToken();
        if (token == null) return;

        Token = token;
        GameLog.Log($"[FirebaseMessageManager] Token received: {token}");
        OnTokenReceived?.Invoke(token);
    }

    /// <summary>Same underlying call as RequestPermission on WebGL — the JS SDK only ever hands
    /// back a token after (re-)confirming notification permission, so there's no separate
    /// "just refresh, don't re-prompt" path here the way native RefreshToken has.</summary>
    public UniTask RefreshToken() => RequestPermission();

    public UniTask SubscribeToTopic(string topic)
    {
        GameLog.LogWarning(
            $"[FirebaseMessageManager] SubscribeToTopic('{topic}') is a no-op on WebGL — the " +
            "client Web SDK has no topic-subscribe API; do this from your backend via the Admin SDK instead.");
        return UniTask.CompletedTask;
    }

    public UniTask UnsubscribeFromTopic(string topic)
    {
        GameLog.LogWarning(
            $"[FirebaseMessageManager] UnsubscribeFromTopic('{topic}') is a no-op on WebGL — same " +
            "reason as SubscribeToTopic.");
        return UniTask.CompletedTask;
    }

    private UniTask<string> FetchToken()
    {
#if UNITY_EDITOR
        GameLog.LogWarning("[FirebaseMessageManager] (Editor stub) RequestPermission/RefreshToken — the .jslib bridge only exists in a real browser build.");
        return UniTask.FromResult<string>(null);
#else
        int id = ++_nextCallbackId;
        var tcs = new UniTaskCompletionSource<string>();
        PendingTokenRequests[id] = tcs;
        FirebaseMessagingWebGL_RequestPermissionAndGetToken(id, OnTokenSucceeded, OnTokenFailed);
        return tcs.Task;
#endif
    }

    [MonoPInvokeCallback(typeof(Action<int, IntPtr>))]
    private static void OnTokenSucceeded(int id, IntPtr tokenPtr)
    {
        if (!PendingTokenRequests.Remove(id, out var tcs)) return;
        tcs.TrySetResult(Marshal.PtrToStringUTF8(tokenPtr));
    }

    [MonoPInvokeCallback(typeof(Action<int, IntPtr>))]
    private static void OnTokenFailed(int id, IntPtr errorMessagePtr)
    {
        if (!PendingTokenRequests.Remove(id, out var tcs)) return;
        GameLog.LogError($"[FirebaseMessageManager] RequestPermission/RefreshToken failed: {Marshal.PtrToStringUTF8(errorMessagePtr)}");
        tcs.TrySetResult(null);
    }

    // Invoked by FirebaseMessagingWebGL.jslib via SendMessage(gameObject.name, ...) — names and
    // signatures are part of the JS<->C# contract; don't rename without updating the .jslib too.
    private void OnMessageReceivedFromJS(string titleAndBody)
    {
        int sep = titleAndBody.IndexOf(FieldSeparator);
        string title = sep >= 0 ? titleAndBody.Substring(0, sep) : titleAndBody;
        string body = sep >= 0 ? titleAndBody.Substring(sep + 1) : string.Empty;

        GameLog.Log($"[FirebaseMessageManager] Message received: '{title}'");
        OnMessageReceived?.Invoke(title, body);
    }
}
#endif
