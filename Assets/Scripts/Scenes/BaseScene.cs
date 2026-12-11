using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AGame.ContentPipeline;
using AGame.Core;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;

/// <summary>
/// Base class for scene-controller scripts (LoginScene, HomeScene, ...). Handles
/// preloading a scene's Addressable dependencies — by label — before switching to
/// it, showing progress through UIManager's loading popup.
/// </summary>
public abstract class BaseScene : MonoBehaviour
{
    /// <summary>
    /// Addressables' AsyncOperationHandle.PercentComplete can sit at ~100% for a while
    /// before IsDone actually flips true, and none of the project's group schemas set a
    /// request timeout — so a stalled download (flaky connection, dead host) never errors
    /// out on its own and would otherwise hang PreloadAssetsAsync's await forever, leaving
    /// the loading popup stuck. These bound both network calls so a stall surfaces as a
    /// catchable TimeoutException (handled by the existing catch (Exception) below) instead.
    /// </summary>
    private const int DownloadSizeTimeoutSeconds = 15;
    private const int DownloadDependenciesTimeoutSeconds = 60;

    /// <summary>
    /// Bounds AddressableManager.InitializeAsync() — the one await in this file that had no
    /// timeout at all. Addressables' catalog fetch runs inside it, and with
    /// AddressableAssetSettings' CatalogRequestsTimeout left at 0 a remote catalog that accepted
    /// the connection and then never sent a body (observed against the S3 host: catalog_*.hash
    /// served fine while catalog_*.bin stalled indefinitely) parked this await forever. Nothing
    /// downstream — LanguageManager's init, HybridCLR's load, the LoginScene switch — ever ran,
    /// so the app sat on a black Bootstrap screen with no error logged at all. Surfaces as a
    /// TimeoutException folded into the false return by the catch (Exception) below.
    /// </summary>
    private const int InitializeTimeoutSeconds = 30;

    /// <summary>
    /// Bounds PreloadLanguageTablesAsync's table load. The Localization groups are the only
    /// Remote.LoadPath content in the project, so a bad catalog or an unreachable CDN strands
    /// this await specifically — and like the rest of that method it's non-fatal, so a timeout
    /// just means the destination scene falls back to on-demand table loads.
    /// </summary>
    private const int LanguageTablesTimeoutSeconds = 20;

    /// <summary>
    /// How long a download is allowed to run before the loading popup actually appears.
    /// GetDownloadSizeAsync can report a false-positive nonzero size on WebGL — Addressables'
    /// Caching API has no persistent-bundle-cache backing in the browser the way Android's
    /// on-disk cache does, so it re-reports "needs downloading" on every scene transition even
    /// when the bytes are actually served instantly from the browser's own HTTP cache. Without
    /// this debounce, every WebGL scene switch flashes the popup for content that was already
    /// local; a genuinely slow download still shows it once this window elapses.
    /// </summary>
    private const int ShowLoadingDebounceMs = 200;

    /// <summary>
    /// Downloads (but does not load into memory) every Addressable tagged with any of
    /// labels (union). Progress is reported via onProgress if given (e.g. a scene's
    /// own status-text event), otherwise falls back to UIManager's loading popup.
    /// onProgressValue is the same progress as a raw 0-1 fraction, for a caller driving its own
    /// progress bar (LoginScene's PanelLoadAsset slider) rather than a text line. It is delivered
    /// independently of reportProgress, so a caller can take the numbers while suppressing the
    /// string reporting entirely.
    /// Pass reportProgress: false for neither — a caller with no UI up yet to report into
    /// (BootstrapScene's Language preload runs before any scene exists). That used to be
    /// expressed by passing a do-nothing onProgress purely to be non-null, which read as
    /// "this caller wants progress messages" and cost a LanguageManager lookup per tick to
    /// build a string the lambda then threw away.
    /// Returns true if nothing needed downloading or the download succeeded; false if
    /// it failed (logged via Debug.LogError) — callers must decide how to handle that
    /// (retry, block the transition, etc.). Never throws: every failure path (a stalled
    /// download hitting DownloadSizeTimeoutSeconds/DownloadDependenciesTimeoutSeconds, any
    /// other Addressables exception, even a failure while hiding the loading popup itself)
    /// is caught internally and folded into the true/false result instead, so a caller can
    /// always safely `await` this without its own try/catch.
    /// </summary>
    protected async UniTask<bool> PreloadAssetsAsync(IEnumerable<string> labels, Action<string> onProgress = null,
        bool reportProgress = true, Action<float> onProgressValue = null)
    {
        var labelList = labels?.Where(l => !string.IsNullOrEmpty(l)).ToList();
        if (labelList == null || labelList.Count == 0) return true;

#if !AGAME_ADDRESSABLES
        // Defensive fallback for any build target where AGAME_ADDRESSABLES isn't defined —
        // there's no Addressables package to preload with, so treat it the same as "nothing
        // needed downloading" rather than faulting every scene transition.
        GameLog.LogWarning(
            $"[BaseScene] AGAME_ADDRESSABLES not defined for this build target — skipping preload for labels '{string.Join(", ", labelList)}'.");
        await UniTask.CompletedTask;
        return true;
#else
        // Tracks whether this call actually put UIManager's loading popup up (i.e. it fell
        // back to it because no onProgress was given AND a download actually started) — the
        // finally below only hides it in that same case, so a caller using its own onProgress,
        // or a no-op preload that returned before ever showing it, doesn't blind-hide a popup
        // some other in-flight flow put up for an unrelated reason.
        bool shownLoading = false;
        // Guards Report() against a Progress<float> callback delivered (via its captured
        // SynchronizationContext.Post) after this method has already moved on to `finally` and
        // hidden the popup — UniTask's scheduling can deliver the final ~100% callback a frame
        // late (observed on WebGL), and without this guard that stray call would resurrect
        // UIManager's shared loading popup with nothing left scheduled to ever hide it again.
        bool active = true;

        void Report(string message)
        {
            if (!active || !reportProgress) return;
            if (onProgress != null) onProgress(message);
            else
            {
                UIManager.Instance.ShowLoading(message);
                shownLoading = true;
            }
        }

        try
        {
            try
            {
                await AddressableManager.Instance.InitializeAsync()
                    .Timeout(TimeSpan.FromSeconds(InitializeTimeoutSeconds), DelayType.Realtime);

                long downloadSize = await AddressableManager.Instance.GetDownloadSizeAsync(labelList)
                    .Timeout(TimeSpan.FromSeconds(DownloadSizeTimeoutSeconds), DelayType.Realtime);
                if (downloadSize <= 0) return true;

                string lastMessage = reportProgress
                    ? LanguageManager.Localized(LanguageManager.StringTableId.Common, "LOADING", "Loading...")
                    : null;

                // A caller-supplied onProgress owns its own UI/flicker handling — forward every
                // tick to it immediately, same as before the debounce below was added. Only the
                // fallback path (UIManager's shared popup) is debounced.
                if (onProgress != null) Report(lastMessage);

                // A plain UniTask from DownloadDependenciesAsync can only be awaited once, even
                // wrapped in .Preserve() (racing it via WhenAny below and then awaiting it again
                // throws "Already continuation registered"). UniTaskCompletionSource is the
                // multi-subscriber-safe primitive: WhenAny and the possible second await both
                // observe the same completion independently.
                var downloadDone = new UniTaskCompletionSource();
                RunDownload().Forget();

                async UniTaskVoid RunDownload()
                {
                    try
                    {
                        await AddressableManager.Instance.DownloadDependenciesAsync(
                                labelList,
                                new Progress<float>(p =>
                                {
                                    // Bail before building the message, not after: a discarded
                                    // message must not cost a LanguageManager lookup. That lookup
                                    // is synchronous and drives the String Table's load to
                                    // completion on the main thread (AsyncOperationHandle.
                                    // WaitForCompletion), and the tables live in Remote
                                    // Addressables groups — so for a table not yet in memory it
                                    // blocks on a UnityWebRequest, which offline is a DNS failure
                                    // per tick. That froze Bootstrap rather than merely logging.
                                    // lastMessage stays on the generic "Loading..." seeded above
                                    // until a tick actually has somewhere to report to, which is
                                    // exactly what the debounce path below wants anyway.
                                    onProgressValue?.Invoke(p);
                                    if (!reportProgress) return;
                                    if (onProgress == null && !shownLoading) return;
                                    lastMessage = LanguageManager.Localized(LanguageManager.StringTableId.Common, "LOADING_PERCENT", $"Loading... {p * 100f:F0}%", (p * 100f).ToString("F0"));
                                    Report(lastMessage);
                                }))
                            .Timeout(TimeSpan.FromSeconds(DownloadDependenciesTimeoutSeconds), DelayType.Realtime);
                        downloadDone.TrySetResult();
                    }
                    catch (Exception e)
                    {
                        downloadDone.TrySetException(e);
                    }
                }

                if (onProgress != null)
                {
                    await downloadDone.Task;
                }
                else
                {
                    int winner = await UniTask.WhenAny(downloadDone.Task,
                        UniTask.Delay(TimeSpan.FromMilliseconds(ShowLoadingDebounceMs), DelayType.Realtime));
                    if (winner == 1) Report(lastMessage);
                    // Always await, even when downloadDone already won the race above — that only
                    // proves it completed, not that it succeeded, and this is the one place that
                    // observes RunDownload's exception (downloadDone.TrySetException) so a fast
                    // failure propagates instead of silently falling through to `return true`.
                    await downloadDone.Task;
                }

                return true;
            }
            catch (InvalidKeyException)
            {
                // None of the labels resolve to any Addressable location yet (nothing has
                // been tagged with them) — treat the same as "nothing to download", not a failure.
                GameLog.LogWarning(
                    $"[BaseScene] No Addressable location found for labels '{string.Join(", ", labelList)}' — treating preload as a no-op.");
                return true;
            }
            catch (Exception e)
            {
                // Covers every other failure, including a stalled download's TimeoutException
                // from the .Timeout() calls above — this method reports failure via its bool
                // return, it never lets an exception (Addressables' own, or a timeout) escape
                // to the caller.
                GameLog.LogError(
                    $"[BaseScene] Failed to preload assets for labels '{string.Join(", ", labelList)}': {e.Message}");
                return false;
            }
        }
        finally
        {
            // Must flip before HideLoading() below so any Progress<float> callback still in
            // flight (see `active` above) becomes a no-op instead of reshowing the popup.
            active = false;

            // Guarded on its own: if hiding the popup itself throws (e.g. UIManager.Instance
            // returns null because the app is mid-quit — see SingletonMono.Instance), that must
            // not replace/suppress whichever true/false result the try/catch above already
            // decided, nor propagate out of this "never throws" method.
            if (shownLoading)
            {
                try
                {
                    UIManager.Instance?.HideLoading();
                }
                catch (Exception e)
                {
                    GameLog.LogWarning($"[BaseScene] Failed to hide loading popup after preload, ignoring: {e.Message}");
                }
            }
        }
#endif
    }

    /// <summary>
    /// Tells the player a scene transition failed. Every caller of LoadSceneAsync already logs on
    /// a false return and then does nothing else, which leaves the button they pressed looking
    /// simply dead — no scene change, no message, nothing to distinguish "failed" from "ignored".
    /// Centralized here so all nine transition sites get the feedback from one place.
    /// </summary>
    private static void ReportSceneLoadFailed(string sceneName)
    {
        GameLog.LogError($"[BaseScene] Scene transition to '{sceneName}' failed.");
        if (!UIManager.HasInstance) return;

        UIManager.Instance.ShowToast(
            LanguageManager.Localized(LanguageManager.StringTableId.Message, "SCENE_LOAD_FAILED",
                "Couldn't load content. Check your connection and try again."),
            ToastMessage.ToastType.Error);
    }

    /// <summary>
    /// Preloads preloadLabels' Addressables (if given), then loads sceneName — through
    /// AddressableManager when Addressables is up, otherwise through SceneManager. Returns false
    /// without switching scenes if the preload failed, or if neither loader can reach the scene.
    ///
    /// Skips LoadSceneWithFallbackAsync entirely unless Addressables actually finished
    /// initializing: that method awaits InitializeAsync() before it even decides which loader to
    /// use, so a stalled catalog fetch blocked scene switches that need nothing from Addressables.
    /// Checking IsInitialized rather than racing it under a timeout is deliberate — a timeout
    /// would abandon an in-flight LoadSceneWithFallbackAsync that could still reach its own
    /// SceneManager.LoadSceneAsync later and load the scene a second time.
    ///
    /// The SceneManager fallback only reaches scenes that are still in Build Settings, which is
    /// now just Bootstrap and LoginScene — Home/Lobby/Game/QuickPlay are Addressable-hosted and
    /// disabled there, so SceneManager.LoadSceneAsync returns null for them and awaiting it would
    /// throw. Hence the CanStreamedLevelBeLoaded guard: for those scenes a cold Addressables is
    /// simply unrecoverable, and saying so via the false return beats a NullReferenceException.
    /// In practice it should be unreachable — LoginScene's Stage.LoadAddressable will not let the
    /// player past until initialization and content have both been verified.
    /// </summary>
    protected async UniTask<bool> LoadSceneAsync(string sceneName, IEnumerable<string> preloadLabels = null,
        Action<string> onProgress = null, bool reportProgress = true)
    {
        if (!await PreloadAssetsAsync(preloadLabels, onProgress, reportProgress))
        {
            ReportSceneLoadFailed(sceneName);
            return false;
        }

        UIManager.Instance.HideToast(animate: false);

#if AGAME_ADDRESSABLES
        if (AddressableManager.Instance.IsInitialized)
        {
            await AddressableManager.Instance.LoadSceneWithFallbackAsync(sceneName, sceneName);
        }
        else if (Application.CanStreamedLevelBeLoaded(sceneName))
#else
        // Defensive fallback for any build target where AGAME_ADDRESSABLES isn't defined —
        // there's no Addressables-initialized path to check, so go straight to the
        // SceneManager fallback below (or the "unreachable" case if that can't reach it either).
        if (Application.CanStreamedLevelBeLoaded(sceneName))
#endif
        {
            GameLog.LogWarning(
                $"[BaseScene] Addressables not initialized — loading '{sceneName}' straight through SceneManager, skipping the Addressable-hosted check.");
            // Fully qualified rather than importing UnityEngine.SceneManagement: AGame.Core
            // also declares a SceneManager, so the bare name would be ambiguous here.
            await UnityEngine.SceneManagement.SceneManager.LoadSceneAsync(sceneName).ToUniTask();
        }
        else
        {
            GameLog.LogError(
                $"[BaseScene] Cannot load '{sceneName}': Addressables never initialized and the scene isn't in Build Settings either (it's Addressable-hosted). Staying put.");
            ReportSceneLoadFailed(sceneName);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Forces the given String Tables into memory ahead of switching scenes — same idea as
    /// BootstrapScene's own LoginScene table preload, generalized so every scene transition can
    /// do it without repeating the HasInstance guard/try-catch. Non-fatal: a failure here just
    /// means the destination scene's LocalizeStringEvents fall back to their own on-demand load
    /// (a possible brief pop-in) instead of blocking the transition.
    /// </summary>
    protected async UniTask PreloadLanguageTablesAsync(params LanguageManager.StringTableId[] tables)
    {
        if (!LanguageManager.HasInstance) return;

        try
        {
            await LanguageManager.Instance.PreloadTablesAsync(tables)
                .Timeout(TimeSpan.FromSeconds(LanguageTablesTimeoutSeconds), DelayType.Realtime);
        }
        catch (Exception e)
        {
            GameLog.LogError($"[BaseScene] Failed to preload language tables, continuing: {e.Message}");
        }
    }
}