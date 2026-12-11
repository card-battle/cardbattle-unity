using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace AGame.ContentPipeline
{
    /// <summary>
    /// Manual view/trigger for PackageDefineSync. The sync itself already runs automatically on
    /// every domain reload, but that's invisible - this window lets you see what it currently
    /// detects and force a re-check on demand, which matters because Unity's asset database can
    /// lag behind the real filesystem (e.g. package files added/removed outside Unity, such as
    /// by git) until a full reimport happens.
    /// </summary>
    public class PackageDefineSyncWindow : EditorWindow
    {
        private string _statusMessage = "";
        private MessageType _statusType = MessageType.None;

        [MenuItem("AGameTools/Content Pipeline/Package Define Sync", false, 103)]
        private static void Init()
        {
            var window = GetWindow<PackageDefineSyncWindow>("Package Define Sync");
            window.minSize = new Vector2(420, 220);
            window.Show();
        }

        private void OnGUI()
        {
            GUILayout.Label("Optional-package define symbols", EditorStyles.boldLabel);
            GUILayout.Space(5);

            var target = NamedBuildTarget.FromBuildTargetGroup(EditorUserBuildSettings.selectedBuildTargetGroup);
            var activeDefines = new System.Collections.Generic.HashSet<string>(
                PlayerSettings.GetScriptingDefineSymbols(target).Split(';'));
            var presentAssemblies = PackageDefineSync.GetPresentAssemblyNames();

            foreach (var (assembly, define) in PackageDefineSync.Rules)
            {
                var detected = presentAssemblies.Contains(assembly);
                var active = activeDefines.Contains(define);

                GUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(assembly, detected ? "detected" : "not detected", GUILayout.Width(260));
                EditorGUILayout.LabelField(define, active ? "ON" : "off");
                GUILayout.EndHorizontal();
            }

            GUILayout.Space(15);

            if (GUILayout.Button("Sync Now"))
            {
                var changed = PackageDefineSync.Sync();
                _statusMessage = changed ? "Defines updated to match detected assemblies." : "Already in sync - no change.";
                _statusType = MessageType.Info;
            }

            GUILayout.Space(5);

            if (GUILayout.Button("Force Reimport All (fixes a stale/lagging asset database)"))
            {
                EditorApplication.ExecuteMenuItem("Assets/Reimport All");
                _statusMessage = "Reimport requested - re-open this window (or click Sync Now) once it finishes.";
                _statusType = MessageType.Info;
            }

            if (!string.IsNullOrEmpty(_statusMessage))
            {
                GUILayout.Space(10);
                EditorGUILayout.HelpBox(_statusMessage, _statusType);
            }
        }
    }
}
