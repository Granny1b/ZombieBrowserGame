using System.Collections.Generic;
using Game.Core;
using Game.Player;
using UnityEditor;
using UnityEngine;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Maps what the player can wear to the artist's local pieces for the Hunter (ADR 028): one <see cref="WearSet"/> in the
    /// git-ignored registry override. Found by name in the pack's folder; nothing committed refers to them, and without them
    /// the character keeps the look it is built with. The pieces fit <see cref="BodyName"/> only.
    /// Batch: <c>-executeMethod Game.DevTools.Editor.LocalWearSetup.CreateFromCommandLine</c>.
    /// </summary>
    public sealed class LocalWearSetup : ILocalLook
    {
        public const string SetPath = LocalAssetRegistrySetup.LocalFolder + "/Characters/wear.character.player.asset";
        private const string Pack = "GrandZ", BodyName = "SM_Chr_Hunter_Male_01";
        private const string Tag = "[Local Wear]";

        [MenuItem("Tools/Setup/Add Worn Gear", priority = 7)]
        public static void CreateFromMenu() => EditorTaskRunner.Run("Add Worn Gear", () => LocalAssetRegistrySetup.Apply(new LocalWearSetup()));

        /// <summary>Batch-mode entry point.</summary>
        public static void CreateFromCommandLine() => CreateFromMenu();

        public void AddTo(AssetRegistry registry)
        {
            if (!registry.TryGet(AssetRegistry.PlayerCharacterId, out var character) || character.Prefab == null)
            {
                Debug.LogWarning($"{Tag} no local player character: nothing to dress.");
                return;
            }

            var body = character.Prefab.GetComponentInChildren<SkinnedMeshRenderer>(true);
            if (body == null || body.sharedMesh == null || body.sharedMesh.name != BodyName)
            {
                Debug.LogWarning($"{Tag} the pieces fit {BodyName}, not {(body != null && body.sharedMesh != null ? body.sharedMesh.name : "this character")}: left alone.");
                return;
            }

            var pieces = new List<WearSet.Piece>();
            void Hang(string item, string whole, string broken, HumanBodyBones bone, bool hidesHat)
            {
                var prefab = Prefab(whole);
                if (prefab != null)
                {
                    pieces.Add(new WearSet.Piece { ItemId = item, Prefab = prefab, Broken = broken != null ? Prefab(broken) : null, Bone = bone, HidesHat = hidesHat });
                }
            }

            Hang("helmet.combat", "Helmet_Combat_Intact", "Helmet_Combat_Broken", HumanBodyBones.Head, true);
            Hang("backpack.small", "FittedBack_Small", null, HumanBodyBones.UpperChest, false);
            Hang("backpack.medium", "FittedBack_Medium", null, HumanBodyBones.UpperChest, false);
            Hang("backpack.large", "FittedBack_Large", null, HumanBodyBones.UpperChest, false);
            var vest = Body("Hunter_VestLight_Intact", body.sharedMesh);
            if (vest != null)
            {
                pieces.Add(new WearSet.Piece { ItemId = "armor.vest_light", Body = vest, BrokenBody = Body("Hunter_VestLight_Broken", body.sharedMesh) });
            }

            if (pieces.Count == 0)
            {
                Debug.LogWarning($"{Tag} no pieces in the {Pack} folder of this PC: the character keeps its own look.");
                return;
            }

            var set = AssetDatabase.LoadAssetAtPath<WearSet>(SetPath);
            if (set == null)
            {
                LocalAssetRegistrySetup.EnsureFolder(LocalAssetRegistrySetup.LocalFolder + "/Characters");
                set = ScriptableObject.CreateInstance<WearSet>();
                AssetDatabase.CreateAsset(set, SetPath);
            }

            set.Pieces = pieces.ToArray();
            set.Harness = Prefab("FittedBack_Harness");
            set.Holster = Prefab("DropLeg");
            set.FitsBody = body.sharedMesh;
            set.StockPack = new[] { "SM_Chr_Attach_Backpack_01 (1)", "SM_Chr_Attach_Bedroll_01" };
            set.StockHat = new[] { "SM_Chr_Attach_Hunter_Male_Hat_01" };
            EditorUtility.SetDirty(set);
            registry.Set(new AssetRegistry.Entry { Id = WearSet.IdOf(AssetRegistry.PlayerCharacterId), Data = set, Scale = 1f });
            Debug.Log($"{Tag} {pieces.Count} pieces, harness {(set.Harness != null ? "yes" : "no")}, holster {(set.Holster != null ? "yes" : "no")} (local only)");
        }

        private static GameObject Prefab(string name)
        {
            var prefab = LocalAssetRegistrySetup.FindByName<GameObject>(name, "t:Prefab", ".prefab", Pack);
            if (prefab == null)
            {
                Debug.LogWarning($"{Tag} no {name} on this PC.");
            }

            return prefab;
        }

        /// <summary>A body mesh to wear: it must have the bones of the character's own.</summary>
        private static Mesh Body(string name, Mesh own)
        {
            var mesh = LocalAssetRegistrySetup.FindByName<Mesh>(name, "t:Mesh", ".asset", Pack);
            if (mesh == null || mesh.bindposes.Length != own.bindposes.Length)
            {
                Debug.LogWarning(mesh == null ? $"{Tag} no {name} on this PC." : $"{Tag} {name} has {mesh.bindposes.Length} bones, the character {own.bindposes.Length}: not used.");
                return null;
            }

            return mesh;
        }
    }
}
