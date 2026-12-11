// Class shell always compiles (see FirebaseManager.cs's file header for why) — only the calls
// into Firebase.Messaging (and the SDK types that would appear in this class's own signatures)
// are excluded on WebGL, where that native SDK has no binary at all.
#if AGAME_FIREBASE && AGAME_FIREBASE_MESSAGING
using System;
using AGame.Core;
using Cysharp.Threading.Tasks;
#if !UNITY_WEBGL
using Firebase.Messaging;
#endif

namespace AGame.ContentPipeline
{
    /// <summary>
    /// Thin wrapper around Firebase.Messaging.FirebaseMessaging (FCM push notifications). Named
    /// "...Manager" for the same reason as FirebaseAnalyticsManager/FirebaseRemoteConfigManager —
    /// avoids colliding with the SDK's own "FirebaseMessaging" type name.
    ///
    /// Subscribes to the SDK's static TokenReceived/MessageReceived events as soon as
    /// FirebaseManager reports ready (see FirebaseFeatureManager for the shared "wait for
    /// Firebase" scaffolding — IsReady/CheckReady, subscribing to FirebaseManager.OnInitialized).
    /// FirebaseMessage/TokenReceivedEventArgs are re-exposed directly (not wrapped in a custom
    /// DTO) since they don't collide with this project's own type names, matching
    /// FirebaseAnalyticsManager's LogEvent(Parameter[]) precedent of passing SDK types through
    /// rather than inventing wrappers for them.
    ///
    /// Every public method below no-ops on WebGL (FirebaseManager.IsReady never becomes true
    /// there, so CheckReady's guard already short-circuits everything — see FirebaseManager.cs's
    /// file header), and OnMessageReceived doesn't exist on WebGL at all since FirebaseMessage is
    /// itself a native-SDK type. This project's WebGL build handles push through a separate JS
    /// bridge instead.
    /// </summary>
    public class FirebaseMessageManager : FirebaseFeatureManager<FirebaseMessageManager>
    {
        /// <summary>This device/app instance's current FCM registration token — used by the backend to target push notifications. Null until the SDK has issued one (see OnTokenReceived).</summary>
        public string Token { get; private set; }

        /// <summary>Fires whenever the SDK issues or refreshes the registration token (first launch, app reinstall, token rotation, etc.).</summary>
        public event Action<string> OnTokenReceived;

#if !UNITY_WEBGL
        /// <summary>Fires when a message arrives while the app is in the foreground. Backgrounded/killed-app delivery is handled entirely by the OS notification tray, not this event.</summary>
        public event Action<FirebaseMessage> OnMessageReceived;

        protected override void OnFirebaseReady()
        {
            FirebaseMessaging.TokenReceived += HandleTokenReceived;
            FirebaseMessaging.MessageReceived += HandleMessageReceived;
        }

        protected override void OnFirebaseFeatureDestroy()
        {
            FirebaseMessaging.TokenReceived -= HandleTokenReceived;
            FirebaseMessaging.MessageReceived -= HandleMessageReceived;
        }

        // Must stay void - assigned directly to FirebaseMessaging's static events, which expect
        // void-returning handlers. FCM delivery is push-based and not guaranteed to fire on the
        // main thread, so the actual work happens in a main-thread-marshaled helper instead.
        private void HandleTokenReceived(object sender, TokenReceivedEventArgs args)
        {
            HandleTokenReceivedOnMainThread(args).Forget();
        }

        private async UniTaskVoid HandleTokenReceivedOnMainThread(TokenReceivedEventArgs args)
        {
            await UniTask.SwitchToMainThread();

            Token = args.Token;
            GameLog.Log($"[FirebaseMessageManager] Token received: {args.Token}");
            OnTokenReceived?.Invoke(args.Token);
        }

        private void HandleMessageReceived(object sender, MessageReceivedEventArgs args)
        {
            HandleMessageReceivedOnMainThread(args).Forget();
        }

        private async UniTaskVoid HandleMessageReceivedOnMainThread(MessageReceivedEventArgs args)
        {
            await UniTask.SwitchToMainThread();

            GameLog.Log($"[FirebaseMessageManager] Message received from '{args.Message.From}': {args.Message.Notification?.Title}");
            OnMessageReceived?.Invoke(args.Message);
        }
#else
        protected override void OnFirebaseReady()
        {
        }
#endif

        // ---------------- Public API ----------------

        /// <summary>
        /// Requests the OS-level notification permission prompt. Required on iOS before any
        /// notification can be shown; a no-op that resolves immediately on platforms that
        /// don't need an explicit prompt (Android below 13, desktop). Safe to call more than
        /// once — the OS only prompts the user the first time either way.
        /// </summary>
        public async UniTask RequestPermission()
        {
            if (!CheckReady(nameof(RequestPermission))) return;

#if UNITY_WEBGL
            await UniTask.CompletedTask;
#else
            try
            {
                await FirebaseMessaging.RequestPermissionAsync().AsUniTask();
                await UniTask.SwitchToMainThread();
            }
            catch (Exception e)
            {
                await UniTask.SwitchToMainThread();
                GameLog.LogError($"[FirebaseMessageManager] RequestPermission failed: {e}");
                return;
            }

            GameLog.Log("[FirebaseMessageManager] Notification permission granted.");
#endif
        }

        /// <summary>Re-fetches the current registration token immediately instead of waiting for the next OnTokenReceived push — same value that event would eventually deliver.</summary>
        public async UniTask RefreshToken()
        {
            if (!CheckReady(nameof(RefreshToken))) return;

#if UNITY_WEBGL
            await UniTask.CompletedTask;
#else
            string token;
            try
            {
                token = await FirebaseMessaging.GetTokenAsync().AsUniTask();
                await UniTask.SwitchToMainThread();
            }
            catch (Exception e)
            {
                await UniTask.SwitchToMainThread();
                GameLog.LogError($"[FirebaseMessageManager] RefreshToken failed: {e}");
                return;
            }

            Token = token;
            GameLog.Log($"[FirebaseMessageManager] Token refreshed: {Token}");
            OnTokenReceived?.Invoke(Token);
#endif
        }

        /// <summary>Subscribes this device to an FCM topic, so the backend can push to every subscriber of that topic instead of targeting per-device tokens.</summary>
        public async UniTask SubscribeToTopic(string topic)
        {
            if (!CheckReady(nameof(SubscribeToTopic))) return;
            if (string.IsNullOrEmpty(topic)) return;

#if UNITY_WEBGL
            await UniTask.CompletedTask;
#else
            try
            {
                await FirebaseMessaging.SubscribeAsync(topic).AsUniTask();
                await UniTask.SwitchToMainThread();
            }
            catch (Exception e)
            {
                await UniTask.SwitchToMainThread();
                GameLog.LogError($"[FirebaseMessageManager] SubscribeToTopic('{topic}') failed: {e}");
                return;
            }

            GameLog.Log($"[FirebaseMessageManager] Subscribed to topic '{topic}'.");
#endif
        }

        public async UniTask UnsubscribeFromTopic(string topic)
        {
            if (!CheckReady(nameof(UnsubscribeFromTopic))) return;
            if (string.IsNullOrEmpty(topic)) return;

#if UNITY_WEBGL
            await UniTask.CompletedTask;
#else
            try
            {
                await FirebaseMessaging.UnsubscribeAsync(topic).AsUniTask();
                await UniTask.SwitchToMainThread();
            }
            catch (Exception e)
            {
                await UniTask.SwitchToMainThread();
                GameLog.LogError($"[FirebaseMessageManager] UnsubscribeFromTopic('{topic}') failed: {e}");
                return;
            }

            GameLog.Log($"[FirebaseMessageManager] Unsubscribed from topic '{topic}'.");
#endif
        }
    }
}
#endif
