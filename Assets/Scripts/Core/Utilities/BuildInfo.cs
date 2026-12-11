using UnityEngine;

/// <summary>
/// The per-build stamp behind MenuPopup's "v1.0.0-22" version label — Application.version
/// (PlayerSettings' Version field) supplies the "1.0.0" half, this asset the "-22" half.
///
/// There's no runtime API for the build number on every platform we ship (Android's
/// versionCode needs a PackageManager JNI call, iOS' CFBundleVersion needs a native plugin,
/// WebGL has neither), so it's baked into an asset at build time instead: BuildNumberStamper
/// (editor-only, runs on every build) increments BuildNumber and writes both fields here,
/// then Resources.Load picks it up at runtime on every platform the same way.
///
/// The counter restarts at 1 whenever PlayerSettings' Version changes — Version is what
/// Version below records, so the stamper can tell "another build of the same version"
/// (increment) from "first build of a new version" (reset to 1).
///
/// The asset lives at Assets/Resources/Configs/BuildInfo.asset and is created automatically
/// by the stamper on the first build; nothing needs wiring in the Inspector.
/// </summary>
public class BuildInfo : ScriptableObject
{
    /// <summary>Resources.Load path (no extension) — the asset itself must stay at Assets/Resources/Configs/BuildInfo.asset to match. Shared with BuildNumberStamper, which creates/writes it.</summary>
    public const string ResourcePath = "Configs/BuildInfo";

    [Tooltip("PlayerSettings' Version as of the last build — a build whose version differs from this one restarts BuildNumber at 1. Written by BuildNumberStamper; don't edit by hand.")]
    [SerializeField]
    private string _version;

    [Tooltip("How many builds of Version have been made, counting from 1. Written by BuildNumberStamper; don't edit by hand.")]
    [SerializeField]
    private int _buildNumber;

    public string Version => _version;
    public int BuildNumber => _buildNumber;

#if UNITY_EDITOR
    /// <summary>Editor-only writer for BuildNumberStamper — the fields are otherwise read-only, since a hand-edited count would just be overwritten by the next build anyway.</summary>
    public void Stamp(string version, int buildNumber)
    {
        _version = version;
        _buildNumber = buildNumber;
    }
#endif

    private static BuildInfo _current;
    private static bool _loadAttempted;

    /// <summary>The loaded asset, or null if it doesn't exist yet (no build has ever run). Cached after the first lookup — a missing asset isn't retried, since nothing creates one at runtime.</summary>
    public static BuildInfo Current
    {
        get
        {
            if (_loadAttempted) return _current;

            _loadAttempted = true;
            _current = Resources.Load<BuildInfo>(ResourcePath);
            return _current;
        }
    }

    /// <summary>
    /// "v1.0.0-22" — what MenuPopup shows.
    ///
    /// In the Editor it's always "v1.0.0-dev" instead: Play Mode isn't a build, so no build
    /// number honestly applies to it. Showing whatever the asset last recorded would claim the
    /// Editor is that build, which is exactly the number someone would quote in a bug report;
    /// "dev" can't be mistaken for one. (It's also what shows before this project has ever been
    /// built — the asset doesn't exist until BuildNumberStamper creates it.)
    ///
    /// In a player, falls back to a plain "v1.0.0" (no suffix) if the stamp somehow can't be
    /// trusted to describe this binary — no asset, or a recorded Version that doesn't match
    /// Application.version. Neither should happen, since every build re-stamps both fields
    /// together right before packaging; it's a safety net against a shipped label that lies.
    /// </summary>
    public static string Display
    {
        get
        {
#if UNITY_EDITOR
            return $"v{Application.version}-dev";
#else
            var info = Current;
            bool stampMatchesThisBuild = info != null && info.BuildNumber > 0 && info.Version == Application.version;

            return stampMatchesThisBuild ? $"v{Application.version}-{info.BuildNumber}" : $"v{Application.version}";
#endif
        }
    }
}
