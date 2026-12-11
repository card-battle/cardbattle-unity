using System;
using System.Collections.Generic;
#if UNITY_EDITOR
using UnityEditor;
#endif
using UnityEngine;

#if UNITY_EDITOR
namespace AGame.Core
{
    public class MessageSetting : ScriptableObject
    {
        public string SavePath = "/Resources/Configs";
        public List<MessageGroup> MessageGroups = new();

        public static MessageSetting CreateAsset()
        {
            var asset = CreateInstance<MessageSetting>();
            if (!AssetDatabase.IsValidFolder("Assets/Resources"))
                AssetDatabase.CreateFolder("Assets", "Resources");
            if (!AssetDatabase.IsValidFolder("Assets/Resources/Configs"))
                AssetDatabase.CreateFolder("Assets/Resources", "Configs");

            var assetPathAndName = "Assets/Resources/Configs/MessageSetting.asset";
            AssetDatabase.CreateAsset(asset, assetPathAndName);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            EditorUtility.FocusProjectWindow();
            Selection.activeObject = asset;
            return asset;
        }

        public static MessageSetting LoadAsset()
        {
            MessageSetting setting = null;
            setting = Resources.Load("Configs/MessageSetting", typeof(MessageSetting)) as MessageSetting;
            if (setting == null) setting = CreateAsset();
            return setting;
        }

        [Serializable]
        public class MessageGroup
        {
            public string ID;
            public List<string> MessageKey = new();
        }
    }
}
#endif