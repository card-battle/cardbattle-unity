using System;
using AGame.ContentPipeline;
using UnityEngine;
using AGame.Core;
using Cysharp.Threading.Tasks;

/// <summary>
/// Entry-point scene (build index 0, before LoginScene): its only job is handing off
/// to LoginScene once ready. The persistent singletons (GameManager, NetworkManager,
/// UIManager, ...) don't need code here — they're SingletonMono GameObjects placed
/// directly in this scene, so their own Awake() registers + DontDestroyOnLoads them
/// as soon as the scene loads. Routed through BaseScene.LoadSceneAsync (rather than a
/// raw SceneManager.LoadScene) so a future Addressables label assigned here gets
/// preloaded first, same as HomeScene will via Constant.PreloadLabel.
/// </summary>
public class BootstrapScene : BaseScene
{
#if AGAME_HYBRIDCLR
    [SerializeField] private HybridCLRConfig _hybridCLRConfig;
#endif
    [SerializeField] private GameObject _debugConsole;
    
    private void Start()
    {
        // Hides only Unity's on-screen error console; Development Builds keep profiler, debugger and logcat.
        Debug.developerConsoleEnabled = false;

        ApplyWebFrameRate();

        if (_debugConsole != null)
        {
// Decoupled from ENABLE_LOGGING (GameLog must stay on in builds); add ENABLE_DEBUG_CONSOLE define to show it on device.
#if ENABLE_DEBUG_CONSOLE && !UNITY_EDITOR
            _debugConsole.SetActive(true);
#else
            _debugConsole.SetActive(false);
#endif
        }

        Boot().Forget();
    }

    /// <summary>
    /// Undoes SettingsManager's Application.targetFrameRate cap for Web builds only.
    ///
    /// SettingsManager (com.agame.core, a SingletonMono sitting in this scene) applies
    /// targetFrameRate = 60 with vSyncCount = 0 on every platform — values chosen for
    /// Android, where a fixed cap is what you want. On Web that combination makes Unity
    /// drive its own 60Hz cadence instead of following the display: per Unity's docs,
    /// content renders at the native display refresh rate only when vSyncCount = 0 AND
    /// targetFrameRate = -1. Any other value runs out of phase with the browser
    /// compositor on a panel that isn't exactly 60Hz (120Hz ProMotion, most external
    /// monitors), which shows up as tearing — worse the larger the canvas, since a bigger
    /// backing store makes frames likelier to overrun a refresh interval.
    ///
    /// Done here rather than on the SettingsManager component because that value is
    /// shared with Android (which should keep its 60 cap) and the component lives in a
    /// package we don't edit. Start() runs after every Awake() in the scene, so
    /// SettingsManager has already applied its own value by this point.
    /// </summary>
    private void ApplyWebFrameRate()
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;
        GameLog.Log("[BootstrapScene] Web build: targetFrameRate = -1 (browser drives the frame rate via requestAnimationFrame).");
#endif
    }

    private async UniTask LoadHybridCLR()
    {
#if AGAME_HYBRIDCLR
        try
        {
            IAssetProvider assetProvider = new FallbackAssetProvider(new AddressablesProvider(),new ResourcesProvider());
            await HybridCLRLoader.LoadAsync(assetProvider, _hybridCLRConfig);
            GameLog.Log("[BootstrapScene] HybridCLR hot update assemblies loaded.");

            HybridCLRLoader.InvokeEntryPoint("HotUpdate", "HotUpdateEntry");
        }
        catch (Exception e)
        {
            // Network failure, missing/misconfigured remote content, etc. - the rest of
            // the game has no dependency on hot-update code running, so continue without
            // it (no hotfix jobs, no hot-update assembly) rather than letting this
            // propagate as an unhandled exception.
            GameLog.LogError($"[BootstrapScene] HybridCLR hot update failed to load, continuing without it: {e}");
        }
#else
        // Defensive fallback for any build target where AGAME_HYBRIDCLR isn't defined (every
        // current target, including WebGL, has it on — see ProjectSettings.asset) — same
        // no-op-and-continue outcome as a failed load above, just without ever attempting one.
        await UniTask.CompletedTask;
        GameLog.Log("[BootstrapScene] AGAME_HYBRIDCLR not defined for this build target — skipping hot update load.");
#endif
    }

    private async UniTask Boot()
    {
        try
        {
            // Fire-and-forget: populates SoundManager's audio pool in the background. Nothing
            // plays a sound this early, so boot shouldn't wait on it. ClipLoader routes clip
            // resolution through Addressables instead of SoundManager's Resources.Load default,
            // so audio clips don't have to ship baked into every build.
            if (SoundManager.HasInstance)
            {
                SoundManager.Instance.ClipLoader = key => AddressableManager.Instance.LoadAssetAsync<AudioClip>(key);
                SoundManager.Instance.Load().Forget();
            }

            // Wait for hot-update assemblies before loading LoginScene. LoadHybridCLR
            // swallows its own failures, so a failed load just logs and continues here.
            await LoadHybridCLR();

            // Addressable content is deliberately NOT preloaded here any more. This scene has no
            // canvas, so every wait it takes is a black screen the player can't read progress
            // from and a failure it can't report — which is why the old "Language" preload was
            // capped at 3s, a limit set by how long a black screen stays tolerable rather than by
            // how long the download actually needs. That cap meant it frequently didn't finish
            // and the work spilled into the next scene anyway. LoginScene now owns the whole
            // preload (Stage.LoadAddressable, behind PanelLoadAsset's slider), where the wait is
            // visible, can afford a real budget, and — because it starts in LoginScene.Start
            // rather than after the intro animation — overlaps that animation instead of
            // following it. LanguageManager.Awake kicks off AddressableManager.InitializeAsync on
            // its own, so nothing here needs to force initialization either.
            await LoadSceneAsync(Constant.LoginScene);
        }
        catch (Exception e)
        {
            // Nothing awaits Boot() (fire-and-forget from Start) - cover the whole body, or an
            // exception here would surface as an unobserved-task crash instead of a logged,
            // recoverable one. No blocking retry popup - just retry the normal LoginScene load
            // path once instead of stranding the player on a black Bootstrap screen.
            GameLog.LogError($"[BootstrapScene] Boot failed, retrying LoginScene load: {e}");
            await LoadSceneAsync(Constant.LoginScene);
        }
    }

}