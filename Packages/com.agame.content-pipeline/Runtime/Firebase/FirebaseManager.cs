// This class shell always compiles (any platform, including WebGL) — only the native Firebase
// SDK plumbing inside it is excluded on WebGL. Splitting it this way (rather than excluding the
// whole class, as v0.3.7 did) matters because Bootstrap.unity — shared across every platform's
// build — carries a serialized MonoBehaviour reference to this exact class. Excluding the class
// entirely made that reference resolve to nothing under a WebGL player, which Unity reports as
// "The referenced script is missing" on every load, rather than a compile error caught once at
// build time. The native Firebase Unity SDK still ships no WebGL binary at all — every precompiled
// Firebase DLL's importer disables the Web/WebStreamed platform flags — so the actual
// FirebaseApp.CheckAndFixDependenciesAsync call and anything typed with a Firebase SDK type
// (DependencyStatus, FirebaseApp) stays behind #if !UNITY_WEBGL. WebGL's own Firebase integration
// goes through a separate JS bridge instead (see Assets/WebGLTemplates/.../index.html and the
// project-local FirebaseManager/FirebaseAnalyticsManager/etc. in Assembly-CSharp) — this stub
// exists purely so the shared scene's component resolves to a real (if inert) MonoBehaviour there.
#if AGAME_FIREBASE
using System;
using AGame.Core;
#if !UNITY_WEBGL
using Cysharp.Threading.Tasks;
using Firebase;
#endif
using UnityEngine;

namespace AGame.ContentPipeline
{
    /// <summary>
    /// Persistent singleton that resolves and initializes the native Firebase SDK
    /// (FirebaseApp.CheckAndFixDependenciesAsync — on Android this also checks/updates
    /// Google Play services). Dependency resolution is async and can take a few frames,
    /// or fail on devices with missing/outdated Play services, so other Firebase
    /// wrappers (FirebaseAnalyticsManager, FirebaseRemoteConfigManager) must wait for
    /// OnInitialized rather than touching the native SDK directly from their own Awake.
    ///
    /// Only compiled when AGAME_FIREBASE is defined - PackageDefineSync adds that define
    /// automatically on the next domain reload once the Firebase.App assembly is present
    /// (e.g. after importing it via the Package Importer window). On WebGL, IsReady/OnInitialized
    /// stay permanently false/unfired — see the file header for why.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public class FirebaseManager : SingletonMono<FirebaseManager>
    {
        public event Action OnInitialized;
        public bool IsReady { get; private set; }

#if !UNITY_WEBGL
        public event Action<DependencyStatus> OnInitializationFailed;
        public FirebaseApp App { get; private set; }
#endif

        protected override void Awake()
        {
            base.Awake();

            if (Instance == this)
            {
#if !UNITY_WEBGL
                Initialize();
#endif
            }
        }

#if !UNITY_WEBGL
        private async UniTaskVoid Initialize()
        {
            DependencyStatus status;
            try
            {
                status = await FirebaseApp.CheckAndFixDependenciesAsync().AsUniTask();
                await UniTask.SwitchToMainThread();
            }
            catch (Exception e)
            {
                await UniTask.SwitchToMainThread();
                GameLog.LogError($"[FirebaseManager] CheckAndFixDependenciesAsync faulted: {e}");
                OnInitializationFailed?.Invoke(DependencyStatus.UnavailableOther);
                return;
            }

            if (status == DependencyStatus.Available)
            {
                App = FirebaseApp.DefaultInstance;
                IsReady = true;
                GameLog.Log("[FirebaseManager] Initialized.");
                OnInitialized?.Invoke();
            }
            else
            {
                GameLog.LogError($"[FirebaseManager] Dependencies not available: {status}");
                OnInitializationFailed?.Invoke(status);
            }
        }
#endif
    }
}
#endif
