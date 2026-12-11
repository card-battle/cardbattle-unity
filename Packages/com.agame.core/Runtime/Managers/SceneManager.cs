using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnitySceneManager = UnityEngine.SceneManagement.SceneManager;

namespace AGame.Core
{
    /// <summary>
    ///     Thin async wrapper around Unity's scene loading.
    ///
    ///     Exposes loading lifecycle events instead of depending on a concrete loading-screen
    ///     UI, so any project can subscribe (e.g. show/hide an overlay, drive a progress bar)
    ///     without this package having to reference that UI.
    /// </summary>
    public static class SceneManager
    {
        /// <summary>Raised right before a scene starts loading.</summary>
        public static event Action LoadStarted;

        /// <summary>Raised with load progress in the 0..1 range while a scene is loading.</summary>
        public static event Action<float> LoadProgress;

        /// <summary>Raised once the scene has finished loading and activating.</summary>
        public static event Action LoadCompleted;

        /// <summary>True while a scene load is in flight. Prevents overlapping loads.</summary>
        public static bool IsLoading { get; private set; }

        /// <summary>
        ///     Loads a scene by name asynchronously, reporting progress through <see cref="LoadProgress" />.
        ///     No-op if a load is already running.
        /// </summary>
        public static async UniTask LoadScene(string scene, CancellationToken cancellationToken = default)
        {
            if (IsLoading)
            {
                GameLog.LogWarning($"[SceneManager] Ignored LoadScene('{scene}') because a load is already in progress.");
                return;
            }

            if (string.IsNullOrEmpty(scene))
            {
                GameLog.LogError("[SceneManager] LoadScene called with a null or empty scene name.");
                return;
            }

            IsLoading = true;
            LoadStarted?.Invoke();

            try
            {
                var operation = UnitySceneManager.LoadSceneAsync(scene);
                if (operation == null)
                {
                    GameLog.LogError($"[SceneManager] Could not start loading scene '{scene}'. " +
                                    "Is it added to the Build Settings?");
                    return;
                }

                while (!operation.isDone)
                {
                    LoadProgress?.Invoke(operation.progress);
                    await UniTask.Yield(PlayerLoopTiming.Update, cancellationToken);
                }

                LoadProgress?.Invoke(1f);
                LoadCompleted?.Invoke();
            }
            finally
            {
                IsLoading = false;
            }
        }
    }
}
