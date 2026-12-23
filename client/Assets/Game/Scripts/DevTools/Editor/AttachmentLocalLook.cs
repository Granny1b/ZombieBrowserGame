using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.Net.Combat;
using Game.Weapons;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// The attachments' models from the owner's packs in the git-ignored registry of this PC (ADR 031): each one a copy in one
    /// mesh, turned to point along +Z, with its origin where it is mounted. Only what a player can see goes into the registry and
    /// so into the download (<see cref="CanBeSeen"/>); the other copies lie beside it, for the tools. Part of Tools &gt; Setup &gt; Apply All Local Looks.
    /// Batch: <c>-executeMethod Game.DevTools.Editor.AttachmentLocalLook.CreateFromCommandLine</c>.
    /// </summary>
    public sealed class AttachmentLocalLook : ILocalLook
    {
        private const string Tag = "[Attachments]";
        private const string Folder = LocalAssetRegistrySetup.LocalFolder + "/Attachments";

        [MenuItem("Tools/Setup/Map Local Attachments", priority = 9)]
        public static void Create() => LocalAssetRegistrySetup.Apply(new AttachmentLocalLook());

        public static void CreateFromCommandLine() => EditorTaskRunner.Run("Map Local Attachments", Create);

        public void AddTo(AssetRegistry registry)
        {
            var catalog = AttachmentCatalog.Load();
            if (catalog == null || catalog.Visuals == null)
            {
                Debug.LogWarning($"{Tag} no catalog with visuals: Tools > Setup > Create Starter Attachments makes one.");
                return;
            }

            var weapons = AssetDatabase.LoadAssetAtPath<WeaponCatalog>(StarterWeaponsGenerator.CatalogPath);
            var missing = new List<string>();
            int made = 0, inGame = 0;
            foreach (var model in catalog.Visuals.Models)
            {
                var part = Array.Find(catalog.Attachments, a => a != null && a.ModelId == model.ModelId);
                var source = LocalAssetRegistrySetup.FindByName<GameObject>(model.PrefabName, "t:Prefab", ".prefab", model.PackName);
                if (part == null || source == null)
                {
                    missing.Add(model.PrefabName);
                    continue;
                }

                var copy = Copy(source, model, part.Slot);
                made++;
                if (CanBeSeen(part, catalog, weapons))
                {
                    registry.Set(new AssetRegistry.Entry { Id = model.ModelId, Prefab = copy, Scale = 1f });
                    inGame++;
                }
            }

            Debug.Log($"{Tag} {made} models in {Folder} (local only), {inGame} of them in the game" + (missing.Count > 0 ? $"; not on this PC: {string.Join(", ", missing)}" : string.Empty));
        }

        /// <summary>A weapon comes with it, or has a place where it fits.</summary>
        public static bool CanBeSeen(AttachmentDefinition part, AttachmentCatalog catalog, WeaponCatalog weapons) =>
            weapons != null && Array.Exists(weapons.Weapons, w => w != null && (part.Fits(w) || catalog.StandardOf(w, part.Slot) == part));

        /// <summary>The copy of a part's model on this PC, null when there is none.</summary>
        public static GameObject CopyOf(string modelId) => AssetDatabase.LoadAssetAtPath<GameObject>($"{Folder}/{modelId}.prefab");

        private static GameObject Copy(GameObject source, in AttachmentVisualDefinition.Model model, AttachmentSlotFlags slot)
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(source);
            var copy = new GameObject(model.ModelId);
            try
            {
                PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                instance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.Euler(model.Euler));
                instance.transform.localScale *= model.Scale > 0f ? model.Scale : 1f;
                var mesh = new Mesh { name = model.ModelId };
                var none = new List<Transform>();
                LocalWeaponSetup.Join(mesh, instance.transform, Matrix4x4.identity, none);
                var origin = AttachmentVisualDefinition.Origin(slot, mesh.bounds);
                mesh.Clear();
                var materials = LocalWeaponSetup.Join(mesh, instance.transform, Matrix4x4.Translate(-origin), none);

                LocalAssetRegistrySetup.EnsureFolder(Folder);
                var path = $"{Folder}/{model.ModelId}";
                AssetDatabase.DeleteAsset(path + "_Mesh.asset");
                AssetDatabase.CreateAsset(mesh, path + "_Mesh.asset");
                copy.AddComponent<MeshFilter>().sharedMesh = mesh;
                copy.AddComponent<MeshRenderer>().sharedMaterials = materials.ToArray();
                return PrefabUtility.SaveAsPrefabAsset(copy, path + ".prefab");
            }
            finally
            {
                Object.DestroyImmediate(instance);
                Object.DestroyImmediate(copy);
            }
        }
    }
}
