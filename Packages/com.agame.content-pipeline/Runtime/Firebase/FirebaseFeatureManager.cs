// Compiles on every platform, including WebGL: nothing in this file references a native Firebase
// SDK type (FirebaseManager.IsReady/OnInitialized are plain bool/Action, same as every other
// member touched here), so there is nothing here for WebGL to fail to compile. See
// FirebaseManager.cs's doc comment for how the *subclasses* (FirebaseAnalyticsManager,
// FirebaseMessageManager, FirebaseRemoteConfigManager) stay compilable on WebGL too, despite
// wrapping SDK types those files do reference directly.
#if AGAME_FIREBASE
using AGame.Core;
using UnityEngine;

namespace AGame.ContentPipeline
{
    /// <summary>
    /// Shared "wait for FirebaseManager.OnInitialized before touching the native SDK" scaffolding
    /// for Firebase*Manager wrappers (FirebaseAnalyticsManager, FirebaseRemoteConfigManager).
    /// Handles the singleton primary-instance check, subscribing/unsubscribing to
    /// FirebaseManager.OnInitialized, and the IsReady/CheckReady guard every wrapper's public API
    /// uses — subclasses only implement OnFirebaseReady() for whatever SDK-specific setup they
    /// need once Firebase is actually ready.
    /// </summary>
    public abstract class FirebaseFeatureManager<T> : SingletonMono<T> where T : MonoBehaviour
    {
        public bool IsReady { get; private set; }

        private bool _isPrimaryInstance;

        protected override void Awake()
        {
            base.Awake();

            _isPrimaryInstance = Instance == this;
            if (_isPrimaryInstance && CanInitialize())
            {
                SubscribeToFirebase();
            }
        }
    
        protected override void OnDestroy()
        {
            if (_isPrimaryInstance)
            {
                if (FirebaseManager.HasInstance)
                {
                    FirebaseManager.Instance.OnInitialized -= HandleFirebaseInitialized;
                }

                if (IsReady)
                {
                    OnFirebaseFeatureDestroy();
                }
            }

            base.OnDestroy();
        }

        /// <summary>
        /// Override to gate whether this manager should even wait for Firebase — e.g.
        /// FirebaseRemoteConfigManager requires its FirebaseConfig asset to be assigned first.
        /// Return false (after logging your own reason) to skip subscribing entirely.
        /// </summary>
        protected virtual bool CanInitialize() => true;

        /// <summary>Called once, on the primary instance, as soon as FirebaseManager reports ready. IsReady is already true by the time this runs — do SDK-specific setup here (subscribe to SDK events, kick off an initial fetch, etc.).</summary>
        protected abstract void OnFirebaseReady();

        /// <summary>Override to undo whatever OnFirebaseReady() set up (e.g. unsubscribe SDK-level events). Only called if OnFirebaseReady() actually ran.</summary>
        protected virtual void OnFirebaseFeatureDestroy()
        {
        }

        private void SubscribeToFirebase()
        {
            if (!FirebaseManager.HasInstance)
            {
                GameLog.LogWarning($"[{GetType().Name}] No FirebaseManager found in scene. Calls will be dropped.");
                return;
            }

            var firebase = FirebaseManager.Instance;
            if (firebase.IsReady)
            {
                HandleFirebaseInitialized();
                return;
            }

            firebase.OnInitialized += HandleFirebaseInitialized;
        }

        private void HandleFirebaseInitialized()
        {
            IsReady = true;
            OnFirebaseReady();
        }

        protected bool CheckReady(string callerName)
        {
            if (IsReady) return true;

            GameLog.LogWarning($"[{GetType().Name}] {callerName} called before Firebase finished initializing.");
            return false;
        }
    }
}
#endif
