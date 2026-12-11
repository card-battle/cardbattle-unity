#if AGAME_ADDRESSABLES
using System;
using System.Collections.Generic;
using AGame.Core;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.SceneManagement;

namespace AGame.ContentPipeline
{
    /// <summary>
    /// Convenience wrapper around the Addressables runtime API: ref-counted load/release
    /// by key (so callers don't have to hold onto AsyncOperationHandles themselves),
    /// catalog-update checks, and pre-download of remote bundle dependencies with
    /// progress reporting (useful before loading content hosted off-device).
    /// </summary>
    public class AddressableManager : SingletonMono<AddressableManager>
    {
        // Realtime (not scaled by Time.timeScale) so progress keeps advancing while paused -
        // the underlying download isn't affected by gameplay time scale either.
        private const int ProgressPollIntervalMs = 100;

        /// <summary>
        /// Ceiling on a single initialization attempt. Addressables' own catalog fetch runs inside
        /// InitializeInternal, and a remote catalog host that accepts the connection then never
        /// sends a body leaves it pending indefinitely — observed against S3, where catalog_*.hash
        /// served fine while catalog_*.bin stalled. Without this the shared _initTask never
        /// settles: a caller that gives up via its own .Timeout() does NOT cancel the underlying
        /// operation, so _initStarted stays true and every later InitializeAsync() in that session
        /// inherits the same dead task, with no error ever surfaced. Bounding it here turns the
        /// stall into a TimeoutException, which the catch below converts into a retryable state.
        /// </summary>
        private const int InitializeTimeoutSeconds = 30;

        /// <summary>
        /// Same remote-stall failure mode as InitializeTimeoutSeconds above, but for every OTHER
        /// Addressables operation this manager wraps (download-size checks, dependency downloads,
        /// key/location lookups) via RunAndRelease/RunWithProgressAndRelease/KeyExistsAsync -
        /// observed 2026-09-15 against S3 HEAD requests for content bundles (GetDownloadSizeAsync),
        /// not just the catalog. Unlike InitializeAsync's shared _initTask, each of these calls its
        /// own fresh AsyncOperationHandle, so a stalled one doesn't block later independent calls
        /// from succeeding - but without a timeout here, an unbounded await never reaches its
        /// `finally`, so Addressables.Release() never runs and the underlying UnityWebRequest is
        /// never aborted. On a browser (WebGL) that leaves the stalled request permanently holding
        /// one of the handful of concurrent per-origin connection slots, so later retries to
        /// completely different, healthy URLs on the same host start queuing behind zombie
        /// requests too. Bounding every operation here guarantees release/abort even on a stall.
        /// </summary>
        private const int OperationTimeoutSeconds = 30;

        [Tooltip("Drives which host remote (http/https) Addressable locations are rewritten to at runtime - see AddressableConfig.AddressablesRemoteUrl. Optional: if left unassigned, remote URLs are used exactly as baked into the build by the Addressables Profile.")]
        [SerializeField] private AddressableConfig _config;

        public bool IsInitialized { get; private set; }

        private UniTask _initTask;
        private bool _initStarted;
        private bool _disposed;
        private readonly Dictionary<string, AsyncOperationHandle> _handles = new();
        private readonly Dictionary<string, int> _refCounts = new();
        private readonly Dictionary<string, object> _loadTasks = new(); // in-flight LoadAssetAsync<T> per key

        private readonly Dictionary<string, SceneInstance> _sceneInstances = new();
        private readonly Dictionary<string, int> _sceneRefCounts = new();
        private readonly Dictionary<string, UniTask<SceneInstance>> _sceneLoadTasks = new(); // in-flight LoadSceneAsync per key

        protected override void OnDestroy()
        {
            _disposed = true;
            ReleaseAll();
            ReleaseAllScenes();
            base.OnDestroy();
        }

        // ---------------- Initialization / catalogs ----------------

        /// <summary>Initializes the Addressables runtime. Safe to call multiple times — returns the
        /// same task, shared correctly across concurrent awaiters. Always settles: an attempt that
        /// stalls rather than faults is bounded by InitializeTimeoutSeconds, so this never hands
        /// back a task that can't complete. Retries on the next call if a previous attempt failed
        /// or timed out (see InitializeInternal's catch for what a retry can and can't recover).</summary>
        public UniTask InitializeAsync()
        {
            if (!_initStarted)
            {
                _initStarted = true;
                _initTask = ShareAcrossConcurrentAwaiters(InitializeInternal());
            }
            return _initTask;
        }

        /// <summary>
        /// Wraps task so it can be safely awaited by multiple concurrent callers before it
        /// completes — unlike this project's vendored UniTask.Preserve()/MemoizeSource, which
        /// forwards OnCompleted straight to the underlying (single-consumer) source until the
        /// first GetResult() call. Two callers both registering a continuation on the same
        /// preserved UniTask before either one completes throws "Already continuation
        /// registered, can not await twice or get Status after await" on the second one - a real
        /// bug hit in practice here, since InitializeAsync() is independently awaited at startup
        /// by both LanguageManager.Awake() and BootstrapScene's preload/HybridCLR-load chains
        /// with no guaranteed ordering. A UniTaskCompletionSource's own Task property fans out to
        /// any number of concurrent awaiters correctly, so route every "cache and share an
        /// in-flight UniTask" site through this instead of .Preserve().
        /// </summary>
        private static UniTask ShareAcrossConcurrentAwaiters(UniTask task)
        {
            var tcs = new UniTaskCompletionSource();
            Run(task, tcs).Forget();
            return tcs.Task;

            static async UniTaskVoid Run(UniTask t, UniTaskCompletionSource completionSource)
            {
                try
                {
                    await t;
                    completionSource.TrySetResult();
                }
                catch (Exception e)
                {
                    completionSource.TrySetException(e);
                }
            }
        }

        /// <summary>Generic-result overload of <see cref="ShareAcrossConcurrentAwaiters(UniTask)"/> — see its doc comment.</summary>
        private static UniTask<T> ShareAcrossConcurrentAwaiters<T>(UniTask<T> task)
        {
            var tcs = new UniTaskCompletionSource<T>();
            Run(task, tcs).Forget();
            return tcs.Task;

            static async UniTaskVoid Run(UniTask<T> t, UniTaskCompletionSource<T> completionSource)
            {
                try
                {
                    var result = await t;
                    completionSource.TrySetResult(result);
                }
                catch (Exception e)
                {
                    completionSource.TrySetException(e);
                }
            }
        }

        private async UniTask InitializeInternal()
        {
            try
            {
                GameLog.Log("[AddressableManager] Initializing...");

                // Rewrites remote (http/https) locations to the configured host
                // (AddressableConfig.AddressablesRemoteUrl) instead of whatever the Addressables
                // Profile baked in at build time.
                Addressables.ResourceManager.InternalIdTransformFunc = TransformInternalId;

                await Addressables.InitializeAsync(false).ToUniTask()
                    .Timeout(TimeSpan.FromSeconds(InitializeTimeoutSeconds), DelayType.Realtime);
                IsInitialized = true;
                GameLog.Log("[AddressableManager] Initialized.");
            }
            catch (Exception e)
            {
                // Allow the next InitializeAsync() call to retry instead of returning this
                // same failed task forever (e.g. after a transient network error), and — via
                // InitializeTimeoutSeconds above — reach this reset at all when the underlying
                // operation stalls rather than faults.
                //
                // Caveat worth knowing at the call site: Addressables.InitializeAsync caches its
                // own operation internally, so a retry after a *stall* may await that same
                // pending operation again and time out the same way. What this guarantees is that
                // every attempt terminates and reports, never that a stalled host becomes
                // reachable — callers should surface the failure rather than retry silently
                // forever.
                _initStarted = false;
                GameLog.LogError($"[AddressableManager] Initialization failed: {e.Message}");
                throw;
            }
        }

        private string TransformInternalId(IResourceLocation location)
        {
            string id = location.InternalId;
            if (string.IsNullOrEmpty(id) || !id.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                return id; // not a remote URL (e.g. a local build path) — leave untouched

            // WebGL has no filesystem, so even LOCAL (bundled) Addressables content is fetched
            // over HTTP from the same origin serving the game — Application.streamingAssetsPath
            // itself returns an http(s) URL there, unlike every other platform where it's a real
            // filesystem path the "not http" check above already filters out. Left unguarded, that
            // made this method misclassify local content as remote and rewrite it onto the CDN
            // host below, producing a URL that was never meant to exist (e.g. "<cdn-host>/
            // addressable/StreamingAssets/aa/catalog.bin") and 403ing. Anything already under
            // streamingAssetsPath is local — leave it untouched, same as the filesystem-path case.
            if (id.StartsWith(Application.streamingAssetsPath, StringComparison.OrdinalIgnoreCase))
                return id;

            string host = _config != null ? _config.AddressablesRemoteUrl : null;
            if (string.IsNullOrEmpty(host)) return id; // no override configured — use whatever was baked into the build

            // Not idempotent to skip this ever mattering: the remote catalog's hash-versioning
            // flow derives the .bin location's InternalId from the .hash location's URL - which,
            // by the time .hash was fetched, was ALREADY run through this same transform and is
            // therefore already a real, fully-qualified host+path, not the profile's placeholder.
            // Observed 2026-09-15: re-prepending host onto an id that already starts with host
            // doubles the shared path segment baked into both (host ".../addressable" + an
            // already-real id path ".../addressable/WebGL/catalog_0.1.0.bin" -> ".../addressable/
            // addressable/WebGL/catalog_0.1.0.bin"), which 403s because that key never existed.
            if (id.StartsWith(host, StringComparison.OrdinalIgnoreCase))
                return id;

            return host.TrimEnd('/') + new Uri(id).PathAndQuery;
        }

        /// <summary>Returns the ids of remote catalogs that have updates available (empty if none).</summary>
        public async UniTask<List<string>> CheckForCatalogUpdatesAsync()
        {
            await InitializeAsync();
            return await RunAndRelease(Addressables.CheckForCatalogUpdates(false));
        }

        /// <summary>Applies updates for the given catalog ids (or all outdated catalogs if null).</summary>
        public async UniTask UpdateCatalogsAsync(List<string> catalogIds = null)
        {
            await InitializeAsync();
            await RunAndRelease(Addressables.UpdateCatalogs(catalogIds, false));
        }

        // ---------------- Remote download (pre-fetch before use) ----------------

        /// <summary>Total bytes that still need downloading for key's dependencies (0 if already cached locally or key not found).</summary>
        public async UniTask<long> GetDownloadSizeAsync(string key)
        {
            await InitializeAsync();

            if (!await KeyExistsAsync(key))
            {
                GameLog.LogWarning($"[AddressableManager] Addressable key '{key}' not found, returning 0 download size.");
                return 0;
            }

            return await RunAndRelease(Addressables.GetDownloadSizeAsync(key));
        }

        /// <summary>Total bytes still needed across every key/label's dependencies combined (union), 0 if all already cached.</summary>
        public async UniTask<long> GetDownloadSizeAsync(IEnumerable<string> keys)
        {
            await InitializeAsync();

            var validKeys = await FilterExistingKeysAsync(keys);
            if (validKeys.Count == 0) return 0;

            return await RunAndRelease(Addressables.GetDownloadSizeAsync(validKeys));
        }

        /// <summary>Downloads key's remote dependencies, reporting 0-1 progress. No-ops if already cached or key not found.</summary>
        public async UniTask DownloadDependenciesAsync(string key, IProgress<float> progress = null)
        {
            await InitializeAsync();

            if (!await KeyExistsAsync(key))
            {
                GameLog.LogWarning($"[AddressableManager] Addressable key '{key}' not found, skipping download.");
                return;
            }

            await RunWithProgressAndRelease(Addressables.DownloadDependenciesAsync(key, false), progress);
        }

        /// <summary>Downloads the union of every key/label's remote dependencies, reporting 0-1 combined progress. No-ops if already cached.</summary>
        public async UniTask DownloadDependenciesAsync(IEnumerable<string> keys, IProgress<float> progress = null)
        {
            await InitializeAsync();

            var validKeys = await FilterExistingKeysAsync(keys);
            if (validKeys.Count == 0) return;

            await RunWithProgressAndRelease(
                Addressables.DownloadDependenciesAsync(validKeys, Addressables.MergeMode.Union, false), progress);
        }

        /// <summary>
        /// True if key/label resolves to at least one Addressable location. Checked via
        /// LoadResourceLocationsAsync rather than an operation like GetDownloadSizeAsync
        /// because it resolves an unknown key to an empty list instead of logging an
        /// Addressables error to the console, letting callers warn on their own terms.
        /// </summary>
        private static async UniTask<bool> KeyExistsAsync(string key)
        {
            var locationsHandle = Addressables.LoadResourceLocationsAsync(key);
            try
            {
                var locations = await locationsHandle.ToUniTask()
                    .Timeout(TimeSpan.FromSeconds(OperationTimeoutSeconds), DelayType.Realtime);
                return locations.Count > 0;
            }
            finally
            {
                Addressables.Release(locationsHandle);
            }
        }

        /// <summary>
        /// True if key resolves to at least one Addressable location. Initializes Addressables
        /// first and never throws on an unknown key (unlike LoadAssetAsync), so callers can probe
        /// before loading and skip / fall back on a miss instead of catching InvalidKeyException.
        /// </summary>
        public async UniTask<bool> HasAssetAsync(string key)
        {
            await InitializeAsync();
            return await KeyExistsAsync(key);
        }

        /// <summary>Returns the subset of keys that exist, logging a warning for each one that doesn't.</summary>
        private static async UniTask<List<string>> FilterExistingKeysAsync(IEnumerable<string> keys)
        {
            var validKeys = new List<string>();
            foreach (var key in keys)
            {
                if (await KeyExistsAsync(key))
                    validKeys.Add(key);
                else
                    GameLog.LogWarning($"[AddressableManager] Addressable key '{key}' not found, excluding it.");
            }
            return validKeys;
        }

        /// <summary>Awaits a handle - bounded by OperationTimeoutSeconds - and releases it afterwards regardless of outcome.</summary>
        private static async UniTask<T> RunAndRelease<T>(AsyncOperationHandle<T> handle)
        {
            try
            {
                return await handle.ToUniTask()
                    .Timeout(TimeSpan.FromSeconds(OperationTimeoutSeconds), DelayType.Realtime);
            }
            finally
            {
                Addressables.Release(handle);
            }
        }

        /// <summary>Awaits a handle - polling and reporting 0-1 progress if requested, bounded by
        /// OperationTimeoutSeconds - and releases it afterwards regardless of outcome.</summary>
        private static async UniTask RunWithProgressAndRelease(AsyncOperationHandle handle, IProgress<float> progress)
        {
            try
            {
                if (progress == null)
                {
                    await handle.ToUniTask()
                        .Timeout(TimeSpan.FromSeconds(OperationTimeoutSeconds), DelayType.Realtime);
                    return;
                }

                var deadline = DateTime.UtcNow.AddSeconds(OperationTimeoutSeconds);
                while (!handle.IsDone)
                {
                    if (DateTime.UtcNow > deadline)
                    {
                        throw new TimeoutException(
                            $"[AddressableManager] Operation timed out after {OperationTimeoutSeconds}s.");
                    }
                    progress.Report(handle.PercentComplete);
                    await UniTask.Delay(ProgressPollIntervalMs, DelayType.Realtime);
                }
                ThrowIfFailed(handle);
                progress.Report(1f);
            }
            finally
            {
                Addressables.Release(handle);
            }
        }

        private static void ThrowIfFailed(AsyncOperationHandle handle)
        {
            if (handle.Status != AsyncOperationStatus.Succeeded)
                throw handle.OperationException ?? new InvalidOperationException(
                    $"[AddressableManager] Operation failed with status {handle.Status}.");
        }

        // ---------------- Load / release ----------------

        /// <summary>
        /// Returns localFallback unless key is Addressable and already fully cached (no
        /// bytes left to download) — in that case loads and returns the Addressable
        /// version instead. Never triggers a download itself, so it never stalls: a
        /// remote version only wins once something else (e.g. a preload step) has
        /// already fetched it. If the version returned is the Addressable one, the
        /// caller is responsible for Release(key) once done with it.
        ///
        /// On WebGL the "already fully cached" half is skipped — see IsFullyDownloaded — so
        /// being Addressable at all is enough, and this CAN start a download there.
        /// </summary>
        public async UniTask<T> LoadWithLocalFallbackAsync<T>(string key, T localFallback) where T : UnityEngine.Object
        {
            if (string.IsNullOrEmpty(key)) return localFallback;

            await InitializeAsync();

            if (!await KeyExistsAsync(key))
            {
                GameLog.LogWarning($"[AddressableManager] Addressable key '{key}' not found, using local fallback.");
                return localFallback;
            }

            if (!await IsFullyDownloaded(key)) return localFallback;

            var remote = await LoadAssetAsync<T>(key);
            return remote != null ? remote : localFallback;
        }

        /// <summary>
        /// Loads (or returns the already-loaded/in-flight) asset for key, bumping its
        /// ref count. Every successful call must be matched by a Release(key) call.
        /// Only one type per key is supported — loading the same key as two different
        /// types throws InvalidOperationException instead of silently misbehaving.
        /// </summary>
        public UniTask<T> LoadAssetAsync<T>(string key) where T : UnityEngine.Object
        {
            if (_handles.TryGetValue(key, out var existing))
            {
                if (existing.Result is not T result)
                {
                    throw new InvalidOperationException(
                        $"[AddressableManager] Key '{key}' was already loaded as " +
                        $"{existing.Result?.GetType().Name ?? "null"}, cannot also load it as " +
                        $"{typeof(T).Name}. LoadAssetAsync only supports one type per key.");
                }

                _refCounts[key]++;
                return UniTask.FromResult(result);
            }

            if (_loadTasks.TryGetValue(key, out var pending))
            {
                if (pending is not UniTask<T> pendingTyped)
                {
                    throw new InvalidOperationException(
                        $"[AddressableManager] Key '{key}' is already being loaded as a different " +
                        $"type, cannot also load it as {typeof(T).Name}. LoadAssetAsync only " +
                        "supports one type per key.");
                }

                _refCounts[key]++;
                return pendingTyped;
            }

            var task = ShareAcrossConcurrentAwaiters(LoadAndCache<T>(key));
            _loadTasks[key] = task;
            _refCounts[key] = 1;
            return task;
        }

        private async UniTask<T> LoadAndCache<T>(string key) where T : UnityEngine.Object
        {
            await InitializeAsync();

            var handle = Addressables.LoadAssetAsync<T>(key);
            try
            {
                var result = await handle.ToUniTask();

                if (_disposed)
                {
                    // The manager was destroyed (ReleaseAll already ran) while this load was
                    // still in flight - don't resurrect tracking state after teardown, just
                    // release immediately so the handle isn't leaked.
                    Addressables.Release(handle);
                    _refCounts.Remove(key);
                    return result;
                }

                _handles[key] = handle;
                return result;
            }
            catch (Exception e)
            {
                GameLog.LogError($"[AddressableManager] Failed to load '{key}' as {typeof(T).Name}: {e.Message}");
                Addressables.Release(handle);
                _refCounts.Remove(key);
                return null;
            }
            finally
            {
                _loadTasks.Remove(key);
            }
        }

        /// <summary>Releases one reference to key's loaded asset, freeing it once the ref count reaches zero.</summary>
        public void Release(string key) => ReleaseByCacheKey(key, $"Release('{key}')");

        /// <summary>
        /// Loads (or returns the already-loaded/in-flight) list of assets matching label,
        /// bumping the label's ref count. Every successful call must be matched by a
        /// ReleaseLabel(label) call. Tracked separately from LoadAssetAsync so a label and a
        /// key can share the same string without colliding. Only one type per label is
        /// supported, same restriction as LoadAssetAsync.
        /// </summary>
        public UniTask<IList<T>> LoadAssetsByLabelAsync<T>(string label) where T : UnityEngine.Object
        {
            string cacheKey = LabelCacheKey(label);

            if (_handles.TryGetValue(cacheKey, out var existing))
            {
                if (existing.Result is not IList<T> result)
                {
                    throw new InvalidOperationException(
                        $"[AddressableManager] Label '{label}' was already loaded as a different type, " +
                        $"cannot also load it as IList<{typeof(T).Name}>. LoadAssetsByLabelAsync only supports one type per label.");
                }

                _refCounts[cacheKey]++;
                return UniTask.FromResult(result);
            }

            if (_loadTasks.TryGetValue(cacheKey, out var pending))
            {
                if (pending is not UniTask<IList<T>> pendingTyped)
                {
                    throw new InvalidOperationException(
                        $"[AddressableManager] Label '{label}' is already being loaded as a different type, " +
                        $"cannot also load it as IList<{typeof(T).Name}>. LoadAssetsByLabelAsync only supports one type per label.");
                }

                _refCounts[cacheKey]++;
                return pendingTyped;
            }

            var task = ShareAcrossConcurrentAwaiters(LoadAssetsByLabelAndCache<T>(label, cacheKey));
            _loadTasks[cacheKey] = task;
            _refCounts[cacheKey] = 1;
            return task;
        }

        private async UniTask<IList<T>> LoadAssetsByLabelAndCache<T>(string label, string cacheKey) where T : UnityEngine.Object
        {
            await InitializeAsync();

            var handle = Addressables.LoadAssetsAsync<T>(label, null);
            try
            {
                var result = await handle.ToUniTask();

                if (_disposed)
                {
                    // Manager was destroyed (ReleaseAll already ran) while this load was still
                    // in flight - don't resurrect tracking state after teardown.
                    Addressables.Release(handle);
                    _refCounts.Remove(cacheKey);
                    return result;
                }

                _handles[cacheKey] = handle;
                return result;
            }
            catch (Exception e)
            {
                GameLog.LogError($"[AddressableManager] Failed to load assets for label '{label}' as {typeof(T).Name}: {e.Message}");
                Addressables.Release(handle);
                _refCounts.Remove(cacheKey);
                return null;
            }
            finally
            {
                _loadTasks.Remove(cacheKey);
            }
        }

        /// <summary>Releases one reference to label's loaded assets, freeing them once the ref count reaches zero.</summary>
        public void ReleaseLabel(string label) => ReleaseByCacheKey(LabelCacheKey(label), $"ReleaseLabel('{label}')");

        private static string LabelCacheKey(string label) => "label:" + label;

        private void ReleaseByCacheKey(string cacheKey, string callDescription)
        {
            if (!_refCounts.TryGetValue(cacheKey, out var count))
            {
                GameLog.LogWarning($"[AddressableManager] {callDescription} called but no tracked handle exists.");
                return;
            }

            count--;
            if (count <= 0)
            {
                if (_handles.TryGetValue(cacheKey, out var handle))
                {
                    Addressables.Release(handle);
                    _handles.Remove(cacheKey);
                }
                _refCounts.Remove(cacheKey);
            }
            else
            {
                _refCounts[cacheKey] = count;
            }
        }

        /// <summary>Releases every tracked handle regardless of ref count. Called on shutdown.</summary>
        public void ReleaseAll()
        {
            foreach (var handle in _handles.Values)
            {
                Addressables.Release(handle);
            }
            _handles.Clear();
            _refCounts.Clear();
        }

        // ---------------- Scene load / unload ----------------

        /// <summary>
        /// Loads (or returns the already-loaded/in-flight) scene for key, bumping its ref
        /// count. Every successful call must be matched by an UnloadSceneAsync(key) call.
        /// Only one loaded instance per key is tracked - calling this again with the same
        /// key while already loaded returns the same SceneInstance instead of loading a
        /// second copy. That reuse only applies to Additive loads: a Single load clears the
        /// tracking first, since Unity unloads every open scene as part of it.
        /// </summary>
        public UniTask<SceneInstance> LoadSceneAsync(string key, LoadSceneMode loadMode = LoadSceneMode.Single, bool activateOnLoad = true)
        {
            if (loadMode == LoadSceneMode.Single)
            {
                // A Single load destroys every currently-loaded scene, so every tracked instance
                // is stale the moment this runs — including one for this very key on a reload.
                // Without this, the cache check below hands back a SceneInstance for a scene Unity
                // already destroyed and returns instantly, loading nothing: A -> B -> A silently
                // does nothing on the second A, reporting success the whole way.
                //
                // Tracking is dropped rather than unloaded. Addressables.UnloadSceneAsync is not
                // called here because Unity is about to unload these scenes itself as part of the
                // Single load, and for the key being reloaded unloading it would be actively
                // wrong. In-flight _sceneLoadTasks are deliberately left alone: LoadSceneAndCache
                // clears its own entry in a finally, and a pending load is the one thing here that
                // is not yet stale.
                _sceneInstances.Clear();
                _sceneRefCounts.Clear();
            }

            if (_sceneInstances.TryGetValue(key, out var existing))
            {
                _sceneRefCounts[key]++;
                return UniTask.FromResult(existing);
            }

            if (_sceneLoadTasks.TryGetValue(key, out var pending))
            {
                _sceneRefCounts[key]++;
                return pending;
            }

            var task = ShareAcrossConcurrentAwaiters(LoadSceneAndCache(key, loadMode, activateOnLoad));
            _sceneLoadTasks[key] = task;
            _sceneRefCounts[key] = 1;
            return task;
        }

        private async UniTask<SceneInstance> LoadSceneAndCache(string key, LoadSceneMode loadMode, bool activateOnLoad)
        {
            await InitializeAsync();

            var handle = Addressables.LoadSceneAsync(key, loadMode, activateOnLoad);
            try
            {
                var result = await handle.ToUniTask();

                if (_disposed)
                {
                    // The manager was destroyed (ReleaseAllScenes already ran) while this load
                    // was still in flight - don't resurrect tracking state after teardown, just
                    // unload immediately so the scene isn't leaked.
                    await Addressables.UnloadSceneAsync(result);
                    return result;
                }

                _sceneInstances[key] = result;
                return result;
            }
            catch (Exception e)
            {
                GameLog.LogError($"[AddressableManager] Failed to load scene '{key}': {e.Message}");
                _sceneRefCounts.Remove(key);
                throw;
            }
            finally
            {
                _sceneLoadTasks.Remove(key);
            }
        }

        /// <summary>
        /// Loads addressableKey via Addressables unless it's not Addressable or would
        /// require a download - in that case loads buildSceneName via SceneManager instead
        /// (the classic build-list version). Never triggers a download itself, so it never
        /// stalls: the Addressable version only wins once something else (e.g. a preload
        /// step) has already fetched it. If the Addressable version was used, the caller is
        /// responsible for UnloadSceneAsync(addressableKey) once done with it; otherwise
        /// unload buildSceneName via SceneManager as usual.
        ///
        /// On WebGL the "would require a download" half of that is skipped - see
        /// IsFullyDownloaded - so key existence alone decides, and this CAN start a download
        /// there. That's the lesser evil: the alternative is never once choosing the
        /// Addressable version on that platform.
        /// </summary>
        public async UniTask LoadSceneWithFallbackAsync(string addressableKey, string buildSceneName, LoadSceneMode loadMode = LoadSceneMode.Single)
        {
            await InitializeAsync();

            bool useAddressable = false;
            if (await KeyExistsAsync(addressableKey))
            {
                useAddressable = await IsFullyDownloaded(addressableKey);
            }
            else
            {
                GameLog.LogWarning($"[AddressableManager] Addressable key '{addressableKey}' not found, falling back to build scene '{buildSceneName}'.");
            }

            if (useAddressable)
            {
                await LoadSceneAsync(addressableKey, loadMode);
                return;
            }

            // SceneManager.LoadSceneAsync returns null - it does not throw - for a scene that
            // isn't in Build Settings, and ToUniTask() on a null AsyncOperation then throws
            // ArgumentNullException("asyncOperation"), which tells the caller nothing about what
            // actually went wrong. Scenes that live only in Addressables (disabled in Build
            // Settings on purpose, so their content isn't duplicated into the player) hit this
            // whenever the branch above declines, so say what happened instead.
            if (!Application.CanStreamedLevelBeLoaded(buildSceneName))
            {
                throw new InvalidOperationException(
                    $"[AddressableManager] Cannot load scene '{buildSceneName}': the Addressable version " +
                    $"('{addressableKey}') was unusable and the scene isn't in Build Settings either.");
            }

            await UnityEngine.SceneManagement.SceneManager.LoadSceneAsync(buildSceneName, loadMode).ToUniTask();
        }

        /// <summary>
        /// True if key's content is already local, i.e. loading it won't hit the network.
        ///
        /// Everywhere except WebGL that's just "download size is zero". WebGL can't answer the
        /// question at all: Addressables derives the size from Caching.IsVersionCached, and Unity
        /// WebGL has no AssetBundle Caching backend, so it reports every bundle as 0% cached
        /// forever - even ones the loader's own UnityCache layer is demonstrably serving out of
        /// IndexedDB ("successfully revalidated and served from the browser cache"). Long-standing
        /// and unfixed (reported against 2022.2.8, still present in 6000.3.17f1), with no known
        /// workaround, so callers on WebGL get "yes" and rely on the browser cache to make the
        /// load cheap in practice. Left as a single helper so every gate that would otherwise
        /// compare GetDownloadSizeAsync to zero picks the WebGL carve-out up automatically.
        /// </summary>
        private async UniTask<bool> IsFullyDownloaded(string key)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            await UniTask.CompletedTask;
            return true;
#else
            return await GetDownloadSizeAsync(key) == 0;
#endif
        }

        /// <summary>Releases one reference to key's loaded scene, unloading it once the ref count reaches zero.</summary>
        public async UniTask UnloadSceneAsync(string key)
        {
            if (!_sceneRefCounts.TryGetValue(key, out var count))
            {
                GameLog.LogWarning($"[AddressableManager] UnloadSceneAsync('{key}') called but no tracked scene exists.");
                return;
            }

            count--;
            if (count <= 0)
            {
                _sceneRefCounts.Remove(key);
                if (_sceneInstances.Remove(key, out var instance))
                {
                    await Addressables.UnloadSceneAsync(instance).ToUniTask();
                }
            }
            else
            {
                _sceneRefCounts[key] = count;
            }
        }

        /// <summary>Unloads every tracked scene regardless of ref count. Called on shutdown.</summary>
        public void ReleaseAllScenes()
        {
            foreach (var instance in _sceneInstances.Values)
            {
                Addressables.UnloadSceneAsync(instance);
            }
            _sceneInstances.Clear();
            _sceneRefCounts.Clear();
        }

        // ---------------- Instantiate ----------------

        public async UniTask<GameObject> InstantiateAsync(string key, Transform parent = null)
        {
            await InitializeAsync();

            var handle = Addressables.InstantiateAsync(key, parent);
            try
            {
                return await handle.ToUniTask();
            }
            catch (Exception e)
            {
                GameLog.LogError($"[AddressableManager] Failed to instantiate '{key}': {e.Message}");
                return null;
            }
        }

        public void ReleaseInstance(GameObject instance)
        {
            if (instance == null) return;
            Addressables.ReleaseInstance(instance);
        }
    }
}
#endif
