using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Core;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Object = UnityEngine.Object;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Smaller pictures for the browser build, and only for it (ADR 008, addition of 2026-12-24). A picture of a material that is
    /// larger than <see cref="Largest"/> gets a smaller copy in the git-ignored local folder; the packs are not touched. In the
    /// scene <see cref="WebSceneProcessor"/> puts the copies in. What comes through the local registry has no scene, so for the
    /// time of the build that registry is replaced by a copy, which has copies of every prefab and material that shows such a
    /// picture. <see cref="LocalAssetBuildRules.RestoreAfterServerBuild"/> puts everything back, also after a crash.
    /// </summary>
    public static class WebTextures
    {
        /// <summary>The longest side of a picture in a browser build, and of a normal map or glow that was larger than that.</summary>
        public const int Largest = 2048, LargestDetail = 1024;

        private const string Folder = LocalAssetRegistrySetup.LocalFolder + "/Web";

        /// <summary>The smaller pictures. They stay, so the next build does not make them again.</summary>
        private const string Pictures = Folder + "/Textures";

        /// <summary>The registry's copy. Exists only while a browser build runs.</summary>
        public const string BuildFolder = Folder + "/Build";

        /// <summary>Path of a picture that is too large, path of its smaller copy.</summary>
        private static readonly Dictionary<string, string> Copies = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Call before a browser build of <paramref name="scenes"/>; dispose what it returns after it. May be null.</summary>
        public static IDisposable Prepare(string[] scenes)
        {
            Copies.Clear();
            const string registry = LocalAssetRegistrySetup.RegistryPath;
            var hasRegistry = File.Exists(registry);
            foreach (var picture in TooLarge(AssetDatabase.GetDependencies(hasRegistry ? scenes.Append(registry).ToArray() : scenes, true)))
            {
                Copies.Add(picture.Key, SmallCopy(picture.Key, picture.Value));
            }

            if (!hasRegistry)
            {
                return null;
            }

            var between = Between(registry, path => CanCopy(path) ? AssetDatabase.GetDependencies(path, false) : Array.Empty<string>(), Copies.ContainsKey);
            if (between.Count == 0)
            {
                return null;
            }

            var guids = new Dictionary<string, string>(StringComparer.Ordinal);
            var pictures = new HashSet<string>(StringComparer.Ordinal);
            foreach (var path in between)
            {
                var guid = AssetDatabase.AssetPathToGUID(path);
                guids.Add(guid, Hash128.Compute(guid + " for the browser").ToString()); // the same in every build
                pictures.UnionWith(AssetDatabase.GetDependencies(path, false).Where(Copies.ContainsKey));
            }

            foreach (var copy in Copies)
            {
                guids.Add(AssetDatabase.AssetPathToGUID(copy.Key), AssetDatabase.AssetPathToGUID(copy.Value));
            }

            var back = LocalAssetBuildRules.MoveAside("the browser build, which gets a copy with smaller pictures");
            try
            {
                CopyRegistry(between, guids);
            }
            catch
            {
                back.Dispose();
                throw;
            }

            Debug.Log($"[Browser build] registry: {Saved(pictures)}; {between.Count} prefabs, materials and lists copied for this build");
            return back;
        }

        /// <summary>
        /// The pictures of the materials among <paramref name="paths"/> that are larger than <see cref="Largest"/>, with the
        /// size they may have. One that is colour anywhere counts as colour.
        /// </summary>
        private static Dictionary<string, int> TooLarge(IEnumerable<string> paths)
        {
            var found = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var path in paths.Where(p => p.EndsWith(".mat", StringComparison.OrdinalIgnoreCase)))
            {
                var material = AssetDatabase.LoadAssetAtPath<Material>(path);
                foreach (var name in material != null ? material.GetTexturePropertyNames() : Array.Empty<string>())
                {
                    var picture = material.GetTexture(name) as Texture2D;
                    var at = picture != null && Side(picture) > Largest ? AssetDatabase.GetAssetPath(picture) : null;
                    if (at != null && AssetImporter.GetAtPath(at) is TextureImporter)
                    {
                        found[at] = Mathf.Max(LimitFor(name), found.TryGetValue(at, out var before) ? before : 0);
                    }
                }
            }

            return found;
        }

        /// <summary>How large a picture may be that a material uses under this name.</summary>
        public static int LimitFor(string property) =>
            property.Contains("Normal") || property.Contains("Bump") || property.Contains("Emissi") ? LargestDetail : Largest;

        private static int Side(Texture picture) => Mathf.Max(picture.width, picture.height);

        private static string SmallCopy(string path, int limit)
        {
            var guid = AssetDatabase.AssetPathToGUID(path);
            var name = guid + "_" + Path.GetFileName(path);
            // A map's own size pass may have a copy under the same name: one picture for both is one less on the graphics card.
            foreach (var other in AssetDatabase.FindAssets(guid + " t:Texture2D").Select(AssetDatabase.GUIDToAssetPath))
            {
                if (Path.GetFileName(other) == name && !other.StartsWith(Folder + "/", StringComparison.Ordinal) &&
                    new FileInfo(other).Length == new FileInfo(path).Length && Side(AssetDatabase.LoadAssetAtPath<Texture2D>(other)) == limit)
                {
                    return other;
                }
            }

            var copy = Pictures + "/" + name;
            var key = $"WebTextures-1-{AssetDatabase.GetAssetDependencyHash(path)}-{limit}";
            var importer = AssetImporter.GetAtPath(copy) as TextureImporter;
            if (importer == null || importer.userData != key)
            {
                LocalAssetRegistrySetup.EnsureFolder(Pictures);
                if (importer != null)
                {
                    AssetDatabase.DeleteAsset(copy);
                }

                if (!AssetDatabase.CopyAsset(path, copy))
                {
                    throw new IOException($"Could not copy {path} to {copy}.");
                }

                importer = (TextureImporter)AssetImporter.GetAtPath(copy);
                importer.maxTextureSize = limit; // everything else stays as the original has it
                var web = importer.GetPlatformTextureSettings("WebGL");
                if (web.overridden)
                {
                    web.maxTextureSize = Mathf.Min(web.maxTextureSize, limit);
                    importer.SetPlatformTextureSettings(web);
                }

                importer.userData = key;
                importer.SaveAndReimport();
            }

            var made = AssetDatabase.LoadAssetAtPath<Texture2D>(copy);
            return made != null && Side(made) <= limit ? copy : throw new BuildFailedException($"{copy} did not become smaller.");
        }

        // ---------------------------------------------------------------- the registry

        private static bool CanCopy(string path) =>
            path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase);

        /// <summary>What lies on a way from <paramref name="root"/> to an end, the root included. Empty when no way leads to one.</summary>
        public static List<string> Between(string root, Func<string, IEnumerable<string>> uses, Func<string, bool> isEnd)
        {
            var usedBy = new Dictionary<string, List<string>>(StringComparer.Ordinal) { [root] = new List<string>() };
            var open = new Queue<string>();
            var ends = new List<string>();
            open.Enqueue(root);
            while (open.Count > 0)
            {
                var user = open.Dequeue();
                foreach (var used in uses(user))
                {
                    if (!usedBy.TryGetValue(used, out var users))
                    {
                        usedBy.Add(used, users = new List<string>());
                        if (isEnd(used))
                        {
                            ends.Add(used);
                        }
                        else
                        {
                            open.Enqueue(used);
                        }
                    }

                    users.Add(user);
                }
            }

            var between = new HashSet<string>(StringComparer.Ordinal);
            ends.ForEach(open.Enqueue);
            while (open.Count > 0)
            {
                foreach (var user in usedBy[open.Dequeue()].Where(between.Add))
                {
                    open.Enqueue(user);
                }
            }

            return between.OrderBy(path => path, StringComparer.Ordinal).ToList();
        }

        /// <summary>The same file with other references. Unity's text files name everything they use by its GUID.</summary>
        public static string WithGuids(string text, IReadOnlyDictionary<string, string> guids) =>
            Regex.Replace(text, "guid: ([0-9a-f]{32})", m => guids.TryGetValue(m.Groups[1].Value, out var other) ? "guid: " + other : m.Value);

        /// <summary>Copies the files with their GUIDs changed. The registry itself lies in the folder that was moved aside.</summary>
        private static void CopyRegistry(List<string> paths, Dictionary<string, string> guids)
        {
            const string registry = LocalAssetRegistrySetup.RegistryPath;
            var aside = LocalAssetBuildRules.ExcludedFolder + "/" + Path.GetFileName(registry);
            var resources = BuildFolder + "/Resources";
            var files = new List<string>();
            foreach (var path in paths)
            {
                var from = path == registry ? aside : path;
                var text = File.ReadAllText(from);
                if (!text.StartsWith("%YAML", StringComparison.Ordinal))
                {
                    throw new BuildFailedException($"{from} is not a text file, so the browser build cannot give it smaller pictures.");
                }

                // A folder each: Unity wants the name of the file to stay the name of what is in it.
                var folder = path == registry ? resources : BuildFolder + "/" + AssetDatabase.AssetPathToGUID(from);
                LocalAssetRegistrySetup.EnsureFolder(folder);
                var to = folder + "/" + Path.GetFileName(path);
                File.WriteAllText(to, WithGuids(text, guids));
                File.WriteAllText(to + ".meta", WithGuids(File.ReadAllText(from + ".meta"), guids));
                files.Add(to);
            }

            AssetDatabase.StartAssetEditing();
            try
            {
                files.ForEach(file => AssetDatabase.ImportAsset(file, ImportAssetOptions.ForceSynchronousImport));
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }

            var before = AssetDatabase.LoadAssetAtPath<AssetRegistry>(aside);
            var after = AssetDatabase.LoadAssetAtPath<AssetRegistry>(resources + "/" + Path.GetFileName(registry));
            if (before == null || after == null || !SameLooks(before, after))
            {
                throw new BuildFailedException("The registry's copy for the browser build is not complete.");
            }
        }

        /// <summary>Whether both have the same ids with something behind the same ones.</summary>
        public static bool SameLooks(AssetRegistry a, AssetRegistry b) => a.Entries.Count == b.Entries.Count && a.Entries.Zip(b.Entries,
            (x, y) => x.Id == y.Id && x.Prefab != null == (y.Prefab != null) && x.Data != null == (y.Data != null)).All(same => same);

        // ---------------------------------------------------------------- the scene

        /// <summary>Gives every renderer below <paramref name="roots"/> the smaller pictures. Returns what to write in the log.</summary>
        internal static string UseIn(IEnumerable<GameObject> roots)
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            UseIn(roots, picture =>
            {
                var path = AssetDatabase.GetAssetPath(picture);
                if (!Copies.TryGetValue(path, out var copy))
                {
                    return picture;
                }

                used.Add(path);
                return AssetDatabase.LoadAssetAtPath<Texture2D>(copy);
            });
            return Saved(used);
        }

        /// <summary>The materials themselves stay as they are: a renderer gets a copy of one that needs another picture.</summary>
        public static void UseIn(IEnumerable<GameObject> roots, Func<Texture, Texture> small)
        {
            var copies = new Dictionary<Material, Material>();
            foreach (var renderer in roots.SelectMany(r => r.GetComponentsInChildren<Renderer>(true)))
            {
                var before = renderer.sharedMaterials;
                var after = before.Select(Small).ToArray();
                if (!before.SequenceEqual(after))
                {
                    renderer.sharedMaterials = after;
                }
            }

            Material Small(Material material)
            {
                if (material == null)
                {
                    return material;
                }

                if (copies.TryGetValue(material, out var copy))
                {
                    return copy;
                }

                copy = material;
                foreach (var name in material.GetTexturePropertyNames())
                {
                    var picture = material.GetTexture(name);
                    var other = picture != null ? small(picture) : picture;
                    if (other == picture)
                    {
                        continue;
                    }

                    copy = copy == material ? new Material(material) { name = material.name } : copy;
                    copy.SetTexture(name, other);
                }

                return copies[material] = copy;
            }
        }

        private static string Saved(ICollection<string> pictures)
        {
            long before = 0, after = 0;
            foreach (var path in pictures)
            {
                before += Bytes(AssetDatabase.LoadAssetAtPath<Texture2D>(path));
                after += Bytes(AssetDatabase.LoadAssetAtPath<Texture2D>(Copies[path]));
            }

            return $"{pictures.Count} pictures smaller, {before / 1048576f:0.0} -> {after / 1048576f:0.0} MB on the graphics card" +
                   (pictures.Count > 0 ? $" ({string.Join(", ", pictures.Select(Path.GetFileNameWithoutExtension))})" : string.Empty);
        }

        private static long Bytes(Texture2D picture) => GraphicsFormatUtility.ComputeMipChainSize(picture.width, picture.height, picture.format, picture.mipmapCount);

        // ---------------------------------------------------------------- after the build

        /// <summary>Warns about every picture in a browser build that is still larger than <see cref="Largest"/>.</summary>
        internal static void Check(BuildReport report, string tag)
        {
            var large = report.packedAssets.SelectMany(f => f.contents).Where(c => c.type == typeof(Texture2D) && !string.IsNullOrEmpty(c.sourceAssetPath))
                .GroupBy(c => c.sourceAssetPath).Where(g => IsLarge(g.Key))
                .Select(g => $"{g.Key} ({g.Sum(c => (long)c.packedSize) / 1048576f:0.0} MB)").ToList();
            if (large.Count > 0)
            {
                Debug.LogWarning($"{tag} {large.Count} picture(s) larger than {Largest} are in this browser build (ADR 008): {string.Join(", ", large)}");
            }
            else
            {
                Debug.Log($"{tag} no picture is larger than {Largest}");
            }
        }

        private static bool IsLarge(string path) => AssetDatabase.LoadAllAssetsAtPath(path).OfType<Texture2D>().Any(t => Side(t) > Largest);
    }
}
