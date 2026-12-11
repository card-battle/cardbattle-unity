using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace AGame.ContentPipeline
{
    /// <summary>
    /// Toggles the ENABLE_LOGGING scripting define symbol (see GameLog.IsEnabled) for the
    /// currently selected build target, so GameLog can be forced verbose in a non-Editor
    /// build without hand-editing Player Settings > Other Settings > Scripting Define Symbols.
    /// </summary>
    public class LoggingSettingsWindow : EditorWindow
    {
        private const string EnableLoggingDefine = "ENABLE_LOGGING";

        private string _statusMessage = "";
        private MessageType _statusType = MessageType.None;

        [MenuItem("AGameTools/Content Pipeline/Logging Settings", false, 101)]
        private static void Init()
        {
            var window = GetWindow<LoggingSettingsWindow>("Logging Settings");
            window.minSize = new Vector2(420, 160);
            window.Show();
        }

        private void OnGUI()
        {
            GUILayout.Label("GameLog verbosity", EditorStyles.boldLabel);
            GUILayout.Space(5);

            var target = NamedBuildTarget.FromBuildTargetGroup(EditorUserBuildSettings.selectedBuildTargetGroup);
            var enabled = IsDefined(target, EnableLoggingDefine);

            EditorGUILayout.HelpBox(
                $"ENABLE_LOGGING forces GameLog.Log/LogWarning/LogError on in non-Editor builds " +
                $"for the active build target group ({EditorUserBuildSettings.selectedBuildTargetGroup}). " +
                "Currently: " + (enabled ? "ON" : "off"), MessageType.None);

            GUILayout.Space(10);

            if (GUILayout.Button(enabled ? "Disable ENABLE_LOGGING" : "Enable ENABLE_LOGGING"))
            {
                SetDefined(target, EnableLoggingDefine, !enabled);
                _statusMessage = !enabled
                    ? "ENABLE_LOGGING added for " + target.TargetName
                    : "ENABLE_LOGGING removed for " + target.TargetName;
                _statusType = MessageType.Info;
            }

            if (!string.IsNullOrEmpty(_statusMessage))
            {
                GUILayout.Space(10);
                EditorGUILayout.HelpBox(_statusMessage, _statusType);
            }
        }

        private static bool IsDefined(NamedBuildTarget target, string define)
        {
            return PlayerSettings.GetScriptingDefineSymbols(target)
                .Split(';')
                .Contains(define);
        }

        private static void SetDefined(NamedBuildTarget target, string define, bool defined)
        {
            var defines = PlayerSettings.GetScriptingDefineSymbols(target)
                .Split(';')
                .Where(d => !string.IsNullOrEmpty(d))
                .ToList();

            if (defined && !defines.Contains(define))
                defines.Add(define);
            else if (!defined)
                defines.Remove(define);

            PlayerSettings.SetScriptingDefineSymbols(target, string.Join(";", defines));
        }
    }
}
