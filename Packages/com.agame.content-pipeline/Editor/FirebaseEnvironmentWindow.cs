using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AGame.ContentPipeline
{
    /// <summary>
    /// Switches which Firebase project a build talks to by copying the matching environment's
    /// google-services.json / GoogleService-Info.plist into Assets/, where the Firebase editor
    /// tooling picks them up (Android resource generation + iOS plist copy) at build time. This is
    /// the mobile-correct way to run dev/prod against different Firebase projects: it covers every
    /// service (including Analytics/Crashlytics, which only ever use the default app), and needs no
    /// runtime code - FirebaseManager keeps using FirebaseApp.DefaultInstance.
    ///
    /// Each subfolder of &lt;project&gt;/FirebaseEnvironments is one environment (e.g. Local,
    /// Development, Production), holding that project's google-services.json and, for iOS,
    /// GoogleService-Info.plist.
    /// Sources live OUTSIDE Assets on purpose: the Firebase tooling scans all of Assets for a file
    /// named exactly "google-services.json" and picks unpredictably if it finds more than one, so
    /// only the active environment's copy is ever placed under Assets.
    /// </summary>
    public class FirebaseEnvironmentWindow : EditorWindow
    {
        private const string SourcesFolderName = "FirebaseEnvironments";
        private const string GoogleServicesJson = "google-services.json";
        private const string GoogleServicePlist = "GoogleService-Info.plist";
        private const string ActiveMarkerPath = "ProjectSettings/FirebaseActiveEnvironment.txt";

        private string _statusMessage = "";
        private MessageType _statusType = MessageType.None;

        [MenuItem("AGameTools/Content Pipeline/Firebase Environment", false, 105)]
        private static void Init()
        {
            var window = GetWindow<FirebaseEnvironmentWindow>("Firebase Environment");
            window.minSize = new Vector2(460, 320);
            window.Show();
        }

        private static string ProjectRoot => Path.GetDirectoryName(Application.dataPath);
        private static string SourcesRoot => Path.Combine(ProjectRoot, SourcesFolderName);

        private void OnGUI()
        {
            GUILayout.Label("Firebase project per environment", EditorStyles.boldLabel);
            GUILayout.Space(5);

            EditorGUILayout.HelpBox(
                $"Each subfolder of {SourcesFolderName}/ (next to Assets/) is one environment and holds " +
                $"that Firebase project's {GoogleServicesJson} (+ {GoogleServicePlist} for iOS). " +
                "Setting one active copies its files into Assets/ so the build talks to that project.",
                MessageType.None);

            GUILayout.Space(6);

            if (!Directory.Exists(SourcesRoot))
            {
                EditorGUILayout.HelpBox(
                    $"No {SourcesFolderName}/ folder yet. Create it, then add one subfolder per " +
                    $"environment (e.g. Local, Development, Production) containing each project's " +
                    $"{GoogleServicesJson} downloaded from the Firebase console.", MessageType.Info);
                if (GUILayout.Button($"Create {SourcesFolderName}/ (with Local, Development & Production)"))
                    CreateFolderScaffold();
                DrawStatus();
                return;
            }

            WarnOnStrayAssetsConfigs();

            var active = File.Exists(ActiveMarkerPath) ? File.ReadAllText(ActiveMarkerPath).Trim() : null;
            var envDirs = Directory.GetDirectories(SourcesRoot)
                .OrderBy(EnvOrder)
                .ThenBy(Path.GetFileName)
                .ToArray();

            if (envDirs.Length == 0)
                EditorGUILayout.HelpBox(
                    $"{SourcesFolderName}/ has no environment subfolders yet. Add one per environment.",
                    MessageType.Info);

            foreach (var envDir in envDirs)
            {
                var envName = Path.GetFileName(envDir);
                var hasJson = File.Exists(Path.Combine(envDir, GoogleServicesJson));
                var hasPlist = File.Exists(Path.Combine(envDir, GoogleServicePlist));
                var isActive = envName == active;

                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField($"{(isActive ? "● " : "")}{envName}", EditorStyles.boldLabel);
                EditorGUI.BeginDisabledGroup(!hasJson || isActive);
                if (GUILayout.Button(isActive ? "Active" : "Set Active", GUILayout.Width(90)))
                    Activate(envDir);
                EditorGUI.EndDisabledGroup();
                EditorGUILayout.EndHorizontal();

                EditorGUILayout.LabelField(
                    $"{GoogleServicesJson}: {Yn(hasJson)}   " +
                    $"{GoogleServicePlist}: {Yn(hasPlist)}",
                    RichMini);
                if (hasJson)
                {
                    var jsonPath = Path.Combine(envDir, GoogleServicesJson);
                    var projectId = ReadProjectId(jsonPath);
                    var unreadable = projectId.StartsWith("(");
                    EditorGUILayout.LabelField(
                        $"Firebase project: {Colored(projectId, unreadable ? RedHex : GreenHex)}",
                        RichMini);

                    var pkg = ReadAndroidPackageName(jsonPath);
                    if (!string.IsNullOrEmpty(pkg))
                    {
                        var matches = pkg == PlayerSettings.applicationIdentifier;
                        EditorGUILayout.LabelField(
                            $"Bundle id: {Colored(pkg, matches ? GreenHex : RedHex)}" +
                            (matches ? "" : "  (Set Active will apply it)"),
                            RichMini);
                    }
                }
                EditorGUILayout.LabelField(
                    $"Drag {GoogleServicesJson} / {GoogleServicePlist} (or a folder) here to add them.",
                    EditorStyles.miniLabel);
                EditorGUILayout.EndVertical();
                HandleDragAndDrop(GUILayoutUtility.GetLastRect(), envDir);
                GUILayout.Space(4);
            }

            GUILayout.Space(6);
            if (GUILayout.Button($"Reveal {SourcesFolderName}/ in Finder"))
                EditorUtility.RevealInFinder(SourcesRoot);

            DrawStatus();
        }

        private void DrawStatus()
        {
            if (string.IsNullOrEmpty(_statusMessage)) return;
            GUILayout.Space(8);
            EditorGUILayout.HelpBox(_statusMessage, _statusType);
        }

        private void CreateFolderScaffold()
        {
            Directory.CreateDirectory(Path.Combine(SourcesRoot, "Local"));
            Directory.CreateDirectory(Path.Combine(SourcesRoot, "Development"));
            Directory.CreateDirectory(Path.Combine(SourcesRoot, "Production"));
            EditorUtility.RevealInFinder(SourcesRoot);
            _statusMessage = $"Created {SourcesFolderName}/Local, {SourcesFolderName}/Development and {SourcesFolderName}/Production. " +
                             $"Drop each project's {GoogleServicesJson} (and {GoogleServicePlist} for iOS) inside.";
            _statusType = MessageType.Info;
        }

        private void Activate(string envDir)
        {
            var envName = Path.GetFileName(envDir);
            var srcJson = Path.Combine(envDir, GoogleServicesJson);
            if (!File.Exists(srcJson))
            {
                _statusMessage = $"{envName} has no {GoogleServicesJson}.";
                _statusType = MessageType.Error;
                return;
            }

            File.Copy(srcJson, Path.Combine(Application.dataPath, GoogleServicesJson), true);

            // iOS plist is optional; if this environment doesn't provide one, leave any existing
            // Assets copy as-is rather than guessing, and flag it so the user notices the mismatch.
            var srcPlist = Path.Combine(envDir, GoogleServicePlist);
            var plistNote = "";
            if (File.Exists(srcPlist))
                File.Copy(srcPlist, Path.Combine(Application.dataPath, GoogleServicePlist), true);
            else if (File.Exists(Path.Combine(Application.dataPath, GoogleServicePlist)))
                plistNote = $" (kept existing Assets/{GoogleServicePlist} - {envName} has none)";

            // Each Firebase project registers its own package name; if PlayerSettings doesn't match,
            // Firebase pops "please fix your bundle id" on Play. Align it now so Play just works.
            var pkg = ReadAndroidPackageName(srcJson);
            var idNote = "";
            if (!string.IsNullOrEmpty(pkg) && pkg != PlayerSettings.applicationIdentifier)
            {
                PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.Android, pkg);
                PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.iOS, pkg);
                idNote = $" Set bundle id to {pkg}.";
            }

            File.WriteAllText(ActiveMarkerPath, envName);
            AssetDatabase.Refresh();

            _statusMessage = $"Active environment: {envName}. Copied {GoogleServicesJson} into Assets/{plistNote}.{idNote} " +
                             "Firebase regenerates Android resources on the next build/refresh.";
            _statusType = MessageType.Info;
        }

        // Green/red read well on both the dark and light editor skins.
        private const string GreenHex = "#4CAF50";
        private const string RedHex = "#E5484D";

        private GUIStyle _richMini;
        private GUIStyle RichMini => _richMini ??= new GUIStyle(EditorStyles.miniLabel) { richText = true };

        private static string Colored(string text, string hex) => $"<color={hex}>{text}</color>";
        private static string Yn(bool present) =>
            present ? Colored("yes", GreenHex) : Colored("MISSING", RedHex);

        // Preferred display order; anything else falls after these (then sorted by name).
        private static readonly string[] EnvOrderPreference = { "Local", "Development", "Production" };

        private static int EnvOrder(string envDir)
        {
            var idx = System.Array.IndexOf(EnvOrderPreference, Path.GetFileName(envDir));
            return idx < 0 ? int.MaxValue : idx;
        }

        // Pull project_id out of a google-services.json so the user can confirm which Firebase project
        // an environment actually points at (a correctly-named file can still be the wrong project).
        private static string ReadProjectId(string jsonPath)
        {
            try
            {
                var parsed = JsonUtility.FromJson<GoogleServicesFile>(File.ReadAllText(jsonPath));
                var id = parsed?.project_info?.project_id;
                return string.IsNullOrEmpty(id) ? "(unreadable - not a valid google-services.json?)" : id;
            }
            catch
            {
                return "(unreadable - not a valid google-services.json?)";
            }
        }

        // First Android package_name registered in a google-services.json, or null. Used to keep the
        // Player bundle id in sync with the active Firebase project.
        private static string ReadAndroidPackageName(string jsonPath)
        {
            try
            {
                var parsed = JsonUtility.FromJson<GoogleServicesFile>(File.ReadAllText(jsonPath));
                return parsed?.client?
                    .Select(c => c?.client_info?.android_client_info?.package_name)
                    .FirstOrDefault(p => !string.IsNullOrEmpty(p));
            }
            catch
            {
                return null;
            }
        }

        [System.Serializable]
        private class GoogleServicesFile { public ProjectInfo project_info; public Client[] client; }

        [System.Serializable]
        private class ProjectInfo { public string project_id; public string project_number; }

        [System.Serializable]
        private class Client { public ClientInfo client_info; }

        [System.Serializable]
        private class ClientInfo { public AndroidClientInfo android_client_info; }

        [System.Serializable]
        private class AndroidClientInfo { public string package_name; }

        // Accept config files (or a folder containing them) dropped onto an environment's box and
        // copy them into that environment's source folder under FirebaseEnvironments/.
        private void HandleDragAndDrop(Rect dropArea, string envDir)
        {
            var evt = Event.current;
            if (evt.type != EventType.DragUpdated && evt.type != EventType.DragPerform) return;
            if (!dropArea.Contains(evt.mousePosition)) return;

            var dropped = CollectDroppedConfigs(DragAndDrop.paths);
            DragAndDrop.visualMode = dropped.Count > 0
                ? DragAndDropVisualMode.Copy
                : DragAndDropVisualMode.Rejected;

            if (evt.type != EventType.DragPerform) return;
            DragAndDrop.AcceptDrag();
            evt.Use();

            if (dropped.Count == 0)
            {
                _statusMessage = $"Nothing copied: drop a {GoogleServicesJson}, {GoogleServicePlist}, " +
                                 "or a folder containing them.";
                _statusType = MessageType.Warning;
                return;
            }

            var envName = Path.GetFileName(envDir);
            var copied = 0;
            foreach (var src in dropped)
            {
                File.Copy(src, Path.Combine(envDir, Path.GetFileName(src)), true);
                copied++;
            }

            _statusMessage = $"Copied {copied} file(s) into {SourcesFolderName}/{envName}. " +
                             $"Use \"Set Active\" to apply {envName} to the build.";
            _statusType = MessageType.Info;
        }

        // From a set of dragged paths, resolve the actual google-services.json / GoogleService-Info.plist
        // files, looking inside any dragged folders too.
        private static System.Collections.Generic.List<string> CollectDroppedConfigs(string[] paths)
        {
            var result = new System.Collections.Generic.List<string>();
            if (paths == null) return result;

            void Consider(string path)
            {
                var name = Path.GetFileName(path);
                if ((name == GoogleServicesJson || name == GoogleServicePlist) && !result.Contains(path))
                    result.Add(path);
            }

            foreach (var path in paths)
            {
                if (string.IsNullOrEmpty(path)) continue;
                if (Directory.Exists(path))
                {
                    foreach (var file in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
                        Consider(file);
                }
                else if (File.Exists(path))
                {
                    Consider(path);
                }
            }
            return result;
        }

        // The Firebase tooling breaks if more than one google-services.json sits under Assets, so
        // surface any strays (e.g. env sources accidentally placed inside Assets).
        private void WarnOnStrayAssetsConfigs()
        {
            var underAssets = Directory.GetFiles(Application.dataPath, GoogleServicesJson, SearchOption.AllDirectories);
            if (underAssets.Length > 1)
                EditorGUILayout.HelpBox(
                    $"{underAssets.Length} {GoogleServicesJson} files exist under Assets/. Firebase may use the " +
                    $"wrong one - keep per-environment copies in {SourcesFolderName}/ (outside Assets), leaving " +
                    "only the active copy under Assets.", MessageType.Warning);
        }
    }
}
