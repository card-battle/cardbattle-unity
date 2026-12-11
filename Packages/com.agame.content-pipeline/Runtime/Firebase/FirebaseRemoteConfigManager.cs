// Class shell always compiles (see FirebaseManager.cs's file header for why) — only the calls
// into Firebase.RemoteConfig are excluded on WebGL, where that native SDK has no binary at all.
#if AGAME_FIREBASE && AGAME_FIREBASE_REMOTE_CONFIG
using System;
using System.Collections.Generic;
using AGame.Core;
using Cysharp.Threading.Tasks;
#if !UNITY_WEBGL
using Firebase.RemoteConfig;
#endif
using UnityEngine;

namespace AGame.ContentPipeline
{
    /// <summary>
    /// Thin wrapper around Firebase.RemoteConfig.FirebaseRemoteConfig. Named "...Manager" for the
    /// same reason as FirebaseAnalyticsManager — avoids colliding with the SDK's own
    /// "FirebaseRemoteConfig" type name.
    ///
    /// As soon as FirebaseManager reports ready, applies FirebaseConfig.RemoteConfigDefaults (if
    /// any) via SetDefaultsAsync, then automatically calls Fetch() — no manual trigger needed for
    /// either. GetX() calls made before that first fetch completes return whatever default was
    /// configured for that key (or the SDK's zero-value fallback if none was set).
    ///
    /// Optionally also opts into Real-time Remote Config (FirebaseRemoteConfig's
    /// OnConfigUpdateListener), which pushes a notification over a persistent connection whenever
    /// new values are published in the console — no polling Fetch() needed. Off by default:
    /// silently changing values mid-session can be surprising for gameplay-affecting config, so
    /// it's an explicit opt-in per project. See FirebaseFeatureManager for the shared "wait for
    /// Firebase" scaffolding (IsReady/CheckReady, subscribing to FirebaseManager.OnInitialized).
    ///
    /// FirebaseManager.IsReady never becomes true on WebGL, so every GetX() below permanently
    /// falls back to its zero-value default there (see FirebaseManager.cs's file header) — this
    /// project's WebGL build reads remote config through a separate JS bridge instead.
    /// </summary>
    public class FirebaseRemoteConfigManager : FirebaseFeatureManager<FirebaseRemoteConfigManager>
    {
        [Tooltip("Cache window and real-time auto-activate settings — see FirebaseConfig.")]
        [SerializeField] private FirebaseConfig _config;

        public event Action OnFetchAndActivateSucceeded;
        public event Action<Exception> OnFetchAndActivateFailed;

        /// <summary>Raised after a real-time push is received and auto-activated (only when FirebaseConfig.RealTimeRemoteConfig is enabled). Passes the keys that changed.</summary>
        public event Action<IEnumerable<string>> OnRemoteConfigUpdated;

        private UniTask _fetchTask;
        private bool _fetchInProgress;
#if !UNITY_WEBGL
        private bool _subscribedToConfigUpdates;
#endif

        protected override bool CanInitialize()
        {
            if (_config != null) return true;

            GameLog.LogError("[FirebaseRemoteConfigManager] No FirebaseConfig assigned — cannot resolve cache/auto-activate settings.");
            return false;
        }

#if !UNITY_WEBGL
        protected override void OnFirebaseReady()
        {
            if (_config.RealTimeRemoteConfig)
            {
                FirebaseRemoteConfig.DefaultInstance.OnConfigUpdateListener += HandleConfigUpdate;
                _subscribedToConfigUpdates = true;
            }

            var defaults = _config.RemoteConfigDefaults ?? new Dictionary<string, object>();
            if (defaults.Count == 0)
            {
                Fetch().Forget();
                return;
            }

            ApplyDefaultsAndFetch(defaults);
        }

        private async UniTaskVoid ApplyDefaultsAndFetch(Dictionary<string, object> defaults)
        {
            try
            {
                await FirebaseRemoteConfig.DefaultInstance.SetDefaultsAsync(defaults).AsUniTask();
                await UniTask.SwitchToMainThread();
            }
            catch (Exception e)
            {
                await UniTask.SwitchToMainThread();
                GameLog.LogError($"[FirebaseRemoteConfigManager] SetDefaults failed: {e}");
            }

            Fetch().Forget();
        }

        protected override void OnFirebaseFeatureDestroy()
        {
            // Guard like FirebaseFeatureManager.OnDestroy does for FirebaseManager.Instance:
            // on teardown/domain-reload ordering, the native Firebase app backing DefaultInstance
            // may already be gone even though this component still is.
            if (_subscribedToConfigUpdates && FirebaseManager.HasInstance)
            {
                FirebaseRemoteConfig.DefaultInstance.OnConfigUpdateListener -= HandleConfigUpdate;
            }
        }

        // Must stay void - assigned directly to FirebaseRemoteConfig's OnConfigUpdateListener
        // event, which expects a void-returning handler. The actual async work happens in
        // ActivateAfterConfigUpdate, fired-and-forgotten from here.
        private void HandleConfigUpdate(object sender, ConfigUpdateEventArgs args)
        {
            if (args.Error != RemoteConfigError.None)
            {
                GameLog.LogError($"[FirebaseRemoteConfigManager] Real-time listener error: {args.Error}");
                return;
            }

            GameLog.Log($"[FirebaseRemoteConfigManager] Real-time update received for keys: {string.Join(", ", args.UpdatedKeys)}");

            ActivateAfterConfigUpdate(args.UpdatedKeys);
        }

        private async UniTaskVoid ActivateAfterConfigUpdate(IEnumerable<string> updatedKeys)
        {
            try
            {
                await FirebaseRemoteConfig.DefaultInstance.ActivateAsync().AsUniTask();
                await UniTask.SwitchToMainThread();
            }
            catch (Exception e)
            {
                await UniTask.SwitchToMainThread();
                GameLog.LogError($"[FirebaseRemoteConfigManager] Auto-activate after real-time update failed: {e}");
                return;
            }

            GameLog.Log("[FirebaseRemoteConfigManager] Auto-activated real-time update.");
            OnRemoteConfigUpdated?.Invoke(updatedKeys);
        }
#else
        protected override void OnFirebaseReady()
        {
        }
#endif

        // ---------------- Public API ----------------

        /// <summary>
        /// Fetches from the server (respecting the cache window) and activates the fetched values so GetX() calls reflect them.
        /// Called automatically once as soon as Firebase finishes initializing — safe to call again manually too (e.g. a "refresh config" debug button). Returns the same in-flight task to every caller while a fetch is already running, instead of starting a second one.
        /// </summary>
        public UniTask Fetch()
        {
            if (!CheckReady(nameof(Fetch))) return UniTask.CompletedTask;

            if (!_fetchInProgress)
            {
                _fetchInProgress = true;
                _fetchTask = FetchInternal().Preserve();
            }
            return _fetchTask;
        }

        private async UniTask FetchInternal()
        {
            try
            {
#if UNITY_WEBGL
                await UniTask.CompletedTask;
#else
                try
                {
                    await FirebaseRemoteConfig.DefaultInstance
                        .FetchAsync(TimeSpan.FromSeconds(_config.RemoteConfigCacheExpirationSeconds))
                        .AsUniTask();
                    await UniTask.SwitchToMainThread();
                }
                catch (Exception e)
                {
                    await UniTask.SwitchToMainThread();
                    GameLog.LogError($"[FirebaseRemoteConfigManager] Fetch failed: {e}");
                    OnFetchAndActivateFailed?.Invoke(e);
                    return;
                }

                try
                {
                    await FirebaseRemoteConfig.DefaultInstance.ActivateAsync().AsUniTask();
                    await UniTask.SwitchToMainThread();
                }
                catch (Exception e)
                {
                    await UniTask.SwitchToMainThread();
                    GameLog.LogError($"[FirebaseRemoteConfigManager] Activate failed: {e}");
                    OnFetchAndActivateFailed?.Invoke(e);
                    return;
                }

                GameLog.Log("[FirebaseRemoteConfigManager] Fetch + activate succeeded.");
                OnFetchAndActivateSucceeded?.Invoke();
#endif
            }
            finally
            {
                _fetchInProgress = false;
            }
        }

        public string GetString(string key)
        {
            if (!CheckReady(nameof(GetString))) return string.Empty;
#if !UNITY_WEBGL
            return FirebaseRemoteConfig.DefaultInstance.GetValue(key).StringValue;
#else
            return string.Empty;
#endif
        }

        public bool GetBool(string key)
        {
            if (!CheckReady(nameof(GetBool))) return false;
#if !UNITY_WEBGL
            return FirebaseRemoteConfig.DefaultInstance.GetValue(key).BooleanValue;
#else
            return false;
#endif
        }

        public long GetLong(string key)
        {
            if (!CheckReady(nameof(GetLong))) return 0;
#if !UNITY_WEBGL
            return FirebaseRemoteConfig.DefaultInstance.GetValue(key).LongValue;
#else
            return 0;
#endif
        }

        public double GetDouble(string key)
        {
            if (!CheckReady(nameof(GetDouble))) return 0;
#if !UNITY_WEBGL
            return FirebaseRemoteConfig.DefaultInstance.GetValue(key).DoubleValue;
#else
            return 0;
#endif
        }
    }
}
#endif
