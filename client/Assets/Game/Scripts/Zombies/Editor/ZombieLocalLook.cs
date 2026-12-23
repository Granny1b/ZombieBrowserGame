using System.Linq;
using Game.Core;
using Game.DevTools.Editor;
using UnityEditor;
using UnityEngine;

namespace Game.Zombies.Editor
{
    /// <summary>
    /// Maps the zombie types to the licensed prefabs of this PC in the git-ignored local registry override. Nothing
    /// committed refers to them; a type without its prefab is a grey box. Also builds each type's lighter meshes for far away
    /// (<see cref="ZombieMeshBank"/>, ADR 026) from the artist's HordeLOD and CinderLOD folders, where this PC has them.
    /// Batch: <c>-executeMethod Game.Zombies.Editor.ZombieLocalLook.CreateFromCommandLine</c>.
    /// </summary>
    public sealed class ZombieLocalLook : ILocalLook
    {
        /// <summary>The ordinary type wears any of these four, each a style of the same prefab.</summary>
        private static readonly string[] Outfits = { "Infected_Breakwater", "Infected_Cinder", "Infected_Triage", "Infected_Static" };

        private static readonly (string Id, string Prefab)[] Looks =
        {
            ("zombie.infected", "Infected_Cinder"),
            ("zombie.military_sentry", "Infected_Sentry"),
            ("zombie.military_corpsman", "Infected_Corpsman"),
            ("zombie.military_breacher", "Infected_Breacher"),
        };

        /// <summary>The guards of the missions (ADR 038). Each costs download: measure the page before adding one.</summary>
        private static readonly (string Id, string Prefab)[] Guards =
        {
            ("zombie.watch_commander", "Infected_T01_WatchCommander"),
            ("zombie.cordon_marshal", "Infected_07_CordonMarshal"),
            ("zombie.floor_manager", "Infected_24_FloorManager"),
            ("zombie.freight_auditor", "Infected_06_FreightAuditor"),
            ("zombie.bridge_guard", "Infected_14_BridgeGuard"),
            ("zombie.isolation_orderly", "Infected_18_IsolationOrderly"),
            ("zombie.flashover", "Infected_23_Flashover"),
            ("zombie.salvage_diver", "Infected_25_SalvageDiver"),
        };

        [MenuItem("Tools/Setup/Map Local Zombie Look", priority = 5)]
        public static void Create() => LocalAssetRegistrySetup.Apply(new ZombieLocalLook());

        public static void CreateFromCommandLine() => Create();

        public void AddTo(AssetRegistry registry)
        {
            foreach (var (id, name) in Looks)
            {
                var prefab = Find(name);
                if (prefab == null)
                {
                    Debug.LogWarning($"[Zombies] no local prefab {name} with a ModularZombie; {id} stays a grey box.");
                    continue;
                }

                registry.Set(new AssetRegistry.Entry { Id = id, Prefab = prefab, Scale = 1f, Data = BuildLighterMeshes(id, prefab) });
                Debug.Log($"[Zombies] {id} -> {AssetDatabase.GetAssetPath(prefab)} (local only)");
            }

            foreach (var (id, name) in Guards)
            {
                var original = Find(name);
                if (original == null)
                {
                    Debug.LogWarning($"[Zombies] no local prefab {name} with a ModularZombie; {id} stays a grey box.");
                    continue;
                }

                registry.Set(ZombieGuardLook.Build(id, original));
                Debug.Log($"[Zombies] {id} -> a plain copy of {AssetDatabase.GetAssetPath(original)} (local only)");
            }
        }

        /// <summary>
        /// Builds the lighter meshes of <paramref name="prefab"/> for the entry's <c>Data</c>, replacing the local asset of that
        /// id. Null when the artist made none for it: then the original is drawn at every distance.
        /// </summary>
        public static ZombieMeshBank BuildLighterMeshes(string id, GameObject prefab)
        {
            var outfits = Outfits.Contains(prefab.name) ? Outfits.Select(Find).Where(p => p != null).ToArray() : new[] { prefab };
            return ZombieMeshBankBuilder.Build(id, prefab, outfits);
        }

        internal static GameObject Find(string name)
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
    }
}
