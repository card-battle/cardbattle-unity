using UnityEngine;

namespace AGame.Core
{
    /// <summary>Drop-in replacement for Debug.Log/LogWarning/LogError that stays silent in builds, so Production builds don't spam the console/device log.</summary>
    public static class GameLog
    {
        public static void Log(object message)
        {
            if (!IsEnabled()) return;
            Debug.Log(message);
        }

        public static void LogWarning(object message)
        {
            if (!IsEnabled()) return;
            Debug.LogWarning(message);
        }

        public static void LogError(object message)
        {
            if (!IsEnabled()) return;
            Debug.LogError(message);
        }

        /// <summary>ENABLE_LOGGING (set per Build Profile) forces logging on in non-Editor builds too — for an internal Production build that should still be verbose.</summary>
        private static bool IsEnabled()
        {
#if ENABLE_LOGGING || UNITY_EDITOR
            return true;
#else
        return false;
#endif
        }
    }
}
