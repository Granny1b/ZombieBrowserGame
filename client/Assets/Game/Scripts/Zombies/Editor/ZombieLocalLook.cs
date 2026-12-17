using Game.Core;
using Game.DevTools.Editor;
using UnityEditor;
using UnityEngine;

namespace Game.Zombies.Editor
{
    /// <summary>
    /// Maps the zombie types to the licensed prefabs of this PC in the git-ignored local registry override. Nothing
    /// committed refers to them; a type without its prefab is a grey box.
    /// Batch: <c>-executeMethod Game.Zombies.Editor.ZombieLocalLook.CreateFromCommandLine</c>.
    /// </summary>
    public static class ZombieLocalLook
    {
        private static readonly (string Id, string Prefab)[] Looks =
        {
            ("zombie.infected", "Infected_Cinder"),
            ("zombie.military_sentry", "Infected_Sentry"),
            ("zombie.military_corpsman", "Infected_Corpsman"),
            ("zombie.military_breacher", "Infected_Breacher"),
        };

        [MenuItem("Tools/Setup/Map Local Zombie Look", priority = 5)]
        public static void Create()
        {
            LocalAssetBuildRules.RestoreAfterServerBuild();
            System.IO.Directory.CreateDirectory(LocalAssetRegistrySetup.ResourcesFolder);
            AssetDatabase.Refresh();
            var registry = AssetDatabase.LoadAssetAtPath<AssetRegistry>(LocalAssetRegistrySetup.RegistryPath);
            if (registry == null)
            {
                registry = ScriptableObject.CreateInstance<AssetRegistry>();
                AssetDatabase.CreateAsset(registry, LocalAssetRegistrySetup.RegistryPath);
            }

            foreach (var (id, name) in Looks)
            {
                var prefab = Find(name);
                if (prefab == null)
                {
                    Debug.LogWarning($"[Zombies] no local prefab {name} with a ModularZombie; {id} stays a grey box.");
                    continue;
                }

                registry.Set(new AssetRegistry.Entry { Id = id, Prefab = prefab, Scale = 1f });
                Debug.Log($"[Zombies] {id} -> {AssetDatabase.GetAssetPath(prefab)} (local only)");
            }

            EditorUtility.SetDirty(registry);
            AssetDatabase.SaveAssets();
            AssetRegistry.ResetLocalOverrideCache();
        }

        private static GameObject Find(string name)
        {
            foreach (var guid in AssetDatabase.FindAssets(name + " t:Prefab"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (LocalAssetBuildRules.IsPaidAsset(path) && asset != null && asset.name == name && asset.TryGetComponent<ModularZombie>(out _))
                {
                    return asset;
                }
            }

            return null;
        }

        public static void CreateFromCommandLine() => Create();
    }
}
