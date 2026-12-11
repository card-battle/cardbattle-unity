#if AGAME_FIREBASE
using System.Collections.Generic;
using UnityEngine;

namespace AGame.ContentPipeline
{
    /// <summary>Key + fallback value for FirebaseConfig.RemoteConfigDefaults. Value is plain text — Firebase itself stores/transmits Remote Config values as strings and parses them into bool/long/double on demand, so this mirrors the console's own default-value fields rather than needing a type dropdown per entry.</summary>
    [System.Serializable]
    public class RemoteConfigDefaultValue
    {
        public string Key;
        public string Value;
    }

    /// <summary>
    /// Single source of truth for Firebase-related tunables: flip values in the Inspector, no
    /// code changes needed. Referenced by FirebaseRemoteConfigManager.
    /// </summary>
    [CreateAssetMenu(fileName = "FirebaseConfig", menuName = "AGame/Content Pipeline/Firebase Config")]
    public class FirebaseConfig : ScriptableObject
    {
        [Header("Remote Config")]
        [Tooltip(
            "Minimum time between real network fetches; a cached result is reused within this window (Firebase's own default is 12h). 0 disables caching — useful during development.")]
        [SerializeField]
        private long _remoteConfigCacheExpirationSeconds = 0;

        [Tooltip(
            "Opt into Firebase's Real-time Remote Config: listens for the console publishing new values and automatically Activate()s them (no polling Fetch() needed). Fires OnRemoteConfigUpdated after each auto-activate.")]
        [SerializeField]
        private bool _realTimeRemoteConfig = false;

        [Tooltip(
            "In-app fallback values, applied via SetDefaultsAsync before the first Fetch(). Used whenever a key hasn't been overridden yet by a successful fetch — first launch before any network call, offline, or a fetch/activate failure.")]
        [SerializeField]
        private List<RemoteConfigDefaultValue> _remoteConfigDefaults = new();

        public long RemoteConfigCacheExpirationSeconds => _remoteConfigCacheExpirationSeconds;
        public bool RealTimeRemoteConfig => _realTimeRemoteConfig;

        public Dictionary<string, object> RemoteConfigDefaults
        {
            get
            {
                var defaults = new Dictionary<string, object>();
                foreach (var entry in _remoteConfigDefaults)
                {
                    if (!string.IsNullOrEmpty(entry.Key)) defaults[entry.Key] = entry.Value;
                }
                return defaults;
            }
        }
    }
}
#endif
