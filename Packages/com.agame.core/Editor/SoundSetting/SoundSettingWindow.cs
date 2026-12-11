using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using static AGame.Core.SoundSetting;

namespace AGame.Core
{
    public class SoundSettingWindow : EditorWindow
    {
        private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".wav", ".mp3", ".ogg", ".aiff", ".aif", ".flac"
        };

        private static SoundSetting _soundSetting;
        private Vector2 _scrollPos = Vector2.zero;

        private void OnEnable()
        {
            if (_soundSetting == null)
                _soundSetting = LoadAsset();
        }

        private void OnGUI()
        {
            EditorGUI.BeginChangeCheck();

            if (GUILayout.Button("Choose Save Path"))
            {
                var temp = EditorUtility.OpenFolderPanel("Choose Save Path", "", "");
                if (!string.IsNullOrEmpty(temp))
                {
                    var assetString = "Assets";
                    var index = temp.IndexOf(assetString, StringComparison.CurrentCulture);
                    index += assetString.Length;
                    if (index > 0) _soundSetting.SavePath = temp.Substring(index, temp.Length - index);
                }
            }

            _soundSetting.SavePath = EditorGUILayout.TextField("Save Path: ", _soundSetting.SavePath);

            GUILayout.Space(15);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Load Audio Folder")) LoadAudioFolder();

            if (GUILayout.Button("Generate Sound Key")) GenerateSoundKey();

            if (GUILayout.Button("Clear"))
                if (EditorUtility.DisplayDialog("Notice", "Want To Clear?", "Yes", "No"))
                    _soundSetting.SoundData.Clear();

            GUILayout.EndHorizontal();

            CreateView();

            if (EditorGUI.EndChangeCheck()) EditorUtility.SetDirty(_soundSetting);
        }

        [MenuItem("AGameTools/Sound Setting")]
        private static void Init()
        {
            _soundSetting = LoadAsset();

            // Get existing open window or if none, make a new one:
            var window = (SoundSettingWindow)GetWindow(typeof(SoundSettingWindow));
            window.minSize = new Vector2(650, 500);
            window.Show();
        }

        private void LoadAudioFolder()
        {
            var searchPath = Application.dataPath + "/Resources";
            var path = EditorUtility.OpenFolderPanel("Sound", searchPath, "");
            if (string.IsNullOrEmpty(path))
                return;

            var segments = path.Replace('\\', '/').Split('/');
            var resourcesSegmentIndex = Array.LastIndexOf(segments, "Resources");
            if (resourcesSegmentIndex == -1)
            {
                EditorUtility.DisplayDialog("Sound Setting", "Selected folder must be inside a \"Resources\" folder.",
                    "OK");
                return;
            }

            var resourcesRoot = string.Join("/", segments.Take(resourcesSegmentIndex + 1));

            var dir = new DirectoryInfo(path);
            var info = dir.GetFiles("*.*", SearchOption.AllDirectories);

            foreach (var f in info)
            {
                if (!AudioExtensions.Contains(f.Extension))
                    continue;

                var fileDir = f.DirectoryName.Replace('\\', '/');
                var cutPath = fileDir.Length > resourcesRoot.Length
                    ? fileDir.Substring(resourcesRoot.Length + 1)
                    : string.Empty;

                var tempName = Path.GetFileNameWithoutExtension(f.Name);
                var tempValue = Path.Combine(cutPath, tempName);

                var existing = _soundSetting.SoundData.Find(x => x.Name == tempName);
                if (existing != null)
                {
                    if (existing.Path != tempValue)
                        GameLog.LogWarning($"[SoundSetting] \"{tempName}\" already registered at " +
                                           $"\"{existing.Path}\" — overwritten with \"{tempValue}\". " +
                                           "Rename one of the files if both should be kept.");
                    existing.Path = tempValue;
                }
                else
                    _soundSetting.SoundData.Add(new SoundKVP
                    {
                        Name = tempName,
                        Path = tempValue,
                        Volume = 1.0f
                    });
            }
        }

        private void GenerateSoundKey()
        {
            var sb = new StringBuilder();
            sb.AppendLine("namespace AGame.Core");
            sb.AppendLine("{");
            sb.AppendLine("\tpublic class SoundKey");
            sb.AppendLine("\t{");
            foreach (var kvp in _soundSetting.SoundData)
                sb.AppendLine("\t\tpublic static string " + kvp.Name + " = \"" + kvp.Path + "\";");
            sb.AppendLine("\t}");
            sb.AppendLine("}");

            var saveDir = Application.dataPath + _soundSetting.SavePath;
            Directory.CreateDirectory(saveDir);
            var savePath = Path.Combine(saveDir, "SoundKey.cs");
            File.WriteAllText(savePath, sb.ToString());
            AssetDatabase.Refresh();

            GameLog.Log("Generated SoundKey.cs at " + savePath);
        }

        private void CreateView()
        {
            GUILayout.BeginVertical(EditorStyles.helpBox);
            _scrollPos = GUILayout.BeginScrollView(_scrollPos);

            if (_soundSetting.SoundData.Count > 0)
            {
                var soundNames = _soundSetting.SoundData.Select(x => x.Name).ToArray();
                var selectBGM = Array.IndexOf(soundNames, _soundSetting.BGM);
                selectBGM = selectBGM < 0 ? 0 : selectBGM;
                selectBGM = EditorGUILayout.Popup("Main BGM: ", selectBGM, soundNames, GUILayout.Width(300));
                _soundSetting.BGM = soundNames[selectBGM];
            }

            _soundSetting.AllowLoop = EditorGUILayout.Toggle("Allow Loop: ", _soundSetting.AllowLoop);

            GUILayout.Space(15);
            if (GUILayout.Button("Add New Sound", GUILayout.Width(150)))
                _soundSetting.SoundData.Add(new SoundKVP { Name = "new_" + _soundSetting.SoundData.Count });

            GUILayout.Space(15);
            if (_soundSetting.SoundData.Count > 0)
            {
                GUILayout.BeginHorizontal();
                EditorGUILayout.LabelField("Name", EditorStyles.boldLabel, GUILayout.Width(200));
                EditorGUILayout.LabelField("Path", EditorStyles.boldLabel);
                EditorGUILayout.LabelField("Volume", EditorStyles.boldLabel, GUILayout.Width(150));
                GUILayout.Space(30);
                GUILayout.EndHorizontal();
            }

            var removeIndex = -1;
            for (var i = 0; i < _soundSetting.SoundData.Count; i++)
            {
                var kvp = _soundSetting.SoundData[i];
                GUILayout.BeginHorizontal();
                kvp.Name = EditorGUILayout.TextField(kvp.Name, GUILayout.Width(200));
                kvp.Path = EditorGUILayout.TextField(kvp.Path);
                kvp.Volume = EditorGUILayout.Slider(kvp.Volume, 0.0f, 1.0f, GUILayout.Width(150));
                if (GUILayout.Button("X", GUILayout.Width(30)))
                    removeIndex = i;
                GUILayout.EndHorizontal();
            }

            if (removeIndex >= 0)
                _soundSetting.SoundData.RemoveAt(removeIndex);

            GUILayout.EndScrollView();
            GUILayout.EndVertical();
        }
    }
}
