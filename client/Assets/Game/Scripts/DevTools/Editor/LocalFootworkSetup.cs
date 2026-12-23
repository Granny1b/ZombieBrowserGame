using System;
using Game.Core;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using Object = UnityEngine.Object;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Puts the Hunter's slow side and back steps (<c>Hunter_Stand_*</c>, <c>Hunter_Crouch_*</c>, by name in the owner's art)
    /// into the clip set of the character and builds its controller again. Git-ignored output only; without the clips nothing
    /// changes.
    /// </summary>
    public sealed class LocalFootworkSetup : ILocalLook
    {
        private const string Pack = "GrandZ", Tag = "[Local Footwork]";

        /// <summary>Metres a second the steps were made for (HUNTER_STRIDE.md): 0.60 m in 20 frames, 0.78 m in 26.</summary>
        private const float Speed = 0.9f;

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

            var found = Fill(clips.Step, "Hunter_Stand_") + Fill(clips.CrouchStep, "Hunter_Crouch_");
            if (found == 0)
            {
                Debug.Log($"{Tag} no steps on this PC: the walk clips play at every speed");
                return;
            }

            InTime(clips.Step, clips.Walk, prefab);
            InTime(clips.CrouchStep, clips.Crouch, prefab);
            LocalAssetRegistrySetup.RenewAnimator(registry, clips);
            Debug.Log($"{Tag} {found} steps at {Speed} m/s, standing from {string.Join(" ", clips.Step.Phases)}, crouched from {string.Join(" ", clips.CrouchStep.Phases)}");
        }

        private static int Fill(CharacterAnimationClipSet.Directional ring, string name)
        {
            AnimationClip Find(string way) => LocalAssetRegistrySetup.FindByName<AnimationClip>(name + way, "t:AnimationClip", ".anim", Pack);
            ring.Left = Find("Left");
            ring.Right = Find("Right");
            ring.Back = Find("Back");
            ring.NaturalSpeed = Speed;
            return (ring.Left != null ? 1 : 0) + (ring.Right != null ? 1 : 0) + (ring.Back != null ? 1 : 0);
        }

        /// <summary>
        /// Starts each step where its feet go up and down together with those of the clip outside it: a blend tree plays its
        /// clips at the same share of their cycle, and out of step the two would cancel each other out.
        /// </summary>
        private static void InTime(CharacterAnimationClipSet.Directional steps, CharacterAnimationClipSet.Directional outside, GameObject prefab)
        {
            var a = steps.All();
            var b = outside.All();
            steps.Phases = new float[a.Length];
            for (var i = 0; i < a.Length; i++)
            {
                if (a[i].Clip == null || b[i].Clip == null)
                {
                    continue;
                }

                var step = Feet(prefab, a[i].Clip);
                var ring = Feet(prefab, b[i].Clip);
                steps.Phases[i] = BestOffset(step, ring) / (float)Samples;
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

        /// <summary>The left toes' height over the right ones', over one cycle.</summary>
        private static float[] Feet(GameObject prefab, AnimationClip clip)
        {
            var instance = Object.Instantiate(prefab);
            var graph = PlayableGraph.Create("Local Footwork");
            try
            {
                var animator = instance.GetComponentInChildren<Animator>();
                animator.applyRootMotion = false;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                var left = animator.GetBoneTransform(HumanBodyBones.LeftToes);
                var right = animator.GetBoneTransform(HumanBodyBones.RightToes);
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var playable = AnimationClipPlayable.Create(graph, clip);
                AnimationPlayableOutput.Create(graph, "Clip", animator).SetSourcePlayable(playable);
                var heights = new float[Samples];
                for (var i = 0; i < Samples; i++)
                {
                    playable.SetTime(clip.length * i / Samples);
                    graph.Evaluate(0f);
                    heights[i] = left.position.y - right.position.y;
                }

                return heights;
            }
            finally
            {
                graph.Destroy();
                Object.DestroyImmediate(instance);
            }
        }
    }
}
