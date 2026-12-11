using UnityEngine;

namespace AGame.Core
{
    /// <summary>
    /// Central place to configure and apply basic app-level settings on startup:
    /// target frame rate, vsync, screen sleep behavior, orientation, and multitouch.
    ///
    /// Place one instance in your first/boot scene. Since it extends the persistent
    /// SingletonMono, it survives scene loads, so these settings only need to be
    /// applied once for the whole session.
    /// </summary>
    public class SettingsManager : SingletonMono<SettingsManager>
    {
        [Header("Frame Rate")]
        [Tooltip(
            "Target FPS. Common mobile values: 60 for most devices, 90/120 if you support high refresh rate screens and want it. -1 = platform default.")]
        [SerializeField]
        private int _targetFrameRate = 60;

        [Tooltip("0 = off (uncapped, relies on targetFrameRate only), 1 = match screen refresh rate. " +
                 "Mobile: usually 0, since VSync + targetFrameRate together can cause stutter on some Android devices.")]
        [SerializeField]
        private int _vSyncCount = 0;

        [Header("Screen")]
        [Tooltip("Prevent the device from auto-locking/dimming while the game is open. " +
                 "Usually true for active games; consider false for idle/turn-based games where players may leave it open.")]
        [SerializeField]
        private bool _neverSleep = true;

        [Tooltip("Lock to a specific orientation, or leave AutoRotation to allow device rotation " +
                 "(only meaningful if your project's Player Settings allow multiple orientations).")]
        [SerializeField]
        private ScreenOrientation _orientation = ScreenOrientation.Portrait;

        [Header("Quality")]
        [Tooltip("-1 = leave Quality Settings as configured in Project Settings. " +
                 "Set explicitly here only if you want to force a level regardless of device tier.")]
        [SerializeField]
        private int _forcedQualityLevel = -1;

        protected override void Awake()
        {
            base.Awake();

            // Only the surviving instance should apply settings (base.Awake already
            // destroys duplicates before this runs).
            if (Instance == this)
            {
                Apply();
            }
        }

        private void Apply()
        {
            Application.targetFrameRate = _targetFrameRate;
            QualitySettings.vSyncCount = _vSyncCount;

            Screen.sleepTimeout = _neverSleep ? SleepTimeout.NeverSleep : SleepTimeout.SystemSetting;
            Screen.orientation = _orientation;

            // Touch is handled by the new Input System (see InputManager, which reads the single
            // primary Pointer). The new system has no global multitouch toggle to apply here.

            if (_forcedQualityLevel >= 0)
            {
                QualitySettings.SetQualityLevel(_forcedQualityLevel, applyExpensiveChanges: true);
            }

            GameLog.Log($"[GameSettings] Applied: targetFrameRate={_targetFrameRate}, vSyncCount={_vSyncCount}, " +
                       $"neverSleep={_neverSleep}, orientation={_orientation}");
        }
    }
}