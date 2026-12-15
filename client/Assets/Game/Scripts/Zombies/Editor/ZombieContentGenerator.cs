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
        private const string BloodFolder = "Assets/Game/Art/Infected/Blood";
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

            RegisterArt(catalog);
            AssetDatabase.SaveAssets();
            Debug.Log($"[Zombies] content ready, hash {StableHash.Format(catalog.ComputeHash())}");
            return catalog;
        }

        /// <summary>
        /// Adds the ids of the committed blood art and of every zombie look (without a prefab: the grey box, unless the local
        /// override has one) to the committed registry. Existing entries are kept.
        /// </summary>
        private static void RegisterArt(ZombieCatalog catalog)
        {
            var registry = catalog.Assets;
            var changed = false;
            void Add(string id, string path)
            {
                if (registry.TryGet(id, out _))
                {
                    return;
                }

                var prefab = path != null ? AssetDatabase.LoadAssetAtPath<GameObject>(path) : null;
                if (path != null && prefab == null)
                {
                    Debug.LogError($"[Zombies] {id}: no prefab at {path}");
                    return;
                }

                registry.Set(new AssetRegistry.Entry { Id = id, Prefab = prefab, Scale = 1f });
                changed = true;
            }

            foreach (var definition in catalog.Definitions)
            {
                Add(definition.AssetId, null);
            }

            foreach (BloodBurst kind in System.Enum.GetValues(typeof(BloodBurst)))
            {
                Add(BloodFx.Id(kind), $"{BloodFolder}/FX/FX_Blood_{(kind == BloodBurst.Splash ? "GroundSplash" : kind.ToString())}.prefab");
            }

            foreach (BloodStain kind in System.Enum.GetValues(typeof(BloodStain)))
            {
                Add(BloodFx.Id(kind), $"{BloodFolder}/Decals/D_Blood_{kind}.prefab");
            }

            if (changed)
            {
                EditorUtility.SetDirty(registry);
            }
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
