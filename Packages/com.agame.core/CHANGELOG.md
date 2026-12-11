# Changelog

## [0.3.18]
- `SoundManager`: a clip that failed to load (`ClipLoader`/`Resources.Load` returning null) used to
  be pooled anyway with `Clip == null`, so `PlaySFX`/`PlayBGM` treated it as loaded and silently did
  nothing for the rest of the session — worse, `PlaySFXMultipleTimes` would throw a
  `NullReferenceException` reading `pooled.Clip.length`. A failed clip is no longer pooled at all;
  it's tracked and can now recover three ways: (1) `PlaySFX`/`PlayBGM`/`PlaySFXMultipleTimes`
  themselves kick off a background reload the moment something tries to play a previously-failed
  key, so the very next attempt can succeed with no caller needing to do anything; (2) the new
  public `RetryFailedClips()` lets a caller that knows the content just became available (e.g. once
  a project's own startup content download finishes) retry everything in one go; (3) a `ClipLoader`
  that *throws* instead of returning null is now caught per-clip too, so one bad clip can no longer
  abort the rest of the batch `Load()`/`RetryFailedClips()` are working through.

## [0.3.17]
- `SoundManager`: added `ClipLoader` (`Func<string, UniTask<AudioClip>>`), an optional hook for
  resolving a `SoundKVP.Path` to its `AudioClip`. Unset, behavior is unchanged (`Resources.Load`);
  set it before calling `Load()` to route through something else instead — e.g. a project's
  Addressables-backed `IAssetProvider` from `com.agame.content-pipeline` — so clips no longer have
  to live under a `Resources` folder (and ship in every build) just to be playable. This package
  can't reference `content-pipeline` directly (that package already depends on this one), so the
  wiring has to come from project code that depends on both.

## [0.3.16]
- Version bump to stay in lockstep with `com.agame.content-pipeline` 0.3.16; no functional changes.

## [0.3.15]
- Version bump to stay in lockstep with `com.agame.content-pipeline` 0.3.15; no functional changes.

## [0.3.14]
- Version bump to stay in lockstep with `com.agame.content-pipeline` 0.3.14; no functional changes.

## [0.3.13]
- Version bump to stay in lockstep with `com.agame.content-pipeline` 0.3.13; no functional changes.

## [0.3.12]
- Version bump to stay in lockstep with `com.agame.content-pipeline` 0.3.12; no functional changes.

## [0.3.11]
- Version bump to stay in lockstep with `com.agame.content-pipeline` 0.3.11; no functional changes.

## [0.3.10]
- Version bump to stay in lockstep with `com.agame.content-pipeline` 0.3.10; no functional changes.

## [0.3.9]
- `SingletonMono<T>.Instance`: fix a lost `DontDestroyOnLoad` when one singleton's `Awake()`
  accesses another singleton's `Instance` before that second object's own `Awake()` has run (Unity
  doesn't guarantee `Awake()` order across different components). Previously, `Instance` finding an
  existing-but-not-yet-Awoken scene object via `FindFirstObjectByType<T>()` left that object's own
  later `Awake()` seeing `_instance` already set to itself, so neither of its branches fired and
  `DontDestroyOnLoad` was never called — the object would then be silently destroyed on the next
  scene load. `Instance` now calls `DontDestroyOnLoad` itself in that case.

## [0.3.8]
- Version bump to stay in lockstep with `com.agame.content-pipeline` 0.3.8; no functional changes.

## [0.3.7]
- Version bump to stay in lockstep with `com.agame.content-pipeline` 0.3.7; no functional changes.

## [0.3.6]
- Version bump to stay in lockstep with `com.agame.content-pipeline` 0.3.6; no functional changes.

## [0.3.5]
- Version bump to stay in lockstep with `com.agame.content-pipeline` 0.3.5; no functional changes.

## [0.3.3]
- Version bump to stay in lockstep with `com.agame.content-pipeline` 0.3.3; no functional changes.

## [0.3.2]
- Version bump to stay in lockstep with `com.agame.content-pipeline` 0.3.2; no functional changes.

## [0.3.1]
- Move the `SoundSettingWindow` and `MessageSettingWindow` editor menu items from the top-level
  `Tools` menu to `AGameTools` (`AGameTools > Sound Setting`, `AGameTools > Message Setting`), so
  the framework's tools group under one root instead of cluttering Unity's shared `Tools` menu.

## [0.3.0]
- Added `InputManager` (`Runtime/Managers`, `SingletonMono<InputManager>`) — single-pointer input
  built on the new Input System's `Pointer` (unifies mouse/touch/pen behind one API): tap/drag/swipe
  events plus two-finger pinch gestures (`PinchGesture`). Requires `com.unity.inputsystem`.
- Added `PressToZoom` (`Runtime/UI`) — magnifying-glass preview component for a UI `Image`: while
  pressed, a lens `RawImage` shows a zoomed region centred on the finger and follows it while
  dragging. Handles atlased sprites (samples only within the sprite's own region).
- Migrated `RaycastUtil.IsPointerOverUIObject()` from legacy `Input.mousePosition` to
  `Pointer.current` (new Input System), matching `InputManager`.
- `SettingsManager`: removed the `multiTouchEnabled` toggle/`Input.multiTouchEnabled` call — the new
  Input System (via `InputManager`) has no equivalent global switch.
- Added `SaveManager` (`Runtime/Managers`) — type-safe `PlayerPrefs` wrapper: adds bool support
  (stored as 0/1) and arbitrary object support (JSON via `JsonUtility`), auto-saves on every write.
- Added `SceneManager` (`Runtime/Managers`) — async scene-load wrapper (`Cysharp.Threading.Tasks`)
  exposing `LoadStarted`/`LoadProgress`/`LoadCompleted` events instead of a concrete loading-screen
  dependency; guards against overlapping loads via `IsLoading`.
- Added `TimeManager` (`Runtime/Managers`) — server-corrected clock (`ServerTime`, synced once via
  `SyncServerTime`) plus persistent timer helpers (start/remaining/ready) backed by `SaveManager`,
  for cheat-resistant cooldowns, daily rewards, and refill timers.
- `ObjectPool<T>`: added a `maxSize` cap (overflow releases destroy instead of growing the pool
  forever), `onGet`/`onRelease` callbacks, `CountActive`/`CountInactive`/`CountAll`, double-release
  protection, and `Clear()`/`ClearAll()`. Constructor now throws `ArgumentNullException` on a null
  prefab instead of pooling nothing silently.
- New dependency: `com.unity.inputsystem` — required by `InputManager` and `RaycastUtil`.

## [0.2.0]
- All package types moved into the `AGame.Core` namespace (previously `Non.Framework` or no namespace),
  except vendored third-party Graphy utilities (`Tayx.Graphy.Utils*`).
- Added `GameLog` — silent-outside-Local/Dev replacement for `Debug.Log`/`LogWarning`/`LogError`
  (`ENABLE_LOGGING` define forces it on); adopted throughout the package in place of `Debug.Log*`.
- Added `SettingsManager` (`Runtime/Managers`) — applies app-level startup settings once per session
  (frame rate, vsync, screen sleep, orientation, multitouch, forced quality level).
- Added `SoundManager` (`Runtime/Managers`) — `SingletonMono` runtime playback layer on top of
  `SoundSetting`: clip preloading/pooling, BGM crossfade, SFX playback. Requires `com.cysharp.unitask`.
- Added `ObjectPool<T>` (`Runtime/Utils`) — generic pool for `Component`-derived prefabs.
- Added `SoundSettingWindow` editor tool (`Tools > Sound Setting`) — load audio folders, generate `SoundKey.cs`.
- `MessageSystem` rewritten on a single `Dictionary<string, Delegate>` (was one dictionary per arity);
  registering a mismatched signature under an existing event name is now rejected with a logged error.

## [0.1.0]
- Initial extraction from match3-unity `Assets/AGameSDK` (script GUIDs preserved).
- `using UnityEditor;` wrapped in `#if UNITY_EDITOR` in `MessageSetting.cs`, `SoundSetting.cs`.
- Excluded: DOTween, CustomZoomableButton, SoundSettingWindow, per-game `MessageSetting.asset`.
