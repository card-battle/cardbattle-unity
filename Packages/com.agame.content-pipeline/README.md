# AGame Content Pipeline (`com.agame.content-pipeline`)

Unified asset-loading facade for shipping content outside the APK, plus editor tooling for
pulling in the packages (Addressables, Firebase, git-hosted tools) that back it.

## Install (Packages/manifest.json)
```json
"com.agame.core": "file:com.agame.core",
"com.agame.content-pipeline": "file:com.agame.content-pipeline",
"com.cysharp.unitask": "https://github.com/Cysharp/UniTask.git?path=src/UniTask/Assets/Plugins/UniTask"
```
Note: UPM git packages cannot pull other git packages automatically — add every `com.agame.*` line
your project needs.

- `com.agame.core` is required if you use any of the Firebase, Addressables, or HybridCLR wrappers
  below (they depend on `SingletonMono<T>` and `GameLog`). Not required otherwise.
- `com.cysharp.unitask` is required by every async manager in this package (`FirebaseManager`,
  `FirebaseRemoteConfigManager`, `FirebaseMessageManager`, `AddressableManager`,
  `HybridCLRLoader`) — their async APIs are `UniTask`/`UniTaskVoid`, not treated as
  optional/detected like the Firebase products/Addressables/HybridCLR are. Only
  `FirebaseAnalyticsManager` and `FirebaseConfig` have no UniTask dependency.
- `IAssetProvider`/`ResourcesProvider` have no dependencies of their own.

## Asset loading
- `IAssetProvider` — the interface game code should depend on (`LoadAsync<T>`, `Load<T>`, `Release`),
  so the backing store can change without touching call sites.
- `ResourcesProvider` — thin `Resources.Load` wrapper. Behavioural bridge for projects that haven't
  migrated to Addressables yet.
- `AddressablesProvider` — backed by `AddressableManager` (see Addressables integration below).
  A missing key resolves to `null` (the provider probes `AddressableManager.HasAssetAsync` before
  loading), honouring the `IAssetProvider` "missing → null" contract instead of surfacing
  Addressables' `InvalidKeyException`. `Load<T>` (synchronous) throws `NotSupportedException` —
  Addressables has no synchronous load API. Gated behind `AGAME_ADDRESSABLES`.
- `FallbackAssetProvider` — an `IAssetProvider` that chains two providers: it tries a primary, and on
  a `null` (key not in the primary's store) falls back to a secondary, returning `null` only when
  neither has the key. Remembers which provider served each asset so `Release` routes back to the
  one that loaded it. Wire it as `new FallbackAssetProvider(new AddressablesProvider(), new
  ResourcesProvider())` to prefer post-build-updatable Addressables, fall back to the copy baked
  into the player via Resources, then skip gracefully — a not-yet-deployed Addressable is a no-op,
  not an error. Gated behind `AGAME_ADDRESSABLES`.

## Package Importer
`Tools > Content Pipeline > Package Importer` — pick a package from a dropdown and Import / Update /
Remove it, instead of hand-editing `manifest.json` or hunting down `.unitypackage` downloads.

Three install mechanisms, picked automatically per package:
- **UPM registry** (Addressables) — `UnityEditor.PackageManager.Client`. Full Import/Update/Remove +
  installed-version status.
- **Git URL** (HybridCLR, Solana SDK, Unity MCP, UniTask) — same `Client` API, pointed at a git URL
  instead of a registry package name. Also supports Update/Remove.
- **`.unitypackage` download** (Firebase products) — Firebase's Unity SDK isn't on a live UPM
  registry (Google's old one was discontinued in 2021), so these are downloaded from Google's CDN
  and handed to Unity's normal interactive import dialog. The SDK version is resolved from
  `firebase/firebase-unity-sdk`'s latest GitHub release at import time (falling back to a
  last-known-good pinned version if that lookup fails). Package Manager can't track or remove a
  `.unitypackage` install — delete the imported assets manually if you need to uninstall.

Dropdown is sorted alphabetically and defined in `PackageImporterWindow.BuildSortedPackages()` —
add an entry there for future packages.

## Firebase integration
Once a Firebase product is imported, `Runtime/Firebase/` provides thin wrappers so game code
doesn't call the native SDK directly:
- `FirebaseManager` — persistent singleton that runs `FirebaseApp.CheckAndFixDependenciesAsync()`
  and exposes `OnInitialized`/`OnInitializationFailed`. Everything else waits on this.
- `FirebaseFeatureManager<T>` — shared base for the wrappers below: subscribes to
  `FirebaseManager.OnInitialized`, exposes `IsReady`/`CheckReady`.
- `FirebaseAnalyticsManager`, `FirebaseRemoteConfigManager`, `FirebaseMessageManager` — wrap
  Analytics, Remote Config, and Cloud Messaging (FCM) respectively.
- `FirebaseConfig` — ScriptableObject for Remote Config tunables (cache window, real-time
  opt-in, default values). Create via `Assets > Create > AGame > Content Pipeline > Firebase Config`.

### Firebase Environment window
`AGameTools > Content Pipeline > Firebase Environment` — switch which Firebase project a build talks
to, per environment. Each subfolder of `<project>/FirebaseEnvironments/` (next to `Assets/`, kept out
of git) holds one environment's `google-services.json` (+ `GoogleService-Info.plist` for iOS); a
Create button scaffolds `Local`/`Development`/`Production`. `Set Active` copies the chosen
environment's files into `Assets/` for Firebase's build tooling **and** aligns the `PlayerSettings`
bundle id (Android + iOS) to that project's `package_name`, so Play mode doesn't prompt "please fix
your bundle id". Drag config files (or a folder) onto an environment to add them; the window shows
each environment's `project_id` and bundle id, and warns if more than one `google-services.json`
ends up under `Assets/`. Sources live outside `Assets/` on purpose — the tooling scans all of
`Assets/` for a file named exactly `google-services.json` and picks unpredictably if it finds more
than one, so only the active environment's copy is ever placed there.

Async calls use `Cysharp.Threading.Tasks.UniTask`/`UniTaskVoid`, not `System.Threading.Tasks.Task` —
Firebase's own SDK still returns plain `Task`s, converted via `.AsUniTask()`. Because Firebase's
native SDK callbacks can complete on a background thread, every awaited Firebase call is followed
by an explicit `await UniTask.SwitchToMainThread();` (in both the success path and the matching
`catch`), so it's always safe to touch Unity APIs / invoke events right after — this replaces what
Firebase's own `ContinueWithOnMainThread()` used to guarantee.

These files are gated behind scripting define symbols (`AGAME_FIREBASE`,
`AGAME_FIREBASE_ANALYTICS`, `AGAME_FIREBASE_REMOTE_CONFIG`, `AGAME_FIREBASE_MESSAGING`) so the
package compiles cleanly whether or not a given Firebase product is installed. **You don't set
these by hand** — see Package Define Sync below.

**WebGL** — the native Firebase Unity SDK ships no WebGL binary at all, so every call into a native
Firebase type is additionally excluded with `#if !UNITY_WEBGL`. The class *shells* still compile on
every platform (v0.3.16), so a scene shared across WebGL and Android/iOS that holds a serialized
reference to one of these components doesn't report "referenced script is missing" on a WebGL boot.
`FirebaseManager.IsReady` simply never becomes true there, so each wrapper's existing `CheckReady()`
guard no-ops its public API — game code needs no WebGL branch of its own.

## Addressables integration
Once Addressables is imported, `Runtime/Addressables/` provides:
- `AddressableManager` — persistent singleton wrapping the Addressables runtime API: ref-counted
  load/release by key, ref-counted load/release by label (`LoadAssetsByLabelAsync<T>`/
  `ReleaseLabel`, tracked separately from key loads so the two can't collide), catalog-update
  checks, and pre-download of remote bundle dependencies with progress reporting.
  Every remote-facing operation is time-bounded — `InitializeTimeoutSeconds` for init,
  `OperationTimeoutSeconds` (30s) for `GetDownloadSizeAsync`/`DownloadDependenciesAsync`/
  `KeyExistsAsync` — because a host that stalls rather than faults (connection accepted, body never
  sent) otherwise leaves the handle unreleased forever: on WebGL that permanently pins one of the
  browser's ~6 connections to that host, and for init it left a shared dead task that every later
  caller in the session inherited. A timeout guarantees the attempt terminates and reports; it does
  not make an unreachable host reachable, so surface the failure rather than retrying silently.
- `LoadWithLocalFallbackAsync<T>(key, localFallback)` / `LoadSceneWithFallbackAsync(addressableKey,
  buildSceneName, loadMode)` — prefer the Addressable copy, fall back to one baked into the player.
  Both ask "is this already downloaded?" first, so on a normal platform they never trigger a download
  of their own. On **WebGL** that question has no usable answer — Addressables derives it from
  `Caching.IsVersionCached` and WebGL has no AssetBundle `Caching` backend, so every bundle reports
  0% cached forever (a long-standing Unity issue). Both therefore treat WebGL as fully downloaded
  (`IsFullyDownloaded`), giving up the no-download guarantee *there only*; the alternative was never
  choosing the Addressable copy at all on WebGL, and in practice the browser cache keeps the load
  cheap. `LoadSceneWithFallbackAsync` also checks `Application.CanStreamedLevelBeLoaded` before
  falling back, so a scene reachable via neither path throws a message naming both the scene and the
  Addressable key.
- `AddressableConfig` — ScriptableObject holding a dev and a production remote URL override (plus
  an `Environment` dropdown to pick between them), used to rewrite remote (http/https) Addressable
  locations at runtime instead of whatever the Addressables Profile baked into the build. Create
  via `Assets > Create > AGame > Content Pipeline > Addressable Config`.
- `AddressablesProvider` — `IAssetProvider` implementation backed by `AddressableManager`, so game
  code that only depends on `IAssetProvider` can be backed by Addressables instead of
  `ResourcesProvider`. Tracks the key each asset was loaded with internally, since
  `IAssetProvider.Release` only receives the asset, not the key. `Load<T>` throws
  `NotSupportedException` — Addressables has no synchronous load path; use `LoadAsync` instead.

Gated behind `AGAME_ADDRESSABLES`. Also requires `com.cysharp.unitask` (see Install above) — that
dependency isn't itself gated/detected, so `AddressableManager` won't compile if Addressables is
present but UniTask isn't.

## HybridCLR integration
Once HybridCLR is imported, `Runtime/HybridCLR/` provides:
- `HybridCLRLoader` — static `LoadAsync(IAssetProvider, HybridCLRConfig)`: loads each AOT dll's
  supplementary metadata via `RuntimeApi.LoadMetadataForAOTAssembly`, then `Assembly.Load`s each
  hot-update dll, in the order listed in `HybridCLRConfig`. Must run before any hot-update type is
  referenced or instantiated. Reads dll bytes through `IAssetProvider`, so they can come from
  `ResourcesProvider` (a `.bytes` `TextAsset` per dll, e.g. `Resources/<name>.bytes`) today or an
  Addressables-backed provider later, without changing call sites. A dll present in neither
  Addressables nor the build is warned and **skipped** (bytes resolve to `null`) rather than
  throwing — a not-yet-deployed hot-update dll is an expected, benign state. Pair it with a
  `FallbackAssetProvider(new AddressablesProvider(), new ResourcesProvider())` for the
  prefer-Addressables/fall-back-to-Resources/skip-if-absent loading order.
- `HybridCLRConfig` — ScriptableObject listing AOT assembly dll names and hot-update assembly dll
  names (in dependency order). Create via
  `Assets > Create > AGame > Content Pipeline > HybridCLR Config`.
- `HybridCLRLoader.InvokeEntryPoint(assemblyName, typeName, methodName = "Main")` — the hand-off
  point from AOT into hot-update code: finds a loaded hot-update assembly by name and invokes a
  static method on it by name, since AOT code can't reference hot-update types at compile time.
  Call once, after `LoadAsync` completes. Returns `false` (and logs) instead of throwing if the
  assembly/type/method isn't found.
- `HybridCLRLoader.LoadHotUpdateAssemblyAsync(IAssetProvider, name)` — loads a single hot-update
  assembly at runtime and returns it, for chain-loading assemblies that aren't in the bootstrap
  config (e.g. a `HotUpdate.Main()` pulling in a `HotUpdate2` shipped after the build, so the baked
  `HybridCLRConfig` never has to change). Returns the already-loaded instance if present, so it's
  safe to call repeatedly. The AOT metadata it needs must already be loaded by `LoadAsync`.

Gated behind `AGAME_HYBRIDCLR`. Also requires `com.cysharp.unitask` (see Install above), same
caveat as Addressables. Everything project-specific — running the HybridCLR Installer, switching
Scripting Backend to IL2CPP, defining and registering the actual hot-update assembly, and running
`Tools > HybridCLR > Generate` before each build — lives in the consuming project, not here; fill
in a project's `HybridCLRConfig` asset with whatever `Generate` produces there.

### HybridCLR Deploy window
`AGameTools > Content Pipeline > HybridCLR Deploy` — regenerates and republishes hot-update content
in one step, instead of running `Generate`, hunting down the output dlls, and copying them by hand:
- **Create hot-update assembly** — a button that creates a `<Folder>/<Name>.asmdef` (plus a
  placeholder script so it compiles to a dll) and registers it in HybridCLR's Hot Update Assembly
  Definitions. Refuses when an assembly of that name already exists anywhere (registers the existing
  one instead) or the target folder already exists. Also lists the registered hot-update assemblies
  with a per-entry Remove (unregister, optionally delete the asmdef's whole folder — guarded so it
  never deletes `Assets/`).
- **Generate && Copy Dlls** — runs `Generate/All` for the active build target, then copies every dll
  in the config's `HotUpdateAssemblyNames`/`AotAssemblyNames` into `<Output Folder>/<name>.bytes`.
  Before copying it auto-syncs the config from what HybridCLR knows: hot-update names from HybridCLR's
  settings and AOT-generic requirements `Generate` detected (e.g. `mscorlib`, `UnityEngine.CoreModule`),
  so neither list has to be maintained by hand. Missing/deleted asmdef references in HybridCLR's
  settings are cleaned instead of throwing.
- **Build Addressables Content** (when `AGAME_ADDRESSABLES` is defined) — ensures a dedicated remote
  `HybridCLR` Addressables group exists and registers every `.bytes` in the output folder into it
  (address = file name, matching the loader's key), then runs a full Addressables content build (all
  groups) — see the code comment in `HybridCLRDeployWindow` for why a scoped Content Update Build
  doesn't fit the hot-update group.

## Package Define Sync
`PackageDefineSync` (`[InitializeOnLoad]`, in `Editor/PackageDefineSync.cs`) checks which optional
packages are actually present in the project — `Firebase.App`, `Firebase.Analytics`,
`Firebase.RemoteConfig`, `Firebase.Messaging`, `Unity.Addressables`, `HybridCLR.Runtime` — and
keeps the matching scripting define symbols in sync automatically, on every domain reload,
regardless of how those assemblies got there (Package Importer, drag-and-drop, or already present
before this tool ran).

If Unity's asset database ever lags behind the real filesystem (e.g. package files added/removed
outside Unity, such as by git) and the defines look stale, open
`Tools > Content Pipeline > Package Define Sync` to see detected-vs-active state, force a
re-check, or force a full reimport.

## Roadmap
- ~~v0.1: `IAssetProvider` + `ResourcesProvider` (behavioural bridge, no new deps)~~ — done
- ~~v0.2: Package Importer editor tool; Firebase manager wrappers; Addressables manager wrapper;
 HybridCLR loader; Package Define Sync generalized beyond Firebase~~ — done
- ~~v0.3: `AddressablesProvider : IAssetProvider`; HybridCLR Deploy window (Generate + dll copy +
  optional Addressables content build); `HybridCLRLoader.InvokeEntryPoint`; Firebase Environment
  window (per-project `google-services.json` switching + bundle-id sync)~~ — done
- ~~v0.3.5: `FallbackAssetProvider` (chain Addressables → Resources → skip); `AddressablesProvider`
  resolves a missing key to `null` via `AddressableManager.HasAssetAsync` instead of throwing;
  `HybridCLRLoader` warns and skips a dll that's in neither Addressables nor the build~~ — done
- ~~v0.3.6: `AddressableManager.LoadAssetsByLabelAsync<T>`/`ReleaseLabel` — ref-counted load/release
  of assets by Addressables label~~ — done
- ~~v0.3.7: Firebase runtime wrappers excluded on WebGL (`&& !UNITY_WEBGL`) — the native Firebase
  SDK has no WebGL binary, so a real per-target compile (HybridCLR/Player Build) would otherwise
  hard-fail there~~ — done (narrowed in v0.3.16: the class shells compile everywhere, only the
  native-SDK calls are excluded)
- ~~v0.3.8: `AddressableManager` fix — WebGL's `Application.streamingAssetsPath` returns an `http(s)`
  URL, which was mistakenly rewritten onto the CDN host as if it were remote content~~ — done
- ~~v0.3.9: `FallbackAssetProvider`/`AddressablesProvider.LoadAsync` fix — catch exceptions inside
  the `async void` body and resolve `onLoaded(null)` instead of letting them vanish unhandled,
  which previously hung any caller (e.g. `HybridCLRLoader`) awaiting the callback forever~~ — done
- ~~v0.3.10: `AddressableManager` fix — `InitializeAsync`/`LoadAssetAsync`/`LoadAssetsByLabelAsync`/
  `LoadSceneAsync`'s shared in-flight-task caching now routes through a `UniTaskCompletionSource`
  instead of `UniTask.Preserve()`, since this vendored UniTask's `Preserve()` throws
  `InvalidOperationException: Already continuation registered` when two callers await the same
  preserved task concurrently before it completes~~ — done
- ~~v0.3.11: `AddressableManager.InitializeAsync` fix — bound the init attempt at `InitializeTimeoutSeconds`,
  so a catalog host that stalls (connection accepted, body never sent) turns into a `TimeoutException` the
  existing `catch` can reset, instead of leaving a permanently-pending shared init task that every later
  `InitializeAsync()` in the session inherits~~ — done
- ~~v0.3.12: `AddressableManager.LoadSceneAsync` fix — `Single` loads now clear the cached `SceneInstance`
  map before the cache lookup, since a `Single` load destroys every open scene and nothing else invalidated
  the cache; previously any return visit to a scene silently no-op'd while reporting success~~ — done
- ~~v0.3.13: `AddressableManager` — `OperationTimeoutSeconds` (30s) now bounds `GetDownloadSizeAsync`,
  `DownloadDependenciesAsync` and `KeyExistsAsync` too, so a stalled remote host can't leave a handle
  unreleased and pin one of the browser's ~6 connections to that host~~ — done
- ~~v0.3.14: `AddressableManager.TransformInternalId` is now idempotent (returns the id unchanged when it
  already starts with the configured host) — Addressables derives the remote catalog's `.bin` location from
  the already-transformed `.hash` URL, so re-transforming it doubled the shared path prefix and 403'd~~ — done
- ~~v0.3.15: `AddressableManager` fix — `LoadSceneWithFallbackAsync`/`LoadWithLocalFallbackAsync` route their
  "is it downloaded?" gate through `IsFullyDownloaded`, which is unconditionally `true` on WebGL; WebGL has
  no AssetBundle `Caching` backend, so every bundle reported 0% cached forever and both gates always declined
  the Addressable copy~~ — done
- ~~v0.3.16: Firebase runtime wrappers compile on every platform again — only the code touching a native
  Firebase SDK type stays behind `#if !UNITY_WEBGL`. v0.3.7's whole-file exclusion made every cross-platform
  scene with a serialized reference to these classes report "referenced script is missing" on WebGL~~ — done
- v0.4: per-project `ContentPipelineConfig` (CDN url, env); S3 upload tooling;
  Resources-migration scanner
