# Changelog

## [0.3.18]
- Version bump to stay in lockstep with `com.agame.core` 0.3.18; no functional changes.

## [0.3.17]
- Version bump to stay in lockstep with `com.agame.core` 0.3.17; no functional changes.

## [0.3.16]
- Firebase runtime wrappers (`FirebaseManager`, `FirebaseAnalyticsManager`, `FirebaseFeatureManager`,
  `FirebaseMessageManager`, `FirebaseRemoteConfigManager`) no longer exclude themselves entirely on
  WebGL. v0.3.7 wrapped each whole file in `#if AGAME_FIREBASE && !UNITY_WEBGL` to fix a real
  `CS0246` compile failure (the native Firebase SDK ships no WebGL binary), but that made every
  scene with a serialized reference to these classes — shared across platforms, e.g. a Bootstrap
  scene that also targets Android/iOS — report "referenced script is missing" (with a full native
  stack trace) on every WebGL boot, since the type no longer existed there at all. Each class shell
  now always compiles on every platform; only the code that actually touches a native Firebase SDK
  type (`FirebaseApp`, `DependencyStatus`, `FirebaseAnalytics`, `FirebaseMessaging`,
  `FirebaseRemoteConfig`, and their event-arg types) stays behind `#if !UNITY_WEBGL`. No behavior
  change on any platform — `FirebaseManager.IsReady` simply never becomes true on WebGL, so every
  subclass's existing `CheckReady()` guard already no-ops its public API correctly there.

## [0.3.15]
- `AddressableManager`: `LoadSceneWithFallbackAsync` / `LoadWithLocalFallbackAsync` no longer lock WebGL out
  of Addressable content. Both gates decided whether to use the Addressable copy by asking whether it still
  needed downloading, and on WebGL that question has no usable answer — Addressables derives the size from
  `Caching.IsVersionCached`, and WebGL has no AssetBundle Caching backend, so every bundle reports as 0%
  cached forever, including ones the loader's own UnityCache layer is demonstrably serving out of IndexedDB
  in the same session. (Long-standing and unfixed: reported against 2022.2.8, still present in 6000.3.17f1,
  acknowledged by Unity staff with no known workaround.) So on WebGL both gates always said "not downloaded"
  and always declined: `LoadWithLocalFallbackAsync` silently returned the local fallback every time, never
  once loading a remote asset, and `LoadSceneWithFallbackAsync` fell through to `SceneManager.LoadSceneAsync`
  for scenes that live only in Addressables — those are disabled in Build Settings on purpose, so it returned
  `null`, and `ToUniTask()` on a null `AsyncOperation` threw `ArgumentNullException("asyncOperation")`.
  Observed in a WebGL build: HomeScene unreachable and the player stuck on LoginScene behind a generic error
  popup, while the console showed every HomeScene bundle having downloaded successfully moments earlier.
  Both gates now route through a shared `IsFullyDownloaded` helper, which returns `true` unconditionally on
  WebGL and compares `GetDownloadSizeAsync` to zero everywhere else — giving up the "never triggers a
  download itself" guarantee on WebGL only, the lesser evil against never choosing the Addressable version
  at all there. The `SceneManager` fallback is additionally guarded with
  `Application.CanStreamedLevelBeLoaded` and throws a message naming both the scene and the Addressable key,
  so a scene that genuinely isn't reachable either way reports that instead of an `ArgumentNullException`
  about a parameter the caller never passed.

## [0.3.14]
- `AddressableManager.TransformInternalId`: fix the remote catalog's `.bin` URL getting its path prefix
  doubled — initialization failed with a 403 fetching `.../addressable/addressable/WebGL/catalog_0.1.0.bin`.
  `AddressableConfig.AddressablesRemoteUrl` is configured as `.../addressable` (the bucket's own namespacing
  prefix), and the transform prepends that host onto a location's existing path. That's correct for a
  location whose `InternalId` is still the profile's placeholder, but Addressables' remote-catalog
  hash-versioning flow derives the `.bin` location's `InternalId` from the `.hash` location's URL — which had
  already been through this same transform, so its id is already a fully-qualified host+path. Re-running the
  transform re-prepended the host onto a path that already started with it, doubling the shared
  `/addressable` prefix baked into both. `TransformInternalId` now returns the id unchanged when it already
  starts with the configured host, making it idempotent regardless of how many times Addressables' internals
  happen to re-resolve a given location.

## [0.3.13]
- `AddressableManager`: bound `GetDownloadSizeAsync`, `DownloadDependenciesAsync`, and `KeyExistsAsync` (via
  `RunAndRelease` / `RunWithProgressAndRelease` / `KeyExistsAsync`'s own await) at a new
  `OperationTimeoutSeconds` (30s, same as `InitializeTimeoutSeconds`). `InitializeAsync` already got a
  timeout in 0.3.11, but these had none. Reproduced against a WebGL build: an S3 HEAD request for a content
  bundle stalled (headers, no body), so the awaiting handle never reached its `finally`,
  `Addressables.Release()` never ran, and the request was never aborted — permanently pinning one of the
  browser's ~6 connections to that host, so later retries to completely different, healthy bundle URLs on
  the same host started queuing behind it too. The handle is now guaranteed to be released/aborted even when
  the remote end stalls instead of faulting.

## [0.3.12]
- `AddressableManager.LoadSceneAsync`: stop handing back a cached `SceneInstance` for a scene Unity had
  already destroyed. The per-key `SceneInstance` cache is correct for `Additive` loads and wrong for
  `Single` ones — a `Single` load destroys every open scene, so the cache (including the entry for the key
  being reloaded) is stale the instant the next load starts, and nothing invalidated it: the cache is only
  cleared by `UnloadSceneAsync`, which callers are documented to invoke but in practice never do (and could
  not correctly, since `Single` already unloaded the scene for them). The result was a silent no-op on any
  return visit to a scene: A → B → A loaded A the first time, then found the stale entry, returned
  `UniTask.FromResult(existing)` without touching Addressables, and reported success — so a back button
  simply did nothing, with no error logged anywhere. `Single` loads now clear `_sceneInstances` /
  `_sceneRefCounts` before the cache lookup. Tracking is dropped rather than unloaded, since Unity is about
  to unload those scenes itself as part of the `Single` load (and for the key being reloaded, unloading it
  would be actively wrong). In-flight `_sceneLoadTasks` are left alone: `LoadSceneAndCache` clears its own
  entry in a `finally`, and a pending load is the one piece of state here that is not yet stale.

## [0.3.11]
- `AddressableManager.InitializeAsync`: bound the init attempt at a new `InitializeTimeoutSeconds` so a
  stalled catalog can't wedge the whole session. `InitializeAsync` caches one shared init task and only
  resets `_initStarted` from `InitializeInternal`'s `catch` — which is reached when Addressables faults, but
  never when it merely stalls. A remote catalog host that accepts the connection and then never sends a body
  (observed against S3: `catalog_*.hash` served fine while `catalog_*.bin` hung) left `_initTask` pending
  forever, and a caller that gives up via its own `.Timeout()` does not cancel the underlying operation, so
  `_initStarted` stayed true and every later `InitializeAsync()` in that session inherited the same dead
  task, with no error surfaced anywhere — the app sat on a black screen with nothing logged past
  "Initializing...". `InitializeInternal` now bounds its own await, turning a stall into a
  `TimeoutException` so the existing `catch` actually runs: `_initStarted` resets, the failure is logged,
  and the exception propagates to whoever asked.
- Deliberately not claimed: `Addressables.InitializeAsync` caches its operation internally, so a retry after
  a stall may await that same pending operation and time out identically. This guarantees every attempt
  terminates and reports, not that an unreachable host becomes reachable — callers should surface the
  failure rather than retry silently forever.

## [0.3.10]
- `AddressableManager`: fix `InitializeAsync()`, `LoadAssetAsync<T>`, `LoadAssetsByLabelAsync<T>`,
  and `LoadSceneAsync` all sharing an in-flight operation across concurrent callers via
  `UniTask.Preserve()` — this vendored UniTask's `Preserve()`/`MemoizeSource` forwards
  `OnCompleted` straight to the underlying (single-consumer) source until the first `GetResult()`
  call, so two callers awaiting the *same* preserved `UniTask` concurrently (both registering a
  continuation before either completes) throws `InvalidOperationException: Already continuation
  registered` on the second one. Confirmed on a real Android device: `LanguageManager.Awake()`'s
  own init chain and `BootstrapScene`'s `HybridCLRLoader`/preload chains both reach
  `AddressableManager.Instance.InitializeAsync()` at nearly the same instant at startup, with no
  guaranteed ordering. All four now route through a `UniTaskCompletionSource`-backed
  `ShareAcrossConcurrentAwaiters` helper instead, which fans out to any number of concurrent
  awaiters correctly.

## [0.3.9]
- `FallbackAssetProvider.LoadAsync` / `AddressablesProvider.LoadAsync`: wrap the `async void` body
  in `try/catch` and resolve `onLoaded(null)` on failure instead of letting the exception vanish
  into Unity's unhandled-exception logger. `async void` can't propagate exceptions back to a
  caller, so an uncaught throw here previously left `onLoaded` never invoked — permanently hanging
  whichever `UniTaskCompletionSource` was awaiting it (e.g. `HybridCLRLoader.LoadDllBytesAsync`,
  which awaits `IAssetProvider.LoadAsync`'s callback with no timeout). Found chasing a WebGL/Android
  player-build boot hang where `HybridCLRLoader.LoadAsync` never returned and never logged either
  its success or its own caught-failure message.

## [0.3.8]
- `AddressableManager`: fix WebGL remote-URL rewrite misfiring on local (bundled) Addressables
  content. On WebGL, `Application.streamingAssetsPath` itself returns an `http(s)` URL (there's no
  filesystem to point at), so the existing "not http → local, leave untouched" check no longer
  caught local content there, and it got rewritten onto the CDN host below — producing a URL that
  was never meant to exist (e.g. `<cdn-host>/addressable/StreamingAssets/aa/catalog.bin`) and
  403ing. Anything already under `streamingAssetsPath` is now left untouched, same as the
  filesystem-path case on other platforms.

## [0.3.7]
- Firebase runtime wrappers (`FirebaseManager`, `FirebaseAnalyticsManager`, `FirebaseFeatureManager`,
  `FirebaseMessageManager`, `FirebaseRemoteConfigManager`) now exclude themselves on WebGL
  regardless of the `AGAME_FIREBASE*` defines (`#if AGAME_FIREBASE && !UNITY_WEBGL`, etc.). The
  native Firebase Unity SDK ships no WebGL binary at all — every precompiled Firebase DLL's
  importer already disables the Web/WebStreamed platform flags — so leaving `AGAME_FIREBASE`
  defined for WebGL (e.g. to share one define list with Android/iOS) previously compiled fine
  under an ordinary Editor domain reload but hard-failed with `CS0246` under a real per-target
  compile (HybridCLR's `CompileDll`, or an actual Player Build).

## [0.3.6]
- `AddressableManager`: add `LoadAssetsByLabelAsync<T>(label)` / `ReleaseLabel(label)` — ref-counted
  load/release of every asset matching an Addressables label (`Addressables.LoadAssetsAsync`),
  mirroring the existing per-key `LoadAssetAsync`/`Release` pair (in-flight dedup, one type per
  label, cleaned up by `ReleaseAll` on shutdown). Tracked under a separate cache-key namespace so a
  label and a key can share the same string without colliding.

## [0.3.5]
- Add `FallbackAssetProvider : IAssetProvider` (`Runtime/FallbackAssetProvider.cs`): chains two
  providers — tries a primary, falls back to a secondary on a `null` (key not in the primary's
  store), and returns `null` only when neither has the key. Remembers which provider served each
  asset so `Release` routes back to the loader. Intended as
  `new FallbackAssetProvider(new AddressablesProvider(), new ResourcesProvider())` to prefer
  post-build-updatable Addressables, fall back to the copy baked into the build, then skip
  gracefully — a not-yet-deployed Addressable is a no-op, not an error. Gated behind
  `AGAME_ADDRESSABLES`.
- `AddressablesProvider`: a missing key now resolves to `null` instead of surfacing Addressables'
  `InvalidKeyException`. The provider probes the new `AddressableManager.HasAssetAsync(key)` before
  loading, honouring the `IAssetProvider` "missing → null" contract; `AddressableManager`'s own
  load methods still throw for direct callers that rely on it.
- `HybridCLRLoader`: a dll present in neither Addressables nor the build is now warned and skipped
  (`LoadDllBytesAsync` returns `null`) rather than throwing — a not-yet-deployed hot-update dll is
  an expected, benign state, so the AOT-metadata, hot-update, and single-assembly load paths all
  skip on `null`.

## [0.3.3]
- `HybridCLRDeployWindow`: several deploy-workflow additions.
  - `Generate && Copy Dlls` now auto-populates **both** config name lists — hot-update names from
    HybridCLR's own settings and AOT names from the detected AOT generic references (previously only
    AOT was synced).
  - New `Create && Register Hot-Update Assembly` button: creates `<Folder>/<Name>.asmdef` (plus a
    placeholder script so it compiles to a dll) and registers it in HybridCLR's Hot Update Assembly
    Definitions. Refuses when an assembly of that name already exists anywhere (registers the
    existing one instead) or the target folder already exists.
  - Lists registered hot-update assemblies with a per-entry Remove (unregister, optionally delete the
    asmdef's whole folder — guarded so it never deletes `Assets/`), and tolerates/cleans missing or
    deleted asmdef references that would otherwise throw `MissingReferenceException`.
  - `Build Addressables Content` now ensures a dedicated remote `HybridCLR` Addressables group exists
    and registers every `.bytes` in the output folder into it (address = file name, matching the
    loader's key) before building, instead of just building the existing groups.
- Add `HybridCLRLoader.LoadHotUpdateAssemblyAsync(IAssetProvider, name)`: loads a single hot-update
  assembly at runtime (one `.bytes` + `Assembly.Load`) and returns it, so hot-update code can
  chain-load assemblies not in the bootstrap config (e.g. `HotUpdate.Main()` pulling in a `HotUpdate2`
  shipped after the build) without the baked `HybridCLRConfig` ever changing. Returns the existing
  instance if already loaded, so it's safe to call repeatedly.

## [0.3.2]
- Add `FirebaseEnvironmentWindow` (`AGameTools > Content Pipeline > Firebase Environment`): switches
  which Firebase project a build targets by copying the matching environment's `google-services.json`
  (+ `GoogleService-Info.plist` for iOS) from `<project>/FirebaseEnvironments/<Env>/` — kept outside
  `Assets/` (and excluded from git) so Firebase's tooling never sees more than one — into `Assets/`,
  where the build picks it up. One subfolder per environment; a Create button scaffolds `Local`,
  `Development`, and `Production` (shown in that order).
  - Drag-and-drop: drop a `google-services.json`/`GoogleService-Info.plist` (or a folder containing
    them) onto an environment's box to copy it into that environment's source folder.
  - Each environment shows its Firebase `project_id` and Android bundle id read from its
    `google-services.json`, so a correctly-named-but-wrong-project file is visible at a glance;
    missing files and a bundle id that doesn't match Player Settings are flagged in red.
  - `Set Active` also aligns the `PlayerSettings` bundle id (Android + iOS) to the environment's
    `package_name`, so entering Play mode no longer triggers Firebase's "please fix your bundle id"
    prompt. Warns when more than one `google-services.json` exists under `Assets/`.
- `ContentPipelineConfigWindow`: the "No `<Type>` asset in the project yet" message now renders in red.

## [0.3.1]
- Move all editor menu items from the top-level `Tools` menu to `AGameTools` and give them an
  explicit order: `AGameTools > Content Pipeline > {Configs, Logging Settings, Package Importer,
  Package Define Sync, HybridCLR Deploy}`.
- Add `ContentPipelineConfigWindow` (`AGameTools > Content Pipeline > Configs`): one window to view
  and edit every content-pipeline config asset. Each section embeds the asset's own Inspector and
  only appears when that config's `AGAME_*` define is set (i.e. the optional package is installed),
  with a Create button (defaults to `Assets/Configs`) when no asset of that type exists yet.
- Add `ServerConfig` (`Runtime/Server/`, menu `AGame/Content Pipeline/Server Config`): backend
  endpoint config, not gated by any optional-package define so it's always available. Holds named
  `ServerEntry` values (a key you define) each with a per-environment override (Local/Development/
  Production); `Get(key)`/`TryGet` resolve against the active environment, and `ServerUrl` is a
  convenience for the entry named `Server`. Ships a `ServerConfigEditor` that renders the entries as
  a compact one-row-per-entry table with add/remove.
- Switch the Package Importer's Firebase install from `.unitypackage` downloads to Google's UPM
  tarballs: it downloads the selected product plus its dependency closure (`com.google.firebase.app`
  and `com.google.external-dependency-manager`) from the games-registry CDN into a project-local
  `LocalPackages/` folder and installs them together via `Client.AddAndRemove` as `file:` references.
  Firebase packages are now tracked by the Package Manager, so Update/Remove and version status work
  like the other entries instead of requiring manual asset cleanup. Firebase's config assets get a
  `FirebaseConfig` create menu aligned under `AGame/Content Pipeline/` like the other configs.

## [0.3.0]
- Add `HybridCLRDeployWindow` (`Tools > Content Pipeline > HybridCLR Deploy`): runs
  `PrebuildCommand.GenerateAll()` for the active build target, copies the resulting hot-update/AOT
  dlls into `.bytes` assets at a configured output folder, and auto-syncs any newly-detected AOT
  assembly requirement into the target `HybridCLRConfig`. If `AGAME_ADDRESSABLES` is also defined,
  adds a button to run a full Addressables content build — deliberately a full build, not a scoped
  Content Update Build, since the hot-update group changes every iteration by design and that build
  type requires "Prevent Updates" semantics that assume stable, rarely-patched content. Gated
  behind `AGAME_HYBRIDCLR`.
- Add `HybridCLRLoader.InvokeEntryPoint(assemblyName, typeName, methodName = "Main")`: reflects into
  a static method on a loaded hot-update assembly by name — the hand-off point from AOT to
  hot-update code, since AOT code can't reference hot-update types at compile time — instead of
  every consuming project hand-rolling the same `AppDomain.CurrentDomain.GetAssemblies()` lookup.
  Returns `false` (and logs) rather than throwing if the assembly/type/method isn't found.
- Add `AddressablesProvider : IAssetProvider` (`Runtime/Addressables/AddressablesProvider.cs`): backs
  `IAssetProvider` with `AddressableManager` instead of `ResourcesProvider`, so game code written
  against `IAssetProvider` can move to Addressables (local or remote-hosted) without touching call
  sites. Tracks which key each returned asset was loaded with internally, since
  `IAssetProvider.Release` only receives the asset while `AddressableManager.Release` needs the key.
  `Load<T>` (the synchronous path) throws `NotSupportedException` — Addressables has no synchronous
  load API, and blocking the main thread on `LoadAssetAsync` would deadlock it. Gated behind
  `AGAME_ADDRESSABLES`.

## [0.2.0]
- Add Package Importer editor window (`Tools > Content Pipeline > Package Importer`): pick a
  package from a dropdown and Import/Update/Remove it. Covers UPM registry packages
  (Addressables), git-hosted packages (HybridCLR, Solana SDK, Unity MCP, UniTask), and Firebase's
  `.unitypackage` distribution (Analytics, App Check, Authentication, Crashlytics, Realtime
  Database, Cloud Firestore, Cloud Functions, Installations, Cloud Messaging, Remote Config, Cloud
  Storage, AI Logic — Dynamic Links intentionally omitted, service shut down 2025-08-25). Firebase
  SDK version is resolved from GitHub's latest release at import time.
- Add HybridCLR integration (`Runtime/HybridCLR/`): `HybridCLRLoader` loads AOT supplementary
  metadata and hot-update assemblies at startup via `IAssetProvider` (so the dlls, shipped as
  `.bytes` assets, can come from Resources today or Addressables later), and `HybridCLRConfig`
  lists which AOT/hot-update dlls to load, in order. Gated behind `AGAME_HYBRIDCLR`. The
  project-specific pieces — running the HybridCLR Installer, switching Scripting Backend to
  IL2CPP, defining the actual hot-update assembly, and running `Generate` before builds — are the
  consuming project's responsibility, not this package's.
- Add Firebase manager wrappers (`Runtime/Firebase/`): `FirebaseManager`,
  `FirebaseFeatureManager<T>`, `FirebaseAnalyticsManager`, `FirebaseRemoteConfigManager`,
  `FirebaseMessageManager`, `FirebaseConfig`. Gated behind `AGAME_FIREBASE`/
  `AGAME_FIREBASE_ANALYTICS`/`AGAME_FIREBASE_REMOTE_CONFIG`/`AGAME_FIREBASE_MESSAGING` so the
  package compiles regardless of which Firebase products (if any) are installed.
- Add `FirebaseDefineSync` (`[InitializeOnLoad]`) to keep those define symbols in sync with
  which Firebase assemblies actually exist in the project, on every domain reload — plus a
  manual `Tools > Content Pipeline > Firebase Define Sync` window to inspect/force that check.
- New dependency: `com.agame.core` (for `SingletonMono<T>`, `GameLog`) — only required once any
  Firebase wrapper is used; `IAssetProvider`/`ResourcesProvider` remain dependency-free.
- Add Addressables integration (`Runtime/Addressables/`): `AddressableManager` (ref-counted
  load/release, catalog updates, remote pre-download with progress, instantiate) and
  `AddressableConfig` (separate dev/production remote URL overrides, picked via an `Environment`
  dropdown). Gated behind `AGAME_ADDRESSABLES`.
- Convert Firebase managers and `AddressableManager` from `System.Threading.Tasks.Task` +
  Firebase's `ContinueWithOnMainThread()` to `Cysharp.Threading.Tasks.UniTask`/`UniTaskVoid` +
  `await`, with explicit `await UniTask.SwitchToMainThread()` after every awaited Firebase/
  Addressables call (success path and matching `catch`) to preserve the main-thread-safety
  guarantee `ContinueWithOnMainThread()` used to provide.
- New dependency: `com.cysharp.unitask` — required by `FirebaseManager`,
  `FirebaseRemoteConfigManager`, `FirebaseMessageManager`, `AddressableManager`, and
  `HybridCLRLoader`. Treated as a hard prerequisite, not auto-detected like the Firebase
  products/Addressables/HybridCLR are.
- Rename `FirebaseDefineSync`/`FirebaseDefineSyncWindow` to `PackageDefineSync`/
  `PackageDefineSyncWindow` (menu: `Tools > Content Pipeline > Package Define Sync`), since the
  define-sync mechanism now also covers `Unity.Addressables` → `AGAME_ADDRESSABLES` and
  `HybridCLR.Runtime` → `AGAME_HYBRIDCLR`, not just Firebase products.
- Rename `Logger` (in `com.agame.core`) to `GameLog` — all call sites in this package updated to
  match.

## [0.1.0]
- Skeleton: `IAssetProvider`, `ResourcesProvider`. No external dependencies.
