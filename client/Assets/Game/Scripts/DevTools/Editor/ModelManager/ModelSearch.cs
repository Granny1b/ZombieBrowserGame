using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.DevTools.Editor;
using Game.Zombies;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.DevTools.ModelManager
{
    /// <summary>One model (or picture, for icons) of the owner's packs that could stand in a place.</summary>
    public sealed class ModelCandidate
    {
        public string Name;
        public string Pack;
        public string Path;

        /// <summary>What the list can be narrowed to: the kind of weapon, or the folder of the pack.</summary>
        public string Category;

        public ModelChoices.Source Source => new ModelChoices.Source(Name, Pack);

        public Object Load() => AssetDatabase.LoadAssetAtPath<Object>(Path) is Texture2D ? AssetDatabase.LoadAssetAtPath<Sprite>(Path) : AssetDatabase.LoadAssetAtPath<GameObject>(Path);
    }

    /// <summary>Finds what the packs have for a place, by folders and names, without loading thousands of models.</summary>
    public static class ModelSearch
    {
        private static readonly (WeaponModelSetup.Kind Kind, string Name)[] WeaponKinds =
        {
            (WeaponModelSetup.Kind.Pistol, "Pistols"), (WeaponModelSetup.Kind.Smg, "Submachine guns"), (WeaponModelSetup.Kind.Rifle, "Rifles"),
            (WeaponModelSetup.Kind.Shotgun, "Shotguns"), (WeaponModelSetup.Kind.Sniper, "Sniper rifles"), (WeaponModelSetup.Kind.Melee, "Melee weapons"),
            (WeaponModelSetup.Kind.Other, "Other weapons"),
        };

        public static string CategoryOf(WeaponModelSetup.Kind kind) => WeaponKinds.First(k => k.Kind == kind).Name;

        /// <summary>Everything in the packs that is meant for such a place. Some of it may still not fit: <see cref="ModelRules.WhyNot"/>.</summary>
        public static List<ModelCandidate> For(ModelNeed need)
        {
            if (need == ModelNeed.LookOnly || LocalAssetRegistrySetup.PaidFolders().Count == 0)
            {
                return new List<ModelCandidate>();
            }

            if (need == ModelNeed.Weapon)
            {
                return WeaponModelSetup.Candidates().Select(c => new ModelCandidate { Name = c.Name, Pack = c.Pack, Path = c.Path, Category = CategoryOf(c.Kind) }).ToList();
            }

            var paths = Paths(need == ModelNeed.Icon ? "t:Sprite" : "t:Prefab").Where(p => Fits(need, p));
            if (need == ModelNeed.Zombie || need == ModelNeed.Soldier)
            {
                paths = WithModularZombie(paths.ToList());
            }

            return paths.Distinct().Select(p => new ModelCandidate
            {
                Name = Path.GetFileNameWithoutExtension(p), Pack = LocalAssetRegistrySetup.PackOf(p), Path = p, Category = FolderOf(p),
            }).OrderBy(c => c.Name, StringComparer.Ordinal).ThenBy(c => c.Pack, StringComparer.Ordinal).ToList();
        }

        private static IEnumerable<string> Paths(string filter) =>
            AssetDatabase.FindAssets(filter, LocalAssetRegistrySetup.PaidFolders().ToArray()).Select(AssetDatabase.GUIDToAssetPath);

        internal static List<string> PathsByName(string name, string filter, string extension) => LocalAssetRegistrySetup.PaidFolders().Count == 0
            ? new List<string>()
            : Paths($"{name} {filter}").Where(p => Path.GetFileName(p) == name + extension).Distinct().ToList();

        /// <summary>
        /// Asking every prefab of the packs takes half a minute the first time, so the answer is kept in Unity's Library folder
        /// until a prefab comes, goes or changes.
        /// </summary>
        private static List<string> WithModularZombie(List<string> paths)
        {
            const string file = "Library/ModelManager/zombies.txt";
            var state = new Hash128();
            foreach (var path in paths)
            {
                state.Append(path);
                state.Append(File.GetLastWriteTimeUtc(path).Ticks.ToString());
            }

            var kept = File.Exists(file) ? File.ReadAllLines(file) : Array.Empty<string>();
            if (kept.Length > 0 && kept[0] == state.ToString())
            {
                return kept.Skip(1).ToList();
            }

            var script = ScriptPath();
            var found = new List<string>();
            try
            {
                for (var i = 0; i < paths.Count; i++)
                {
                    if (i % 100 == 0)
                    {
                        EditorUtility.DisplayProgressBar("Looking for zombies in your packs", "Only the first time, and when a pack changed.", (float)i / paths.Count);
                    }

                    if (Array.IndexOf(AssetDatabase.GetDependencies(paths[i], false), script) >= 0)
                    {
                        found.Add(paths[i]);
                    }
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            Directory.CreateDirectory(Path.GetDirectoryName(file) ?? ".");
            File.WriteAllLines(file, found.Prepend(state.ToString()));
            return found;
        }

        private static string ScriptPath() => AssetDatabase.FindAssets(nameof(ModularZombie) + " t:MonoScript").Select(AssetDatabase.GUIDToAssetPath)
            .First(p => Path.GetFileNameWithoutExtension(p) == nameof(ModularZombie));

        /// <summary>By the names and folders the packs use.</summary>
        public static bool Fits(ModelNeed need, string path)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            bool Has(string part) => name.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
            bool In(string folder) => path.IndexOf("/" + folder + "/", StringComparison.OrdinalIgnoreCase) >= 0;
            switch (need)
            {
                case ModelNeed.Zombie:
                case ModelNeed.Soldier:
                    // The artist's lighter versions: the game takes them by itself for zombies far away.
                    return !System.Text.RegularExpressions.Regex.IsMatch(name, @"_LOD\d$");

                case ModelNeed.Player:
                case ModelNeed.Person:
                    return (Has("_Chr_") || Has("Character_")) && !Has("Attach") && !In("Attachments") && !Has("_Hands");

                case ModelNeed.Prop:
                    return name.StartsWith("SM_", StringComparison.Ordinal) && (Has("_Prop_") || Has("_Item_") || In("Props") || In("Items"));

                case ModelNeed.Glass:
                    return name.StartsWith("GZ_Window", StringComparison.Ordinal);

                case ModelNeed.Shatter:
                    return Has("FX_") && Has("Glass");

                case ModelNeed.Blood:
                    return name.StartsWith("FX_", StringComparison.Ordinal);

                case ModelNeed.Stain:
                    return Has("Decal") || Has("Stain") || Has("Splat") || Has("Blood") && !name.StartsWith("FX_", StringComparison.Ordinal);

                case ModelNeed.Icon:
                    return name.StartsWith("ICON_", StringComparison.Ordinal) && path.EndsWith(".png", StringComparison.OrdinalIgnoreCase);

                default:
                    return false;
            }
        }

        /// <summary>The first folder below the pack's folder of prefabs, which the packs name by what is in it.</summary>
        private static string FolderOf(string path)
        {
            foreach (var start in new[] { "/Prefabs/", "/Sprites/" })
            {
                var at = path.IndexOf(start, StringComparison.OrdinalIgnoreCase);
                if (at >= 0)
                {
                    var rest = path.Substring(at + start.Length);
                    var end = rest.IndexOf('/');
                    if (end > 0)
                    {
                        return rest.Substring(0, end).Replace('_', ' ');
                    }
                }
            }

            return Path.GetFileName(Path.GetDirectoryName(path));
        }

        /// <summary>Every word of the search is somewhere in the name.</summary>
        public static bool Matches(string name, string search) =>
            (search ?? string.Empty).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).All(w => Nice(name).IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);

        /// <summary>"SM_Prop_Example_01" is "Example 01" for the owner.</summary>
        public static string Nice(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return string.Empty;
            }

            foreach (var start in new[] { "ICON_", "SM_", "GZ_", "Wep_", "Prop_", "Chr_", "Char_", "Item_" })
            {
                if (name.StartsWith(start, StringComparison.Ordinal) && name.Length > start.Length)
                {
                    name = name.Substring(start.Length);
                }
            }

            return name.Replace('_', ' ');
        }

        /// <summary>"PolygonExample" is "Polygon Example".</summary>
        public static string NicePack(string pack) => string.IsNullOrEmpty(pack) ? "the game itself"
            : string.Concat(pack.Select((c, i) => i > 0 && char.IsUpper(c) && char.IsLower(pack[i - 1]) ? " " + c : c.ToString()));
    }
}
