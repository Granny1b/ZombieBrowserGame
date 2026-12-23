using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Game.Core;
using Game.DevTools.Editor;
using Game.Player;
using Game.Weapons;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Game.DevTools.AnimationReview
{
    /// <summary>
    /// Fits both hands to every weapon's surface: closes each finger joint by joint until its skin touches, for many palm
    /// positions around the authored one, and keeps the hand with the best contact, the least penetration and the smallest
    /// turn. Writes the numbers (no paid data) to <c>WeaponHandFits.cs</c>, which <c>WeaponVisualsGenerator</c> reads. Run it
    /// after adding a weapon or changing a grip: <c>Tools &gt; Animation &gt; Fit Hands</c>, batch
    /// <c>HandFitter.RunFromCommandLine [-reviewWeapons ar_carbine,...]</c>. A weapon the owner made is fitted only when it is
    /// named there or with the button in the Weapon Creator (<see cref="FitAndStore"/>), because he may have moved its hands
    /// since; they go into <c>WeaponVisuals.asset</c> (ADR 012 E6).
    /// </summary>
    public static class HandFitter
    {
        public const string Output = "Assets/Game/Scripts/DevTools/Editor/WeaponHandFits.cs";
        private const float Touch = 0.002f; // a joint stops when its skin is this deep
        private const int Candidates = 1100;
        private const int Careful = 120; // the last candidates try several knuckle bends

        private static readonly Vector3[] Thumbs =
        {
            new Vector3(0f, 0f, 0f), new Vector3(20f, 0f, 0f), new Vector3(40f, 0f, 0f), new Vector3(60f, 0f, 0f), new Vector3(80f, 0f, 0f),
        };

        private struct Fit
        {
            public Vector3 Position;
            public Vector3 Euler;
            public HandShape Shape;
            public float Cost;
            public string Report;
            public float Strain;
        }

        [MenuItem("Tools/Animation/Fit Hands")]
        private static void FitAll() => Run(null);

        public static void RunFromCommandLine()
        {
            string[] only = null;
            var args = Environment.GetCommandLineArgs();
            for (var i = 0; i + 1 < args.Length; i++)
            {
                if (args[i] == "-reviewWeapons")
                {
                    only = args[i + 1].Split(',');
                }
            }

            Run(only);
        }

        /// <summary>
        /// The Hunter (ADR 028) holds a long gun further back, where his stretched arm reaches it at every look angle: metres
        /// behind the weapon's own support point, from the artist's HunterActions. The fingers are fitted there too.
        /// </summary>
        private static readonly (string ModelId, float Back)[] Supports =
        {
            ("weapon.ar_carbine", 0.13f), ("weapon.ar_battle", 0.13f), ("weapon.shotgun_pump", 0.096f), ("weapon.sniper_bolt", 0.114f),
        };

        private const string SupportOutput = "Assets/Game/Scripts/DevTools/Editor/WeaponSupportFits.cs";

        /// <summary>Batch: fits the left hand of the long guns where the Hunter holds them and writes <c>WeaponSupportFits.cs</c>.</summary>
        public static void FitSupportsFromCommandLine() => EditorTaskRunner.Run("Fit the Hunter's support hands", () =>
        {
            using var bench = Bench.Open(out var problem);
            if (bench == null)
            {
                throw new InvalidOperationException(problem);
            }

            var visuals = WeaponVisualsGenerator.Ensure();
            var code = new StringBuilder("using System.Collections.Generic;\nusing Game.Weapons;\nusing UnityEngine;\n\nnamespace Game.DevTools.Editor\n{\n"
                + "    /// <summary>\n    /// Written by HandFitter.FitSupportsFromCommandLine; do not edit by hand. Per model id: the left hand of a long gun where the\n"
                + "    /// Hunter holds it (ADR 028), in the weapon's space.\n    /// </summary>\n    public static class WeaponSupportFits\n    {\n"
                + "        private static Vector3 V(float x, float y, float z) => new Vector3(x, y, z);\n\n"
                + "        private static WeaponHandFits.Fit F(Vector3 position, Vector3 euler, Vector3 thumb, Vector3 index, Vector3 fingers) =>\n"
                + "            new WeaponHandFits.Fit(position, euler, new HandShape(thumb, index, fingers));\n\n"
                + "        public static readonly Dictionary<string, WeaponHandFits.Fit> All = new Dictionary<string, WeaponHandFits.Fit>\n        {\n");
            foreach (var entry in visuals.Entries)
            {
                var at = Array.FindIndex(Supports, x => x.ModelId == entry.ModelId);
                if (at < 0 || string.IsNullOrEmpty(entry.PrefabName))
                {
                    continue;
                }

                var moved = entry;
                moved.SupportHandPosition += Vector3.back * Supports[at].Back;
                var failed = bench.Hold(visuals.FindHold(entry.Hold), moved, null, out _, out var left);
                if (failed != null)
                {
                    throw new InvalidOperationException(failed);
                }

                code.Append($"            [\"{entry.ModelId}\"] = {Code(left)},\n");
                Debug.Log($"[Hand Fit] {entry.ModelId} support: {left.Report}");
            }

            File.WriteAllText(SupportOutput, code.Append("        };\n    }\n}\n").ToString());
            AssetDatabase.ImportAsset(SupportOutput);
        });

        private static void Run(string[] only)
        {
            using var bench = Bench.Open(out var problem);
            if (bench == null)
            {
                Debug.LogError("[Hand Fit] " + problem);
                return;
            }

            // The starter weapons begin at the numbers in the generator and end in WeaponHandFits.cs; the others live in the asset.
            var starters = ScriptableObject.CreateInstance<WeaponVisualDefinition>();
            WeaponVisualsGenerator.Fill(starters, false);
            var asset = WeaponVisualsGenerator.Ensure();
            var lines = new SortedDictionary<string, string>(StringComparer.Ordinal);
            ReadBack(lines);
            try
            {
                foreach (var entry in starters.Entries)
                {
                    if (Wanted(entry) && bench.Hold(starters.FindHold(entry.Hold), entry, null, out var r, out var l) == null)
                    {
                        var key = $"{entry.ModelId}|{entry.PrefabName}";
                        lines[key] = $"            [\"{key}\"] = ({Code(r)},\n                {Code(l)}),";
                        Report(entry, r, l);
                    }
                }

                foreach (var entry in asset.Entries)
                {
                    if (only != null && !WeaponVisualsGenerator.IsStarter(entry.ModelId) && !string.IsNullOrEmpty(entry.PrefabName) && Wanted(entry) &&
                        bench.Hold(asset.FindHold(entry.Hold), entry, null, out var r, out var l) == null)
                    {
                        Store(asset, entry.ModelId, entry.PrefabName, Rounded(r), Rounded(l));
                        Report(entry, r, l);
                    }
                }
            }
            finally
            {
                Object.DestroyImmediate(starters);
            }

            AssetDatabase.SaveAssets();
            Write(lines);
            AssetDatabase.ImportAsset(Output);

            bool Wanted(in WeaponVisualDefinition.Entry entry) =>
                only == null || Array.IndexOf(only, entry.ModelId.Replace("weapon.", string.Empty)) >= 0;
        }

        private static void Report(in WeaponVisualDefinition.Entry entry, in Fit right, in Fit left) =>
            Debug.Log($"[Hand Fit] {entry.ModelId}|{entry.PrefabName} right: {right.Report}\n[Hand Fit] {entry.ModelId}|{entry.PrefabName} left: {left.Report}");

        /// <summary>
        /// Fits both hands to one entry, from where they are in it, without touching the open scene. Shows a progress bar with
        /// Cancel. Returns null when it worked, else why not, in plain words. The left hand is only filled in when the weapon
        /// is held with two hands.
        /// </summary>
        public static string FitHands(WeaponVisualDefinition visuals, in WeaponVisualDefinition.Entry entry,
            out WeaponHandFits.Fit right, out WeaponHandFits.Fit left)
        {
            right = left = default;
            using var bench = Bench.Open(out var problem);
            if (bench == null)
            {
                return problem;
            }

            try
            {
                problem = bench.Hold(visuals.FindHold(entry.Hold), entry, share =>
                {
                    if (EditorUtility.DisplayCancelableProgressBar("Fit the hands", "Closing the fingers around the weapon...", share))
                    {
                        throw new OperationCanceledException();
                    }
                }, out var r, out var l);
                if (problem == null)
                {
                    right = Rounded(r);
                    left = Rounded(l);
                }

                return problem;
            }
            catch (OperationCanceledException)
            {
                return "Stopped. The hands are as they were.";
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        /// <summary>
        /// Fits the hands of a weapon the owner made and writes them into <paramref name="visuals"/> (Undo works). Returns null
        /// when it worked, else why not, in plain words.
        /// </summary>
        public static string FitAndStore(WeaponVisualDefinition visuals, string modelId, string prefabName)
        {
            if (WeaponVisualsGenerator.IsStarter(modelId))
            {
                return "The hands of the game's first weapons are part of the game's code. Change them on a copy of the weapon.";
            }

            if (string.IsNullOrEmpty(prefabName) || !visuals.TryFind(modelId, prefabName, out var entry) || entry.PrefabName != prefabName)
            {
                return "This weapon has no model of its own yet.";
            }

            var problem = FitHands(visuals, entry, out var right, out var left);
            if (problem == null)
            {
                Undo.RecordObject(visuals, "Fit hands");
                Store(visuals, modelId, prefabName, right, left);
                AssetDatabase.SaveAssets();
            }

            return problem;
        }

        private static void Store(WeaponVisualDefinition visuals, string modelId, string prefabName, in WeaponHandFits.Fit right, in WeaponHandFits.Fit left)
        {
            var index = Array.FindIndex(visuals.Entries, e => e.ModelId == modelId && e.PrefabName == prefabName);
            ref var entry = ref visuals.Entries[index];
            entry.GripPosition = right.Position;
            entry.GripEuler = right.Euler;
            entry.GripShape = right.Shape;
            if (entry.HasSupportHand)
            {
                entry.SupportHandPosition = left.Position;
                entry.SupportHandEuler = left.Euler;
                entry.SupportShape = left.Shape;
            }

            EditorUtility.SetDirty(visuals);
        }

        /// <summary>The numbers as they are written: tenths of a millimetre and whole degrees.</summary>
        private static WeaponHandFits.Fit Rounded(in Fit f)
        {
            float N(float v) => Mathf.Round(v * 10000f) / 10000f;
            float A(float v) => Mathf.Round(Mathf.DeltaAngle(0f, v));
            Vector3 V(Vector3 v) => new Vector3(A(v.x), A(v.y), A(v.z));
            return new WeaponHandFits.Fit(new Vector3(N(f.Position.x), N(f.Position.y), N(f.Position.z)), V(f.Euler),
                new HandShape(V(f.Shape.Thumb), V(f.Shape.Index), V(f.Shape.Fingers)));
        }

        /// <summary>The owner's character and a weapon in a scene of their own, so the open scene stays as it is.</summary>
        private sealed class Bench : IDisposable
        {
            private readonly Scene _scene = EditorSceneManager.NewPreviewScene();
            private readonly AssetRegistry _registry;
            private readonly Material _material;
            private readonly HandSkin _right, _left;

            private Bench(AssetRegistry registry, GameObject character)
            {
                _registry = registry;
                _material = AssetDatabase.LoadAssetAtPath<Material>("Assets/Game/Placeholders/Materials/GreyBox_Player.mat");
                var body = (GameObject)PrefabUtility.InstantiatePrefab(character, _scene);
                var animator = body.GetComponentInChildren<Animator>();
                var renderer = body.GetComponentInChildren<SkinnedMeshRenderer>();
                _right = new HandSkin(animator, renderer, false);
                _left = new HandSkin(animator, renderer, true);
            }

            public static Bench Open(out string problem)
            {
                var registry = AssetDatabase.LoadAssetAtPath<AssetRegistry>("Assets/Game/Content/AssetRegistry.asset");
                var character = AssetRegistry.Resolve(AssetRegistry.PlayerCharacterId, registry);
                problem = character == null || character.Prefab == null
                    ? "Your character model is needed for this. Run Tools > Setup > Create Local Asset Registry once."
                    : null;
                return problem == null ? new Bench(registry, character.Prefab) : null;
            }

            /// <summary>Null when the hands were fitted, else why not. <paramref name="progress"/> gets 0..1.</summary>
            public string Hold(WeaponVisualDefinition.HoldProfile hold, in WeaponVisualDefinition.Entry entry, Action<float> progress, out Fit right, out Fit left)
            {
                right = left = default;
                GameObject weapon;
                if (string.IsNullOrEmpty(entry.PrefabName))
                {
                    weapon = PlaceholderWeapon.Create(entry.Hold, _material);
                    SceneManager.MoveGameObjectToScene(weapon, _scene);
                }
                else
                {
                    var asset = AssetRegistry.Resolve(entry.ModelId, _registry);
                    if (asset == null || asset.Prefab == null || asset.Prefab.name != entry.PrefabName)
                    {
                        return $"The model {entry.PrefabName} is not ready on this computer. Choose it again first.";
                    }

                    weapon = (GameObject)PrefabUtility.InstantiatePrefab(asset.Prefab, _scene);
                }

                try
                {
                    var share = entry.HasSupportHand ? 0.5f : 1f;
                    weapon.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                    _right.Use(hold, entry);
                    right = Search(_right, weapon, entry.GripPosition, entry.GripEuler, t => progress?.Invoke(t * share));
                    if (entry.HasSupportHand)
                    {
                        _left.Use(hold, entry);
                        left = Search(_left, weapon, entry.SupportHandPosition, entry.SupportHandEuler, t => progress?.Invoke(share + t * share));
                    }

                    return null;
                }
                finally
                {
                    Object.DestroyImmediate(weapon);
                }
            }

            public void Dispose() => EditorSceneManager.ClosePreviewScene(_scene);
        }

        private static Fit Search(HandSkin hand, GameObject weapon, Vector3 position, Vector3 euler, Action<float> progress)
        {
            var field = new DistanceField(weapon, position, 0.15f, 0.003f);
            var start = Quaternion.Euler(euler);
            var best = Grasp(hand, field, position, start, position, start);
            var random = new System.Random(7);
            float Roll() => (float)(random.NextDouble() * 2 - 1);
            for (var i = 0; i < Candidates; i++)
            {
                if (i % 20 == 0)
                {
                    progress((float)i / Candidates);
                }

                var wide = Mathf.Lerp(1f, 0.08f, (float)i / Candidates);
                var p = best.Position + new Vector3(Roll(), Roll(), Roll()) * (0.025f * wide);
                var q = Quaternion.Euler(best.Euler) * Quaternion.Euler(new Vector3(Roll(), Roll(), Roll()) * (22f * wide));
                if (i == Candidates - Careful)
                {
                    best = Grasp(hand, field, best.Position, Quaternion.Euler(best.Euler), position, start, true);
                }

                var fit = Grasp(hand, field, p, q, position, start, i >= Candidates - Careful);
                if (fit.Cost < best.Cost)
                {
                    best = fit;
                }
            }

            return best;
        }

        /// <summary>Closes the hand at one palm pose and prices the result.</summary>
        private static Fit Grasp(HandSkin hand, DistanceField field, Vector3 position, Quaternion rotation, Vector3 wanted, Quaternion wantedRotation,
            bool careful = false)
        {
            var shortOf = hand.Place(position, rotation) * 1000f;
            var shape = new HandShape(Vector3.zero, Vector3.zero, Vector3.zero);
            for (var group = 1; group <= 2; group++)
            {
                Close(hand, field, ref shape, group, 0);
                var knuckle = group == 1 ? shape.Index.x : shape.Fingers.x;
                if (careful)
                {
                    // A knuckle bent less lets the rest of the finger wrap further round.
                    var bestWrap = float.MinValue;
                    var chosen = shape;
                    for (var share = 0; share <= 4; share++)
                    {
                        var tried = shape;
                        Bend(ref tried, group, 0, knuckle * share / 4f);
                        Close(hand, field, ref tried, group, 1);
                        var bend = group == 1 ? tried.Index : tried.Fingers;
                        hand.Shape(tried);
                        var wrap = field.Near(hand.Points(group, 0), 0.007f) * 100f + Mathf.Min(bend.y, 45f) * 0.35f + Mathf.Min(bend.z, 30f) * 0.2f;
                        if (wrap > bestWrap)
                        {
                            bestWrap = wrap;
                            chosen = tried;
                        }
                    }

                    shape = chosen;
                }
                else
                {
                    Close(hand, field, ref shape, group, 1);
                }
            }

            var bestThumb = Vector3.zero;
            var bestGap = float.MaxValue;
            foreach (var thumb in Thumbs)
            {
                var t = thumb;
                for (var joint = 1; joint < 3; joint++)
                {
                    for (var step = 8f; step >= 1f; step *= 0.5f)
                    {
                        while (t[joint] + step <= (joint == 1 ? 55f : 60f))
                        {
                            var next = t;
                            next[joint] += step;
                            shape.Thumb = next;
                            hand.Shape(shape);
                            if (field.Least(hand.Points(0, joint == 1 ? 0 : 2)) < -Touch)
                            {
                                break;
                            }

                            t = next;
                        }
                    }
                }

                shape.Thumb = t;
                hand.Shape(shape);
                var least = field.Least(hand.Points(0, 0)) * 1000f;
                var gap = least < 0f ? -least * 2f : least + (t.y + t.z) * 0.02f;
                if (gap < bestGap)
                {
                    bestGap = gap;
                    bestThumb = t;
                }
            }

            shape.Thumb = bestThumb;
            hand.Shape(shape);
            float palm = field.Least(hand.Points(3, 0)) * 1000f, index = field.Least(hand.Points(1, 0)) * 1000f,
                fingers = field.Least(hand.Points(2, 0)) * 1000f, thumbGap = field.Least(hand.Points(0, 0)) * 1000f;
            var cost = Price(palm, 2f) + Price(index, 1f) + Price(fingers, 1.5f) + Price(thumbGap, 1f);
            // The more of the palm and the fingers lies on the weapon the better: points within 8 mm.
            cost -= 30f * field.Near(hand.Points(3, 0), 0.008f) + 30f * field.Near(hand.Points(2, 0), 0.008f);
            var moved = (position - wanted).magnitude * 1000f;
            var turned = Quaternion.Angle(rotation, wantedRotation);
            cost += moved * moved * 0.01f + turned * turned * 0.012f;
            var strain = hand.Strain(position, rotation);
            cost += shortOf * 5f;
            cost += Mathf.Max(0f, strain + 12f) * 0.6f;
            return new Fit
            {
                Position = position, Euler = rotation.eulerAngles, Shape = shape, Cost = cost, Strain = strain,
                Report = $"palm {palm:0.0} thumb {thumbGap:0.0} index {index:0.0} fingers {fingers:0.0} mm; moved {moved:0} mm, turned {turned:0} deg; " +
                         $"near palm {field.Near(hand.Points(3, 0), 0.008f):0.00} fingers {field.Near(hand.Points(2, 0), 0.008f):0.00}; strain {strain:0}; cost {cost:0.0}",
            };
        }

        /// <summary>Bends a finger's joints from <paramref name="first"/> on, each until the skin after it touches.</summary>
        private static void Close(HandSkin hand, DistanceField field, ref HandShape shape, int group, int first)
        {
            for (var joint = first; joint < (first == 0 ? 1 : 3); joint++)
            {
                var limit = joint == 0 ? 88f : joint == 1 ? 100f : 65f;
                var angle = 0f;
                for (var step = 8f; step >= 1f; step *= 0.5f)
                {
                    while (angle + step <= limit)
                    {
                        Bend(ref shape, group, joint, angle + step);
                        hand.Shape(shape);
                        if (field.Least(hand.Points(group, joint)) < -Touch)
                        {
                            break;
                        }

                        angle += step;
                    }
                }

                Bend(ref shape, group, joint, angle);
            }
        }

        /// <summary>mm from the skin to the surface: best 0-3 mm deep, dear beyond 5 mm, dearer than a gap.</summary>
        private static float Price(float mm, float weight) => weight * (mm > 0f ? mm * 2f : mm > -3f ? 0f : (-3f - mm) * (mm < -5f ? 8f : 3f));

        private static void Bend(ref HandShape shape, int group, int joint, float angle)
        {
            if (group == 1)
            {
                shape.Index[joint] = angle;
            }
            else
            {
                shape.Fingers[joint] = angle;
            }
        }

        private static string Code(in Fit fit)
        {
            string N(float v) => v.ToString("0.####", CultureInfo.InvariantCulture) + "f";
            string V(Vector3 v) => $"V({N(v.x)}, {N(v.y)}, {N(v.z)})";
            var f = Rounded(fit);
            return $"F({V(f.Position)}, {V(f.Euler)}, {V(f.Shape.Thumb)}, {V(f.Shape.Index)}, {V(f.Shape.Fingers)})";
        }

        /// <summary>Entries of weapons that are not refitted keep their lines.</summary>
        private static void ReadBack(SortedDictionary<string, string> lines)
        {
            if (!File.Exists(Output))
            {
                return;
            }

            var text = File.ReadAllLines(Output);
            for (var i = 0; i + 1 < text.Length; i++)
            {
                var from = text[i].IndexOf("[\"weapon.", StringComparison.Ordinal);
                if (from >= 0)
                {
                    lines[text[i].Substring(from + 2, text[i].IndexOf("\"]", StringComparison.Ordinal) - from - 2)] = text[i] + "\n" + text[i + 1];
                }
            }
        }

        private static void Write(SortedDictionary<string, string> lines)
        {
            var code = new StringBuilder();
            code.Append("using System.Collections.Generic;\nusing Game.Weapons;\nusing UnityEngine;\n\nnamespace Game.DevTools.Editor\n{\n");
            code.Append("    /// <summary>\n    /// Written by Tools > Animation > Fit Hands (HandFitter); do not edit by hand. Per model id and prefab name: the right and\n");
            code.Append("    /// the left hand in the weapon's space (palm position, palm degrees) and its fingers.\n    /// </summary>\n");
            code.Append("    public static class WeaponHandFits\n    {\n        public readonly struct Fit\n        {\n            public readonly Vector3 Position;\n");
            code.Append("            public readonly Vector3 Euler;\n            public readonly HandShape Shape;\n\n            public Fit(Vector3 position, Vector3 euler, HandShape shape)\n");
            code.Append("            {\n                Position = position;\n                Euler = euler;\n                Shape = shape;\n            }\n        }\n\n");
            code.Append("        private static Vector3 V(float x, float y, float z) => new Vector3(x, y, z);\n\n");
            code.Append("        private static Fit F(Vector3 position, Vector3 euler, Vector3 thumb, Vector3 index, Vector3 fingers) =>\n            new Fit(position, euler, new HandShape(thumb, index, fingers));\n\n");
            code.Append("        public static readonly Dictionary<string, (Fit Right, Fit Left)> All = new Dictionary<string, (Fit Right, Fit Left)>\n        {\n");
            foreach (var line in lines.Values)
            {
                code.Append(line).Append('\n');
            }

            code.Append("        };\n    }\n}\n");
            File.WriteAllText(Output, code.ToString());
        }

        /// <summary>One hand's skin, moved by its bones; the same points as <see cref="SkinnedBody"/> measures.</summary>
        private sealed class HandSkin
        {
            private readonly ArmIk _arm;
            private readonly Transform _hand;
            private readonly Transform[] _bones;
            private readonly BoneWeight[] _weights;
            private readonly List<int> _vertices = new List<int>();
            private readonly Vector3[] _rest; // four per vertex: the vertex in each of its bones' space
            private readonly Vector3[] _now;
            private readonly List<int>[] _triangles = new List<int>[12]; // [group * 3 + joint]: this joint and those after it; 9 = palm
            private readonly List<Vector3> _out = new List<Vector3>();
            private bool _dirty = true;
            private readonly bool _left;
            private readonly Transform _body, _rightShoulder;
            private readonly Vector3 _otherShoulder; // the left one, from the right
            private WeaponVisualDefinition.HoldProfile _hold;
            private WeaponVisualDefinition.Entry _entry;

            public HandSkin(Animator animator, SkinnedMeshRenderer renderer, bool left)
            {
                _arm = new ArmIk(animator, left);
                _left = left;
                _body = animator.transform.root;
                _rightShoulder = animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
                _otherShoulder = animator.GetBoneTransform(HumanBodyBones.LeftUpperArm).position - animator.GetBoneTransform(HumanBodyBones.RightUpperArm).position;
                _hand = animator.GetBoneTransform(left ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
                _bones = renderer.bones;
                _weights = renderer.sharedMesh.boneWeights;
                for (var i = 0; i < _triangles.Length; i++)
                {
                    _triangles[i] = new List<int>();
                }

                var first = (int)(left ? HumanBodyBones.LeftThumbProximal : HumanBodyBones.RightThumbProximal);
                var place = new Dictionary<Transform, (int Group, int Joint)> { [_hand] = (3, 0) };
                for (var i = 0; i < 9; i++)
                {
                    var bone = animator.GetBoneTransform((HumanBodyBones)(first + i));
                    if (bone != null)
                    {
                        place[bone] = (i / 3, i % 3);
                    }
                }

                var mesh = new Mesh();
                renderer.BakeMesh(mesh, true);
                var vertices = mesh.vertices;
                var triangles = mesh.triangles;
                var to = renderer.transform.localToWorldMatrix;
                _rest = new Vector3[vertices.Length * 4];
                _now = new Vector3[vertices.Length];
                var used = new HashSet<int>();
                for (var i = 0; i < triangles.Length; i += 3)
                {
                    var corners = new (int Group, int Joint)[3];
                    var inHand = true;
                    for (var k = 0; k < 3 && inHand; k++)
                    {
                        var bone = _bones[_weights[triangles[i + k]].boneIndex0];
                        inHand = bone.IsChildOf(_hand);
                        while (inHand && !place.TryGetValue(bone, out corners[k]))
                        {
                            bone = bone.parent; // a tip bone belongs to its last joint
                        }
                    }

                    if (!inHand)
                    {
                        continue;
                    }

                    var group = corners[0].Group == corners[1].Group || corners[0].Group == corners[2].Group ? corners[0].Group : corners[1].Group;
                    var joint = 0;
                    for (var k = 0; k < 3; k++)
                    {
                        joint = corners[k].Group == group ? Mathf.Max(joint, corners[k].Joint) : joint;
                        if (used.Add(triangles[i + k]))
                        {
                            Remember(triangles[i + k], to.MultiplyPoint3x4(vertices[triangles[i + k]]));
                        }
                    }

                    for (var j = 0; j <= joint; j++)
                    {
                        _triangles[group * 3 + j].AddRange(new[] { triangles[i], triangles[i + 1], triangles[i + 2] });
                    }
                }
            }

            public void Use(WeaponVisualDefinition.HoldProfile hold, in WeaponVisualDefinition.Entry entry)
            {
                _hold = hold;
                _entry = entry;
                var turn = Quaternion.Inverse(Quaternion.Euler(hold.Ready.Euler));
                _body.rotation = turn * Quaternion.Euler(0f, hold.Ready.TorsoYaw, 0f);
                _body.position += turn * -(hold.Ready.Position + entry.HoldOffset) - _rightShoulder.position;
            }

            /// <summary>The worst arm joint over ready and aim, degrees over its limit, with the shoulders where the stance puts them.</summary>
            public float Strain(Vector3 palm, Quaternion rotation)
            {
                var worst = -90f;
                for (var i = 0; i < 2; i++)
                {
                    var pose = i == 0 ? _hold.Ready : _hold.Aim;
                    var at = pose.Position + _entry.HoldOffset + (i == 0 ? Vector3.zero : _entry.AdsOffset);
                    var turn = Quaternion.Euler(pose.Euler);
                    var shoulder = (_left ? Quaternion.Euler(0f, pose.TorsoYaw, 0f) * _otherShoulder : Vector3.zero) + Vector3.up * (i == 0 ? 0.01f : 0.035f);
                    _arm.Plan(shoulder, at + turn * palm, turn * rotation, _left ? new Vector3(-0.7f, -1f, -0.1f) : new Vector3(1f, -1f, -0.1f),
                        out var elbow, out var wrist);
                    worst = Mathf.Max(worst, JointRanges.Over(_left, shoulder, elbow, wrist, turn * rotation, out _));
                }

                return worst;
            }

            private void Remember(int vertex, Vector3 world)
            {
                _vertices.Add(vertex);
                var w = _weights[vertex];
                _rest[vertex * 4] = _bones[w.boneIndex0].InverseTransformPoint(world);
                _rest[vertex * 4 + 1] = _bones[w.boneIndex1].InverseTransformPoint(world);
                _rest[vertex * 4 + 2] = _bones[w.boneIndex2].InverseTransformPoint(world);
                _rest[vertex * 4 + 3] = _bones[w.boneIndex3].InverseTransformPoint(world);
            }

            /// <summary>
            /// Puts the palm on the weapon at the origin with the whole arm, the body standing as it does when the weapon is
            /// ready: the skin round the wrist then bends as in the game. Returns how far the arm stays short of it.
            /// </summary>
            public float Place(Vector3 palm, Quaternion rotation)
            {
                _arm.Solve(palm, rotation, _body.rotation * (_left ? new Vector3(-0.7f, -1f, -0.1f) : new Vector3(1f, -1f, -0.1f)), 1f);
                _dirty = true;
                return Vector3.Distance(_arm.PalmPosition, palm);
            }

            public void Shape(in HandShape shape)
            {
                _arm.Shape(shape, 1f);
                _dirty = true;
            }

            /// <summary>The skin of a group from a joint on, now. 0 thumb, 1 index, 2 fingers, 3 palm.</summary>
            public List<Vector3> Points(int group, int joint)
            {
                if (_dirty)
                {
                    _dirty = false;
                    foreach (var v in _vertices)
                    {
                        var w = _weights[v];
                        _now[v] = Part(w.boneIndex0, w.weight0, v * 4) + Part(w.boneIndex1, w.weight1, v * 4 + 1) +
                                  Part(w.boneIndex2, w.weight2, v * 4 + 2) + Part(w.boneIndex3, w.weight3, v * 4 + 3);
                    }
                }

                _out.Clear();
                var t = _triangles[group * 3 + joint];
                for (var i = 0; i < t.Count; i += 3)
                {
                    Vector3 a = _now[t[i]], b = _now[t[i + 1]], c = _now[t[i + 2]];
                    _out.Add(a);
                    _out.Add((a + b) * 0.5f);
                    _out.Add((b + c) * 0.5f);
                    _out.Add((a + c) * 0.5f);
                    _out.Add((a + b + c) / 3f);
                }

                return _out;
            }

            private Vector3 Part(int bone, float weight, int at) => weight > 0f ? _bones[bone].TransformPoint(_rest[at]) * weight : Vector3.zero;
        }

        /// <summary>Signed distance to a weapon on a grid around a point.</summary>
        private sealed class DistanceField
        {
            private readonly float[] _d;
            private readonly int _n;
            private readonly float _cell;
            private readonly Vector3 _min;

            public DistanceField(GameObject weapon, Vector3 centre, float radius, float cell)
            {
                var probe = new MeshProbe();
                foreach (var filter in weapon.GetComponentsInChildren<MeshFilter>(false))
                {
                    var v = filter.sharedMesh.vertices;
                    var t = filter.sharedMesh.triangles;
                    var m = filter.transform.localToWorldMatrix;
                    for (var i = 0; i < t.Length; i += 3)
                    {
                        probe.Add(m.MultiplyPoint3x4(v[t[i]]), m.MultiplyPoint3x4(v[t[i + 1]]), m.MultiplyPoint3x4(v[t[i + 2]]));
                    }
                }

                _cell = cell;
                _n = Mathf.CeilToInt(2f * radius / cell) + 1;
                _min = centre - Vector3.one * radius;
                _d = new float[_n * _n * _n];
                Parallel.For(0, _n, z =>
                {
                    for (var y = 0; y < _n; y++)
                    {
                        for (var x = 0; x < _n; x++)
                        {
                            _d[(z * _n + y) * _n + x] = probe.Distance(_min + new Vector3(x, y, z) * _cell, 1f);
                        }
                    }
                });
            }

            private float At(Vector3 p)
            {
                p = (p - _min) / _cell;
                int x = Mathf.Clamp((int)p.x, 0, _n - 2), y = Mathf.Clamp((int)p.y, 0, _n - 2), z = Mathf.Clamp((int)p.z, 0, _n - 2);
                float fx = Mathf.Clamp01(p.x - x), fy = Mathf.Clamp01(p.y - y), fz = Mathf.Clamp01(p.z - z);
                float D(int i, int j, int k) => _d[((z + k) * _n + y + j) * _n + x + i];
                return Mathf.Lerp(
                    Mathf.Lerp(Mathf.Lerp(D(0, 0, 0), D(1, 0, 0), fx), Mathf.Lerp(D(0, 1, 0), D(1, 1, 0), fx), fy),
                    Mathf.Lerp(Mathf.Lerp(D(0, 0, 1), D(1, 0, 1), fx), Mathf.Lerp(D(0, 1, 1), D(1, 1, 1), fx), fy), fz);
            }

            public float Least(List<Vector3> points)
            {
                var least = 1f;
                foreach (var p in points)
                {
                    least = Mathf.Min(least, At(p));
                }

                return least;
            }

            /// <summary>The share of points within <paramref name="metres"/> of the surface.</summary>
            public float Near(List<Vector3> points, float metres)
            {
                var near = 0;
                foreach (var p in points)
                {
                    near += Mathf.Abs(At(p)) < metres ? 1 : 0;
                }

                return points.Count == 0 ? 0f : (float)near / points.Count;
            }
        }
    }
}
