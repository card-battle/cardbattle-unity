// Class shell always compiles (see FirebaseManager.cs's file header for why) — only the calls
// into Firebase.Analytics are excluded on WebGL, where that native SDK has no binary at all.
#if AGAME_FIREBASE && AGAME_FIREBASE_ANALYTICS
#if !UNITY_WEBGL
using Firebase.Analytics;
#endif

namespace AGame.ContentPipeline
{
    /// <summary>
    /// Thin wrapper around Firebase.Analytics.FirebaseAnalytics. Named "...Manager" (rather than
    /// reusing the SDK's own "FirebaseAnalytics" type name) to avoid colliding with the SDK type
    /// (this class lives in the AGame.ContentPipeline.Firebase namespace, but the SDK type is
    /// referenced unqualified below via the using directive).
    ///
    /// Unlike the other Firebase*Manager wrappers, calls here are NOT gated on FirebaseManager
    /// readiness: the Firebase Analytics SDK buffers events internally and is safe to call before
    /// dependency resolution finishes, and the earliest events (app_open, first screen, onboarding)
    /// are exactly the ones we don't want to drop. It still derives from FirebaseFeatureManager for
    /// the singleton/OnInitialized plumbing, but doesn't use the IsReady/CheckReady guard.
    ///
    /// Every public method below silently no-ops on WebGL (see FirebaseManager.cs's file header) —
    /// this project's WebGL build reports analytics through a separate JS bridge instead.
    /// </summary>
    public class FirebaseAnalyticsManager : FirebaseFeatureManager<FirebaseAnalyticsManager>
    {
        protected override void OnFirebaseReady()
        {
            // Nothing else to set up — FirebaseAnalytics is usable as soon as Firebase itself is.
        }

        // ---------------- Public API ----------------

        public void SetAnalyticsCollectionEnabled(bool enabled)
        {
#if !UNITY_WEBGL
            FirebaseAnalytics.SetAnalyticsCollectionEnabled(enabled);
#endif
        }

        public void SetUserId(string userId)
        {
#if !UNITY_WEBGL
            FirebaseAnalytics.SetUserId(userId);
#endif
        }

        public void SetUserProperty(string name, string value)
        {
#if !UNITY_WEBGL
            FirebaseAnalytics.SetUserProperty(name, value);
#endif
        }

        public void LogEvent(string eventName)
        {
#if !UNITY_WEBGL
            FirebaseAnalytics.LogEvent(eventName);
#endif
        }

        public void LogEvent(string eventName, string paramName, string paramValue)
        {
#if !UNITY_WEBGL
            FirebaseAnalytics.LogEvent(eventName, paramName, paramValue);
#endif
        }

        public void LogEvent(string eventName, string paramName, double paramValue)
        {
#if !UNITY_WEBGL
            FirebaseAnalytics.LogEvent(eventName, paramName, paramValue);
#endif
        }

#if !UNITY_WEBGL
        /// <summary>For events needing more than one parameter — build with `new Parameter("name", value)` entries. Not available on WebGL: Parameter is a native-SDK type with no WebGL binary to back it.</summary>
        public void LogEvent(string eventName, params Parameter[] parameters)
        {
            FirebaseAnalytics.LogEvent(eventName, parameters);
        }
#endif
    }
}
#endif
