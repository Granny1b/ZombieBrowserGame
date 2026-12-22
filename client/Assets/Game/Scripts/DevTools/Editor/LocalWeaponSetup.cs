using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.Player;
using Game.Weapons;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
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

        /// <summary>Parts the starter weapons' models come with that those weapons do not have (substrings of child names).</summary>
        private static readonly string[] Unwanted = { "_Silencer_", "_Stock_01", "_Scope_" };

        /// <summary>A weapon the owner chose keeps its stock and silencer, but is not swung in its sheath.</summary>
        private static readonly string[] Covers = { "_Sheath" };

        private const string Tag = "[Local Weapons]";

        /// <summary>Goes up with every copy made, so an open preview knows that its model is old.</summary>
        public static int Changes { get; private set; }

        [MenuItem("Tools/Setup/Add Weapon Models To Local Registry", priority = 6)]
        public static void CreateFromMenu() => EditorTaskRunner.Run("Add Weapon Models", Create);

        /// <summary>Batch-mode entry point.</summary>
        public static void CreateFromCommandLine() => EditorTaskRunner.Run("Add Weapon Models", Create);

        private static void Create() => AddTo(LoadRegistry());

        private static AssetRegistry LoadRegistry()
        {
            LocalAssetBuildRules.RestoreAfterServerBuild();
            var registry = AssetDatabase.LoadAssetAtPath<AssetRegistry>(LocalAssetRegistrySetup.RegistryPath);
            if (registry == null)
            {
                throw new InvalidOperationException(
                    $"No {LocalAssetRegistrySetup.RegistryPath}: run Tools > Setup > Create Local Asset Registry.");
            }

            return registry;
        }

        /// <summary>
        /// Where the copy of a weapon's model goes. A weapon made by the owner has its own folder: two weapons can then use
        /// the same prefab with other moving parts, or two packs' prefabs of the same name.
        /// </summary>
        public static string CopyPath(string modelId, string prefabName) =>
            (WeaponVisualsGenerator.IsStarter(modelId) ? WeaponFolder : $"{WeaponFolder}/{modelId}") + $"/{prefabName}.prefab";

        /// <summary>
        /// Adds or refreshes every weapon whose model is on this PC. A missing one keeps its placeholder; one that cannot be
        /// made is named in the log and does not stop the others.
        /// </summary>
        internal static void AddTo(AssetRegistry registry)
        {
            var missing = new List<string>();
            var problems = new List<string>();
            var added = 0;
            foreach (var entry in WeaponVisualsGenerator.Ensure().Entries)
            {
                if (string.IsNullOrEmpty(entry.PrefabName))
                {
                    continue;
                }

                try
                {
                    if (Add(registry, entry))
                    {
                        added++;
                    }
                    else
                    {
                        missing.Add(entry.PrefabName);
                    }
                }
                catch (Exception e)
                {
                    problems.Add($"{entry.ModelId}: {e.Message}");
                }
            }

            LocalMotionSetup.AddTo(registry); // what the body does with them, recorded from the owner's clips
            Save(registry);
            Debug.Log($"{Tag} {added} weapon models in {WeaponFolder}" +
                      (missing.Count > 0 ? $"; not found (placeholder stays): {string.Join(", ", missing)}" : string.Empty) +
                      ". All of it is git-ignored.");
            if (problems.Count > 0)
            {
                Debug.LogError($"{Tag} {problems.Count} weapon model(s) could not be made:\n{string.Join("\n", problems)}");
            }
        }

        /// <summary>
        /// Makes or renews the copy of one weapon's model and puts it in the local registry. Returns null when it worked, else
        /// why not, in plain words.
        /// </summary>
        public static string Refresh(string modelId)
        {
            var entry = EntryOf(modelId);
            if (string.IsNullOrEmpty(entry.PrefabName))
            {
                return "This weapon has no model chosen yet.";
            }

            try
            {
                var registry = LoadRegistry();
                if (!Add(registry, entry))
                {
                    return $"The model {entry.PrefabName} is not on this computer.";
                }

                Save(registry);
                return null;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return e.Message;
            }
        }

        /// <summary>
        /// The copy of a weapon's own model was made with other numbers than the weapon has now: an Undo changes the numbers, not
        /// the copy. False when a new copy cannot be made on this PC anyway.
        /// </summary>
        public static bool IsOld(string modelId)
        {
            var entry = EntryOf(modelId);
            var registry = AssetDatabase.LoadAssetAtPath<AssetRegistry>(LocalAssetRegistrySetup.RegistryPath);
            if (string.IsNullOrEmpty(entry.PrefabName) || WeaponVisualsGenerator.IsStarter(modelId) || registry == null)
            {
                return false;
            }

            if (registry.TryGet(modelId, out var made) && made.Prefab != null &&
                AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(made.Prefab)) is var importer && importer != null && importer.userData == CopyNumbers(entry))
            {
                return false;
            }

            return LocalAssetRegistrySetup.PaidFolders().Count > 0 && FindSource(entry) != null;
        }

        private static WeaponVisualDefinition.Entry EntryOf(string modelId) =>
            Array.Find(WeaponVisualsGenerator.Ensure().Entries, e => e.ModelId == modelId && !string.IsNullOrEmpty(e.PrefabName));

        /// <summary>What a copy is made from, kept with the copy.</summary>
        public static string CopyNumbers(in WeaponVisualDefinition.Entry e) =>
            string.Join("|", e.PrefabName, e.PackName, e.ModelOffset.ToString("F4"), e.ModelEuler.ToString("F4"), e.SlideChild, e.BoltChild, e.MagazineChild);

        /// <summary>The prefab an entry names, in the owner's packs; null when it is not on this PC.</summary>
        public static GameObject FindSource(in WeaponVisualDefinition.Entry entry) =>
            LocalAssetRegistrySetup.FindByName<GameObject>(entry.PrefabName, "t:Prefab", ".prefab", entry.PackName);

        private static bool Add(AssetRegistry registry, in WeaponVisualDefinition.Entry entry)
        {
            var source = FindSource(entry);
            if (source == null)
            {
                return false;
            }

            var copy = SaveCopy(source, entry);
            var path = AssetDatabase.GetAssetPath(copy);
            var importer = AssetImporter.GetAtPath(path);
            var numbers = CopyNumbers(entry);
            if (importer.userData != numbers)
            {
                importer.userData = numbers;
                importer.SaveAndReimport();
                copy = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            }

            registry.Set(new AssetRegistry.Entry { Id = entry.ModelId, Prefab = copy, Scale = 1f });
            Changes++;
            return true;
        }

        private static void Save(AssetRegistry registry)
        {
            EditorUtility.SetDirty(registry);
            AssetDatabase.SaveAssets();
            AssetRegistry.ResetLocalOverrideCache();
        }

        /// <summary>
        /// What is in the way of using <paramref name="prefab"/> as a weapon, in plain words; empty when nothing is.
        /// <paramref name="parts"/> are the names of the moving parts (empty ones are skipped).
        /// </summary>
        public static List<string> Problems(GameObject prefab, params string[] parts)
        {
            if (prefab == null)
            {
                return new List<string> { "Choose a model first." };
            }

            var problems = ShapeProblems(prefab, parts);
            if (!LocalAssetRegistrySetup.IsPaidAsset(AssetDatabase.GetAssetPath(prefab)))
            {
                problems.Insert(0, $"{prefab.name} is not a model from one of your packs.");
            }

            return problems;
        }

        /// <summary><see cref="Problems"/> without asking where the model comes from.</summary>
        public static List<string> ShapeProblems(GameObject model, params string[] parts)
        {
            var problems = new List<string>();
            if (!Drawn(model.transform).Any())
            {
                problems.Add(model.GetComponentInChildren<SkinnedMeshRenderer>(true) != null
                    ? $"{model.name} bends like a body. A weapon must be made of stiff parts."
                    : $"{model.name} has nothing to show.");
                return problems;
            }

            var used = new HashSet<string>();
            foreach (var name in parts ?? Array.Empty<string>())
            {
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                var part = model.transform.Find(name);
                if (part == null || part.parent != model.transform)
                {
                    problems.Add($"{model.name} has no part called {name}.");
                }
                else if (!Drawn(part).Any())
                {
                    problems.Add($"The part {name} has nothing to show.");
                }
                else if (!used.Add(name))
                {
                    problems.Add($"The part {name} is used for two things. Choose another part for one of them.");
                }
            }

            return problems;
        }

        /// <summary>Every mesh the model draws. Works on a prefab that is not in a scene (nothing is "active" there).</summary>
        internal static IEnumerable<MeshFilter> Drawn(Transform root)
        {
            if (!root.gameObject.activeSelf)
            {
                yield break;
            }

            if (root.TryGetComponent<MeshFilter>(out var filter) && filter.sharedMesh != null &&
                root.TryGetComponent<MeshRenderer>(out var renderer) && renderer.enabled)
            {
                yield return filter;
            }

            for (var i = 0; i < root.childCount; i++)
            {
                foreach (var child in Drawn(root.GetChild(i)))
                {
                    yield return child;
                }
            }
        }

        /// <summary>The children of a source prefab that do not come along into the weapon's copy.</summary>
        internal static List<Transform> LeftOut(Transform model, string modelId)
        {
            var names = WeaponVisualsGenerator.IsStarter(modelId) ? Unwanted : Covers;
            return model.GetComponentsInChildren<Transform>(true).Where(t => t != model && Array.Exists(names, t.name.Contains)).ToList();
        }

        private static GameObject SaveCopy(GameObject source, in WeaponVisualDefinition.Entry entry)
        {
            var modelId = entry.ModelId;
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(source);
            var copy = new GameObject(source.name); // the file name is the key in WeaponVisuals.asset
            try
            {
                instance.transform.SetPositionAndRotation(entry.ModelOffset, Quaternion.Euler(entry.ModelEuler));
                PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                foreach (var t in LeftOut(instance.transform, modelId))
                {
                    if (t != null)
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
                        throw new InvalidOperationException($"{source.name} has no part called {name}.");
                    }
                }

                Show(copy, holder, Join(holder, instance.transform, Matrix4x4.identity, moving));
                var meshes = new List<Mesh>();
                foreach (var part in moving)
                {
                    var child = new GameObject(part.name);
                    child.transform.SetParent(copy.transform, false);
                    child.transform.SetPositionAndRotation(part.position, part.rotation);
                    var mesh = new Mesh { name = part.name };
                    Show(child, mesh, Join(mesh, part, child.transform.worldToLocalMatrix, new List<Transform>()));
                    meshes.Add(mesh);
                }

                if (moving.Count > 0)
                {
                    // Once more in one piece, for a weapon that is only carried or far away.
                    var whole = new GameObject(PlayerWeaponView.WholeChild);
                    whole.transform.SetParent(copy.transform, false);
                    var mesh = new Mesh { name = whole.name };
                    Show(whole, mesh, Join(mesh, instance.transform, Matrix4x4.identity, new List<Transform>()));
                    meshes.Add(mesh);
                    whole.SetActive(false);
                }

                // Everything fits: only now the copy of an earlier run is replaced, so a failed run leaves it working.
                var path = CopyPath(modelId, source.name);
                LocalAssetRegistrySetup.EnsureFolder(path.Substring(0, path.LastIndexOf('/')));
                var meshPath = path.Replace(".prefab", "_Meshes.asset");
                AssetDatabase.DeleteAsset(meshPath);
                AssetDatabase.CreateAsset(holder, meshPath);
                foreach (var mesh in meshes)
                {
                    AssetDatabase.AddObjectToAsset(mesh, meshPath);
                }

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

        /// <summary>
        /// Joins every mesh under <paramref name="root"/>, except the <paramref name="without"/> branches. Returns the
        /// materials: the mesh has one submesh, so one draw call, for each.
        /// </summary>
        /// <param name="toMesh">From the world to the new mesh's space.</param>
        public static List<Material> Join(Mesh mesh, Transform root, Matrix4x4 toMesh, List<Transform> without)
        {
            var materials = new List<Material>();
            var groups = new List<List<CombineInstance>>();
            var vertices = 0;
            foreach (var filter in Drawn(root))
            {
                if (without.Exists(w => filter.transform.IsChildOf(w)))
                {
                    continue;
                }

                var used = filter.GetComponent<MeshRenderer>().sharedMaterials;
                vertices += filter.sharedMesh.vertexCount;
                for (var i = 0; i < filter.sharedMesh.subMeshCount; i++)
                {
                    var material = used.Length == 0 ? null : used[Mathf.Min(i, used.Length - 1)];
                    var group = materials.IndexOf(material);
                    if (group < 0)
                    {
                        group = materials.Count;
                        materials.Add(material);
                        groups.Add(new List<CombineInstance>());
                    }

                    groups[group].Add(new CombineInstance
                    {
                        mesh = filter.sharedMesh, subMeshIndex = i,
                        transform = toMesh * filter.transform.localToWorldMatrix,
                    });
                }
            }

            if (groups.Count == 0)
            {
                throw new InvalidOperationException($"{root.name} has nothing to show without its moving parts.");
            }

            var format = vertices > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.indexFormat = format;
            if (groups.Count == 1)
            {
                mesh.CombineMeshes(groups[0].ToArray(), true, true);
            }
            else
            {
                // First each material's pieces into one, then those side by side.
                var pieces = groups.ConvertAll(_ => new Mesh { indexFormat = format });
                for (var i = 0; i < groups.Count; i++)
                {
                    pieces[i].CombineMeshes(groups[i].ToArray(), true, true);
                }

                mesh.CombineMeshes(pieces.ConvertAll(p => new CombineInstance { mesh = p }).ToArray(), false, false);
                pieces.ForEach(Object.DestroyImmediate);
            }

            mesh.UploadMeshData(false);
            return materials;
        }

        private static void Show(GameObject target, Mesh mesh, List<Material> materials)
        {
            target.AddComponent<MeshFilter>().sharedMesh = mesh;
            target.AddComponent<MeshRenderer>().sharedMaterials = materials.ToArray();
        }

        /// <summary>
        /// The corners of everything drawn under <paramref name="root"/>, and its triangles. Through a joined mesh, because the
        /// packs' own meshes may not be read directly.
        /// </summary>
        internal static Vector3[] Corners(Transform root, Matrix4x4 toMesh, List<Transform> without, out int[] triangles)
        {
            var mesh = new Mesh();
            try
            {
                Join(mesh, root, toMesh, without);
                triangles = mesh.triangles;
                return mesh.vertices;
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }
    }
}
