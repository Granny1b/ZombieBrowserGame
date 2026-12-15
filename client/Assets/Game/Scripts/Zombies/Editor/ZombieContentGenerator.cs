using System.IO;
using Game.Core;
using Game.Net;
using UnityEditor;
using UnityEngine;

namespace Game.Zombies.Editor
{
    /// <summary>
    /// Creates the zombie content (ADR 006) with the code defaults when it is missing; existing assets keep their values.
    /// Batch: <c>-executeMethod Game.Zombies.Editor.ZombieContentGenerator.CreateFromCommandLine</c>.
    /// </summary>
    public static class ZombieContentGenerator
    {
        public const string Folder = "Assets/Game/Content/Zombies";
        public const string DefinitionPath = Folder + "/zombie.infected.asset";
        public const string CatalogPath = Folder + "/Resources/" + ZombieCatalog.ResourcePath + ".asset";
        private const string PlaceholderPath = "Assets/Game/Placeholders/Materials/GreyBox_Dummy.mat";
        private const string RegistryPath = "Assets/Game/Content/AssetRegistry.asset";

        [MenuItem("Tools/Setup/Create Zombie Content", priority = 4)]
        public static ZombieCatalog Ensure()
        {
            Directory.CreateDirectory(Folder + "/Resources");
            AssetDatabase.Refresh();
            var definition = Load<ZombieDefinition>(DefinitionPath);
            var catalog = AssetDatabase.LoadAssetAtPath<ZombieCatalog>(CatalogPath);
            if (catalog == null)
            {
                catalog = Load<ZombieCatalog>(CatalogPath);
                catalog.Configure(new[] { definition }, null, null);
            }

            if (catalog.Assets == null || catalog.Placeholder == null)
            {
                catalog.Configure(catalog.Definitions, AssetDatabase.LoadAssetAtPath<AssetRegistry>(RegistryPath),
                    AssetDatabase.LoadAssetAtPath<Material>(PlaceholderPath));
                EditorUtility.SetDirty(catalog);
            }

            AssetDatabase.SaveAssets();
            Debug.Log($"[Zombies] content ready, hash {StableHash.Format(catalog.ComputeHash())}");
            return catalog;
        }

        public static void CreateFromCommandLine()
        {
            foreach (var definition in Ensure().Definitions)
            {
                foreach (var problem in definition.Validate())
                {
                    Debug.LogError($"[Zombies] {definition.Id}: {problem}");
                }
            }
        }

        private static T Load<T>(string path) where T : ScriptableObject
        {
            var asset = AssetDatabase.LoadAssetAtPath<T>(path);
            if (asset == null)
            {
                asset = ScriptableObject.CreateInstance<T>();
                AssetDatabase.CreateAsset(asset, path);
            }

            return asset;
        }
    }
}
