using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// Bumps BuildInfo's build number on every build (File > Build Settings, any platform), so
/// MenuPopup's label reads "v1.0.0-1" for the first build of a version, "-2" for the next, and
/// so on — restarting at 1 the first time a build runs after PlayerSettings' Version changes
/// (see BuildInfo's own doc comment for why the count is baked into an asset rather than read
/// from the OS at runtime).
///
/// Platform-agnostic: it runs for WebGL exactly as it does for Android/iOS, and the number
/// reaches the running app the same way on all three (a Resources asset — see BuildInfo), so
/// the WebGL build shows its number too. One shared counter across platforms: an Android build
/// and a WebGL build of the same version get consecutive numbers rather than each keeping its
/// own, so a number identifies one build of one version, period. The store-facing fields
/// (Android's bundleVersionCode, iOS' buildNumber) are only written when actually building for
/// that platform — see StampStoreBuildNumber.
///
/// The counter lives in the committed BuildInfo.asset, so it advances per *repo*, not per
/// machine — two people building the same version both move the same counter, and whoever
/// commits the asset defines what the next build continues from. Created on the first build if
/// missing.
/// </summary>
public class BuildNumberStamper : IPreprocessBuildWithReport
{
    private const string AssetDirectory = "Assets/Resources/Configs";
    private const string AssetPath = AssetDirectory + "/BuildInfo.asset";

    private const string AutoBumpMenuPath = "AGameTools/Build Number/Auto Bump";
    private const string AutoBumpPrefKey = "BuildNumberStamper.AutoBump";

    /// <summary>Per-machine (EditorPrefs, not committed) switch for the bump below. Off = builds leave BuildInfo and PlayerSettings untouched and ship whatever number is already recorded — for rebuilding an existing build number on another platform, or throwaway builds that shouldn't advance the shared counter.</summary>
    private static bool AutoBump
    {
        get => EditorPrefs.GetBool(AutoBumpPrefKey, true);
        set => EditorPrefs.SetBool(AutoBumpPrefKey, value);
    }

    public int callbackOrder => 0;

    public void OnPreprocessBuild(BuildReport report)
    {
        var info = LoadOrCreate();
        string version = PlayerSettings.bundleVersion;

        if (!AutoBump)
        {
            if (info.Version != version)
                Debug.LogWarning($"[BuildNumberStamper] Auto Bump is off but BuildInfo records v{info.Version}, not v{version} — this build's label will show a plain \"v{version}\" with no build number.");

            Debug.LogWarning($"[BuildNumberStamper] Auto Bump is off — reusing v{info.Version}-{info.BuildNumber} ({report.summary.platform}). Re-enable via {AutoBumpMenuPath}.");
            return;
        }

        // A version bump restarts the count; anything else (same version, any platform) continues it.
        int buildNumber = info.Version == version ? info.BuildNumber + 1 : 1;

        info.Stamp(version, buildNumber);
        EditorUtility.SetDirty(info);

        StampStoreBuildNumber(report.summary.platform, buildNumber);

        // Has to land on disk before the build collects Resources, or the binary ships the
        // previous build's number while the project shows the new one.
        AssetDatabase.SaveAssets();

        Debug.Log($"[BuildNumberStamper] Stamped v{version}-{buildNumber} ({report.summary.platform}).");
    }

    /// <summary>
    /// Mirrors the count into the store-facing build number of whichever platform is actually
    /// being built — and only that one. WebGL/Standalone have no such field and touch nothing,
    /// which matters because PlayerSettings writes dirty the committed ProjectSettings.asset:
    /// a WebGL build has no business leaving an Android versionCode bump in the diff (and the
    /// webgl-run skill reads a modified ProjectSettings.asset as a signal the build is stale).
    /// Skipping the other platforms costs nothing — the counter itself is what advances, so an
    /// Android build after a few WebGL ones simply lands on a higher number, still increasing,
    /// which is all the stores require.
    /// </summary>
    private static void StampStoreBuildNumber(BuildTarget platform, int buildNumber)
    {
        switch (platform)
        {
            case BuildTarget.Android:
                PlayerSettings.Android.bundleVersionCode = buildNumber;
                break;
            case BuildTarget.iOS:
                PlayerSettings.iOS.buildNumber = buildNumber.ToString();
                break;
        }
    }

    /// <summary>Loads the committed BuildInfo asset, creating an empty one (version unset, build number 0 — so the build about to run stamps it as 1) the first time a build runs in a fresh clone.</summary>
    private static BuildInfo LoadOrCreate()
    {
        var info = AssetDatabase.LoadAssetAtPath<BuildInfo>(AssetPath);
        if (info != null) return info;

        if (!Directory.Exists(AssetDirectory))
        {
            Directory.CreateDirectory(AssetDirectory);
            AssetDatabase.Refresh();
        }

        info = ScriptableObject.CreateInstance<BuildInfo>();
        AssetDatabase.CreateAsset(info, AssetPath);
        Debug.Log($"[BuildNumberStamper] Created {AssetPath} — commit it so the build count is shared, not per-machine.");

        return info;
    }

    [MenuItem(AutoBumpMenuPath)]
    private static void ToggleAutoBump()
    {
        AutoBump = !AutoBump;
        Debug.Log($"[BuildNumberStamper] Auto Bump {(AutoBump ? "on — each build advances the build number" : "off — builds reuse the current build number")}.");
    }

    [MenuItem(AutoBumpMenuPath, true)]
    private static bool ToggleAutoBumpValidate()
    {
        Menu.SetChecked(AutoBumpMenuPath, AutoBump);
        return true;
    }

    /// <summary>Restarts the count without touching PlayerSettings' Version — for when a version's builds need to start over (e.g. throwaway local builds inflated the number before the real first build of that version). The next build stamps 1.</summary>
    [MenuItem("AGameTools/Build Number/Reset To 1")]
    private static void ResetBuildNumber()
    {
        var info = LoadOrCreate();
        info.Stamp(string.Empty, 0);
        EditorUtility.SetDirty(info);
        AssetDatabase.SaveAssets();

        Debug.Log("[BuildNumberStamper] Build number reset — the next build will be 1.");
    }

    /// <summary>Selects the BuildInfo asset in the Project window (creating it if this clone has never built) so the current stamp is visible in the Inspector.</summary>
    [MenuItem("AGameTools/Build Number/Show Current")]
    private static void ShowBuildInfo()
    {
        var info = LoadOrCreate();
        Selection.activeObject = info;
        EditorGUIUtility.PingObject(info);

        Debug.Log(info.BuildNumber > 0
            ? $"[BuildNumberStamper] Last build: v{info.Version}-{info.BuildNumber}."
            : "[BuildNumberStamper] No build stamped yet — the next build will be 1.");
    }
}
