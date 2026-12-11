using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace AGame.Core
{
    public class MessageSettingWindow : EditorWindow
    {
        private static MessageSetting _setting;

        private static int _choseIndex;

        private static ReorderableList _reorderableList;
        private static SerializedObject _so;
        private Vector2 _scrollPos = Vector2.zero;
        private Vector2 _scrollPosKey = Vector2.zero;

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
                    if (index > 0) _setting.SavePath = temp.Substring(index, temp.Length - index);
                }
            }

            _setting.SavePath = EditorGUILayout.TextField("Save Path: ", _setting.SavePath);

            GUILayout.Space(15);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Create"))
            {
                _setting.MessageGroups.Add(new MessageSetting.MessageGroup
                {
                    ID = "Key_" + _setting.MessageGroups.Count
                });
                _so.Update();
            }

            if (GUILayout.Button("Clear"))
                if (EditorUtility.DisplayDialog("Notice",
                        "Want To Clear?",
                        "Yes", "No"))
                {
                    _setting.MessageGroups.Clear();
                    _so.Update();
                }

            if (GUILayout.Button("Generate File")) GenerateKey();
            GUILayout.EndHorizontal();
            GUILayout.Space(15);

            GUILayout.BeginHorizontal();
            GUILayout.BeginVertical(GUILayout.Width(200));
            _scrollPos = GUILayout.BeginScrollView(_scrollPos);
            _reorderableList.DoLayoutList();
            GUILayout.EndScrollView();
            GUILayout.EndVertical();
            _scrollPosKey = GUILayout.BeginScrollView(_scrollPosKey);
            CreateView();
            GUILayout.EndScrollView();
            GUILayout.EndHorizontal();


            if (EditorGUI.EndChangeCheck())
            {
                EditorUtility.SetDirty(_setting);
                _so.ApplyModifiedProperties();
            }
        }

        [MenuItem("AGameTools/Message Setting")]
        private static void Init()
        {
            _setting = MessageSetting.LoadAsset();

            _so = new SerializedObject(_setting);
            _reorderableList = new ReorderableList(_so, _so.FindProperty("MessageGroups"), true, true, false, false);
            _reorderableList.onSelectCallback += _reoderList_OnSelectCallback;
            _reorderableList.drawHeaderCallback += _reorderableList_DrawHeaderCallback;
            _reorderableList.index = _choseIndex;

            // Get existing open window or if none, make a new one:
            var window = (MessageSettingWindow)GetWindow(typeof(MessageSettingWindow));
            window.minSize = new Vector2(650, 500);
            window.Show();
        }

        private static void _reorderableList_DrawHeaderCallback(Rect rect)
        {
            GUI.Label(rect, "Message Group");
        }


        private static void _reoderList_OnSelectCallback(ReorderableList list)
        {
            _choseIndex = list.index;
        }

        private void CreateView()
        {
            if (_setting.MessageGroups.Count == 0)
            {
                EditorGUILayout.HelpBox("No Message Groups yet. Click \"Create\" to add one.", MessageType.Info);
                return;
            }

            if (_choseIndex < 0 || _choseIndex >= _setting.MessageGroups.Count)
            {
                EditorGUILayout.HelpBox("Select a Message Group on the left to edit its keys.", MessageType.Info);
                return;
            }

            GUILayout.BeginVertical(EditorStyles.helpBox);
            GUILayout.BeginHorizontal();
            var group = _setting.MessageGroups[_choseIndex];
            EditorGUI.BeginChangeCheck();
            group.ID = EditorGUILayout.TextField("ID: ", group.ID);
            if (EditorGUI.EndChangeCheck()) _so.Update();
            if (GUILayout.Button("Create Key")) group.MessageKey.Add("new_" + group.MessageKey.Count);
            if (GUILayout.Button("X", GUILayout.Width(30)))
                if (EditorUtility.DisplayDialog("Notice",
                        "Want To Delete This Key?",
                        "Yes", "No"))
                {
                    _setting.MessageGroups.RemoveAt(_choseIndex);
                    _choseIndex--;
                    _choseIndex = _choseIndex < 0 ? 0 : _choseIndex;
                    _so.Update();
                }

            GUILayout.EndHorizontal();
            GUILayout.Space(10);

            var removeKeyIndex = -1;
            for (var i = 0; i < group.MessageKey.Count; i++)
            {
                EditorGUI.indentLevel++;
                GUILayout.BeginHorizontal();
                group.MessageKey[i] = EditorGUILayout.TextField(group.MessageKey[i]);
                if (GUILayout.Button("X", GUILayout.Width(30))) removeKeyIndex = i;
                GUILayout.EndHorizontal();
                EditorGUI.indentLevel--;
            }

            if (removeKeyIndex >= 0)
                group.MessageKey.RemoveAt(removeKeyIndex);

            GUILayout.EndVertical();
        }

        private void GenerateKey()
        {
            if (!ValidateForGeneration()) return;

            var sb = new StringBuilder();
            sb.AppendLine("namespace AGame.Core");
            sb.AppendLine("{");
            sb.AppendLine("\tpublic class MessageKey");
            sb.AppendLine("\t{");
            foreach (var group in _setting.MessageGroups)
            {
                sb.AppendLine("\t\tpublic class " + group.ID);
                sb.AppendLine("\t\t{");
                foreach (var key in group.MessageKey)
                    sb.AppendLine("\t\t\tpublic const string " + key + " = \"" + group.ID.Trim() + "." + key.Trim() +
                                  "\";");
                sb.AppendLine("\t\t}");
                sb.AppendLine("");
            }

            sb.AppendLine("\t}");
            sb.AppendLine("}");

            var savePath = Application.dataPath + _setting.SavePath + "/MessageKey.cs";
            File.WriteAllText(savePath, sb.ToString());
            AssetDatabase.Refresh();

            GameLog.Log("Generated MessageKey.cs at " + savePath);
        }

        /// <summary>
        ///     Blocks generation if group IDs or in-group keys collide, since that would emit
        ///     duplicate class/const names and fail to compile.
        /// </summary>
        private bool ValidateForGeneration()
        {
            var seenGroupIds = new HashSet<string>();
            foreach (var group in _setting.MessageGroups)
            {
                if (!seenGroupIds.Add(group.ID))
                {
                    EditorUtility.DisplayDialog("Message Setting",
                        $"Duplicate Message Group ID \"{group.ID}\". Each group ID must be unique.", "OK");
                    return false;
                }

                var seenKeys = new HashSet<string>();
                foreach (var key in group.MessageKey)
                    if (!seenKeys.Add(key))
                    {
                        EditorUtility.DisplayDialog("Message Setting",
                            $"Duplicate key \"{key}\" in group \"{group.ID}\". Keys within a group must be unique.",
                            "OK");
                        return false;
                    }
            }

            return true;
        }
    }
}
