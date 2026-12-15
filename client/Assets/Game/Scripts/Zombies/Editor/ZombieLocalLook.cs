using Game.Core;
using Game.DevTools.Editor;
using UnityEditor;
using UnityEngine;

namespace Game.Zombies.Editor
{
    /// <summary>
    /// Maps <c>zombie.infected</c> to a licensed prefab of this PC in the git-ignored local registry override. Nothing
    /// committed refers to it; without it every zombie is a grey box.
    /// Batch: <c>-executeMethod Game.Zombies.Editor.ZombieLocalLook.CreateFromCommandLine</c>.
    /// </summary>
    public static class ZombieLocalLook
    {
        private const string Id = "zombie.infected";
        private const string DefaultPrefab = "Infected_Cinder";

        [MenuItem("Tools/Setup/Map Local Zombie Look", priority = 5)]
        public static void Create()
        {
            LocalAssetBuildRules.RestoreAfterServerBuild();
            GameObject prefab = null;
            foreach (var guid in AssetDatabase.FindAssets(DefaultPrefab + " t:Prefab"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (LocalAssetBuildRules.IsPaidAsset(path) && asset != null && asset.name == DefaultPrefab && asset.TryGetComponent<ModularZombie>(out _))
                {
                    prefab = asset;
                    break;
                }
            }

            if (prefab == null)
            {
                Debug.LogError($"[Zombies] no local prefab {DefaultPrefab} with a ModularZombie; zombies stay grey boxes.");
                return;
            }

            System.IO.Directory.CreateDirectory(LocalAssetRegistrySetup.ResourcesFolder);
            AssetDatabase.Refresh();
            var registry = AssetDatabase.LoadAssetAtPath<AssetRegistry>(LocalAssetRegistrySetup.RegistryPath);
            if (registry == null)
            {
                registry = ScriptableObject.CreateInstance<AssetRegistry>();
                AssetDatabase.CreateAsset(registry, LocalAssetRegistrySetup.RegistryPath);
            }

            registry.Set(new AssetRegistry.Entry { Id = Id, Prefab = prefab, Scale = 1f });
            EditorUtility.SetDirty(registry);
            AssetDatabase.SaveAssets();
            AssetRegistry.ResetLocalOverrideCache();
            Debug.Log($"[Zombies] {Id} -> {AssetDatabase.GetAssetPath(prefab)} (local only)");
        }

        public static void CreateFromCommandLine() => Create();
    }
}
