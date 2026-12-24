using Game.Core;
using Game.DevTools.Editor;
using UnityEditor;
using UnityEngine;

namespace Game.SafeZone.Editor
{
    /// <summary>
    /// The bought look of the quest giver and the stash chest (ADR 020 Z7), in the git-ignored registry of this PC: the prefabs
    /// are found by name under the paid folders, so nothing committed refers to them. Without them the simple shapes stay. The
    /// quest giver stands idle with the player's generated controller when this PC has it, and is a copy without the other
    /// characters of the pack.
    /// Batch: <c>-executeMethod Game.SafeZone.Editor.SafeZoneLocalLook.CreateFromCommandLine</c>; also part of
    /// Tools &gt; Setup &gt; Apply All Local Looks. Its own assembly: Game.DevTools.Editor already refers to Game.SafeZone.Editor.
    /// </summary>
    public sealed class SafeZoneLocalLook : ILocalLook
    {
        private const string Tag = "[Safe zone look]";
        private const string Folder = LocalAssetRegistrySetup.LocalFolder + "/Characters";

        // Id in the game, name of the bought prefab, whether it is a person (then it gets the idle controller).
        internal static readonly (string Id, string Prefab, bool Person)[] Looks =
        {
            (SafeZoneProp.QuestGiverId, "SM_Chr_Sheriff_Male_01", true),
            (SafeZoneProp.StashId, "SM_Gen_Prop_Chest_01", false),
        };

        [MenuItem("Tools/Setup/Map Local Safe Zone Look", priority = 7)]
        public static void Create() => LocalAssetRegistrySetup.Apply(new SafeZoneLocalLook());

        public static void CreateFromCommandLine() => EditorTaskRunner.Run("Map Local Safe Zone Look", Create);

        public void AddTo(AssetRegistry registry)
        {
            var idle = AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(LocalAssetRegistrySetup.ControllerPath);
            foreach (var (id, name, person) in Looks)
            {
                var prefab = Find(name);
                if (prefab == null)
                {
                    Debug.LogWarning($"{Tag} no local prefab {name}; {id} keeps its simple shape.");
                    continue;
                }

                if (person)
                {
                    prefab = LocalAssetRegistrySetup.SaveWithoutUnseen(prefab, $"{Folder}/{id}.prefab");
                }

                registry.Set(new AssetRegistry.Entry { Id = id, Prefab = prefab, Controller = person ? idle : null, Scale = 1f });
                Debug.Log($"{Tag} {id} -> {AssetDatabase.GetAssetPath(prefab)} (local only)");
            }
        }

        private static GameObject Find(string name)
        {
            foreach (var guid in AssetDatabase.FindAssets(name + " t:Prefab"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (LocalAssetBuildRules.IsPaidAsset(path) && asset != null && asset.name == name)
                {
                    return asset;
                }
            }

            return null;
        }
    }
}
