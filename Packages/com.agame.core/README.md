# AGame Core (`com.agame.core`)

Core utilities shared across Unity projects: a string-key event bus, a sound-setting/playback system,
persistent app settings, new-Input-System input/gesture handling, save/scene/time managers, and a grab-bag of
singleton/pooling/extension helpers.

## Install (Packages/manifest.json)
```json
"com.agame.core": "file:com.agame.core"
```

`com.unity.ugui` and `com.unity.inputsystem` are declared as dependencies and resolve automatically.
`com.cysharp.unitask` (required by `SoundManager`, `SceneManager`) is git-only with no registry entry, so Unity
Package Manager can't auto-resolve it transitively — add it to your own project's `manifest.json` as well:
```json
"com.cysharp.unitask": "https://github.com/Cysharp/UniTask.git?path=src/UniTask/Assets/Plugins/UniTask#2.5.10"
```

## Contents

### MessageSystem (`Runtime/MessageSystem`, namespace `AGame.Core`)
A static, string-keyed pub/sub event bus supporting 0–3 parameter callbacks (`Action` through `Action<A,B,C>`).
Backed by a single `Dictionary<string, Delegate>` — each event name is bound to exactly one signature;
registering a mismatched signature under an existing name is rejected with a logged error instead of silently
corrupting the previous listeners.

```csharp
MessageSystem.StartListening("player_died", OnPlayerDied);
MessageSystem.StartListening<int>("score_changed", OnScoreChanged);
MessageSystem.TriggerEvent<int>("score_changed", 100);
MessageSystem.StopListening("player_died", OnPlayerDied);
```

**Editor tooling** — `Tools > Message Setting` opens a window backed by the `MessageSetting` ScriptableObject
(auto-created at `Assets/Resources/Configs/MessageSetting.asset` on first use). Define named groups of keys,
then click **Generate File** to emit a `MessageKey.cs` (nested `static class` per group, `const string` per key)
into `Application.dataPath + SavePath` — defaults to `/Resources/Configs`, editable per-project via the "Save
Path" field or the "Choose Save Path" folder picker. Generation is blocked if any group ID or in-group key is
duplicated, since that would emit non-compiling C#.

### SoundSetting / SoundManager (`Runtime/SoundSetting`, `Runtime/Managers`, namespace `AGame.Core`)
`SoundSetting` is a ScriptableObject registry of named sound clips (path + per-clip volume) plus a BGM key and
loop flag. Auto-created at `Assets/Resources/Configs/SoundSetting.asset` on first `SoundSetting.LoadAsset()`.

**Editor tooling** — `Tools > Sound Setting` opens a window to add sounds manually, or **Load Audio Folder** to
scan any folder under a `Resources` directory for audio files (`.wav .mp3 .ogg .aiff .aif .flac`) and
register/update entries automatically. **Generate Sound Key** emits a `SoundKey.cs` (one `static string` per
sound, valued with its `Resources.Load` path) into `Application.dataPath + SavePath` (same `/Resources/Configs`
default/override pattern as `MessageSetting`).

`SoundManager` (`SingletonMono<SoundManager>`) is the runtime playback layer: preloads every clip from
`SoundSetting` into an audio-source pool, then exposes BGM (with crossfade) and SFX playback. Requires
`com.cysharp.unitask` (see Install above).

```csharp
await SoundManager.Instance.Load();          // preload clips from SoundSetting
SoundManager.Instance.PlayBGM(SoundKey.Theme, volume: 0.8f);
SoundManager.Instance.PlaySFX(SoundKey.Click);
SoundManager.Instance.SetSoundOn(false);      // persisted via PlayerPrefs
SoundManager.Instance.Vibration();            // haptic on iOS/Android, if enabled
```

By default a clip's `Path` resolves via `Resources.Load`, so clips ship baked into every build. Set
`ClipLoader` (`Func<string, UniTask<AudioClip>>`) before calling `Load()` to resolve `Path` some other
way instead — e.g. through `com.agame.content-pipeline`'s Addressables-backed `IAssetProvider`, so
clips aren't forced into a `Resources` folder (v0.3.17):
```csharp
SoundManager.Instance.ClipLoader = key => provider.LoadAsync... // wrap your IAssetProvider as a UniTask
await SoundManager.Instance.Load();
```
This package doesn't reference `content-pipeline` itself (that package already depends on this one),
so the wiring above lives in project code that depends on both.

A clip that fails to load (`ClipLoader` or `Resources.Load` returning null, or `ClipLoader` throwing)
is never pooled as if it had succeeded, and isn't left stuck failed forever either (v0.3.18):
`PlaySFX`/`PlayBGM`/`PlaySFXMultipleTimes` each retry a failed key lazily the moment something tries
to play it again, and `RetryFailedClips()` lets a caller that knows the content just became
available (e.g. once a startup content download finishes) retry everything that's failed so far in
one go.
```csharp
await SoundManager.Instance.RetryFailedClips();
```

### SettingsManager (`Runtime/Managers`, namespace `AGame.Core`)
`SingletonMono<SettingsManager>` that applies app-level startup settings once per session: target frame rate,
vsync count, screen sleep behavior, orientation, and an optional forced quality level. Drop one instance into
your boot scene; inspector fields control the applied values (see tooltips in-editor for per-field guidance,
e.g. mobile-friendly vsync/frame-rate defaults). Multitouch is handled by `InputManager` (new Input System),
not this manager.

### InputManager (`Runtime/Managers`, namespace `AGame.Core`)
`SingletonMono<InputManager>` built on the new Input System's `Pointer`, which unifies mouse (Editor/standalone),
touch (mobile) and pen behind one API. Drop one instance into your boot scene; subscribe to its events rather
than polling `Input`/`Touch` from many places, so gesture thresholds are decided once:
- Single-pointer tap, drag, and swipe (`SwipeDirection`) events.
- Two-finger pinch gestures (`PinchGesture`: midpoint, distance, delta, scale factor) via
  `UnityEngine.InputSystem.EnhancedTouch`.

Requires `com.unity.inputsystem` (declared as a package dependency — resolves automatically).

### PressToZoom (`Runtime/UI`, namespace `AGame.Core`)
`[RequireComponent(typeof(Image))]` component that shows a magnifying-glass lens preview while a UI `Image` is
pressed: a fixed-size lens (typically a circular `RawImage`) samples a zoomed-in region of the source texture
centred on the finger, following it while dragging. Handles atlased sprites (samples only within the sprite's
own region).

### SaveManager (`Runtime/Managers`, namespace `AGame.Core`)
Type-safe wrapper around `PlayerPrefs`: adds bool support (stored as 0/1) and arbitrary object support (JSON via
`JsonUtility`) on top of `PlayerPrefs`' native int/float/string, and auto-saves on every write so a crash/force-quit
doesn't lose data. Keep it as the single entry point for persistence so keys and encoding stay consistent.

### SceneManager (`Runtime/Managers`, namespace `AGame.Core`)
Thin async wrapper (`Cysharp.Threading.Tasks`) around Unity's scene loading. Exposes `LoadStarted`/
`LoadProgress`/`LoadCompleted` events instead of depending on a concrete loading-screen UI, so any project can
subscribe (show/hide an overlay, drive a progress bar) without this package referencing that UI. `IsLoading`
guards against overlapping loads (a second `LoadScene` call while one is in flight is ignored and logged).

### TimeManager (`Runtime/Managers`, namespace `AGame.Core`)
Central, trustworthy clock and time-math helper. Prefer `ServerTime` over `Now`/`UtcNow` for anything a player
could cheat by changing their device clock (cooldowns, daily rewards, energy refill) — call `SyncServerTime`
once after fetching authoritative time from your backend; until then it falls back to device UTC. Persistent
timer helpers (start/remaining/ready) store their end time via `SaveManager`, so they survive app restarts —
usable for offline progress, buff durations, and refill timers.

### Utils (`Runtime/Utils`, namespace `AGame.Core` unless noted)
- **`GameLog`** — drop-in replacement for `Debug.Log`/`LogWarning`/`LogError` that stays silent outside
  Local/Dev (per `ServerEnvironmentConfig`), so Production builds don't spam the console/device log. Force it
  on regardless of environment with the `ENABLE_LOGGING` scripting define (set per Build Profile). Used
  throughout this package instead of `Debug.Log*` directly — use it the same way in your own project code.
- **`Singleton<T>`** — lazy `new T()` singleton for plain (non-`MonoBehaviour`) classes.
- **`SingletonMono<T>`** — persistent (`DontDestroyOnLoad`) singleton for `MonoBehaviour`s. Auto-instantiates a
  GameObject if no instance exists yet, guards against use-after-quit (`HasInstance`, quitting check in
  `Instance`), and destroys duplicates. Override `Awake`/`OnDestroy`/`OnApplicationQuit` (all `protected
  virtual`) for subclass setup — always call `base.Awake()` first, as `SoundManager` and `SettingsManager` do.
  `Instance` also calls `DontDestroyOnLoad` itself when it finds an existing-but-not-yet-Awoken scene object
  (Unity doesn't guarantee `Awake()` order across components), so accessing another singleton's `Instance`
  from your own `Awake()` can't leave that other object un-persisted (v0.3.9).
- **`ObjectPool<T>`** — generic pool for `Component`-derived prefabs (`Get()` / `Release()`); pre-warms
  `initialSize` instances under an optional parent `Transform`. Optional `maxSize` cap (overflow releases
  destroy instead of growing the pool forever), `onGet`/`onRelease` reset callbacks, `CountActive`/
  `CountInactive`/`CountAll`, double-release protection, and `Clear()`/`ClearAll()` for teardown.
- **`StringExtension`** (no namespace) — `IsMatchRegex`, `ToMD5`, `ToMKB` (compact `1.2K`/`3.4M`/`5.6B`
  formatting), `FormatStringWithDelimiter`, `FormatStringWithDot`/`FormatStringWithComma` (thousands separators
  for `int`/`long`).
- **`ObjectUtil`** (no namespace) — `ObjectUtil.Clone<T>(source)` deep-clones via a Newtonsoft JSON
  serialize/deserialize round-trip. Only works for JSON-serializable types; not for `UnityEngine.Object`
  references (`GameObject`, `Component`, etc.) or types with cycles.
- **`RaycastUtil`** (no namespace) — `IsPointerOverUIObject()` / `PointerIsOverUIButton(screenPos, go)` test
  whether the pointer is over UI. Reads the pointer via the new Input System's `Pointer.current`. Requires UI
  elements meant to block clicks to be tagged `"Button"` (a Unity built-in tag) — used to stop UI clicks from
  falling through onto 3D scene objects underneath.
- **`CameraUtil`** (no namespace) — `WorldToCanvasPosition`, `WorldPositionToCanvasPosition`,
  `GetWorldPositionFromCanvas` for converting between world space and canvas/viewport space.
- **`BoxColliderUtil`** (no namespace) — `OverlapArea(BoxCollider a, BoxCollider b)` returns the overlap extents
  (multiply `x*y*z` for overlap volume); `Vector3.zero` if they don't intersect.

### Vendored third-party utilities (`Runtime/Utils`, namespace `Tayx.Graphy.Utils*`)
`G_ExtensionMethods.cs`, `G_Singleton.cs`, `G_FloatString.cs`, `G_Intstring.cs` are lifted as-is from
[Graphy](https://github.com/Tayx94/graphy) (MIT-licensed, © Martin Pane). Deliberately left in their original
`Tayx.Graphy.Utils`/`Tayx.Graphy.Utils.NumString` namespace rather than renamed into `AGame.Core`, to keep them
a clean drop-in/upgrade target from upstream. Mainly non-allocating int/float-to-string caching
(`ToStringNonAlloc`) and a lock-based `MonoBehaviour` singleton variant distinct from this package's own
`SingletonMono<T>`.

## Per-project data (NOT shipped in this package)
- `MessageSetting.asset` / `SoundSetting.asset` — created via their editor windows / first `LoadAsset()` call,
  under `Assets/Resources/Configs/`.
- `SoundKey.cs` / `MessageKey.cs` — generated into your project via the editor windows.

## Deliberately excluded
- DOTween (paid asset — install per-project) and `CustomZoomableButton` (depends on DOTween)
