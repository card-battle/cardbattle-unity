using System;
using System.Collections;
using System.Collections.Concurrent;
using UnityEngine;

// ReSharper disable once CheckNamespace

namespace Solana.Unity.SDK
{
    /// <summary>LOCAL PATCH (see PATCHES.md #45). Android's only signal for "the app really went
    /// to the background" is <c>OnApplicationPause</c>; <c>Application.focusChanged</c> also fires
    /// for a notification shade or a biometric prompt. Same hidden-GameObject pattern as
    /// the SDK's other hidden lifecycle hooks.</summary>
    public static class AppPauseBridge
    {
        private const string BridgeGameObjectName = "SolanaAppPauseBridge";

        private static PauseBridge _bridge;

        // Plain bool, never a UnityEngine.Object comparison: Run() may be called from a worker
        // thread, where Unity's fake-null check on a destroyed object is not legal.
        private static volatile bool _bridgeAlive;

        // Coroutines can only be started on the main thread, but a wallet round-trip can begin on
        // any thread — so requests are queued here and Update() starts them.
        private static readonly ConcurrentQueue<IEnumerator> PendingRoutines = new();

        /// <summary>True when the app was pushed to the background, false when it came back.
        /// Only ever raised on the main thread. Never fires outside play mode.</summary>
        public static event Action<bool> PauseChanged;

        /// <summary>Creates the bridge once. Main thread and play mode only: in the Editor there
        /// is no player to pause and coroutines are not pumped, so callers degrade to no watchdog
        /// rather than to a broken one.</summary>
        public static void Ensure()
        {
            if (_bridgeAlive && _bridge != null) return;
            if (!Application.isPlaying) return;

            var go = new GameObject(BridgeGameObjectName) { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(go);
            _bridge = go.AddComponent<PauseBridge>();
            _bridgeAlive = true;
        }

        /// <summary>Queues a coroutine to run on the bridge. Thread safe, and a silent no-op when
        /// no bridge exists (Editor, or before <see cref="Ensure"/>) — a caller that needs the
        /// watchdog must arm it through a signal it can also observe missing.</summary>
        public static void Run(IEnumerator routine)
        {
            if (routine == null || !_bridgeAlive) return;
            PendingRoutines.Enqueue(routine);
        }

        private sealed class PauseBridge : MonoBehaviour
        {
            private void Update()
            {
                while (PendingRoutines.TryDequeue(out var routine)) StartCoroutine(routine);
            }

            // Unity calls this with true when the player is backgrounded and false on resume.
            private void OnApplicationPause(bool paused) => PauseChanged?.Invoke(paused);

            private void OnDestroy()
            {
                _bridgeAlive = false;
                _bridge = null;
            }
        }
    }
}
