#if AGAME_HYBRIDCLR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AGame.Core;
using HybridCLR.Editor;
using HybridCLR.Editor.Commands;
using HybridCLR.Editor.Settings;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
#if AGAME_ADDRESSABLES
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
#endif

namespace AGame.ContentPipeline
{
    /// <summary>
    /// Runs HybridCLR/Generate/All and copies the resulting hot-update/AOT dlls into
    /// .bytes assets at a target folder - the "regenerate, then copy the fresh dlls"
    /// part of the hot-update iteration loop (see HybridCLRLoader/HybridCLRConfig).
    /// If Addressables is installed, also offers a full Addressables content build.
    ///
    /// Deliberately a full build, not a scoped Content Update Build: the latter requires
    /// the target group to be marked "Prevent Updates" (ContentUpdateGroupSchema.StaticContent),
    /// which assumes content that's normally stable and only rarely patched. The hot-update
    /// group is the opposite by design - it changes every iteration - so "Prevent Updates"
    /// semantics actively conflict with it (confirmed: it silently produced a stale/missing
    /// bundle while still reporting success). A full build has no such requirement.
    /// </summary>
    public class HybridCLRDeployWindow : EditorWindow
    {
        // EditorPrefs are shared across every Unity project on this machine, so keys are
        // namespaced by Application.dataPath to avoid one project's saved config/folder
        // leaking into another project that also has this window.
        private static readonly string ConfigGuidPrefKey = $"{Application.dataPath}.AGame.HybridCLRDeployWindow.ConfigGuid";
        private static readonly string OutputFolderPrefKey = $"{Application.dataPath}.AGame.HybridCLRDeployWindow.OutputFolder";

        // Creating an asmdef recompiles and triggers a domain reload, which resets window fields
        // (including the status). Stash the post-create message here so OnEnable can restore it.
        private static readonly string PendingStatusKey = $"{Application.dataPath}.AGame.HybridCLRDeployWindow.PendingStatus";

        private HybridCLRConfig _config;
        private string _outputFolder = "Assets/HybridCLRContent";
        private string _newAssemblyName = "HotUpdate";
        private string _newAssemblyFolder = "Assets/HotUpdate";
        private string _statusMessage = "";
        private MessageType _statusType = MessageType.None;

        [MenuItem("AGameTools/Content Pipeline/HybridCLR Deploy", false, 104)]
        private static void Init()
        {
            var window = GetWindow<HybridCLRDeployWindow>("HybridCLR Deploy");
            window.minSize = new Vector2(420, 180);
            window.Show();
        }

        private void OnEnable()
        {
            var configGuid = EditorPrefs.GetString(ConfigGuidPrefKey, "");
            if (!string.IsNullOrEmpty(configGuid))
            {
                var path = AssetDatabase.GUIDToAssetPath(configGuid);
                if (!string.IsNullOrEmpty(path))
                    _config = AssetDatabase.LoadAssetAtPath<HybridCLRConfig>(path);
            }

            _outputFolder = EditorPrefs.GetString(OutputFolderPrefKey, _outputFolder);

            var pending = SessionState.GetString(PendingStatusKey, "");
            if (!string.IsNullOrEmpty(pending))
            {
                _statusMessage = pending;
                _statusType = MessageType.Info;
                SessionState.EraseString(PendingStatusKey);
            }
        }

        private void OnGUI()
        {
            GUILayout.Label("Create hot-update assembly", EditorStyles.boldLabel);
            GUILayout.Space(5);

            _newAssemblyName = EditorGUILayout.TextField("Assembly Name", _newAssemblyName);
            _newAssemblyFolder = EditorGUILayout.TextField("Folder", _newAssemblyFolder);

            EditorGUILayout.HelpBox(
                "Creates <Folder>/<Name>.asmdef (plus a placeholder script so it compiles to a dll) and " +
                "registers it in HybridCLR's Hot Update Assembly Definitions. It's then auto-picked up by " +
                "Generate && Copy below. Nothing marks an assembly hot-update except this registration.",
                MessageType.None);

            EditorGUI.BeginDisabledGroup(string.IsNullOrWhiteSpace(_newAssemblyName));
            if (GUILayout.Button("Create && Register Hot-Update Assembly"))
                CreateAndRegisterHotUpdateAssembly();
            EditorGUI.EndDisabledGroup();

            DrawRegisteredHotUpdateAssemblies();

            GUILayout.Space(15);
            GUILayout.Label("Generate hot-update dlls and copy them to .bytes assets", EditorStyles.boldLabel);
            GUILayout.Space(5);

            EditorGUI.BeginChangeCheck();
            var config = (HybridCLRConfig)EditorGUILayout.ObjectField(
                "HybridCLR Config", _config, typeof(HybridCLRConfig), false);
            if (EditorGUI.EndChangeCheck())
            {
                _config = config;
                var path = _config != null ? AssetDatabase.GetAssetPath(_config) : "";
                EditorPrefs.SetString(ConfigGuidPrefKey, string.IsNullOrEmpty(path) ? "" : AssetDatabase.AssetPathToGUID(path));
            }

            EditorGUI.BeginChangeCheck();
            var outputFolder = EditorGUILayout.TextField("Output Folder", _outputFolder);
            if (EditorGUI.EndChangeCheck())
            {
                _outputFolder = outputFolder;
                EditorPrefs.SetString(OutputFolderPrefKey, _outputFolder);
            }

            EditorGUILayout.HelpBox(
                $"Runs Generate/All for the active build target ({EditorUserBuildSettings.activeBuildTarget}), " +
                "auto-adds any missing hot-update assemblies (from HybridCLR's settings) and AOT assemblies " +
                "(from the freshly-detected AOT generic references) to the config, then copies every dll in " +
                "HotUpdateAssemblyNames/AotAssemblyNames into <Output Folder>/<name>.bytes, overwriting what's there.",
                MessageType.None);

            GUILayout.Space(10);

            EditorGUI.BeginDisabledGroup(_config == null);
            if (GUILayout.Button("Generate && Copy Dlls"))
                GenerateAndCopy();
            EditorGUI.EndDisabledGroup();

#if AGAME_ADDRESSABLES
            GUILayout.Space(15);
            GUILayout.Label("Publish Addressables content", EditorStyles.boldLabel);
            GUILayout.Space(5);

            EditorGUILayout.HelpBox(
                $"Ensures a remote '{HybridCLRGroupName}' Addressables group exists, registers every " +
                $".bytes in '{_outputFolder}' into it (address = file name, matching the key the loader " +
                "requests), then runs a full Addressables content build (all groups). The hot-update " +
                "group changes every iteration by design, so it's not marked \"Prevent Updates\" - a " +
                "scoped Content Update Build requires that flag and assumes stable content, which " +
                "doesn't fit here.", MessageType.None);

            GUILayout.Space(5);
            if (GUILayout.Button("Build Addressables Content"))
                BuildAddressablesContent();
#endif

            if (!string.IsNullOrEmpty(_statusMessage))
            {
                GUILayout.Space(10);
                EditorGUILayout.HelpBox(_statusMessage, _statusType);
            }
        }

        private void GenerateAndCopy()
        {
            try
            {
                // Clean out any missing/deleted asmdef references first: HybridCLR's own Generate
                // (and SettingsUtil) call .text on every hot-update entry with no null guard, so a
                // stale reference throws MissingReferenceException before we get anywhere.
                SanitizeHotUpdateDefinitions();

                PrebuildCommand.GenerateAll();

                // Auto-populate the config from what HybridCLR knows, so the two name lists don't
                // have to be kept in sync by hand:
                //  - hot-update assemblies come straight from HybridCLR's own settings, and
                //  - AOT assemblies come from the AOT-generic requirements Generate/All just detected
                //    (e.g. mscorlib, UnityEngine.CoreModule).
                // Missing entries are appended to the config instead of requiring an Inspector edit.
                var detectedHotUpdateNames = GetHotUpdateAssemblyNamesSafe();
                var newlyAddedHotUpdateNames = SyncMissingNames("_hotUpdateAssemblyNames", _config.HotUpdateAssemblyNames, detectedHotUpdateNames);

                var aotGenericReferencesPath = Path.Combine(Application.dataPath, HybridCLRSettings.Instance.outputAOTGenericReferenceFile);
                var detectedAotNames = ParsePatchedAotAssemblyNames(aotGenericReferencesPath);
                var newlyAddedAotNames = SyncMissingNames("_aotAssemblyNames", _config.AotAssemblyNames, detectedAotNames);

                var target = EditorUserBuildSettings.activeBuildTarget;
                var hotUpdateDir = SettingsUtil.GetHotUpdateDllsOutputDirByTarget(target);
                var aotDir = SettingsUtil.GetAssembliesPostIl2CppStripDir(target);

                Directory.CreateDirectory(_outputFolder);

                var copied = 0;
                foreach (var name in _config.HotUpdateAssemblyNames ?? (IReadOnlyList<string>)Array.Empty<string>())
                {
                    CopyAsBytes(Path.Combine(hotUpdateDir, name + ".dll"), Path.Combine(_outputFolder, name + ".bytes"));
                    copied++;
                }

                foreach (var name in _config.AotAssemblyNames ?? (IReadOnlyList<string>)Array.Empty<string>())
                {
                    CopyAsBytes(Path.Combine(aotDir, name + ".dll"), Path.Combine(_outputFolder, name + ".bytes"));
                    copied++;
                }

                AssetDatabase.Refresh();
                var autoAddedParts = new List<string>();
                if (newlyAddedHotUpdateNames.Count > 0)
                    autoAddedParts.Add($"hot-update [{string.Join(", ", newlyAddedHotUpdateNames)}]");
                if (newlyAddedAotNames.Count > 0)
                    autoAddedParts.Add($"AOT [{string.Join(", ", newlyAddedAotNames)}]");
                var autoAddedSuffix = autoAddedParts.Count > 0
                    ? $" Auto-added to the config: {string.Join("; ", autoAddedParts)}."
                    : "";
                _statusMessage = $"Generated and copied {copied} dll(s) to '{_outputFolder}' for {target}.{autoAddedSuffix}";
                _statusType = MessageType.Info;
            }
            catch (Exception e)
            {
                _statusMessage = $"Failed: {e.Message}";
                _statusType = MessageType.Error;
                GameLog.LogError($"[HybridCLRDeployWindow] {e}");
            }
        }

        // Creates a fresh asmdef (with a placeholder script so it actually compiles to a dll) and
        // registers it as a HybridCLR hot-update assembly. Hot-update-ness is decided purely by this
        // registration, not by anything inside the asmdef.
        private void CreateAndRegisterHotUpdateAssembly()
        {
            try
            {
                var name = (_newAssemblyName ?? "").Trim();
                if (string.IsNullOrEmpty(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                {
                    _statusMessage = "Enter a valid assembly name (no path/invalid characters).";
                    _statusType = MessageType.Error;
                    return;
                }

                // An assembly name must be unique across the whole project regardless of folder -
                // Unity errors on a duplicate name even in a different path. If one already exists,
                // register it as hot-update (if it isn't already) instead of creating a clashing asmdef.
                var existing = FindAssemblyDefinitionByName(name, out var existingPath);
                if (existing != null)
                {
                    var existingSettings = HybridCLRSettings.Instance;
                    var existingDefs = (existingSettings.hotUpdateAssemblyDefinitions ?? Array.Empty<AssemblyDefinitionAsset>())
                        .Where(d => d != null).ToList(); // drop missing/deleted references
                    if (existingDefs.Contains(existing))
                    {
                        _statusMessage = $"Assembly '{name}' already exists ({existingPath}) and is already registered as a hot-update assembly.";
                        _statusType = MessageType.Warning;
                    }
                    else
                    {
                        existingDefs.Add(existing);
                        existingSettings.hotUpdateAssemblyDefinitions = existingDefs.ToArray();
                        HybridCLRSettings.Save();
                        _statusMessage = $"Assembly '{name}' already exists ({existingPath}); registered it as a hot-update assembly. No new asmdef created.";
                        _statusType = MessageType.Info;
                    }
                    return;
                }

                var folder = (_newAssemblyFolder ?? "").Trim().Replace('\\', '/').TrimEnd('/');
                if (folder != "Assets" && !folder.StartsWith("Assets/"))
                {
                    _statusMessage = "Folder must be inside Assets/.";
                    _statusType = MessageType.Error;
                    return;
                }

                var asmdefPath = $"{folder}/{name}.asmdef";
                if (File.Exists(asmdefPath))
                {
                    _statusMessage = $"{asmdefPath} already exists.";
                    _statusType = MessageType.Error;
                    return;
                }

                var absFolder = Path.GetFullPath(Path.Combine(Application.dataPath, "..", folder));
                if (Directory.Exists(absFolder))
                {
                    _statusMessage = $"Folder '{folder}' already exists. Pick a new folder so an existing one isn't touched.";
                    _statusType = MessageType.Error;
                    return;
                }
                Directory.CreateDirectory(absFolder);

                File.WriteAllText(asmdefPath, "{\n    \"name\": \"" + name + "\"\n}\n");

                // An asmdef with no scripts produces no dll, which would break the copy step - drop in
                // a placeholder marker type so the assembly compiles. Safe to delete once it has code.
                var placeholderPath = $"{folder}/__{name}Placeholder.cs";
                if (!File.Exists(placeholderPath))
                    File.WriteAllText(placeholderPath,
                        "// Auto-generated so the '" + name + "' hot-update assembly compiles to a dll.\n" +
                        "// Add your hot-update code to this assembly; delete this file once it has other scripts.\n" +
                        "internal static class __" + name.Replace('.', '_') + "Placeholder { }\n");

                AssetDatabase.ImportAsset(asmdefPath, ImportAssetOptions.ForceUpdate);
                AssetDatabase.ImportAsset(placeholderPath, ImportAssetOptions.ForceUpdate);

                var asmdef = AssetDatabase.LoadAssetAtPath<AssemblyDefinitionAsset>(asmdefPath);
                if (asmdef == null)
                {
                    _statusMessage = $"Created {asmdefPath} but couldn't load it as an assembly definition.";
                    _statusType = MessageType.Error;
                    return;
                }

                var settings = HybridCLRSettings.Instance;
                var defs = (settings.hotUpdateAssemblyDefinitions ?? Array.Empty<AssemblyDefinitionAsset>())
                    .Where(d => d != null).ToList(); // drop missing/deleted references
                var alreadyRegistered = defs.Contains(asmdef);
                if (!alreadyRegistered)
                {
                    defs.Add(asmdef);
                    settings.hotUpdateAssemblyDefinitions = defs.ToArray();
                    HybridCLRSettings.Save();
                }

                var msg = $"Created {asmdefPath} and " +
                          (alreadyRegistered ? "it was already registered" : $"registered '{name}'") +
                          " as a HybridCLR hot-update assembly. Run Generate && Copy to include it.";
                // Survive the recompile/domain reload the new asmdef triggers.
                SessionState.SetString(PendingStatusKey, msg);
                _statusMessage = msg;
                _statusType = MessageType.Info;
            }
            catch (Exception e)
            {
                _statusMessage = $"Failed: {e.Message}";
                _statusType = MessageType.Error;
                GameLog.LogError($"[HybridCLRDeployWindow] {e}");
            }
        }

        // Lists the currently-registered hot-update assemblies (both asmdef-backed and by-name) with
        // a Remove button each - the inverse of the create/register button above.
        private void DrawRegisteredHotUpdateAssemblies()
        {
            var gs = HybridCLRSettings.Instance;
            var defs = gs.hotUpdateAssemblyDefinitions ?? Array.Empty<AssemblyDefinitionAsset>();
            var rawNames = gs.hotUpdateAssemblies ?? Array.Empty<string>();

            GUILayout.Space(8);
            EditorGUILayout.LabelField("Registered hot-update assemblies", EditorStyles.miniBoldLabel);

            var any = false;
            foreach (var ad in defs)
            {
                if (ad == null) continue; // missing/deleted reference - cleaned on next generate
                any = true;

                string name;
                try { name = JsonUtility.FromJson<AsmdefName>(ad.text)?.name; } catch { name = null; }
                if (string.IsNullOrEmpty(name)) name = ad.name;
                var path = AssetDatabase.GetAssetPath(ad);

                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(new GUIContent(name, path));
                if (GUILayout.Button("Ping", GUILayout.Width(48)))
                    EditorGUIUtility.PingObject(ad);
                if (GUILayout.Button("Remove", GUILayout.Width(70)))
                {
                    RemoveHotUpdateDefinition(ad, name, path);
                    GUIUtility.ExitGUI();
                }
                EditorGUILayout.EndHorizontal();
            }

            foreach (var n in rawNames)
            {
                if (string.IsNullOrEmpty(n)) continue;
                any = true;

                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField($"{n}  (by name)");
                if (GUILayout.Button("Remove", GUILayout.Width(70)))
                {
                    RemoveHotUpdateName(n);
                    GUIUtility.ExitGUI();
                }
                EditorGUILayout.EndHorizontal();
            }

            if (!any)
                EditorGUILayout.LabelField("   (none)", EditorStyles.miniLabel);
        }

        // Unregisters an asmdef-backed hot-update assembly, optionally deleting its whole folder too.
        private void RemoveHotUpdateDefinition(AssemblyDefinitionAsset ad, string name, string assetPath)
        {
            // Delete the folder the asmdef lives in - unless that folder is Assets/ itself, in which
            // case fall back to deleting just the .asmdef so we never wipe the whole project.
            var folder = string.IsNullOrEmpty(assetPath) ? "" : Path.GetDirectoryName(assetPath).Replace('\\', '/');
            var deletePath = (folder == "Assets" || string.IsNullOrEmpty(folder)) ? assetPath : folder;
            var deleteLabel = deletePath == folder ? $"Unregister & delete folder ({folder})" : "Unregister & delete .asmdef";

            var choice = EditorUtility.DisplayDialogComplex(
                "Remove hot-update assembly",
                $"Remove '{name}' from HybridCLR's hot-update list?\n\nAsset: {assetPath}",
                "Unregister only", // 0
                "Cancel",          // 1
                deleteLabel);      // 2
            if (choice == 1) return;

            var gs = HybridCLRSettings.Instance;
            gs.hotUpdateAssemblyDefinitions = (gs.hotUpdateAssemblyDefinitions ?? Array.Empty<AssemblyDefinitionAsset>())
                .Where(d => d != null && d != ad).ToArray();
            HybridCLRSettings.Save();
            RemoveNameFromConfigHotUpdate(name);

            if (choice == 2 && !string.IsNullOrEmpty(deletePath))
            {
                AssetDatabase.DeleteAsset(deletePath);
                var msg = $"Unregistered '{name}' and deleted {deletePath}.";
                SessionState.SetString(PendingStatusKey, msg); // deleting scripts recompiles
                _statusMessage = msg;
            }
            else
            {
                _statusMessage = $"Unregistered '{name}' from HybridCLR's hot-update list. Its files were left in place.";
            }
            _statusType = MessageType.Info;
        }

        // Unregisters a by-name hot-update assembly entry.
        private void RemoveHotUpdateName(string name)
        {
            if (!EditorUtility.DisplayDialog("Remove hot-update assembly",
                    $"Remove '{name}' from HybridCLR's hot-update list?", "Remove", "Cancel"))
                return;

            var gs = HybridCLRSettings.Instance;
            gs.hotUpdateAssemblies = (gs.hotUpdateAssemblies ?? Array.Empty<string>())
                .Where(n => n != name).ToArray();
            HybridCLRSettings.Save();
            RemoveNameFromConfigHotUpdate(name);

            _statusMessage = $"Unregistered '{name}' from HybridCLR's hot-update list.";
            _statusType = MessageType.Info;
        }

        // Drops a name from the assigned config's hot-update list too, so a later Generate && Copy
        // doesn't try to copy a dll for an assembly that's no longer built. No-op if unassigned.
        private void RemoveNameFromConfigHotUpdate(string name)
        {
            if (_config == null) return;

            var serializedConfig = new SerializedObject(_config);
            var namesProperty = serializedConfig.FindProperty("_hotUpdateAssemblyNames");
            if (namesProperty == null) return;

            for (var i = namesProperty.arraySize - 1; i >= 0; i--)
                if (namesProperty.GetArrayElementAtIndex(i).stringValue == name)
                    namesProperty.DeleteArrayElementAtIndex(i);
            serializedConfig.ApplyModifiedProperties();
        }

        // Removes missing/deleted asmdef references from HybridCLR's hot-update list and persists,
        // so its own tooling (which calls .text on each entry) doesn't throw MissingReferenceException.
        private static void SanitizeHotUpdateDefinitions()
        {
            var gs = HybridCLRSettings.Instance;
            var defs = gs.hotUpdateAssemblyDefinitions;
            if (defs == null || defs.Length == 0) return;

            var cleaned = defs.Where(d => d != null).ToArray();
            if (cleaned.Length == defs.Length) return;

            gs.hotUpdateAssemblyDefinitions = cleaned;
            HybridCLRSettings.Save();
        }

        // Reads HybridCLR's configured hot-update assembly names without going through
        // SettingsUtil.HotUpdateAssemblyNamesExcludePreserved, which calls .text on every entry with
        // no null guard and so throws MissingReferenceException if the settings hold a missing/
        // deleted asmdef reference. Skips those bad entries instead of blowing up.
        private static List<string> GetHotUpdateAssemblyNamesSafe()
        {
            var names = new List<string>();
            var gs = HybridCLRSettings.Instance;

            foreach (var ad in gs.hotUpdateAssemblyDefinitions ?? Array.Empty<AssemblyDefinitionAsset>())
            {
                if (ad == null) continue; // missing/destroyed reference - skip
                try
                {
                    var parsed = JsonUtility.FromJson<AsmdefName>(ad.text);
                    if (parsed != null && !string.IsNullOrEmpty(parsed.name))
                        names.Add(parsed.name);
                }
                catch { /* unparseable asmdef - skip */ }
            }

            names.AddRange((gs.hotUpdateAssemblies ?? Array.Empty<string>()).Where(n => !string.IsNullOrEmpty(n)));
            return names;
        }

        // Finds an existing assembly definition by its declared assembly name (the JSON "name",
        // which can differ from the file name) anywhere in the project, or null. Used to avoid
        // creating a duplicate-name asmdef, which Unity rejects regardless of folder.
        private static AssemblyDefinitionAsset FindAssemblyDefinitionByName(string name, out string assetPath)
        {
            foreach (var guid in AssetDatabase.FindAssets("t:AssemblyDefinitionAsset"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var asset = AssetDatabase.LoadAssetAtPath<AssemblyDefinitionAsset>(path);
                if (asset == null) continue;
                var parsed = JsonUtility.FromJson<AsmdefName>(asset.text);
                if (parsed != null && parsed.name == name)
                {
                    assetPath = path;
                    return asset;
                }
            }
            assetPath = null;
            return null;
        }

        [Serializable]
        private class AsmdefName { public string name; }

        private static void CopyAsBytes(string sourceDllPath, string destBytesPath)
        {
            if (!File.Exists(sourceDllPath))
                throw new FileNotFoundException(
                    $"Expected compiled dll not found - did Generate run for the active build target? {sourceDllPath}");

            File.Copy(sourceDllPath, destBytesPath, overwrite: true);
        }

        // Reads the dll names out of AOTGenericReferences.cs's "// {{ AOT assemblies" block
        // directly (text, not compiled-type reflection) - Generate/All writes this file
        // synchronously, but Unity's recompile of it happens on the next domain reload, so
        // reflecting into the freshly-generated type here could see a stale version.
        private static List<string> ParsePatchedAotAssemblyNames(string aotGenericReferencesPath)
        {
            var names = new List<string>();
            if (!File.Exists(aotGenericReferencesPath)) return names;

            var text = File.ReadAllText(aotGenericReferencesPath);
            var startIndex = text.IndexOf("// {{ AOT assemblies", StringComparison.Ordinal);
            if (startIndex < 0) return names;
            var endIndex = text.IndexOf("// }}", startIndex, StringComparison.Ordinal);
            if (endIndex < 0) return names;

            var block = text.Substring(startIndex, endIndex - startIndex);
            foreach (Match m in Regex.Matches(block, "\"([^\"]+)\""))
            {
                var name = m.Groups[1].Value;
                if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    name = name.Substring(0, name.Length - 4);
                names.Add(name);
            }

            return names;
        }

        // Appends any detected name missing from the given config array (by serialized field name)
        // via SerializedObject, rather than requiring HybridCLRConfig (a Runtime-side class) to
        // expose public setters just for this editor tool's convenience. Returns the names actually
        // added, in the order they were detected.
        private List<string> SyncMissingNames(string serializedFieldName, IEnumerable<string> currentNames, IEnumerable<string> detectedNames)
        {
            var current = new HashSet<string>(currentNames ?? Enumerable.Empty<string>());
            var missing = detectedNames.Where(n => !string.IsNullOrEmpty(n) && current.Add(n)).ToList();
            if (missing.Count == 0) return missing;

            var serializedConfig = new SerializedObject(_config);
            var namesProperty = serializedConfig.FindProperty(serializedFieldName);
            var startIndex = namesProperty.arraySize;
            namesProperty.arraySize += missing.Count;
            for (var i = 0; i < missing.Count; i++)
                namesProperty.GetArrayElementAtIndex(startIndex + i).stringValue = missing[i];
            serializedConfig.ApplyModifiedProperties();

            return missing;
        }

#if AGAME_ADDRESSABLES
        private const string HybridCLRGroupName = "HybridCLR";

        private void BuildAddressablesContent()
        {
            try
            {
                var registered = EnsureHybridCLRContentAddressable();

                AddressableAssetSettings.BuildPlayerContent(out var result);
                if (result == null || !string.IsNullOrEmpty(result.Error))
                {
                    _statusMessage = $"Addressables build failed: {result?.Error ?? "unknown error"}";
                    _statusType = MessageType.Error;
                }
                else
                {
                    _statusMessage = $"Addressables content built (all groups). Ensured {registered} .bytes " +
                                     $"entr{(registered == 1 ? "y" : "ies")} in the '{HybridCLRGroupName}' group.";
                    _statusType = MessageType.Info;
                }
            }
            catch (Exception e)
            {
                _statusMessage = $"Failed: {e.Message}";
                _statusType = MessageType.Error;
                GameLog.LogError($"[HybridCLRDeployWindow] {e}");
            }
        }

        // Makes sure a dedicated remote '<HybridCLRGroupName>' Addressables group exists and that every
        // .bytes in the output folder is an entry in it, addressed by its file name (without extension)
        // so the address matches the key HybridCLRLoader/IAssetProvider requests. Returns the count.
        private int EnsureHybridCLRContentAddressable()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            if (settings == null)
                throw new InvalidOperationException(
                    "No Addressables settings found. Open Window > Asset Management > Addressables > Groups " +
                    "and create/initialize Addressables settings first.");

            var normalizedFolder = _outputFolder.Replace('\\', '/').TrimEnd('/');
            if (normalizedFolder != "Assets" && !normalizedFolder.StartsWith("Assets/"))
                throw new InvalidOperationException(
                    $"Output folder '{_outputFolder}' must be inside Assets/ to be Addressable.");
            if (!Directory.Exists(normalizedFolder))
                throw new DirectoryNotFoundException(
                    $"Output folder '{_outputFolder}' doesn't exist yet - run Generate && Copy Dlls first.");

            var group = settings.FindGroup(HybridCLRGroupName);
            if (group == null)
            {
                group = settings.CreateGroup(HybridCLRGroupName, false, false, false, null,
                    typeof(BundledAssetGroupSchema), typeof(ContentUpdateGroupSchema));

                // Hot-update content ships remotely (that's the point of shipping it post-build), so
                // point the group at the Remote profile build/load paths.
                var bundled = group.GetSchema<BundledAssetGroupSchema>();
                bundled.BuildPath.SetVariableByName(settings, AddressableAssetSettings.kRemoteBuildPath);
                bundled.LoadPath.SetVariableByName(settings, AddressableAssetSettings.kRemoteLoadPath);

                // It changes every iteration, so it's not "Prevent Updates" (StaticContent).
                var contentUpdate = group.GetSchema<ContentUpdateGroupSchema>();
                if (contentUpdate != null) contentUpdate.StaticContent = false;
            }

            var count = 0;
            foreach (var file in Directory.GetFiles(normalizedFolder, "*.bytes", SearchOption.TopDirectoryOnly))
            {
                var assetPath = file.Replace('\\', '/');
                var guid = AssetDatabase.AssetPathToGUID(assetPath);
                if (string.IsNullOrEmpty(guid)) continue;

                var entry = settings.CreateOrMoveEntry(guid, group, readOnly: false, postEvent: false);
                entry.address = Path.GetFileNameWithoutExtension(assetPath);
                count++;
            }

            settings.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification, group, true, true);
            AssetDatabase.SaveAssets();
            return count;
        }
#endif
    }
}
#endif
