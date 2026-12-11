#if UNITY_WEBGL
using System.Globalization;
using System.Runtime.InteropServices;
using AGame.Core;

/// <summary>
/// WebGL-only stand-in for AGame.ContentPipeline.FirebaseAnalyticsManager (the native Firebase SDK
/// manager used on Android/iOS/Standalone) — see FirebaseRemoteConfigWebGL.cs's doc comment for the
/// general pattern (shared jslib bridge in Assets/WebGLTemplates/TheCollector/index.html,
/// global-namespace class shadowing the package's namespaced one for any unqualified call site,
/// both compiling side by side because AGAME_FIREBASE_ANALYTICS stays on for WebGL too — the real
/// class instead excludes itself via `&& !UNITY_WEBGL` since Firebase has no WebGL binary at all).
///
/// Nothing in this game currently calls FirebaseAnalyticsManager at all,
/// so this exists to keep the type present/functional for WebGL rather than to satisfy an
/// existing call site — any future `using AGame.ContentPipeline;` caller written against
/// Instance.LogEvent(...) etc. gets this transparently, same as MascotChatUI/MenuPopup do for
/// Remote Config today.
///
/// Matches the real class's public surface except LogEvent(string, params Parameter[]) —
/// Firebase.Analytics.Parameter is a native-SDK type that doesn't exist on WebGL, and there's
/// nothing to translate it to; add a WebGL-specific overload here if a future call site needs
/// multiple event params at once. Still a SingletonMono (like the real class) purely so
/// Instance.Method(...) call sites compile identically across platforms — unlike Remote Config
/// there's no async init/IsReady step to gate on, since firebase-js-sdk's analytics buffers and
/// sends events immediately, matching the real manager's own "usable as soon as Firebase itself
/// is" behavior.
/// </summary>
public class FirebaseAnalyticsManager : SingletonMono<FirebaseAnalyticsManager>
{
    [DllImport("__Internal")] private static extern void FirebaseAnalyticsWebGL_SetCollectionEnabled(bool enabled);
    [DllImport("__Internal")] private static extern void FirebaseAnalyticsWebGL_SetUserId(string userId);
    [DllImport("__Internal")] private static extern void FirebaseAnalyticsWebGL_SetUserProperty(string name, string value);
    [DllImport("__Internal")] private static extern void FirebaseAnalyticsWebGL_LogEvent(string eventName, string paramName, string paramValue);

    public void SetAnalyticsCollectionEnabled(bool enabled)
    {
#if !UNITY_EDITOR
        FirebaseAnalyticsWebGL_SetCollectionEnabled(enabled);
#else
        GameLog.Log($"[FirebaseAnalyticsManager] (Editor stub) SetAnalyticsCollectionEnabled({enabled})");
#endif
    }

    public void SetUserId(string userId)
    {
#if !UNITY_EDITOR
        FirebaseAnalyticsWebGL_SetUserId(userId);
#else
        GameLog.Log($"[FirebaseAnalyticsManager] (Editor stub) SetUserId({userId})");
#endif
    }

    public void SetUserProperty(string name, string value)
    {
#if !UNITY_EDITOR
        FirebaseAnalyticsWebGL_SetUserProperty(name, value);
#else
        GameLog.Log($"[FirebaseAnalyticsManager] (Editor stub) SetUserProperty({name}, {value})");
#endif
    }

    public void LogEvent(string eventName)
    {
#if !UNITY_EDITOR
        FirebaseAnalyticsWebGL_LogEvent(eventName, null, null);
#else
        GameLog.Log($"[FirebaseAnalyticsManager] (Editor stub) LogEvent({eventName})");
#endif
    }

    public void LogEvent(string eventName, string paramName, string paramValue)
    {
#if !UNITY_EDITOR
        FirebaseAnalyticsWebGL_LogEvent(eventName, paramName, paramValue);
#else
        GameLog.Log($"[FirebaseAnalyticsManager] (Editor stub) LogEvent({eventName}, {paramName}={paramValue})");
#endif
    }

    public void LogEvent(string eventName, string paramName, double paramValue) =>
        LogEvent(eventName, paramName, paramValue.ToString(CultureInfo.InvariantCulture));
}
#endif
