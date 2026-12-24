using System;
using System.Linq;
using Game.Core;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using Object = UnityEngine.Object;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Puts the Hunter's leg clips (<c>Hunter_Stand_*</c>, <c>Hunter_Crouch_*</c>, by name in the owner's art) into the clip set of
    /// the character and builds its controller again: slow steps in eight directions, up and down a hill, landings and stops.
    /// Git-ignored output only; without the clips nothing changes.
    /// </summary>
    public sealed class LocalFootworkSetup : ILocalLook
    {
        private const string Pack = "GrandZ", Tag = "[Local Footwork]";

        /// <summary>The names in the order of Directional.All(), and the metres a second they were made for (HUNTER_STRIDE.md, HUNTER_MOVEMENT.md).</summary>
        private static readonly string[] Ways = { "Forward", "FrontRight", "Right", "BackRight", "Back", "BackLeft", "Left", "FrontLeft" };
        private static readonly float[] Speeds = { 1.2f, 1.112f, 0.9f, 0.9f, 0.9f, 0.9f, 0.9f, 1.112f };

        private const string ClipFolder = LocalAssetRegistrySetup.LocalFolder + "/Animation/Legs";

        /// <summary>How the names of the arm and finger muscles begin. Not the shoulders: those move the weapon hold too.</summary>
        private static readonly string[] Arms = { "Left Arm", "Right Arm", "Left Forearm", "Right Forearm", "Left Hand ", "Right Hand ", "LeftHand.", "RightHand." };

        private static readonly string[] Root = { "RootT.x", "RootT.y", "RootT.z" };

        /// <summary>Points of a cycle at which two clips are compared.</summary>
        private const int Samples = 40;

        [MenuItem("Tools/Setup/Add Footwork", priority = 12)]
        public static void CreateFromMenu() => EditorTaskRunner.Run("Add Footwork", () => LocalAssetRegistrySetup.Apply(new LocalFootworkSetup()));

        /// <summary>Batch-mode entry point.</summary>
        public static void CreateFromCommandLine() => CreateFromMenu();

        public void AddTo(AssetRegistry registry)
        {
            if (!LocalAssetRegistrySetup.TryCharacter(out var clips, out var prefab))
            {
                return;
            }

            var found = Fill(clips.Step, clips.Standing, clips.Idle, "Hunter_Stand_", prefab) + Fill(clips.CrouchStep, clips.Crouched, clips.CrouchIdle, "Hunter_Crouch_", prefab);
            if (found == 0)
            {
                Debug.Log($"{Tag} no steps on this PC: the walk clips play at every speed");
                return;
            }

            InTime(clips.Step, clips.Walk, prefab);
            InTime(clips.CrouchStep, clips.Crouch, prefab);
            LocalAssetRegistrySetup.RenewAnimator(registry, clips);
            Debug.Log($"{Tag} {found} clips, standing from {string.Join(" ", clips.Step.Phases)}, crouched from {string.Join(" ", clips.CrouchStep.Phases)}");
        }

        private static int Fill(CharacterAnimationClipSet.Directional ring, CharacterAnimationClipSet.Once once, AnimationClip idle, string name, GameObject prefab)
        {
            var found = 0;
            AnimationClip Find(string way)
            {
                var clip = LocalAssetRegistrySetup.FindByName<AnimationClip>(name + way, "t:AnimationClip", ".anim", Pack);
                found += clip != null ? 1 : 0;
                return clip == null || idle == null ? clip : WithArms(clip, idle, prefab);
            }

            (ring.Forward, ring.ForwardRight, ring.Right, ring.BackRight) = (Find(Ways[0]), Find(Ways[1]), Find(Ways[2]), Find(Ways[3]));
            (ring.Back, ring.BackLeft, ring.Left, ring.ForwardLeft) = (Find(Ways[4]), Find(Ways[5]), Find(Ways[6]), Find(Ways[7]));
            (ring.Uphill, ring.Downhill) = (Find("Uphill"), Find("Downhill"));
            (once.LandSoft, once.LandHard) = (Find("LandSoft"), Find("LandHard"));
            (once.StopLeft, once.StopRight, once.SprintBrake) = (Find("StopLeft"), Find("StopRight"), Find("SprintBrake"));
            ring.NaturalSpeed = Speeds[2];
            ring.Speeds = (float[])Speeds.Clone();
            return found;
        }

        /// <summary>
        /// A git-ignored copy of <paramref name="clip"/> in which the arms hang as in <paramref name="idle"/>. The clips move no arm:
        /// our solver puts the hands on the weapon, but with empty hands Unity would stretch both arms forward.
        /// </summary>
        private static AnimationClip WithArms(AnimationClip clip, AnimationClip idle, GameObject prefab)
        {
            var copy = Object.Instantiate(clip);
            copy.name = clip.name;
            var has = AnimationUtility.GetCurveBindings(clip).Select(b => b.propertyName).ToArray();
            foreach (var binding in AnimationUtility.GetCurveBindings(idle))
            {
                if (binding.type == typeof(Animator) && Array.Exists(Arms, a => binding.propertyName.StartsWith(a, StringComparison.Ordinal)) && !has.Contains(binding.propertyName))
                {
                    AnimationUtility.SetEditorCurve(copy, binding, AnimationCurve.Constant(0f, clip.length, AnimationUtility.GetEditorCurve(idle, binding).Evaluate(0f)));
                }
            }

            // A humanoid clip places the body's centre of mass, which the arms have moved: the hips have to stay where they were.
            var hips = Hips(prefab, clip) - Hips(prefab, copy);
            foreach (var binding in AnimationUtility.GetCurveBindings(copy))
            {
                var axis = Array.IndexOf(Root, binding.propertyName);
                if (axis >= 0)
                {
                    var curve = AnimationUtility.GetEditorCurve(copy, binding);
                    curve.keys = Array.ConvertAll(curve.keys, k =>
                    {
                        k.value += hips[axis];
                        return k;
                    });
                    AnimationUtility.SetEditorCurve(copy, binding, curve);
                }
            }

            LocalAssetRegistrySetup.EnsureFolder(ClipFolder);
            var path = $"{ClipFolder}/{clip.name}.anim";
            var made = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            if (made == null)
            {
                AssetDatabase.CreateAsset(copy, path);
                return copy;
            }

            EditorUtility.CopySerialized(copy, made);
            Object.DestroyImmediate(copy);
            EditorUtility.SetDirty(made);
            return made;
        }

        /// <summary>
        /// Starts each step where its feet go up and down together with those of the clip outside it and of the steps beside it:
        /// a blend tree plays its clips at the same share of their cycle, and out of step two would cancel each other out.
        /// </summary>
        private static void InTime(CharacterAnimationClipSet.Directional steps, CharacterAnimationClipSet.Directional outside, GameObject prefab)
        {
            var feet = Array.ConvertAll(steps.All(), c => Feet(prefab, c.Clip));
            var ring = Array.ConvertAll(outside.All(), c => Feet(prefab, c.Clip));
            var starts = InTime(feet, ring);
            steps.Phases = new float[CharacterAnimationClipSet.Directional.DownhillAt + 1];
            for (var i = 0; i < starts.Length; i++)
            {
                steps.Phases[i] = starts[i] / (float)Samples;
            }

            steps.Phases[CharacterAnimationClipSet.Directional.UphillAt] = BestOffset(Feet(prefab, steps.Uphill), ring[0]) / (float)Samples;
            steps.Phases[CharacterAnimationClipSet.Directional.DownhillAt] = BestOffset(Feet(prefab, steps.Downhill), ring[0]) / (float)Samples;
        }

        /// <summary>
        /// The sample each step of a ring starts at: first in time with the clip outside it alone, then with half a mind to the
        /// steps on both sides of it as they stand by then.
        /// </summary>
        public static int[] InTime(float[][] feet, float[][] outside)
        {
            var count = feet.Length;
            var starts = new int[count];
            for (var pass = 0; pass < 4; pass++)
            {
                for (var i = 0; i < count; i++)
                {
                    var target = new float[Samples];
                    Add(target, outside[i], 0, 1f);
                    if (pass > 0)
                    {
                        Add(target, feet[(i + 1) % count], starts[(i + 1) % count], 0.25f);
                        Add(target, feet[(i + count - 1) % count], starts[(i + count - 1) % count], 0.25f);
                    }

                    starts[i] = BestOffset(feet[i], target);
                }
            }

            return starts;
        }

        /// <summary>Adds a curve from <paramref name="start"/> on, all curves as large as each other.</summary>
        private static void Add(float[] sum, float[] curve, int start, float weight)
        {
            var size = Mathf.Sqrt(curve.Sum(x => x * x));
            for (var i = 0; i < sum.Length && size > 0f; i++)
            {
                sum[i] += weight * curve[(i + start) % curve.Length] / size;
            }
        }

        /// <summary>How many samples <paramref name="a"/> has to start later to go up and down with <paramref name="b"/>.</summary>
        internal static int BestOffset(float[] a, float[] b)
        {
            var best = 0;
            var most = float.NegativeInfinity;
            for (var offset = 0; offset < a.Length; offset++)
            {
                var sum = 0f;
                for (var i = 0; i < a.Length; i++)
                {
                    sum += a[(i + offset) % a.Length] * b[i];
                }

                if (sum > most)
                {
                    (most, best) = (sum, offset);
                }
            }

            return best;
        }

        /// <summary>The left toes' height over the right ones', over one cycle; all 0 without a clip.</summary>
        private static float[] Feet(GameObject prefab, AnimationClip clip) => Sample(prefab, clip, a =>
            a.GetBoneTransform(HumanBodyBones.LeftToes).position.y - a.GetBoneTransform(HumanBodyBones.RightToes).position.y);

        /// <summary>Where the hips are on average, in the unit of a clip's root curves.</summary>
        private static Vector3 Hips(GameObject prefab, AnimationClip clip) =>
            Sample(prefab, clip, a => a.GetBoneTransform(HumanBodyBones.LeftUpperLeg).position / a.humanScale).Aggregate((x, y) => x + y) / Samples;

        /// <summary>Reads something of the body at <see cref="Samples"/> points of the clip.</summary>
        private static T[] Sample<T>(GameObject prefab, AnimationClip clip, Func<Animator, T> read)
        {
            if (clip == null)
            {
                return new T[Samples];
            }

            var instance = Object.Instantiate(prefab);
            var graph = PlayableGraph.Create("Local Footwork");
            try
            {
                var animator = instance.GetComponentInChildren<Animator>();
                animator.applyRootMotion = false;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var playable = AnimationClipPlayable.Create(graph, clip);
                playable.SetApplyFootIK(false); // on by default, and these clips have no foot goals: both feet would stand still
                AnimationPlayableOutput.Create(graph, "Clip", animator).SetSourcePlayable(playable);
                var values = new T[Samples];
                for (var i = 0; i < Samples; i++)
                {
                    playable.SetTime(clip.length * i / Samples);
                    graph.Evaluate(0f);
                    values[i] = read(animator);
                }

                return values;
            }
            finally
            {
                graph.Destroy();
                Object.DestroyImmediate(instance);
            }
        }
    }
}
