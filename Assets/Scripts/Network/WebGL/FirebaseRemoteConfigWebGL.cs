#if UNITY_WEBGL
using System;
using System.Runtime.InteropServices;
using AGame.Core;
using UnityEngine;

/// <summary>
/// WebGL-only stand-in for AGame.ContentPipeline.FirebaseRemoteConfigManager (the native Firebase
/// SDK manager used on Android/iOS/Standalone). The native Firebase C# SDK's own plugin importer
/// disables itself for Web/WebStreamed at the asset level, so it can never run in a browser build
/// regardless of scripting defines. This bridges into the official
/// firebase-js-sdk instead (loaded by the WebGL build's index.html template — see
/// Assets/WebGLTemplates/TheCollector/index.html) via FirebaseRemoteConfigWebGL.jslib.
///
/// Deliberately named and shaped to match the package class's public surface 1:1 (Instance/
/// HasInstance, IsReady, GetString, OnFetchAndActivateSucceeded) — just the subset MascotChatUI/
/// MenuPopup actually call — so those call sites need only a `|| UNITY_WEBGL` added to their
/// existing `#if AGAME_FIREBASE_REMOTE_CONFIG` guard, not a separate code path.
///
/// WebGL's scripting defines DO also include AGAME_FIREBASE_REMOTE_CONFIG (see
/// ProjectSettings.asset — kept on deliberately so the native package's FirebaseManager/
/// FirebaseRemoteConfigManager components stay present rather than showing as missing scripts on
/// any persistent GameObject that has them attached), so both this class (global namespace) and
/// AGame.ContentPipeline.FirebaseRemoteConfigManager (namespace-qualified) compile side by side
/// under WebGL. That's not ambiguous: MascotChatUI/MenuPopup have `using AGame.ContentPipeline;`
/// but live in the global namespace themselves, and C# resolves an unqualified name against the
/// referencing file's own (global) namespace before ever consulting `using` directives — so their
/// bare `FirebaseRemoteConfigManager` always binds to this class on WebGL, silently shadowing the
/// package's. The package's real class only matters if some GameObject actually has it attached;
/// it isn't reachable from these two call sites.
///
/// Needs a real Firebase Web app registration (apiKey/authDomain/projectId/etc. — a separate
/// registration from the Android app's google-services.json, made under the same Firebase project
/// via console → Project settings → General → Your apps → Add app → Web) pasted into the
/// index.html template's `firebaseConfig` object before this connects to anything real — see that
/// file's own "REPLACE_ME" placeholders.
/// </summary>
public class FirebaseRemoteConfigManager : SingletonMono<FirebaseRemoteConfigManager>
{
    [DllImport("__Internal")] private static extern void FirebaseRemoteConfigWebGL_Init(string gameObjectName);
    [DllImport("__Internal")] private static extern string FirebaseRemoteConfigWebGL_GetString(string key);

    public event Action OnFetchAndActivateSucceeded;
    public event Action<Exception> OnFetchAndActivateFailed;

    public bool IsReady { get; private set; }

    private void Start()
    {
#if !UNITY_EDITOR
        FirebaseRemoteConfigWebGL_Init(gameObject.name);
#else
        // The .jslib bridge only exists in an actual browser build — running this in the Editor
        // (e.g. Device Simulator) would hit an unresolved DllImport, so just stay not-ready.
        GameLog.LogWarning("[FirebaseRemoteConfigManager] WebGL Remote Config bridge is unavailable in the Editor; only real browser builds fetch values.");
#endif
    }

    public string GetString(string key) =>
        IsReady ?
#if !UNITY_EDITOR
        (FirebaseRemoteConfigWebGL_GetString(key) ?? string.Empty)
#else
        string.Empty
#endif
        : string.Empty;

    // Invoked by FirebaseRemoteConfigWebGL.jslib via SendMessage(gameObject.name, ...) — names and
    // signatures are part of the JS<->C# contract; don't rename without updating the .jslib too.
    private void OnFetchAndActivateSucceededFromJS(string _)
    {
        IsReady = true;
        GameLog.Log($"[FirebaseRemoteConfigManager] fetchAndActivate succeeded (WebGL). App version: {Application.version}");
        OnFetchAndActivateSucceeded?.Invoke();
    }

    private void OnFetchAndActivateFailedFromJS(string errorMessage)
    {
        GameLog.LogError($"[FirebaseRemoteConfigManager] fetchAndActivate failed: {errorMessage}");
        OnFetchAndActivateFailed?.Invoke(new Exception(errorMessage));
    }
}
#endif
