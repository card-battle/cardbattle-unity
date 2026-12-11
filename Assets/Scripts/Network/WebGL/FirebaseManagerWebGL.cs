#if UNITY_WEBGL
using System;
using AGame.Core;
using UnityEngine;

/// <summary>
/// WebGL-only stand-in for AGame.ContentPipeline.FirebaseManager — see
/// FirebaseRemoteConfigWebGL.cs's doc comment for the general pattern. Exists purely so the
/// Bootstrap scene's "FirebaseManager" GameObject (present for Android/iOS) doesn't show as a
/// missing script when the project's active platform is WebGL — nothing bridges into
/// firebase-js-sdk's core app init here because nothing needs to: FirebaseAnalyticsWebGL and
/// FirebaseRemoteConfigWebGL each initialize their own piece of the JS SDK independently (see
/// index.html), and FirebaseMessagingWebGL lazily calls getMessaging() on first use — none of them
/// wait on a shared "app ready" signal the way the real FirebaseManager/FirebaseFeatureManager
/// pairing provides on native platforms.
///
/// IsReady is always true and OnInitialized fires immediately on Awake so that if some future
/// caller (or another package) still does the native `if (!FirebaseManager.HasInstance) return;`
/// dance from FirebaseFeatureManager, it degrades to "proceed immediately" here rather than
/// silently blocking forever waiting for an initialization that would otherwise never come.
/// </summary>
public class FirebaseManager : SingletonMono<FirebaseManager>
{
    public bool IsReady { get; private set; }
    public event Action OnInitialized;

    protected override void Awake()
    {
        base.Awake();
        IsReady = true;
        GameLog.Log($"[FirebaseManager] Initialized (WebGL bridge). App version: {Application.version}");
        OnInitialized?.Invoke();
    }
}
#endif
