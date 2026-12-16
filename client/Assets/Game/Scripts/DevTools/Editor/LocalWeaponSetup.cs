using System;
using System.Collections.Generic;
using Game.Core;
using Game.Player;
using Game.Weapons;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Maps the owner's weapon models in the git-ignored local registry override (the weapons' model ids), so
    /// <see cref="Game.Player.PlayerWeaponView"/> shows them on this PC. Writes only under <see cref="WeaponFolder"/>: per
    /// weapon a trimmed copy (no colliders, unwanted parts removed, everything that does not move joined into one mesh: a
    /// rifle is then 2-3 draw calls instead of 5, the revolver 2 instead of 11). The source is the prefab named in
    /// <c>WeaponVisuals.asset</c>, looked up by name in the paid folders; nothing committed references it.
    /// <c>Tools &gt; Setup &gt; Create Local Asset Registry</c> runs it too.
    /// </summary>
    public static class LocalWeaponSetup
    {
        public const string WeaponFolder = LocalAssetRegistrySetup.LocalFolder + "/Weapons";

        /// <summary>Parts a model comes with that the weapon does not have (substrings of child names).</summary>
        private static readonly string[] Unwanted = { "_Silencer_", "_Stock_01" };

        private const string Tag = "[Local Weapons]";

        [MenuItem("Tools/Setup/Add Weapon Models To Local Registry", priority = 6)]
        public static void CreateFromMenu() => EditorTaskRunner.Run("Add Weapon Models", Create);

        /// <summary>Batch-mode entry point.</summary>
        public static void CreateFromCommandLine() => EditorTaskRunner.Run("Add Weapon Models", Create);

        private static void Create()
        {
            LocalAssetBuildRules.RestoreAfterServerBuild();
            var registry = AssetDatabase.LoadAssetAtPath<AssetRegistry>(LocalAssetRegistrySetup.RegistryPath);
            if (registry == null)
            {
                throw new InvalidOperationException(
                    $"No {LocalAssetRegistrySetup.RegistryPath}: run Tools > Setup > Create Local Asset Registry.");
            }

            AddTo(registry);
        }

        /// <summary>Adds or refreshes every weapon whose model is on this PC. A missing one keeps its placeholder.</summary>
        internal static void AddTo(AssetRegistry registry)
        {
            LocalAssetRegistrySetup.EnsureFolder(WeaponFolder);
            var visuals = WeaponVisualsGenerator.Ensure();
            var missing = new List<string>();
            var added = 0;
            foreach (var entry in visuals.Entries)
            {
                if (string.IsNullOrEmpty(entry.PrefabName))
                {
                    continue;
                }

                var source = LocalAssetRegistrySetup.FindByName<GameObject>(entry.PrefabName, "t:Prefab", ".prefab");
                if (source == null)
                {
                    missing.Add(entry.PrefabName);
                    continue;
                }

                registry.Set(new AssetRegistry.Entry { Id = entry.ModelId, Prefab = SaveCopy(source, entry), Scale = 1f });
                added++;
            }

            LocalMotionSetup.AddTo(registry); // what the body does with them, recorded from the owner's clips
            EditorUtility.SetDirty(registry);
            AssetDatabase.SaveAssets();
            AssetRegistry.ResetLocalOverrideCache();
            Debug.Log($"{Tag} {added} weapon models in {WeaponFolder}" +
                      (missing.Count > 0 ? $"; not found (placeholder stays): {string.Join(", ", missing)}" : string.Empty) +
                      ". All of it is git-ignored.");
        }

        private static GameObject SaveCopy(GameObject source, in WeaponVisualDefinition.Entry entry)
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(source);
            var copy = new GameObject(source.name); // the file name is the key in WeaponVisuals.asset
            try
            {
                instance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                foreach (var t in instance.GetComponentsInChildren<Transform>(true))
                {
                    if (t != null && t != instance.transform && Array.Exists(Unwanted, u => t.name.Contains(u)))
                    {
                        Object.DestroyImmediate(t.gameObject);
                    }
                }

                var holder = new Mesh { name = source.name };
                var moving = new List<Transform>();
                foreach (var name in new[] { entry.SlideChild, entry.BoltChild, entry.MagazineChild })
                {
                    var part = string.IsNullOrEmpty(name) ? null : instance.transform.Find(name);
                    if (part != null)
                    {
                        moving.Add(part);
                    }
                    else if (!string.IsNullOrEmpty(name))
                    {
                        throw new InvalidOperationException($"{source.name} has no part '{name}' (WeaponVisuals.asset).");
                    }
                }

                Join(holder, instance.transform, instance.transform, moving, copy);
                var meshes = new List<Mesh>();
                foreach (var part in moving)
                {
                    var child = new GameObject(part.name);
                    child.transform.SetParent(copy.transform, false);
                    child.transform.SetPositionAndRotation(part.position, part.rotation);
                    var mesh = new Mesh { name = part.name };
                    Join(mesh, part, part, new List<Transform>(), child);
                    meshes.Add(mesh);
                }

                if (moving.Count > 0)
                {
                    // Once more in one piece, for a weapon that is only carried or far away.
                    var whole = new GameObject(PlayerWeaponView.WholeChild);
                    whole.transform.SetParent(copy.transform, false);
                    var mesh = new Mesh { name = whole.name };
                    Join(mesh, instance.transform, instance.transform, new List<Transform>(), whole);
                    meshes.Add(mesh);
                    whole.SetActive(false);
                }

                // Everything fits: only now the copy of an earlier run is replaced, so a failed run leaves it working.
                var meshPath = $"{WeaponFolder}/{source.name}_Meshes.asset";
                AssetDatabase.DeleteAsset(meshPath);
                AssetDatabase.CreateAsset(holder, meshPath);
                foreach (var mesh in meshes)
                {
                    AssetDatabase.AddObjectToAsset(mesh, meshPath);
                }

                var path = $"{WeaponFolder}/{source.name}.prefab";
                var prefab = PrefabUtility.SaveAsPrefabAsset(copy, path, out var saved);
                if (!saved || prefab == null)
                {
                    throw new InvalidOperationException($"Could not save {path}.");
                }

                return prefab;
            }
            finally
            {
                Object.DestroyImmediate(instance);
                Object.DestroyImmediate(copy);
            }
        }

        /// <summary>Joins every mesh under <paramref name="root"/>, except the <paramref name="without"/> branches, in <paramref name="space"/>.</summary>
        private static void Join(Mesh mesh, Transform root, Transform space, List<Transform> without, GameObject target)
        {
            var parts = new List<CombineInstance>();
            Material material = null;
            foreach (var filter in root.GetComponentsInChildren<MeshFilter>())
            {
                if (filter.sharedMesh == null || without.Exists(w => filter.transform.IsChildOf(w)) ||
                    !filter.TryGetComponent<MeshRenderer>(out var renderer) || !renderer.enabled)
                {
                    continue;
                }

                if (material == null)
                {
                    material = renderer.sharedMaterial;
                }
                else if (material != renderer.sharedMaterial)
                {
                    throw new InvalidOperationException($"{root.name}: '{filter.name}' has another material; parts can only be joined with one.");
                }

                for (var i = 0; i < filter.sharedMesh.subMeshCount; i++)
                {
                    parts.Add(new CombineInstance
                    {
                        mesh = filter.sharedMesh, subMeshIndex = i,
                        transform = space.worldToLocalMatrix * filter.transform.localToWorldMatrix,
                    });
                }
            }

            mesh.CombineMeshes(parts.ToArray(), true, true);
            mesh.UploadMeshData(false);
            target.AddComponent<MeshFilter>().sharedMesh = mesh;
            target.AddComponent<MeshRenderer>().sharedMaterial = material;
        }
    }
}
