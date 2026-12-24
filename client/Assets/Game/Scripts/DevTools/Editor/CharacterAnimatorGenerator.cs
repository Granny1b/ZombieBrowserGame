using System;
using System.Collections.Generic;
using Game.Player;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Builds the character's Animator Controller from a <see cref="CharacterAnimationClipSet"/> with the
    /// <see cref="CharacterAnimatorParameters"/> names (ADR 003, "Animation"), so it can be regenerated at any time
    /// instead of being edited by hand. Layer 0:
    /// <list type="bullet">
    /// <item><b>Locomotion</b> (default): a 2D freeform directional blend tree on MoveX/MoveZ (m/s, local): idle at
    /// 0, the walk ring at the movement definition's WalkSpeed, the run ring at RunSpeed, sprint forward at
    /// SprintSpeed (<see cref="LocomotionPoints"/>). With <see cref="CharacterAnimationClipSet.MatchClipSpeed"/> each
    /// clip plays at placement speed / natural speed.</item>
    /// <item><b>Slow steps</b>: a ring inside the walk and the crouch ring (aiming at a walk), each clip at the speed it was
    /// made for, when the clip set has them; forward is blended with uphill and downhill by Slope. A whole ring shows only at a
    /// steady slow pace (Slow).</item>
    /// <item><b>Crouching</b> is part of Locomotion (ADR 003 step S8, since round 4 of ADR 005 a blend instead of a state):
    /// the crouch idle at 0 and the crouch ring at the movement definition's CrouchSpeed (<see cref="CrouchPoints"/>), mixed
    /// in by the driver's CrouchBlend.</item>
    /// <item><b>Jump</b> (Jump trigger), <b>Fall</b> (Grounded false, or the jump clip ends),
    /// <b>Land</b> (Land trigger; back to Locomotion at its end, or at once when moving faster than 1.5 m/s; Locomotion
    /// goes on to Crouch when the posture says so). With the clips for it a soft and a hard landing, standing and crouched,
    /// blended by LandHard.</item>
    /// <item><b>Stop</b>, only with the clips for it: the hips settle while the driver says Stopping (<see cref="AddStop"/>).</item>
    /// <item><b>Vault</b> (ADR 003 step S12): from any state while Vaulting is true, back to Locomotion when it is not;
    /// the clip (<see cref="CharacterAnimationClipSet.Vault"/>, else the jump start) plays once over the vault's
    /// duration (<see cref="VaultClipSpeed"/>).</item>
    /// </list>
    /// Layer 0 has the IK pass on: <see cref="PlayerAnimationDriver"/> spreads AimPitch over the spine bones in
    /// OnAnimatorIK (ADR 003 D6, procedural). Aiming is declared but not used by any state (no rifle clips yet).
    /// Root motion is not used (in-place clips, the instance's Animator has applyRootMotion off).
    /// The controller references the clips it is built from, so for Synty clips it is written into the git-ignored
    /// local folder (<see cref="LocalAssetRegistrySetup"/>), never into Assets/Game.
    /// </summary>
    public static class CharacterAnimatorGenerator
    {
        public const string LocomotionState = "Locomotion";
        public const string JumpState = "Jump";
        public const string FallState = "Fall";
        public const string LandState = "Land";
        public const string VaultState = "Vault";
        public const string StopState = "Stop";

        /// <summary>Playback speed limits of the vault clip (stretched or squeezed to the vault's duration).</summary>
        public const float MinVaultSpeed = 0.5f;
        public const float MaxVaultSpeed = 3f;

        /// <summary>Clip playback speed limits when matching the clip's natural speed to its placement.</summary>
        public const float MinTimeScale = 0.5f;
        public const float MaxTimeScale = 2f;

        /// <summary>One child of the locomotion blend tree.</summary>
        public readonly struct Point
        {
            public readonly Vector2 Position;
            public readonly AnimationClip Clip;
            public readonly float TimeScale;
            public readonly float Phase;

            /// <summary>The ring whose uphill and downhill clips are blended with this one, or null.</summary>
            public readonly CharacterAnimationClipSet.Directional Hills;

            public Point(Vector2 position, AnimationClip clip, float timeScale, float phase = 0f, CharacterAnimationClipSet.Directional hills = null)
            {
                Hills = hills;
                Phase = phase;
                Position = position;
                Clip = clip;
                TimeScale = timeScale;
            }
        }

        /// <summary>
        /// Deletes and recreates the controller at <paramref name="path"/> (references to the old one, such as the
        /// local registry's, must be set again; <see cref="LocalAssetRegistrySetup"/> does).
        /// </summary>
        public static AnimatorController CreateAt(string path, CharacterAnimationClipSet clips, PlayerMotorSettings motor)
        {
            if (AssetDatabase.LoadMainAssetAtPath(path) != null)
            {
                AssetDatabase.DeleteAsset(path);
            }

            var controller = AnimatorController.CreateAnimatorControllerAtPath(path);
            Populate(controller, clips, motor);
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            return controller;
        }

        /// <summary>
        /// Fills <paramref name="controller"/> (which has one empty base layer: a new asset, or an in-memory controller
        /// in tests) with the parameters and layer 0. Missing clips are skipped (an empty set still gives every
        /// parameter and state).
        /// </summary>
        public static void Populate(AnimatorController controller, CharacterAnimationClipSet clips, PlayerMotorSettings motor)
        {
            if (controller == null)
            {
                throw new ArgumentNullException(nameof(controller));
            }

            if (controller.layers.Length == 0)
            {
                controller.AddLayer("Base Layer");
            }

            AddParameters(controller, clips != null ? StepSpeed(clips.Step, motor.WalkSpeed) : 0f);
            var lands = clips != null && clips.Standing.Lands && clips.Crouched.Lands;
            var stops = clips != null && clips.Standing.Stops && clips.Crouched.Stops;

            if (clips != null && (clips.Step.Uphill != null && clips.Step.Downhill != null || clips.CrouchStep.Uphill != null && clips.CrouchStep.Downhill != null))
            {
                Add(controller, CharacterAnimatorParameters.Slope, AnimatorControllerParameterType.Float);
            }

            if (lands)
            {
                Add(controller, CharacterAnimatorParameters.LandHard, AnimatorControllerParameterType.Float);
            }

            if (stops)
            {
                Add(controller, CharacterAnimatorParameters.Stopping, AnimatorControllerParameterType.Bool);
                Add(controller, CharacterAnimatorParameters.StopKind, AnimatorControllerParameterType.Float);
            }

            var machine = controller.layers[0].stateMachine;
            var locomotion = machine.AddState(LocomotionState, new Vector3(300f, 100f, 0f));

            // With a step forward the ring lies in the way of every start and stop, so there is a tree with it and one without.
            var forward = clips != null && WalksForwardSlowly(clips);
            if (forward)
            {
                Add(controller, CharacterAnimatorParameters.Slow, AnimatorControllerParameterType.Float);
            }

            BlendTree Moves(string name, Func<bool, List<Point>> points) => !forward ? BuildTree(controller, name, points(true))
                : Blend(controller, name + " Pace", CharacterAnimatorParameters.Slow, Child(BuildTree(controller, name, points(false)), 0f), Child(BuildTree(controller, name + " Slow", points(true)), 1f));
            locomotion.motion = BuildPostures(controller, "Locomotion", Moves("Standing", slow => LocomotionPoints(clips, motor, slow)), Moves("Crouched", slow => CrouchPoints(clips, motor, slow)));
            machine.defaultState = locomotion;

            var jumpClip = clips != null ? (clips.JumpStart != null ? clips.JumpStart : clips.Fall) : null;
            var fallClip = clips != null ? (clips.Fall != null ? clips.Fall : clips.JumpStart) : null;
            var jump = machine.AddState(JumpState, new Vector3(550f, 0f, 0f));
            jump.motion = jumpClip;
            var fall = machine.AddState(FallState, new Vector3(800f, 100f, 0f));
            fall.motion = fallClip;
            var land = machine.AddState(LandState, new Vector3(550f, 220f, 0f));
            land.motion = clips == null ? null : !lands ? clips.Land : BuildPostures(controller, "Land",
                Blend(controller, "Standing Land", CharacterAnimatorParameters.LandHard, Child(clips.Standing.LandSoft, 0f), Child(clips.Standing.LandHard, 1f)),
                Blend(controller, "Crouched Land", CharacterAnimatorParameters.LandHard, Child(clips.Crouched.LandSoft, 0f), Child(clips.Crouched.LandHard, 1f)));

            // Order matters where two can fire in the same frame: Jump before Fall (a jump also clears Grounded).
            Transition(locomotion, jump, 0.1f, null, (AnimatorConditionMode.If, 0f, CharacterAnimatorParameters.Jump));
            var drop = Transition(locomotion, fall, 0.2f, null, (AnimatorConditionMode.IfNot, 0f, CharacterAnimatorParameters.Grounded));
            var touch = lands ? 0.13f : 0.1f; // the landing clips bend the knees further
            Transition(jump, land, touch, null, (AnimatorConditionMode.If, 0f, CharacterAnimatorParameters.Land));
            var sink = Transition(jump, fall, 0.2f, 0.9f);
            Transition(fall, land, touch, null, (AnimatorConditionMode.If, 0f, CharacterAnimatorParameters.Land));
            if (lands)
            {
                // A landing does not wait until the body has blended into the fall.
                drop.interruptionSource = sink.interruptionSource = TransitionInterruptionSource.Destination;
            }

            // Safety net: grounded again without a Land trigger (a trigger reset by a later jump).
            Transition(fall, locomotion, 0.2f, null, (AnimatorConditionMode.If, 0f, CharacterAnimatorParameters.Grounded));
            Transition(land, jump, 0.1f, null, (AnimatorConditionMode.If, 0f, CharacterAnimatorParameters.Jump));
            Transition(land, locomotion, 0.15f, null, (AnimatorConditionMode.Greater, 1.5f, CharacterAnimatorParameters.Speed));
            Transition(land, locomotion, 0.25f, 0.7f);

            // Vault (step S12): any state while Vaulting is set (the driver keeps Grounded true and fires no Jump/Land
            // then), the clip played once over the vault's duration; back to Locomotion when it ends (Locomotion goes on
            // to Fall by its own transitions).
            var vault = machine.AddState(VaultState, new Vector3(800f, 260f, 0f));
            var vaultClip = clips != null ? (clips.Vault != null ? clips.Vault : clips.JumpStart) : null;
            vault.motion = vaultClip;
            vault.speed = VaultClipSpeed(vaultClip != null ? vaultClip.length : 0f, motor);
            var toVault = machine.AddAnyStateTransition(vault);
            toVault.duration = 0.08f;
            toVault.hasFixedDuration = true;
            toVault.hasExitTime = false;
            toVault.canTransitionToSelf = false;
            toVault.AddCondition(AnimatorConditionMode.If, 0f, CharacterAnimatorParameters.Vaulting);
            Transition(vault, locomotion, 0.15f, null, (AnimatorConditionMode.IfNot, 0f, CharacterAnimatorParameters.Vaulting));

            if (stops)
            {
                AddStop(controller, machine, clips, locomotion, jump, fall);
            }

            // D6: the driver sets the spine's aim pitch in OnAnimatorIK, which Unity calls only with the IK pass on.
            var layers = controller.layers;
            layers[0].iKPass = true;
            controller.layers = layers;
        }

        /// <summary>
        /// The crouch blend tree's children, pure: the crouch idle at 0 and the crouch ring at
        /// <see cref="PlayerMotorSettings.CrouchSpeed"/> (step S8; walking or aiming while crouched is slower and blends
        /// towards idle). Missing clips are left out.
        /// </summary>
        public static List<Point> CrouchPoints(CharacterAnimationClipSet clips, PlayerMotorSettings motor, bool slow = true)
        {
            var points = new List<Point>();
            if (clips == null)
            {
                return points;
            }

            if (clips.CrouchIdle != null)
            {
                points.Add(new Point(Vector2.zero, clips.CrouchIdle, 1f));
            }

            AddRing(points, slow ? clips.CrouchStep : null, StepSpeed(clips.CrouchStep, motor.CrouchSpeed), clips.MatchClipSpeed, WalksForwardSlowly(clips));
            AddRing(points, clips.Crouch, motor.CrouchSpeed, clips.MatchClipSpeed);
            return points;
        }

        /// <summary>
        /// The locomotion blend tree's children, pure: idle at 0; walk ring at <see cref="PlayerMotorSettings.WalkSpeed"/>
        /// (the walk gait, step S7; kept below 80% of the run ring so the rings never overlap); run ring at
        /// <see cref="PlayerMotorSettings.RunSpeed"/>; sprint forward at <see cref="PlayerMotorSettings.SprintSpeed"/>.
        /// Backward and sideways rings sit at the full gait speed although the motor moves slower there
        /// (<see cref="PlayerMotorSettings.BackStrafeMultiplier"/>): the blend tree then plays them at the matching
        /// weight between idle and the ring. Missing clips are left out.
        /// </summary>
        public static List<Point> LocomotionPoints(CharacterAnimationClipSet clips, PlayerMotorSettings motor, bool slow = true)
        {
            var points = new List<Point>();
            if (clips == null)
            {
                return points;
            }

            var runSpeed = motor.RunSpeed;
            if (clips.Idle != null)
            {
                points.Add(new Point(Vector2.zero, clips.Idle, 1f));
            }

            var walkSpeed = Mathf.Min(motor.WalkSpeed, 0.8f * runSpeed);
            AddRing(points, slow ? clips.Step : null, StepSpeed(clips.Step, walkSpeed), clips.MatchClipSpeed, WalksForwardSlowly(clips));
            AddRing(points, clips.Walk, walkSpeed, clips.MatchClipSpeed);
            AddRing(points, clips.Run, runSpeed, clips.MatchClipSpeed);

            if (clips.SprintForward != null && motor.SprintSpeed > runSpeed)
            {
                points.Add(new Point(new Vector2(0f, motor.SprintSpeed), clips.SprintForward,
                    TimeScale(motor.SprintSpeed, clips.SprintNaturalSpeed, clips.MatchClipSpeed)));
            }

            return points;
        }

        /// <summary>
        /// Playback speed that makes a clip of <paramref name="clipLength"/> seconds last one vault
        /// (<see cref="VaultSettings.DurationTicks"/> at <see cref="Game.Net.NetworkTimings.ServerTickRate"/>), clamped to
        /// [<see cref="MinVaultSpeed"/>, <see cref="MaxVaultSpeed"/>]; 1 without a clip.
        /// </summary>
        public static float VaultClipSpeed(float clipLength, PlayerMotorSettings motor)
        {
            var seconds = PlayerMotorSimulation.VaultDuration(motor) / (float)Game.Net.NetworkTimings.ServerTickRate;
            if (!(clipLength > 0f) || !(seconds > 0f))
            {
                return 1f;
            }

            return Mathf.Clamp(clipLength / seconds, MinVaultSpeed, MaxVaultSpeed);
        }

        /// <summary>placement / natural, clamped to [<see cref="MinTimeScale"/>, <see cref="MaxTimeScale"/>]; 1 when unknown or off.</summary>
        public static float TimeScale(float placementSpeed, float naturalSpeed, bool match)
        {
            if (!match || !(naturalSpeed > 0f) || !(placementSpeed > 0f))
            {
                return 1f;
            }

            return Mathf.Clamp(placementSpeed / naturalSpeed, MinTimeScale, MaxTimeScale);
        }

        /// <summary>Both slow steps forward are there. With only a part of them the forward half is left out: no tree could keep it out of the way.</summary>
        private static bool WalksForwardSlowly(CharacterAnimationClipSet clips) => clips.Step.Forward != null && clips.CrouchStep.Forward != null;

        private static void AddRing(List<Point> points, CharacterAnimationClipSet.Directional ring, float speed, bool match, bool forward = true)
        {
            if (ring == null || !(speed > 0f))
            {
                return;
            }

            var all = ring.All();
            for (var i = 0; i < all.Length; i++)
            {
                if (all[i].Clip != null && (forward || all[i].Direction.y < 0.01f))
                {
                    var own = ring.Speed(i);
                    points.Add(own > 0f ? new Point(all[i].Direction * own, all[i].Clip, 1f, ring.Phase(i), i == 0 && ring.Uphill != null && ring.Downhill != null ? ring : null)
                        : new Point(all[i].Direction * speed, all[i].Clip, TimeScale(speed, ring.NaturalSpeed, match), ring.Phase(i)));
                }
            }
        }

        /// <summary>The speed of the side and back steps of a slow ring, 0 = left out: no clips, or it does not fit inside the ring at <paramref name="outside"/>.</summary>
        private static float StepSpeed(CharacterAnimationClipSet.Directional steps, float outside)
        {
            var speed = steps != null ? steps.NaturalSpeed : 0f;
            return speed > 0f && Mathf.Max(speed, Mathf.Max(steps.Speeds)) <= 0.8f * outside && Array.Exists(steps.All(), c => c.Clip != null) ? speed : 0f;
        }

        private static void AddParameters(AnimatorController controller, float stepSpeed)
        {
            foreach (var existing in controller.parameters)
            {
                if (existing.name == CharacterAnimatorParameters.StepSpeed)
                {
                    controller.RemoveParameter(existing);
                    break;
                }
            }

            controller.AddParameter(new AnimatorControllerParameter
            {
                name = CharacterAnimatorParameters.StepSpeed, type = AnimatorControllerParameterType.Float, defaultFloat = stepSpeed,
            });
            Add(controller, CharacterAnimatorParameters.MoveX, AnimatorControllerParameterType.Float);
            Add(controller, CharacterAnimatorParameters.MoveZ, AnimatorControllerParameterType.Float);
            Add(controller, CharacterAnimatorParameters.Speed, AnimatorControllerParameterType.Float);
            Add(controller, CharacterAnimatorParameters.Grounded, AnimatorControllerParameterType.Bool, defaultBool: true);
            Add(controller, CharacterAnimatorParameters.Jump, AnimatorControllerParameterType.Trigger);
            Add(controller, CharacterAnimatorParameters.Land, AnimatorControllerParameterType.Trigger);
            Add(controller, CharacterAnimatorParameters.Posture, AnimatorControllerParameterType.Int);
            Add(controller, CharacterAnimatorParameters.CrouchBlend, AnimatorControllerParameterType.Float);
            Add(controller, CharacterAnimatorParameters.AimPitch, AnimatorControllerParameterType.Float);
            Add(controller, CharacterAnimatorParameters.Aiming, AnimatorControllerParameterType.Bool);
            Add(controller, CharacterAnimatorParameters.Vaulting, AnimatorControllerParameterType.Bool);
        }

        private static void Add(AnimatorController controller, string name, AnimatorControllerParameterType type,
            bool defaultBool = false)
        {
            foreach (var existing in controller.parameters)
            {
                if (existing.name == name)
                {
                    return;
                }
            }

            controller.AddParameter(new AnimatorControllerParameter { name = name, type = type, defaultBool = defaultBool });
        }

        /// <summary>
        /// Standing and crouched locomotion in one state, blended by the driver's eased CrouchBlend: a state transition blends
        /// at an even rate, so the body started down and stopped dead within a frame.
        /// </summary>
        private static BlendTree BuildPostures(AnimatorController controller, string name, BlendTree standing, BlendTree crouched) =>
            Blend(controller, name, CharacterAnimatorParameters.CrouchBlend, Child(standing, 0f), Child(crouched, 1f));

        private static ChildMotion Child(Motion motion, float threshold, float phase = 0f) => new ChildMotion
        {
            motion = motion, threshold = threshold, timeScale = 1f, cycleOffset = phase, directBlendParameter = CharacterAnimatorParameters.MoveX,
        };

        private static BlendTree Blend(AnimatorController controller, string name, string parameter, params ChildMotion[] children)
        {
            var tree = new BlendTree
            {
                name = name, blendType = BlendTreeType.Simple1D, blendParameter = parameter,
                useAutomaticThresholds = false, hideFlags = HideFlags.HideInHierarchy,
            };
            if (!string.IsNullOrEmpty(AssetDatabase.GetAssetPath(controller)))
            {
                AssetDatabase.AddObjectToAsset(tree, controller);
            }

            tree.children = children;
            return tree;
        }

        /// <summary>
        /// The hips settle after a stop. The state is left the moment the driver says so, also half way in: the motor decides, and
        /// a player who goes on running is never held back.
        /// </summary>
        private static void AddStop(AnimatorController controller, AnimatorStateMachine machine, CharacterAnimationClipSet clips, AnimatorState locomotion, AnimatorState jump, AnimatorState fall)
        {
            BlendTree Kinds(string name, CharacterAnimationClipSet.Once from) => Blend(controller, name, CharacterAnimatorParameters.StopKind,
                Child(from.StopLeft, 0f), Child(from.StopRight, 1f), Child(from.SprintBrake, 2f));
            var stop = machine.AddState(StopState, new Vector3(300f, 260f, 0f));
            stop.motion = BuildPostures(controller, "Stop", Kinds("Standing Stop", clips.Standing), Kinds("Crouched Stop", clips.Crouched));
            var into = Transition(locomotion, stop, 0.12f, null, (AnimatorConditionMode.If, 0f, CharacterAnimatorParameters.Stopping));
            into.interruptionSource = TransitionInterruptionSource.Destination;
            into.offset = 0.25f; // where the weight is lowest: a runner is low already, and would rise and sink again
            Transition(stop, jump, 0.1f, null, (AnimatorConditionMode.If, 0f, CharacterAnimatorParameters.Jump));
            Transition(stop, fall, 0.2f, null, (AnimatorConditionMode.IfNot, 0f, CharacterAnimatorParameters.Grounded));
            Transition(stop, locomotion, 0.12f, null, (AnimatorConditionMode.IfNot, 0f, CharacterAnimatorParameters.Stopping)).offset = 0.35f; // runs on from the low part of a stride
        }

        private static BlendTree BuildTree(AnimatorController controller, string name, List<Point> points)
        {
            var tree = new BlendTree
            {
                name = name,
                blendType = BlendTreeType.FreeformDirectional2D,
                blendParameter = CharacterAnimatorParameters.MoveX,
                blendParameterY = CharacterAnimatorParameters.MoveZ,
                useAutomaticThresholds = false,
                hideFlags = HideFlags.HideInHierarchy,
            };

            if (!string.IsNullOrEmpty(AssetDatabase.GetAssetPath(controller)))
            {
                AssetDatabase.AddObjectToAsset(tree, controller);
            }

            var children = new List<ChildMotion>();
            foreach (var point in points)
            {
                children.Add(new ChildMotion
                {
                    motion = point.Hills == null ? point.Clip : Blend(controller, name + " Forward", CharacterAnimatorParameters.Slope,
                        Child(point.Hills.Downhill, -CharacterAnimationClipSet.Directional.SlopeDegrees, point.Hills.Phase(CharacterAnimationClipSet.Directional.DownhillAt)),
                        Child(point.Clip, 0f, point.Phase),
                        Child(point.Hills.Uphill, CharacterAnimationClipSet.Directional.SlopeDegrees, point.Hills.Phase(CharacterAnimationClipSet.Directional.UphillAt))),
                    position = point.Position,
                    timeScale = point.TimeScale,
                    cycleOffset = point.Hills == null ? point.Phase : 0f,
                    directBlendParameter = CharacterAnimatorParameters.MoveX,
                });
            }

            tree.children = children.ToArray();
            return tree;
        }

        private static AnimatorStateTransition Transition(AnimatorState from, AnimatorState to, float duration, float? exitTime,
            params (AnimatorConditionMode Mode, float Threshold, string Parameter)[] conditions)
        {
            var t = from.AddTransition(to);
            t.duration = duration;
            t.hasFixedDuration = true;
            t.hasExitTime = exitTime.HasValue;
            if (exitTime.HasValue)
            {
                t.exitTime = exitTime.Value;
            }

            t.interruptionSource = TransitionInterruptionSource.None;
            foreach (var (mode, threshold, parameter) in conditions)
            {
                t.AddCondition(mode, threshold, parameter);
            }

            return t;
        }
    }
}
