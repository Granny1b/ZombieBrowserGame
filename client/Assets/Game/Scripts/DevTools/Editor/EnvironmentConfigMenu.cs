using System.IO;
using Game.Core;
using UnityEditor;
using UnityEngine;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Creates the local, git-ignored <see cref="EnvironmentConfig"/> with a "Local" preset (direct to a game
    /// server on this PC) and an empty "Dev" preset to fill in by hand. Never commit the asset.
    /// </summary>
    public static class EnvironmentConfigMenu
    {
        [MenuItem("Tools/Setup/Create Environment Config", priority = 2)]
        public static void Create() => EditorTaskRunner.Run("Create Environment Config", () =>
        {
            var existing = AssetDatabase.LoadAssetAtPath<EnvironmentConfig>(EnvironmentConfig.AssetPath);
            if (existing != null)
            {
                Selection.activeObject = existing;
                Debug.Log($"[Environment Config] {EnvironmentConfig.AssetPath} already exists.");
                return;
            }

            var folder = Path.GetDirectoryName(EnvironmentConfig.AssetPath)?.Replace('\\', '/');
            if (!AssetDatabase.IsValidFolder(folder))
            {
                AssetDatabase.CreateFolder(Path.GetDirectoryName(folder)?.Replace('\\', '/'), Path.GetFileName(folder));
            }

            var config = ScriptableObject.CreateInstance<EnvironmentConfig>();
            var so = new SerializedObject(config);
            var presets = so.FindProperty("_presets");
            presets.arraySize = 2;
            presets.GetArrayElementAtIndex(0).FindPropertyRelative("Name").stringValue = "Local";
            presets.GetArrayElementAtIndex(0).FindPropertyRelative("GameServerUrl").stringValue = "ws://localhost:7770";
            presets.GetArrayElementAtIndex(1).FindPropertyRelative("Name").stringValue = "Dev";
            presets.GetArrayElementAtIndex(1).FindPropertyRelative("GameServerUrl").stringValue = string.Empty;
            so.ApplyModifiedPropertiesWithoutUndo();

            AssetDatabase.CreateAsset(config, EnvironmentConfig.AssetPath);
            AssetDatabase.SaveAssets();
            Selection.activeObject = config;
            Debug.Log($"[Environment Config] Created {EnvironmentConfig.AssetPath} (git-ignored). " +
                      "Fill in the Dev preset's game server URL, e.g. wss://<dev host>/play/1.");
        });
    }
}
