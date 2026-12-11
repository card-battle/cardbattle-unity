using System;
using System.Collections.Generic;
#if UNITY_EDITOR
using UnityEditor;
#endif
using UnityEngine;

namespace AGame.Core
{
    public class SoundSetting : ScriptableObject
    {
        public bool AllowLoop;
        public string BGM;
        public string SavePath = "/Resources/Configs";
        public List<SoundKVP> SoundData = new();

        public static SoundSetting CreateAsset()
        {
            var asset = CreateInstance<SoundSetting>();
#if UNITY_EDITOR
            if (!AssetDatabase.IsValidFolder("Assets/Resources"))
                AssetDatabase.CreateFolder("Assets", "Resources");
            if (!AssetDatabase.IsValidFolder("Assets/Resources/Configs"))
                AssetDatabase.CreateFolder("Assets/Resources", "Configs");

            var assetPathAndName = "Assets/Resources/Configs/SoundSetting.asset";
            AssetDatabase.CreateAsset(asset, assetPathAndName);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            EditorUtility.FocusProjectWindow();
            Selection.activeObject = asset;
#endif
            return asset;
        }

        public static SoundSetting LoadAsset()
        {
            SoundSetting setting = null;
            setting = Resources.Load("Configs/SoundSetting",
                typeof(SoundSetting)) as SoundSetting;
            if (setting == null) setting = CreateAsset();
            return setting;
        }

        [Serializable]
        public class SoundKVP
        {
            public string Name;
            public string Path;
            public float Volume = 1.0f;
        }
    }
}
