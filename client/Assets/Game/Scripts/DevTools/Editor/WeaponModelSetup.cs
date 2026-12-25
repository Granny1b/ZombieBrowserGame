using System;
using System.Collections.Generic;
using System.Linq;
using Game.Weapons;
using UnityEditor;
using UnityEngine;
using Entry = Game.Weapons.WeaponVisualDefinition.Entry;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Gives a weapon made in the Weapon Creator its own model from the owner's packs (ADR 012 E6). Everything the game needs
    /// to know about the model is guessed from its shape and the names of its parts, starting from the numbers of a weapon
    /// that already works, so that a new model is usable at once and only has to be fine-tuned. Writes names and numbers into
    /// <c>WeaponVisuals.asset</c>; the model's copy and its icon are made by the local setup tools.
    /// </summary>
    public static class WeaponModelSetup
    {
        public enum Kind
        {
            Pistol,
            Smg,
            Rifle,
            Shotgun,
            Sniper,
            Melee,
            Other,
        }

        /// <summary>A weapon prefab of one of the owner's packs.</summary>
        public sealed class Candidate
        {
            public string Name;
            public string Pack;
            public string Path;
            public Kind Kind;

            public GameObject Load() => AssetDatabase.LoadAssetAtPath<GameObject>(Path);
        }

        /// <summary>Names of the moving parts (children directly under the model); empty = it has none.</summary>
        public struct Parts
        {
            public string Slide;
            public string Bolt;
            public string Magazine;
        }

        /// <summary>What <see cref="Choose"/> did, in plain words.</summary>
        public sealed class Result
        {
            public bool Done;

            /// <summary>Why nothing was changed.</summary>
            public List<string> Problems = new List<string>();

            /// <summary>What the owner should look at or know.</summary>
            public List<string> Notes = new List<string>();
        }

        // ------------------------------------------------------------------ the list to choose from

        private const string WeaponsFolder = "/Prefabs/Weapons/";

        /// <summary>The first that is found in the name wins; what is not named here is <see cref="Kind.Other"/>.</summary>
        private static readonly (Kind Kind, string[] Words)[] KindWords =
        {
            (Kind.Other, new[]
            {
                "Grenade", "Bomb", "Flashbang", "Molotov", "Claymore", "Launcher", "RPG", "Rocket", "Flame", "Flare", "Nailgun", "Minigun", "SpearGun",
                "CrossBow", "Shield", "ChainSaw", "Trimmer", "Cross_",
            }),
            (Kind.Shotgun, new[] { "Shotgun" }),
            (Kind.Sniper, new[] { "Sniper", "HuntingRifle" }),
            (Kind.Smg, new[] { "SubM", "SMG" }),
            (Kind.Rifle, new[] { "Wep_Revolver_02" }), // a long gun with a stock
            (Kind.Pistol, new[] { "Pistol", "Revolver" }),
            (Kind.Rifle, new[] { "Rifle", "MachineGun", "Preset_", "Hybrid" }),
            (Kind.Melee, new[]
            {
                "Melee", "Knife", "Machete", "Sword", "Katana", "Axe", "axe", "Hatchet", "Bat", "Hammer", "Wrench", "Spade", "Pipe", "Crowbar", "Club",
                "Plank", "Butcher", "Crutch",
            }),
        };

        /// <summary>Loose pieces that lie between the weapons.</summary>
        private static readonly string[] Pieces = { "_Scope_", "_Rocket_Seperate", "Launcher_MIssile", "SpearGun_Spear", "_Veh_" };

        /// <summary>Every complete weapon in the owner's packs, by kind and name. Empty without the packs.</summary>
        public static List<Candidate> Candidates()
        {
            var found = new List<Candidate>();
            var folders = LocalAssetRegistrySetup.PaidFolders();
            if (folders.Count == 0)
            {
                return found;
            }

            foreach (var guid in AssetDatabase.FindAssets("t:Prefab", folders.ToArray()))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (IsCandidate(path))
                {
                    var name = System.IO.Path.GetFileNameWithoutExtension(path);
                    found.Add(new Candidate { Name = name, Pack = LocalAssetRegistrySetup.PackOf(path), Path = path, Kind = KindOf(name) });
                }
            }

            return found.OrderBy(c => c.Kind).ThenBy(c => c.Name, StringComparer.Ordinal).ThenBy(c => c.Pack, StringComparer.Ordinal).ToList();
        }

        /// <summary>True for a weapon one can hold: not the parts to build one from, nor the guns of vehicles.</summary>
        public static bool IsCandidate(string path)
        {
            var at = path.IndexOf(WeaponsFolder, StringComparison.Ordinal);
            if (at < 0)
            {
                return false;
            }

            var rest = path.Substring(at + WeaponsFolder.Length);
            var name = System.IO.Path.GetFileNameWithoutExtension(path);
            return name.StartsWith("SM_", StringComparison.Ordinal) && !rest.StartsWith("Modular/", StringComparison.Ordinal) &&
                   !rest.StartsWith("Weapons/", StringComparison.Ordinal) && !Array.Exists(Pieces, name.Contains);
        }

        public static Kind KindOf(string prefabName)
        {
            foreach (var (kind, words) in KindWords)
            {
                if (Array.Exists(words, prefabName.Contains))
                {
                    return kind;
                }
            }

            return Kind.Other;
        }

        // ------------------------------------------------------------------ guesses from a model

        /// <summary>The moving parts by the last word of the children's names. The owner can choose others.</summary>
        public static Parts GuessParts(GameObject prefab)
        {
            var parts = new Parts { Slide = string.Empty, Bolt = string.Empty, Magazine = string.Empty };
            int bestSlide = int.MaxValue, bestBolt = int.MaxValue, bestMagazine = int.MaxValue;
            var shotgun = KindOf(prefab.name) == Kind.Shotgun;
            for (var i = 0; i < prefab.transform.childCount; i++)
            {
                var child = prefab.transform.GetChild(i);
                if (!LocalWeaponSetup.Drawn(child).Any())
                {
                    continue;
                }

                var words = Words(child.name);
                var last = words.LastOrDefault();
                var before = words.Count > 1 ? words[words.Count - 2] : string.Empty;
                if (before == "trigger")
                {
                    continue; // the bolt of a trigger
                }

                Take(ref parts.Slide, ref bestSlide, child.name, last == "slide" ? 0 : -1);
                Take(ref parts.Bolt, ref bestBolt, child.name, IsLever(child.name, shotgun) ? 1 : last == "bolt" ? 0 : -1);
                Take(ref parts.Magazine, ref bestMagazine, child.name,
                    last == "spin" && before != "cylinder" ? -1 : Array.IndexOf(MagazineWords, last));
            }

            return parts;
        }

        /// <summary>The best first: a revolver has both a frame and what turns in it.</summary>
        private static readonly string[] MagazineWords = { "spin", "cylinderflip", "magazine", "mag", "cylinder" };

        private static void Take(ref string part, ref int best, string name, int rank)
        {
            if (rank >= 0 && rank < best)
            {
                part = name;
                best = rank;
            }
        }

        /// <summary>The words of a name, lower case, without the numbers.</summary>
        private static List<string> Words(string name) =>
            (name ?? string.Empty).ToLowerInvariant().Split(new[] { '_', ' ' }, StringSplitOptions.RemoveEmptyEntries).Where(w => !w.All(char.IsDigit)).ToList();

        /// <summary>A lever swings down. What a pack calls a handle is one on a shotgun; on a rifle it is for carrying.</summary>
        private static bool IsLever(string name, bool shotgun)
        {
            var last = Words(name).LastOrDefault();
            return last == "lever" || last == "leaver" || shotgun && last == "handle";
        }

        private static bool IsCylinder(string name) => name.IndexOf("cylinder", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>Where the barrel ends: the middle of the model's foremost edge.</summary>
        public static Vector3 GuessMuzzle(GameObject prefab) => new Shape(prefab, Vector3.zero, Vector3.zero).Muzzle();

        /// <summary>The model as it will be held: its corners in the weapon's space.</summary>
        private sealed class Shape
        {
            private readonly Transform _model;
            private readonly Matrix4x4 _place;
            private readonly Vector3[] _corners;
            private readonly int[] _triangles;

            public Bounds Bounds { get; }

            public Shape(GameObject prefab, Vector3 offset, Vector3 euler)
            {
                _model = prefab.transform;
                _place = Matrix4x4.TRS(offset, Quaternion.Euler(euler), Vector3.one) * Matrix4x4.TRS(_model.position, _model.rotation, Vector3.one).inverse;
                _corners = LocalWeaponSetup.Corners(_model, _place, LocalWeaponSetup.LeftOut(_model, null), out _triangles);
                Bounds = GeometryUtility.CalculateBounds(_corners, Matrix4x4.identity);
            }

            public Bounds Part(string name) => GeometryUtility.CalculateBounds(
                LocalWeaponSetup.Corners(_model.Find(name), _place, new List<Transform>(), out _), Matrix4x4.identity);

            public Vector3 Muzzle()
            {
                var front = _corners.Where(c => c.z > Bounds.max.z - 0.01f).Select(c => c.y).ToList();
                return Round(new Vector3(0f, (front.Min() + front.Max()) * 0.5f, Bounds.max.z));
            }

            /// <summary>The height of the lowest surface right above a point below the weapon, in its middle plane; null = air.</summary>
            public float? Underside(float z)
            {
                float? lowest = null;
                for (var i = 0; i < _triangles.Length; i += 3)
                {
                    Vector3 a = _corners[_triangles[i]], b = _corners[_triangles[i + 1]], c = _corners[_triangles[i + 2]];
                    var area = (b.z - c.z) * (a.x - c.x) + (c.x - b.x) * (a.z - c.z);
                    if (Mathf.Abs(area) < 1e-9f)
                    {
                        continue;
                    }

                    var u = ((b.z - c.z) * -c.x + (c.x - b.x) * (z - c.z)) / area;
                    var v = ((c.z - a.z) * -c.x + (a.x - c.x) * (z - c.z)) / area;
                    if (u >= 0f && v >= 0f && u + v <= 1f)
                    {
                        var y = u * a.y + v * b.y + (1f - u - v) * c.y;
                        lowest = lowest.HasValue ? Mathf.Min(lowest.Value, y) : y;
                    }
                }

                return lowest;
            }
        }

        private static Vector3 Round(Vector3 v) => new Vector3(Round(v.x), Round(v.y), Round(v.z));

        private static float Round(float metres) => Mathf.Round(metres * 1000f) / 1000f;

        /// <summary>Two hands need this much length, metres; a shorter melee weapon is held in one.</summary>
        private const float TwoHandLength = 0.7f;

        /// <summary>
        /// The numbers for a new model: those of a weapon that works, with the model's own name and parts, and everything that
        /// depends on its shape measured. Public for the tests.
        /// </summary>
        public static Entry Adapt(Entry from, string modelId, GameObject prefab, string pack, in Parts parts, List<string> notes)
        {
            var e = from;
            e.ModelId = modelId;
            e.PrefabName = prefab.name;
            e.PackName = pack ?? string.Empty;
            e.ModelOffset = Vector3.zero;
            e.ModelEuler = Vector3.zero;

            var melee = e.Hold == WeaponHold.TwoHandedMelee;
            var shape = new Shape(prefab, Vector3.zero, Vector3.zero);
            if (melee && shape.Bounds.size.y > shape.Bounds.size.z)
            {
                // It stands upright in its pack. One with its blade to the side is turned as well, so that the blade hangs down.
                e.ModelEuler = shape.Bounds.size.x < 1.5f * shape.Bounds.size.z ? new Vector3(90f, 0f, 0f)
                    : shape.Bounds.center.x >= 0f ? new Vector3(0f, -90f, -90f)
                    : new Vector3(0f, 90f, 90f);
                shape = new Shape(prefab, Vector3.zero, e.ModelEuler);
                notes.Add("This model stands upright in its pack, so it was laid down. Look which way the blade points.");
            }

            e.ModelOffset = melee ? MeleeOffset(ref e, shape.Bounds, notes) : GunOffset(from, shape.Bounds, notes);
            shape = new Shape(prefab, e.ModelOffset, e.ModelEuler);
            if (melee)
            {
                return e;
            }

            e.MuzzlePosition = shape.Muzzle();
            if (e.Hold != WeaponHold.Pistol && e.HasSupportHand && from.MuzzlePosition.z > 0.01f)
            {
                // The same share of the way to the muzzle, right under the fore-end.
                var z = Round(from.SupportHandPosition.z * e.MuzzlePosition.z / from.MuzzlePosition.z);
                e.SupportHandPosition = new Vector3(from.SupportHandPosition.x, Round(shape.Underside(z) ?? from.SupportHandPosition.y), z);
            }

            SetAction(ref e, from, shape, parts);
            SetMagazine(ref e, from, shape, parts);
            return e;
        }

        /// <summary>Melee weapons that are held with the hands wide apart, as the fire axe is.</summary>
        private static readonly string[] LongHandles = { "Axe", "axe", "Spade", "Shovel", "Hammer", "hammer", "Spear" };

        /// <summary>From palm to palm on a sword or a bat, in metres.</summary>
        private const float HandsApart = 0.11f;

        /// <summary>The same on a long handle, as on the fire axe.</summary>
        private const float HandsWideApart = 0.34f;

        private static Vector3 MeleeOffset(ref Entry e, Bounds bounds, List<string> notes)
        {
            if (bounds.size.z < TwoHandLength)
            {
                if (e.HasSupportHand)
                {
                    e.HasSupportHand = false;
                    notes.Add("This weapon is short, so it is held in one hand.");
                }

                // The packs' short weapons have their zero point in the handle, but for some it is the end or the middle.
                var handle = bounds.min.z > -0.03f || Mathf.Abs(bounds.center.z) < 0.05f * bounds.size.z ? bounds.min.z + 0.06f : 0f;
                return new Vector3(0f, 0f, Round(e.GripPosition.z - handle));
            }

            var isLong = Array.Exists(LongHandles, e.PrefabName.Contains);
            if (e.HasSupportHand && isLong && e.GripPosition.z - e.SupportHandPosition.z < HandsWideApart / 2f)
            {
                e.SupportHandPosition.z = Round(e.GripPosition.z - HandsWideApart); // the example was a sword
            }

            if (e.HasSupportHand && !isLong)
            {
                // Both hands at the lower end: further up is the blade.
                e.SupportHandPosition.z = Round(Mathf.Max(e.SupportHandPosition.z, e.GripPosition.z - HandsApart));
                return new Vector3(0f, 0f, Round(e.SupportHandPosition.z - 0.06f - bounds.min.z));
            }

            var end = e.HasSupportHand ? e.SupportHandPosition.z : e.GripPosition.z;
            return bounds.min.z < end - 0.04f ? Vector3.zero : new Vector3(0f, 0f, Round(end - 0.06f - bounds.min.z));
        }

        /// <summary>
        /// The packs' guns have their zero point at the top of the grip, where our numbers expect it. One that clearly has not
        /// is moved so that the likely place of its grip comes there.
        /// </summary>
        private static Vector3 GunOffset(in Entry from, Bounds bounds, List<string> notes)
        {
            var share = -bounds.min.z / Mathf.Max(bounds.size.z, 0.01f);
            if (share > 0f && share < 0.7f && bounds.min.y < 0f && bounds.max.y > 0f)
            {
                return Vector3.zero;
            }

            notes.Add("The place of the grip is a guess. Look at the right hand and move the model if it is wrong.");
            var z = bounds.min.z + bounds.size.z * (from.Hold == WeaponHold.Rifle ? 0.28f : 0.2f);
            var x = Mathf.Abs(bounds.center.x) > 0.03f ? bounds.center.x : 0f; // a handle on one side does not move the barrel
            return Round(-new Vector3(x, Mathf.Min(bounds.min.y + 0.1f, bounds.center.y), z));
        }

        // How far a lever swings and a bolt travels when no weapon tells it.
        private const float LeverDegrees = -34f;
        private const float BoltMetres = 0.08f;

        private static void SetAction(ref Entry e, in Entry from, Shape shape, in Parts parts)
        {
            e.SlideChild = e.BoltChild = string.Empty;
            var part = from.Cycle == WeaponCycle.None ? First(parts.Slide, IsLever(parts.Bolt, true) ? null : parts.Bolt) : First(parts.Bolt, parts.Slide);
            if (part.Length == 0)
            {
                e.Cycle = WeaponCycle.None;
                return;
            }

            var lever = part == parts.Bolt && IsLever(part, KindOf(e.PrefabName) == Kind.Shotgun);
            if (from.Cycle == WeaponCycle.None || part == parts.Slide && from.Cycle == WeaponCycle.Lever)
            {
                // Jumps back with every shot.
                e.Cycle = WeaponCycle.None;
                e.SlideChild = part;
                e.SlideTravel = from.SlideTravel > 0f ? from.SlideTravel : 0.05f;
            }
            else
            {
                e.BoltChild = part;
                e.Cycle = lever ? WeaponCycle.Lever : WeaponCycle.Bolt;
                e.ActionTravel = e.Cycle == from.Cycle ? from.ActionTravel : lever ? LeverDegrees : BoltMetres;
            }

            if (e.Cycle != WeaponCycle.Lever)
            {
                e.ActionPosition = ActionPlace(e, shape.Part(part)); // a lever keeps the place it was made from
            }
        }

        /// <summary>Where the hand takes the slide, bolt or lever that fills <paramref name="box"/>.</summary>
        private static Vector3 ActionPlace(in Entry e, Bounds box) => Round(e.Cycle switch
        {
            WeaponCycle.Bolt => new Vector3(box.max.x + 0.015f, box.center.y, box.min.z + 0.02f),
            WeaponCycle.Lever => new Vector3(box.max.x, box.min.y + 0.02f, box.center.z),
            _ => e.Hold == WeaponHold.Pistol
                ? new Vector3(0f, box.max.y, box.min.z + 0.04f)
                : new Vector3(Mathf.Max(box.max.x - 0.01f, 0f), box.max.y + 0.01f, box.center.z),
        });

        /// <summary>
        /// The owner chose the moving parts himself: names them and gives each what it needs to move, as <see cref="Adapt"/> does.
        /// What was tuned stays while the part does. Returns null, or why not in plain words; then nothing is changed.
        /// </summary>
        /// <param name="prefab">The model in the pack (<see cref="LocalWeaponSetup.FindSource"/>).</param>
        public static string SetParts(ref Entry e, GameObject prefab, in Parts parts)
        {
            if (prefab == null)
            {
                return $"The model {e.PrefabName} is not on this computer.";
            }

            var problems = LocalWeaponSetup.ShapeProblems(prefab, parts.Slide, parts.Bolt, parts.Magazine);
            if (problems.Count > 0)
            {
                return string.Join("\n", problems);
            }

            var from = e;
            var shape = new Shape(prefab, e.ModelOffset, e.ModelEuler);
            e.SlideChild = parts.Slide ?? string.Empty;
            if (e.SlideChild.Length > 0 && e.SlideTravel <= 0f)
            {
                e.SlideTravel = 0.05f;
            }

            e.BoltChild = parts.Bolt ?? string.Empty;
            var lever = IsLever(e.BoltChild, KindOf(e.PrefabName) == Kind.Shotgun);
            var cycle = e.BoltChild.Length == 0 ? WeaponCycle.None : lever ? WeaponCycle.Lever : WeaponCycle.Bolt;
            if (cycle != WeaponCycle.None && (cycle != e.Cycle || Mathf.Approximately(e.ActionTravel, 0f)))
            {
                e.ActionTravel = lever ? LeverDegrees : BoltMetres;
            }

            // The hand goes to the bolt, or to the slide of a weapon without one (a cylinder has its own place for the hand).
            e.Cycle = cycle;
            var part = First(e.BoltChild, e.SlideChild);
            if (part.Length > 0 && (cycle != from.Cycle || part != First(from.BoltChild, from.SlideChild)) &&
                (cycle != WeaponCycle.None || e.ReloadMotion != WeaponReloadMotion.SwingOut))
            {
                e.ActionPosition = ActionPlace(e, shape.Part(part));
            }

            if ((parts.Magazine ?? string.Empty) != (from.MagazineChild ?? string.Empty))
            {
                SetMagazine(ref e, from, shape, parts);
            }

            return null;
        }

        private static void SetMagazine(ref Entry e, in Entry from, Shape shape, in Parts parts)
        {
            e.MagazineChild = parts.Magazine ?? string.Empty;
            if (e.MagazineChild.Length == 0 || from.ReloadMotion == WeaponReloadMotion.Rounds)
            {
                return; // loaded round by round, as the weapon it was made from
            }

            var box = shape.Part(e.MagazineChild);
            if (IsCylinder(e.MagazineChild))
            {
                e.ReloadMotion = WeaponReloadMotion.SwingOut;
                e.MagazinePosition = Round(new Vector3(box.min.x - 0.002f, box.center.y, box.min.z + 0.016f));
                e.ActionPosition = Round(new Vector3(box.min.x - 0.007f, box.center.y, box.min.z + 0.006f));
                return;
            }

            e.ReloadMotion = WeaponReloadMotion.Magazine;
            e.MagazinePosition = Round(new Vector3(e.Hold == WeaponHold.Pistol ? 0f : -0.014f, box.min.y + 0.025f, box.center.z));
        }

        private static string First(string a, string b) => !string.IsNullOrEmpty(a) ? a : b ?? string.Empty;

        // ------------------------------------------------------------------ choosing

        /// <summary>
        /// What is in the way of giving <paramref name="weapon"/> this model with the hands of
        /// <paramref name="templateWeapon"/>, in plain words; empty when nothing is.
        /// </summary>
        public static List<string> Problems(WeaponDefinition weapon, WeaponDefinition templateWeapon, GameObject prefab)
        {
            var problems = new List<string>();
            if (weapon == null || templateWeapon == null)
            {
                problems.Add("Choose a weapon first.");
                return problems;
            }

            if (weapon.IsMelee != templateWeapon.IsMelee)
            {
                problems.Add($"{weapon.DisplayName} cannot be held like {templateWeapon.DisplayName}: one is a gun, the other is not.");
            }

            if (!TryFindEntries(WeaponVisualsGenerator.Ensure(), templateWeapon.ModelId, out _, out _))
            {
                problems.Add($"Nobody knows yet how {templateWeapon.DisplayName} is held. Take another weapon as the example.");
            }

            problems.AddRange(LocalWeaponSetup.Problems(prefab));
            if (problems.Count == 0 && !weapon.IsMelee)
            {
                var size = new Shape(prefab, Vector3.zero, Vector3.zero).Bounds.size;
                if (size.y > size.z || size.x > size.z)
                {
                    problems.Add($"{prefab.name} does not point forward, so it cannot be held as a gun.");
                }
            }

            return problems;
        }

        /// <summary>
        /// Gives <paramref name="weapon"/> its own model: two entries in <c>WeaponVisuals.asset</c> made from
        /// <paramref name="templateWeapon"/>'s, its own model and icon ids, the local copy and the icon. Changes nothing when
        /// there is a problem. Undo takes the numbers back, not the local files.
        /// </summary>
        public static Result Choose(WeaponDefinition weapon, WeaponDefinition templateWeapon, GameObject prefab)
        {
            var result = new Result { Problems = Problems(weapon, templateWeapon, prefab) };
            if (result.Problems.Count > 0)
            {
                return result;
            }

            var visuals = WeaponVisualsGenerator.Ensure();
            TryFindEntries(visuals, templateWeapon.ModelId, out var model, out var placeholder);
            var entry = Adapt(model, OwnModelId(weapon), prefab, LocalAssetRegistrySetup.PackOf(AssetDatabase.GetAssetPath(prefab)), GuessParts(prefab), result.Notes);
            return Put(weapon, entry, placeholder, result);
        }

        /// <summary>
        /// Gives <paramref name="weapon"/> a model it had before, with the hands and places as they were tuned then
        /// (<see cref="Numbers"/>).
        /// </summary>
        public static Result ChooseAgain(WeaponDefinition weapon, string numbers)
        {
            var result = new Result();
            var entry = JsonUtility.FromJson<Remembered>(numbers)?.Entry ?? default;
            entry.ModelId = OwnModelId(weapon);
            if (string.IsNullOrEmpty(entry.PrefabName) || !TryFindEntries(WeaponVisualsGenerator.Ensure(), weapon.ModelId, out _, out var placeholder))
            {
                result.Problems.Add("Nobody knows any more how this model was held. Choose it from the packs again.");
                return result;
            }

            Put(weapon, entry, placeholder, result);
            var feel = JsonUtility.FromJson<Remembered>(numbers).Feel;
            if (result.Done && !string.IsNullOrEmpty(feel.ModelId))
            {
                WeaponFeels.Restore(WeaponVisualsGenerator.Ensure(), entry.ModelId, feel);
            }

            return result;
        }

        [Serializable]
        private sealed class Remembered
        {
            public Entry Entry;
            public WeaponFeel Feel; // no model id: it was remembered before weapons had one
        }

        /// <summary>How the weapon's model is held and how it feels, as text to keep; empty when it has none of its own.</summary>
        public static string Numbers(WeaponDefinition weapon) =>
            TryFindOwn(weapon, out var entry) ? JsonUtility.ToJson(new Remembered { Entry = entry, Feel = WeaponFeels.Of(WeaponVisualsGenerator.Ensure(), weapon.ModelId) }) : string.Empty;

        /// <summary>The numbers of the model that was chosen for this weapon.</summary>
        public static bool TryFindOwn(WeaponDefinition weapon, out Entry entry)
        {
            entry = default;
            return HasOwnModel(weapon) && TryFindEntries(WeaponVisualsGenerator.Ensure(), weapon.ModelId, out entry, out _) && !string.IsNullOrEmpty(entry.PrefabName);
        }

        /// <summary>
        /// The model id that belongs to this weapon alone. The entries of the game's first weapons are written by the generator, so
        /// another model for one of them gets an id beside it. No new weapon can have a second dot in its id.
        /// </summary>
        public static string OwnModelId(WeaponDefinition weapon) => WeaponVisualsGenerator.IsStarter(weapon.Id) ? weapon.Id + ".own" : weapon.Id;

        /// <summary>It has a model that was chosen for it.</summary>
        public static bool HasOwnModel(WeaponDefinition weapon) => weapon.ModelId == OwnModelId(weapon);

        private static Result Put(WeaponDefinition weapon, Entry entry, Entry placeholder, Result result)
        {
            var visuals = WeaponVisualsGenerator.Ensure();
            var ownId = entry.ModelId;
            placeholder.ModelId = ownId;

            var (oldEntries, oldFeels, oldModel, oldIcon) = (visuals.Entries, visuals.Feels, weapon.ModelId, weapon.IconId);
            Undo.RecordObject(visuals, "Choose weapon model");
            Undo.RecordObject(weapon, "Choose weapon model");
            visuals.Entries = oldEntries.Where(e => e.ModelId != ownId).Append(entry).Append(placeholder).ToArray();
            WeaponFeels.Copy(visuals, oldModel, ownId, entry.Hold);
            weapon.ModelId = ownId;
            weapon.IconId = OwnIconId(weapon);
            EditorUtility.SetDirty(visuals);
            EditorUtility.SetDirty(weapon);

            var problem = LocalWeaponSetup.Refresh(weapon.ModelId);
            if (problem != null)
            {
                visuals.Entries = oldEntries;
                visuals.Feels = oldFeels;
                weapon.ModelId = oldModel;
                weapon.IconId = oldIcon;
                AssetDatabase.SaveAssets();
                result.Problems.Add(problem);
                return result;
            }

            var icon = LocalHudSetup.IsChosen(weapon.IconId) ? null : LocalHudSetup.MakeIcon(weapon.IconId, weapon.ModelId);
            if (icon != null)
            {
                if (!LocalHudSetup.HasIcon(weapon.IconId))
                {
                    weapon.IconId = oldIcon;
                    EditorUtility.SetDirty(weapon);
                }

                result.Notes.Add("The weapon keeps the icon it had. " + icon);
            }
            else if (LocalHudSetup.IsChosen(weapon.IconId))
            {
                result.Notes.Add("Your own picture was kept as the icon. Use \"Make from the model\" for a new one.");
            }

            result.Done = true;
            return result;
        }

        /// <summary>The id of an icon that only this weapon has.</summary>
        public static string OwnIconId(WeaponDefinition weapon) => "icon." + OwnModelId(weapon);

        /// <summary>
        /// Gives one of the game's first weapons the model and icon it came with. Returns null when it worked, else why not, in
        /// plain words. With Undo.
        /// </summary>
        public static string UseFirstLook(WeaponDefinition weapon)
        {
            if (weapon == null || !WeaponVisualsGenerator.IsStarter(weapon.Id))
            {
                return "Only the game's first weapons have a look of their own to go back to.";
            }

            SetLook(weapon, weapon.Id, "icon." + weapon.Id);
            return null;
        }

        /// <summary>
        /// Makes <paramref name="weapon"/> look like <paramref name="otherWeapon"/> again: model and icon are shared, its own
        /// numbers are removed. Returns null when it worked, else why not, in plain words.
        /// </summary>
        public static string UseLookOf(WeaponDefinition weapon, WeaponDefinition otherWeapon)
        {
            if (weapon == null || otherWeapon == null || weapon == otherWeapon)
            {
                return "Choose another weapon first.";
            }

            if (WeaponVisualsGenerator.IsStarter(weapon.Id))
            {
                return $"{weapon.DisplayName} is one of the game's first weapons. Choose a model for it, or go back to its first look.";
            }

            if (weapon.IsMelee != otherWeapon.IsMelee)
            {
                return $"{weapon.DisplayName} cannot look like {otherWeapon.DisplayName}: one is a gun, the other is not.";
            }

            if (otherWeapon.ModelId == OwnModelId(weapon))
            {
                return $"{otherWeapon.DisplayName} looks like {weapon.DisplayName}, so this would change nothing.";
            }

            SetLook(weapon, otherWeapon.ModelId, otherWeapon.IconId);
            return null;
        }

        /// <summary>The weapon's own numbers go when no other weapon looks like it.</summary>
        private static void SetLook(WeaponDefinition weapon, string modelId, string iconId)
        {
            var ownId = OwnModelId(weapon);
            Undo.RecordObject(weapon, "Use another look");
            weapon.ModelId = modelId;
            weapon.IconId = iconId;
            EditorUtility.SetDirty(weapon);
            var catalog = AssetDatabase.LoadAssetAtPath<WeaponCatalog>(StarterWeaponsGenerator.CatalogPath);
            if (catalog == null || !Array.Exists(catalog.Weapons, w => w != null && w != weapon && w.ModelId == ownId))
            {
                var visuals = WeaponVisualsGenerator.Ensure();
                Undo.RecordObject(visuals, "Use another look");
                visuals.Entries = visuals.Entries.Where(e => e.ModelId != ownId).ToArray();
                WeaponFeels.Remove(visuals, ownId);
                EditorUtility.SetDirty(visuals);
            }

            AssetDatabase.SaveAssets();
        }

        /// <summary>The entry of the model and of the stand-in; a weapon without a model gives its stand-in for both.</summary>
        internal static bool TryFindEntries(WeaponVisualDefinition visuals, string modelId, out Entry model, out Entry placeholder)
        {
            var found = visuals.TryFind(modelId, string.Empty, out placeholder);
            var index = Array.FindIndex(visuals.Entries, e => e.ModelId == modelId && !string.IsNullOrEmpty(e.PrefabName));
            model = index >= 0 ? visuals.Entries[index] : placeholder;
            return found;
        }
    }
}
