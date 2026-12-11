using UnityEngine;

namespace AGame.Core
{
    public abstract class SingletonMono<T> : MonoBehaviour where T : MonoBehaviour
    {
        private static T _instance;
        private static bool _isQuitting;

        /// <summary>
        ///     Access the singleton instance. Returns null if the application
        ///     is quitting, to avoid recreating objects during shutdown.
        /// </summary>
        public static T Instance
        {
            get
            {
                if (_isQuitting)
                {
                    GameLog.LogWarning($"[Singleton] Instance of '{typeof(T)}' requested after " +
                                      "application quit. Returning null.");
                    return null;
                }

                if (_instance == null)
                {
                    _instance = FindFirstObjectByType<T>();

                    if (_instance == null)
                    {
                        var go = new GameObject($"{typeof(T).Name} (Singleton)");
                        _instance = go.AddComponent<T>();
                    }
                    else
                    {
                        // Found an existing scene object whose own Awake() hasn't necessarily run
                        // yet - Unity doesn't guarantee Awake() order across different components,
                        // so a caller (e.g. another singleton's own Awake()) can reach here first.
                        // Without this, that object's later Awake() finds _instance already set to
                        // itself and skips both branches below, silently never calling
                        // DontDestroyOnLoad - it would then be destroyed on the next scene load.
                        DontDestroyOnLoad(_instance.gameObject);
                    }
                }

                return _instance;
            }
        }

        public static bool HasInstance => _instance != null && !_isQuitting;

        protected virtual void Awake()
        {
            if (_instance == null)
            {
                _instance = this as T;
                DontDestroyOnLoad(gameObject);
            }
            else if (_instance != this)
            {
                GameLog.LogWarning($"[Singleton] Duplicate instance of '{typeof(T)}' " +
                                  $"on '{gameObject.name}' destroyed.");
                Destroy(gameObject);
            }
        }

        protected virtual void OnDestroy()
        {
            if (_instance == this) _instance = null;
        }

        protected virtual void OnApplicationQuit()
        {
            _isQuitting = true;
        }
    }
}