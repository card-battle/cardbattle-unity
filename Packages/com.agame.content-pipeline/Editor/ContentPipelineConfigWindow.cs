using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AGame.ContentPipeline
{
    /// <summary>
    /// One place to view and edit every content-pipeline config asset (AddressableConfig,
    /// HybridCLRConfig, FirebaseConfig, ...) instead of hunting each ScriptableObject down in the
    /// Project window. Each config type lives behind the same AGAME_* scripting define that gates
    /// its class, so a section only appears when that optional package is actually installed -
    /// "enabled" here means the define is set (see PackageDefineSync). Sections embed the asset's
    /// normal Inspector, so edits are identical to selecting the asset directly; a Create button is
    /// offered when no asset of that type exists yet.
    /// </summary>
    public class ContentPipelineConfigWindow : EditorWindow
    {
        private Vector2 _scroll;
        private int _sectionsDrawn;

        // Reddish tone that reads on both the dark and light editor skins.
        private const string RedHex = "#E5484D";

        private GUIStyle _richLabel;
        private GUIStyle RichLabel => _richLabel ??=
            new GUIStyle(EditorStyles.wordWrappedLabel) { richText = true };

        // Cached embedded inspectors, one per config asset. Reused across repaints and destroyed in
        // OnDisable so we don't leak an Editor per frame.
        private readonly Dictionary<Object, Editor> _editors = new();

        // Which asset is selected when more than one of a type exists, keyed by config type name.
        private readonly Dictionary<string, int> _selectedIndexByType = new();

        [MenuItem("AGameTools/Content Pipeline/Configs", false, 100)]
        private static void Init()
        {
            var window = GetWindow<ContentPipelineConfigWindow>("Content Pipeline Configs");
            window.minSize = new Vector2(420, 300);
            window.Show();
        }

        private void OnDisable()
        {
            foreach (var editor in _editors.Values)
                if (editor != null)
                    DestroyImmediate(editor);
            _editors.Clear();
        }

        private void OnGUI()
        {
            GUILayout.Label("Content pipeline configs", EditorStyles.boldLabel);
            GUILayout.Space(5);

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            _sectionsDrawn = 0;

            // Always available - not gated by an optional-package define like the others below.
            DrawConfigSection<ServerConfig>("Server");

#if AGAME_ADDRESSABLES
            DrawConfigSection<AddressableConfig>("Addressables");
#endif
#if AGAME_FIREBASE
            DrawConfigSection<FirebaseConfig>("Firebase");
#endif
#if AGAME_HYBRIDCLR
            DrawConfigSection<HybridCLRConfig>("HybridCLR");
#endif

            if (_sectionsDrawn == 0)
                EditorGUILayout.HelpBox(
                    "No optional packages are installed, so there are no configs to edit. Install a " +
                    "package via AGameTools > Content Pipeline > Package Importer.", MessageType.Info);
            else
                EditorGUILayout.HelpBox(
                    "Only configs for installed packages are shown. Manage packages via " +
                    "AGameTools > Content Pipeline > Package Importer.", MessageType.None);

            EditorGUILayout.EndScrollView();
        }

        private void DrawConfigSection<T>(string label) where T : ScriptableObject
        {
            _sectionsDrawn++;

            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField($"{label}  ({typeof(T).Name})", EditorStyles.boldLabel);

            var guids = AssetDatabase.FindAssets($"t:{typeof(T).Name}");
            if (guids.Length == 0)
            {
                EditorGUILayout.LabelField(
                    $"<color={RedHex}>No {typeof(T).Name} asset in the project yet.</color>", RichLabel);
                if (GUILayout.Button($"Create {typeof(T).Name}"))
                    CreateConfigAsset<T>();
                EditorGUILayout.EndVertical();
                GUILayout.Space(6);
                return;
            }

            var paths = guids.Select(AssetDatabase.GUIDToAssetPath).ToArray();
            var index = 0;
            if (paths.Length > 1)
            {
                _selectedIndexByType.TryGetValue(typeof(T).Name, out index);
                index = Mathf.Clamp(index, 0, paths.Length - 1);
                // Popup labels escape '/' as a submenu separator; slashes in asset paths would nest
                // them, so show plain filenames and rely on Ping/Select to disambiguate.
                var options = paths.Select(System.IO.Path.GetFileNameWithoutExtension).ToArray();
                index = EditorGUILayout.Popup("Asset", index, options);
                _selectedIndexByType[typeof(T).Name] = index;
            }
            else
            {
                EditorGUILayout.LabelField("Asset", paths[0]);
            }

            var asset = AssetDatabase.LoadAssetAtPath<T>(paths[index]);
            if (asset != null)
            {
                GUILayout.Space(4);
                GetEditor(asset).OnInspectorGUI();
                GUILayout.Space(4);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Ping", GUILayout.Width(60))) EditorGUIUtility.PingObject(asset);
                if (GUILayout.Button("Select", GUILayout.Width(60))) Selection.activeObject = asset;
                GUILayout.EndHorizontal();
            }

            EditorGUILayout.EndVertical();
            GUILayout.Space(6);
        }

        private Editor GetEditor(Object target)
        {
            if (!_editors.TryGetValue(target, out var editor) || editor == null)
            {
                editor = Editor.CreateEditor(target);
                _editors[target] = editor;
            }
            return editor;
        }

        private const string DefaultConfigFolder = "Assets/Configs";

        private void CreateConfigAsset<T>() where T : ScriptableObject
        {
            // Default the save dialog to Assets/Configs, creating it first so the panel can actually
            // navigate there (SaveFilePanelInProject falls back to the Assets root otherwise).
            if (!AssetDatabase.IsValidFolder(DefaultConfigFolder))
                AssetDatabase.CreateFolder("Assets", "Configs");

            var path = EditorUtility.SaveFilePanelInProject(
                $"Create {typeof(T).Name}", typeof(T).Name, "asset",
                "Choose where to save the config asset.", DefaultConfigFolder);
            if (string.IsNullOrEmpty(path)) return;

            var asset = CreateInstance<T>();
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssets();
            EditorGUIUtility.PingObject(asset);
            Selection.activeObject = asset;
        }
    }
}
