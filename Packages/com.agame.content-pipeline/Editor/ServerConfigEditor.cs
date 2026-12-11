using UnityEditor;
using UnityEngine;

namespace AGame.ContentPipeline
{
    /// <summary>
    /// Renders ServerConfig.Entries as a compact one-row-per-entry table (Key | Local | Development
    /// | Production) instead of Unity's default stacked-fields list, so many named per-environment
    /// values stay readable. Used both in the standalone Inspector and embedded in
    /// ContentPipelineConfigWindow.
    /// </summary>
    [CustomEditor(typeof(ServerConfig))]
    public class ServerConfigEditor : Editor
    {
        private const float KeyColumnWidth = 120f;
        private const float RemoveButtonWidth = 22f;

        private SerializedProperty _environment;
        private SerializedProperty _entries;

        private void OnEnable()
        {
            _environment = serializedObject.FindProperty("_environment");
            _entries = serializedObject.FindProperty("_entries");
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            EditorGUILayout.PropertyField(_environment);
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Entries", EditorStyles.boldLabel);

            DrawHeaderRow();

            var removeIndex = -1;
            for (var i = 0; i < _entries.arraySize; i++)
            {
                var entry = _entries.GetArrayElementAtIndex(i);
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.PropertyField(entry.FindPropertyRelative("Key"), GUIContent.none, GUILayout.Width(KeyColumnWidth));
                EditorGUILayout.PropertyField(entry.FindPropertyRelative("Local"), GUIContent.none);
                EditorGUILayout.PropertyField(entry.FindPropertyRelative("Development"), GUIContent.none);
                EditorGUILayout.PropertyField(entry.FindPropertyRelative("Production"), GUIContent.none);
                if (GUILayout.Button("✕", GUILayout.Width(RemoveButtonWidth)))
                    removeIndex = i;
                EditorGUILayout.EndHorizontal();
            }

            if (removeIndex >= 0)
                _entries.DeleteArrayElementAtIndex(removeIndex);

            EditorGUILayout.Space();
            if (GUILayout.Button("Add Entry"))
                AddBlankEntry();

            serializedObject.ApplyModifiedProperties();
        }

        private static void DrawHeaderRow()
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("Key", EditorStyles.miniBoldLabel, GUILayout.Width(KeyColumnWidth));
            EditorGUILayout.LabelField("Local", EditorStyles.miniBoldLabel);
            EditorGUILayout.LabelField("Development", EditorStyles.miniBoldLabel);
            EditorGUILayout.LabelField("Production", EditorStyles.miniBoldLabel);
            GUILayout.Space(RemoveButtonWidth + 4f); // keep header aligned with the remove-button column
            EditorGUILayout.EndHorizontal();
        }

        // arraySize++ duplicates the previous element's values in Unity, so blank the new row out.
        private void AddBlankEntry()
        {
            _entries.arraySize++;
            var entry = _entries.GetArrayElementAtIndex(_entries.arraySize - 1);
            entry.FindPropertyRelative("Key").stringValue = "";
            entry.FindPropertyRelative("Local").stringValue = "";
            entry.FindPropertyRelative("Development").stringValue = "";
            entry.FindPropertyRelative("Production").stringValue = "";
        }
    }
}
