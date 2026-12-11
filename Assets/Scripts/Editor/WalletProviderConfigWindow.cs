using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Dedicated window for viewing/editing the WalletProviderConfig asset (single source of
/// truth for HeliusService + SolanaNft, see WalletProviderConfig.cs) instead of hunting it
/// down in the Project window. Embeds the asset's normal Inspector, so edits are identical to
/// selecting it directly; offers a Create button when none exists yet. Mirrors AGame's
/// ContentPipelineConfigWindow pattern (com.agame.content-pipeline/Editor).
/// </summary>
public class WalletProviderConfigWindow : EditorWindow
{
    private const string DefaultConfigFolder = "Assets/Configs";

    private Vector2 _scroll;
    private Editor _editor;
    private int _selectedIndex;

    [MenuItem("AGameTools/WalletProviderConfig")]
    private static void Init()
    {
        var window = GetWindow<WalletProviderConfigWindow>("Wallet Provider Config");
        window.minSize = new Vector2(420, 320);
        window.Show();
    }

    private void OnDisable()
    {
        if (_editor != null) DestroyImmediate(_editor);
    }

    private void OnGUI()
    {
        GUILayout.Label("Wallet Provider Config", EditorStyles.boldLabel);
        GUILayout.Space(5);

        var guids = AssetDatabase.FindAssets($"t:{nameof(WalletProviderConfig)}");
        if (guids.Length == 0)
        {
            EditorGUILayout.HelpBox("No WalletProviderConfig asset in the project yet.", MessageType.Info);
            if (GUILayout.Button("Create WalletProviderConfig")) CreateConfigAsset();
            return;
        }

        var paths = guids.Select(AssetDatabase.GUIDToAssetPath).ToArray();
        var index = 0;
        if (paths.Length > 1)
        {
            index = Mathf.Clamp(_selectedIndex, 0, paths.Length - 1);
            // Popup labels escape '/' as a submenu separator; slashes in asset paths would nest
            // them, so show plain filenames and rely on Ping/Select to disambiguate.
            var options = paths.Select(Path.GetFileNameWithoutExtension).ToArray();
            index = EditorGUILayout.Popup("Asset", index, options);
            _selectedIndex = index;
        }
        else
        {
            EditorGUILayout.LabelField("Asset", paths[0]);
        }

        var asset = AssetDatabase.LoadAssetAtPath<WalletProviderConfig>(paths[index]);
        if (asset == null) return;

        GUILayout.Space(4);
        _scroll = EditorGUILayout.BeginScrollView(_scroll);
        GetEditor(asset).OnInspectorGUI();
        EditorGUILayout.EndScrollView();

        GUILayout.Space(4);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Ping", GUILayout.Width(60))) EditorGUIUtility.PingObject(asset);
        if (GUILayout.Button("Select", GUILayout.Width(60))) Selection.activeObject = asset;
        GUILayout.EndHorizontal();
    }

    // Cached embedded inspector, rebuilt only when the selected asset changes — reused across
    // repaints and destroyed in OnDisable so we don't leak an Editor per frame.
    private Editor GetEditor(Object target)
    {
        if (_editor == null || _editor.target != target)
        {
            if (_editor != null) DestroyImmediate(_editor);
            _editor = Editor.CreateEditor(target);
        }
        return _editor;
    }

    private void CreateConfigAsset()
    {
        // Default the save dialog to Assets/Configs (where WalletProviderConfig.asset already
        // lives), creating it first so the panel can actually navigate there
        // (SaveFilePanelInProject falls back to the Assets root otherwise).
        if (!AssetDatabase.IsValidFolder(DefaultConfigFolder))
            AssetDatabase.CreateFolder("Assets", "Configs");

        var path = EditorUtility.SaveFilePanelInProject(
            "Create WalletProviderConfig", "WalletProviderConfig", "asset",
            "Choose where to save the config asset.", DefaultConfigFolder);
        if (string.IsNullOrEmpty(path)) return;

        var asset = CreateInstance<WalletProviderConfig>();
        AssetDatabase.CreateAsset(asset, path);
        AssetDatabase.SaveAssets();
        EditorGUIUtility.PingObject(asset);
        Selection.activeObject = asset;
    }
}
