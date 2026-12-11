using UnityEngine;

namespace AGame.Core
{
    /// <summary>
    ///     Type-safe wrapper around <see cref="PlayerPrefs" />.
    ///
    ///     PlayerPrefs only understands int/float/string, so this adds bool support
    ///     (stored as 0/1) and object support (stored as JSON via <see cref="JsonUtility" />),
    ///     and auto-saves on every write so a crash/force-quit doesn't lose data.
    ///     Keep it as the single entry point for persistence so keys and encoding stay consistent.
    /// </summary>
    public static class SaveManager
    {
        public static void SetInt(string key, int value)
        {
            PlayerPrefs.SetInt(key, value);
            PlayerPrefs.Save();
        }

        public static int GetInt(string key, int defaultValue = 0)
        {
            return PlayerPrefs.GetInt(key, defaultValue);
        }

        public static void SetFloat(string key, float value)
        {
            PlayerPrefs.SetFloat(key, value);
            PlayerPrefs.Save();
        }

        public static float GetFloat(string key, float defaultValue = 0f)
        {
            return PlayerPrefs.GetFloat(key, defaultValue);
        }

        public static void SetString(string key, string value)
        {
            PlayerPrefs.SetString(key, value);
            PlayerPrefs.Save();
        }

        public static string GetString(string key, string defaultValue = "")
        {
            return PlayerPrefs.GetString(key, defaultValue);
        }

        public static void SetBool(string key, bool value)
        {
            PlayerPrefs.SetInt(key, value ? 1 : 0);
            PlayerPrefs.Save();
        }

        public static bool GetBool(string key, bool defaultValue = false)
        {
            return PlayerPrefs.GetInt(key, defaultValue ? 1 : 0) == 1;
        }

        /// <summary>
        ///     Serializes a serializable object/struct to JSON and stores it under key.
        ///     Note: <see cref="JsonUtility" /> only serializes public fields and [SerializeField]
        ///     members; it can't serialize a bare Dictionary or a plain top-level value type.
        /// </summary>
        public static void SetObject<T>(string key, T value)
        {
            SetString(key, JsonUtility.ToJson(value));
        }

        /// <summary>
        ///     Reads and deserializes an object previously stored with <see cref="SetObject{T}" />.
        ///     Returns defaultValue if the key is missing or the stored JSON can't be parsed.
        /// </summary>
        public static T GetObject<T>(string key, T defaultValue = default)
        {
            if (!HasKey(key)) return defaultValue;

            var json = PlayerPrefs.GetString(key);
            if (string.IsNullOrEmpty(json)) return defaultValue;

            try
            {
                return JsonUtility.FromJson<T>(json);
            }
            catch (System.Exception e)
            {
                GameLog.LogError($"[SaveManager] Failed to deserialize key '{key}' as {typeof(T)}: {e.Message}");
                return defaultValue;
            }
        }

        public static bool HasKey(string key)
        {
            return PlayerPrefs.HasKey(key);
        }

        /// <summary>Removes a single saved key.</summary>
        public static void Delete(string key)
        {
            PlayerPrefs.DeleteKey(key);
            PlayerPrefs.Save();
        }

        /// <summary>Wipes ALL PlayerPrefs for this app. Irreversible — use with care.</summary>
        public static void DeleteAll()
        {
            PlayerPrefs.DeleteAll();
            PlayerPrefs.Save();
        }
    }
}
