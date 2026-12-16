using System;
using Game.Core;
using Game.Player;
using Game.Weapons;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using Object = UnityEngine.Object;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Records the owner's bought animation clips on the player's model as <see cref="BodyMotion"/>s in the git-ignored local
    /// registry override (asset ids <c>motion.*</c>). Clips are looked up by name in the paid folders; nothing committed
    /// references one, and without them the weapon system's own motion stays. Run by <see cref="LocalWeaponSetup"/>.
    /// </summary>
    public static class LocalMotionSetup
    {
        public const string MotionFolder = LocalAssetRegistrySetup.LocalFolder + "/Motions";

        private const int FrameCount = 97;
        private const string Tag = "[Local Motions]";

        private sealed class Source
        {
            public string Id, File, Weapon;

            /// <summary>Motion time (0..1) to clip seconds.</summary>
            public Vector2[] Times;

            public float Raised, Through;

            /// <summary>How much of the clip's turning to the sides is kept: recorded fights turn further than a player who aims.</summary>
            public float Turning = 1f;

            /// <summary>How much of the clip's way down and aside the hips go, and how far apart its feet stand.</summary>
            public float HipMove = 1f, Stride = 1f;
        }

        private static readonly Source[] Sources =
        {
            new Source
            {
                Id = "motion.swing_two_handed", File = "HumanM@Attack2H01", Weapon = "weapon.melee_fireaxe", Raised = 0.333f, Through = 0.533f,
                Times = new[]
                {
                    // The blow itself passes slower than the actor's, whose hands go at 30 m/s: ours are seen at 60 frames a second.
                    new Vector2(0f, 0.1f), new Vector2(0.2f, 0.36f), new Vector2(0.27f, 0.43f), new Vector2(0.333f, 0.49f), new Vector2(0.365f, 0.515f),
                    new Vector2(0.40f, 0.537f), new Vector2(0.44f, 0.558f), new Vector2(0.48f, 0.58f), new Vector2(0.52f, 0.61f), new Vector2(0.56f, 0.65f), new Vector2(0.61f, 0.7f),
                    new Vector2(0.75f, 0.86f), new Vector2(1f, 1.25f),
                },
                Turning = 0.62f, HipMove = 0.7f, Stride = 0.6f,
            },
        };

        /// <summary>Records every motion whose clip is on this PC.</summary>
        internal static void AddTo(AssetRegistry registry)
        {
            if (!registry.TryGet(AssetRegistry.PlayerCharacterId, out var character) || character.Prefab == null)
            {
                return;
            }

            LocalAssetRegistrySetup.EnsureFolder(MotionFolder);
            foreach (var source in Sources)
            {
                var clip = FindClip(source.File);
                if (clip == null)
                {
                    Debug.Log($"{Tag} {source.Id}: no clip {source.File} on this PC (the weapon system's own motion stays)");
                    continue;
                }

                var path = $"{MotionFolder}/{source.Id}.asset";
                var motion = AssetDatabase.LoadAssetAtPath<BodyMotion>(path);
                if (motion == null)
                {
                    motion = ScriptableObject.CreateInstance<BodyMotion>();
                    AssetDatabase.CreateAsset(motion, path);
                }

                Record(motion, source, clip, character);
                EditorUtility.SetDirty(motion);
                registry.Set(new AssetRegistry.Entry { Id = source.Id, Data = motion, Scale = 1f });
                Debug.Log($"{Tag} {source.Id}: {motion.Frames.Length} frames from {source.File} in {path}, git-ignored");
            }
        }

        private static AnimationClip FindClip(string file)
        {
            var model = LocalAssetRegistrySetup.FindByName<GameObject>(file, "t:Model", ".fbx");
            if (model == null)
            {
                return null;
            }

            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(model)))
            {
                if (asset is AnimationClip clip && !clip.name.StartsWith("__", StringComparison.Ordinal) && clip.humanMotion)
                {
                    return clip;
                }
            }

            return null;
        }

        private static void Record(BodyMotion motion, Source source, AnimationClip clip, AssetRegistry.Entry character)
        {
            var visuals = WeaponVisualsGenerator.Ensure();
            var entry = Array.Find(visuals.Entries, e => e.ModelId == source.Weapon && !string.IsNullOrEmpty(e.PrefabName));
            var instance = Object.Instantiate(character.Prefab);
            var graph = PlayableGraph.Create("Local Motion");
            try
            {
                instance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                var animator = instance.GetComponentInChildren<Animator>();
                if (animator.avatar == null)
                {
                    animator.avatar = character.Avatar;
                }

                animator.applyRootMotion = false;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate; // nothing is drawn here
                var body = animator.transform;
                var bones = Array.ConvertAll(new[]
                {
                    HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest, HumanBodyBones.Neck, HumanBodyBones.Head,
                }, animator.GetBoneTransform);
                var rest = Array.ConvertAll(bones, b => b != null ? b.rotation : Quaternion.identity);
                var top = bones[2] != null ? 2 : bones[1] != null ? 1 : 0;
                var right = new ArmIk(animator, false);
                var left = new ArmIk(animator, true);
                var armRest = new[] { right.Read(), left.Read() };
                var rightElbow = animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
                var leftElbow = animator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
                var rightLeg = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
                var leftLeg = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
                var rightFoot = animator.GetBoneTransform(HumanBodyBones.RightToes);
                var leftFoot = animator.GetBoneTransform(HumanBodyBones.LeftToes);
                var restHips = (rightLeg.position + leftLeg.position) * 0.5f - (rightFoot.position + leftFoot.position) * 0.5f;
                var restStride = leftFoot.position - rightFoot.position;

                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var playable = AnimationClipPlayable.Create(graph, clip);
                AnimationPlayableOutput.Create(graph, "Clip", animator).SetSourcePlayable(playable);
                var curve = Curve(source.Times);
                motion.Raised = source.Raised;
                motion.Through = source.Through;
                motion.Frames = new BodyMotion.Frame[FrameCount];
                for (var i = 0; i < FrameCount; i++)
                {
                    playable.SetTime(curve.Evaluate(i / (FrameCount - 1f)));
                    graph.Evaluate();
                    var turns = new Quaternion[bones.Length];
                    for (var b = 0; b < bones.Length; b++)
                    {
                        turns[b] = bones[b] != null ? Less(bones[b].rotation * Quaternion.Inverse(rest[b]), source.Turning) : Quaternion.identity;
                    }

                    // The weapon where the clip's right hand has it, by our own grip on it.
                    var chest = Quaternion.Inverse(bones[top].rotation * Quaternion.Inverse(rest[top]));
                    var weapon = right.PalmRotation * Quaternion.Inverse(Quaternion.Euler(entry.GripEuler));
                    var place = right.PalmPosition - weapon * entry.GripPosition;
                    var across = rightLeg.position - leftLeg.position;
                    var hips = (rightLeg.position + leftLeg.position) * 0.5f - (rightFoot.position + leftFoot.position) * 0.5f - restHips;
                    if (i == 0)
                    {
                        motion.Step = Vector3.ProjectOnPlane(leftFoot.position - rightFoot.position - restStride, Vector3.up) * source.Stride;
                    }

                    motion.Frames[i] = new BodyMotion.Frame
                    {
                        Spine = turns[0], Chest = turns[1], UpperChest = turns[2], Neck = turns[3], Head = turns[4],
                        WeaponPosition = chest * (place - bones[top].position), WeaponRotation = chest * weapon,
                        RightElbow = chest * Elbow(right.Shoulder.position, rightElbow.position, right.PalmPosition),
                        LeftElbow = chest * Elbow(left.Shoulder.position, leftElbow.position, left.PalmPosition),
                        Hips = new Vector3(hips.x, hips.y, hips.z) * source.HipMove,
                        HipYaw = -Mathf.Atan2(across.z, across.x) * Mathf.Rad2Deg * source.Turning,
                    };
                }

                var fitter = new MotionFitter(motion.Frames, animator, right, left, bones[top], rest[top], entry, armRest);
                motion.Frames = fitter.Fit();
                Debug.Log($"{Tag} {source.Id}: fitted, worst joint {fitter.WorstJoint:0.0} deg over ({fitter.WorstName}), worst palm {fitter.WorstPalm * 1000f:0.0} mm off");
            }
            finally
            {
                graph.Destroy();
                Object.DestroyImmediate(instance);
            }
        }

        private static Vector3 Elbow(Vector3 shoulder, Vector3 elbow, Vector3 hand) =>
            Vector3.ProjectOnPlane(elbow - shoulder, hand - shoulder).normalized;

        /// <summary>A turn with only <paramref name="share"/> of its turning to the side.</summary>
        private static Quaternion Less(Quaternion turn, float share)
        {
            var forward = turn * Vector3.forward;
            var yaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
            return Quaternion.AngleAxis(-yaw * (1f - share), Vector3.up) * turn;
        }

        /// <summary>A smooth curve through the points that never goes back (monotone cubic).</summary>
        private static AnimationCurve Curve(Vector2[] points)
        {
            var keys = new Keyframe[points.Length];
            for (var i = 0; i < points.Length; i++)
            {
                var before = i > 0 ? Slope(points[i - 1], points[i]) : Slope(points[0], points[1]);
                var after = i < points.Length - 1 ? Slope(points[i], points[i + 1]) : before;
                var slope = 2f * before * after / (before + after);
                keys[i] = new Keyframe(points[i].x, points[i].y, slope, slope);
            }

            return new AnimationCurve(keys);
        }

        private static float Slope(Vector2 a, Vector2 b) => (b.y - a.y) / (b.x - a.x);
    }
}
