using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
using Game.Net;
using Game.Player;
using NUnit.Framework;
using UnityEditor.Animations;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// Animation from gameplay state (ADR 003): velocity to MoveX/MoveZ/Speed, remote players from the interpolated poses
    /// and the broadcast's flags (step S5), Jump/Land edges, and the generated controller's parameters and blend tree layout.
    /// No paid clips are needed: the generator tests use empty in-memory clips.
    /// </summary>
    public sealed class CharacterAnimationTests
    {
        private const int TickRate = NetworkTimings.ServerTickRate;
        private const float Dt = 1f / TickRate;

        [Test]
        public void LocalPlanarVelocity_IsRelativeToTheYaw()
        {
            var v = new Vector3(0f, 3f, 4.5f); // forward along +Z, with some vertical speed (ignored)
            Assert.That(CharacterAnimationMath.LocalPlanarVelocity(v, 0f), Is.EqualTo(new Vector2(0f, 4.5f)));

            // Facing +X: moving +X is forward, moving +Z is to the left.
            var forward = CharacterAnimationMath.LocalPlanarVelocity(new Vector3(4.5f, 0f, 0f), 90f);
            Assert.That(forward.x, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(forward.y, Is.EqualTo(4.5f).Within(1e-4f));
            var left = CharacterAnimationMath.LocalPlanarVelocity(new Vector3(0f, 0f, 2f), 90f);
            Assert.That(left.x, Is.EqualTo(-2f).Within(1e-4f));
            Assert.That(left.y, Is.EqualTo(0f).Within(1e-4f));

            // Strafing right while facing 225 degrees.
            var yaw = 225f;
            var right = Quaternion.Euler(0f, yaw, 0f) * Vector3.right * 3f;
            var strafe = CharacterAnimationMath.LocalPlanarVelocity(right, yaw);
            Assert.That(strafe.x, Is.EqualTo(3f).Within(1e-4f));
            Assert.That(strafe.y, Is.EqualTo(0f).Within(1e-4f));
        }

        [Test]
        public void Smooth_ReachesTheTarget_AndSnapsWithoutSmoothTime()
        {
            var velocity = Vector2.zero;
            Assert.That(CharacterAnimationMath.Smooth(Vector2.zero, Vector2.one, ref velocity, 0f, Dt), Is.EqualTo(Vector2.one));

            var current = Vector2.zero;
            velocity = Vector2.zero;
            var previous = 0f;
            for (var i = 0; i < 60; i++)
            {
                current = CharacterAnimationMath.Smooth(current, new Vector2(0f, 4.5f), ref velocity, 0.1f, 1f / 60f);
                Assert.That(current.y, Is.GreaterThanOrEqualTo(previous), "monotonic");
                previous = current.y;
            }

            Assert.That(current.y, Is.EqualTo(4.5f).Within(0.01f));
        }

        [Test]
        public void SampleRemote_WalkingGivesTheWalkVelocity_OnTheGround()
        {
            var poses = new PoseBuffer();
            var yaw = 30f;
            var step = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward * (4.5f * Dt);
            for (uint t = 100; t < 110; t++)
            {
                poses.Add(t, PoseQuantization.Quantize(step * (t - 100)), yaw);
            }

            Assert.That(CharacterAnimationMath.SampleRemote(poses, new ViewTime(105, 0.4f), TickRate,
                out var velocity, out var pose), Is.True);
            Assert.That(pose.Airborne, Is.False);
            var local = CharacterAnimationMath.LocalPlanarVelocity(velocity, yaw);
            Assert.That(local.y, Is.EqualTo(4.5f).Within(0.25f), "1/128 m per tick = 0.23 m/s resolution");
            Assert.That(local.x, Is.EqualTo(0f).Within(0.25f));
            Assert.That(CharacterAnimationMath.SampleRemote(new PoseBuffer(), new ViewTime(3, 0f), TickRate, out _, out _),
                Is.False);
        }

        /// <summary>
        /// The real simulation on flat ground, quantized like the broadcast (QuantizedPose, then dequantized as the
        /// client stores it): walking forward, jump on tick 20.
        /// </summary>
        private static PoseBuffer JumpPoses(out Dictionary<uint, bool> grounded, params uint[] lost)
        {
            var settings = PlayerMotorSettings.Default;
            var state = new MotorState { Grounded = true };
            var poses = new PoseBuffer(64);
            grounded = new Dictionary<uint, bool>();
            for (uint t = 0; t < 60; t++)
            {
                var input = new PlayerInput { Move = Vector2.up, Buttons = t == 20 ? PlayerButtons.Jump : PlayerButtons.None };
                state = PlayerMotorSimulation.Step(state, input, Dt, settings, FlatGround.Instance);
                grounded[t] = state.Grounded;
                if (lost.Contains(t))
                {
                    continue;
                }

                var wire = new QuantizedPose
                {
                    Feet = PoseQuantization.ToGrid(state.Position),
                    Yaw = PoseQuantization.PackYaw(state.Yaw),
                    Pitch = PoseQuantization.PackPitch(state.Pitch),
                    Flags = PoseFlagBits.Pack(state.Posture, state.Aiming, !state.Grounded, false, state.Sprinting),
                };
                poses.Add(PoseQuantization.Dequantize(t, wire));
            }

            return poses;
        }

        [Test]
        public void SampleRemote_AirborneIsTheBroadcastFlag_SwitchingHalfWayBetweenTicks()
        {
            // Round 2 estimated this from the heights; the flag is exact: airborne at view tick t exactly when the
            // server state of t was airborne (alpha < 0.5), or of t + 1 (alpha >= 0.5).
            var poses = JumpPoses(out var grounded);
            for (uint t = 2; t < 58; t++)
            {
                foreach (var alpha in new[] { 0f, 0.49f, 0.51f })
                {
                    Assert.That(CharacterAnimationMath.SampleRemote(poses, new ViewTime(t, alpha), TickRate, out _, out var pose),
                        Is.True);
                    var expected = !(alpha < 0.5f ? grounded[t] : grounded[t + 1]);
                    Assert.That(pose.Airborne, Is.EqualTo(expected), $"view {t} + {alpha}");
                }
            }

            Assert.That(grounded.Values.Count(g => !g), Is.GreaterThan(10), "the jump really left the ground");
        }

        [Test]
        public void SampleRemote_LostStatesMidAir_BridgeWithTheNeighboursFlags_NeverLandEarly()
        {
            // States lost in mid-air: the bridged pose takes the flag of a neighbouring (airborne) state.
            var poses = JumpPoses(out var grounded, 25, 26, 27);
            Assert.That(grounded[24] || grounded[28], Is.False, "the lost ticks are inside the jump");
            for (var view = 24d; view < 28d; view += 0.25d)
            {
                var tick = (uint)view;
                CharacterAnimationMath.SampleRemote(poses, new ViewTime(tick, (float)(view - tick)), TickRate, out _, out var pose);
                Assert.That(pose.Airborne, Is.True, $"view {view}");
            }
        }

        [Test]
        public void RemoteInput_UsesTheBroadcastFlagsAndPitch()
        {
            var pose = new PoseSample
            {
                Yaw = 45f,
                Pitch = 20f, // looking down
                Flags = PoseFlagBits.Pack(Posture.Crouch, aiming: true, airborne: true, vaulting: false, sprinting: false),
            };
            var input = CharacterAnimationMath.RemoteInput(new Vector3(1f, 2f, 3f), pose);
            Assert.That(input.Velocity, Is.EqualTo(new Vector3(1f, 2f, 3f)));
            Assert.That(input.Yaw, Is.EqualTo(45f));
            Assert.That(input.Grounded, Is.False);
            Assert.That(input.Posture, Is.EqualTo(Posture.Crouch));
            Assert.That(input.Aiming, Is.True);
            Assert.That(input.AimPitch, Is.EqualTo(-20f), "AimPitch is positive up");
            Assert.That(input.Vaulting, Is.False);

            // Step S12: the vaulting flag reaches the animation.
            pose.Flags = PoseFlagBits.Pack(Posture.Stand, aiming: false, airborne: true, vaulting: true, sprinting: false);
            Assert.That(CharacterAnimationMath.RemoteInput(Vector3.zero, pose).Vaulting, Is.True);
        }

        [Test]
        public void GroundedEdges_JumpAtOnce_FallAfterTheDelay_LandOnce()
        {
            var d = new GroundedEdgeDetector { UngroundedDelay = 0.12f, JumpSpeed = 1f };
            Assert.That(d.Update(true, 0f, Dt), Is.EqualTo(GroundedEdge.None));
            Assert.That(d.Update(false, 5.5f, Dt), Is.EqualTo(GroundedEdge.Jump));
            Assert.That(d.Grounded, Is.False);
            Assert.That(d.Update(false, 2f, Dt), Is.EqualTo(GroundedEdge.None));
            Assert.That(d.Update(true, 0f, Dt), Is.EqualTo(GroundedEdge.Land));
            Assert.That(d.Update(true, 0f, Dt), Is.EqualTo(GroundedEdge.None));

            // A short ungrounded spell going down (a step): ignored, no Land afterwards.
            Assert.That(d.Update(false, -2f, Dt), Is.EqualTo(GroundedEdge.None));
            Assert.That(d.Update(false, -2.6f, Dt), Is.EqualTo(GroundedEdge.None));
            Assert.That(d.Update(true, 0f, Dt), Is.EqualTo(GroundedEdge.None));
            Assert.That(d.Grounded, Is.True);

            // Walking off a ledge: Fall after the delay, then Land.
            var edges = new List<GroundedEdge>();
            for (var i = 0; i < 10; i++)
            {
                edges.Add(d.Update(false, -2f - i, Dt));
            }

            Assert.That(edges.Count(e => e == GroundedEdge.Fall), Is.EqualTo(1));
            Assert.That(edges.IndexOf(GroundedEdge.Fall), Is.EqualTo(3), "0.12 s at 30 Hz");
            Assert.That(d.Update(true, 0f, Dt), Is.EqualTo(GroundedEdge.Land));
        }

        [Test]
        public void ParameterNames_AreTheStableSet()
        {
            Assert.That(CharacterAnimatorParameters.All, Is.EquivalentTo(new[]
                { "MoveX", "MoveZ", "Speed", "Grounded", "Jump", "Land", "Posture", "CrouchBlend", "AimPitch", "Aiming", "Vaulting", "StepSpeed" }));
        }

        [Test]
        public void Generator_EmptyClipSet_StillHasEveryParameterAndState()
        {
            var controller = new AnimatorController();
            var clips = ScriptableObject.CreateInstance<CharacterAnimationClipSet>();
            try
            {
                CharacterAnimatorGenerator.Populate(controller, clips, PlayerMotorSettings.Default);
                var names = controller.parameters.Select(p => p.name).ToArray();
                Assert.That(names, Is.EquivalentTo(CharacterAnimatorParameters.All));
                Assert.That(controller.parameters.First(p => p.name == "Grounded").defaultBool, Is.True);
                Assert.That(controller.parameters.First(p => p.name == "Jump").type, Is.EqualTo(AnimatorControllerParameterType.Trigger));

                var machine = controller.layers[0].stateMachine;
                var states = machine.states.Select(s => s.state.name).ToArray();
                Assert.That(states, Is.EquivalentTo(new[] { "Locomotion", "Jump", "Fall", "Land", "Vault" }));
                Assert.That(machine.defaultState.name, Is.EqualTo("Locomotion"));
                var postures = (BlendTree)machine.defaultState.motion;
                Assert.That(postures.blendType, Is.EqualTo(BlendTreeType.Simple1D), "standing and crouched, blended by the driver");
                Assert.That(postures.blendParameter, Is.EqualTo("CrouchBlend"));
                Assert.That(postures.children.Select(c => c.threshold), Is.EqualTo(new[] { 0f, 1f }));
                var tree = (BlendTree)postures.children[0].motion;
                Assert.That(tree.blendType, Is.EqualTo(BlendTreeType.FreeformDirectional2D));
                Assert.That(tree.blendParameter, Is.EqualTo("MoveX"));
                Assert.That(tree.blendParameterY, Is.EqualTo("MoveZ"));

                // Step S8: the crouched tree; D6: the IK pass is on for the spine pitch.
                Assert.That(((BlendTree)postures.children[1].motion).blendType, Is.EqualTo(BlendTreeType.FreeformDirectional2D));
                var locomotion = machine.defaultState;
                Assert.That(locomotion.transitions.Any(t => t.destinationState.name == "Fall"), Is.True, "walking off a ledge");
                Assert.That(controller.layers[0].iKPass, Is.True);

                // Step S12: Vault from any state while Vaulting is set (never restarting itself), back to Locomotion after.
                var vault = machine.states.Single(s => s.state.name == "Vault").state;
                var toVault = machine.anyStateTransitions.Single(t => t.destinationState == vault);
                Assert.That(toVault.conditions.Single().parameter, Is.EqualTo("Vaulting"));
                Assert.That(toVault.conditions.Single().mode, Is.EqualTo(AnimatorConditionMode.If));
                Assert.That(toVault.canTransitionToSelf, Is.False);
                var fromVault = vault.transitions.Single();
                Assert.That(fromVault.destinationState, Is.EqualTo(locomotion));
                Assert.That(fromVault.conditions.Single().mode, Is.EqualTo(AnimatorConditionMode.IfNot));
                Assert.That(fromVault.conditions.Single().parameter, Is.EqualTo("Vaulting"));
                Assert.That(controller.parameters.First(p => p.name == "Vaulting").type, Is.EqualTo(AnimatorControllerParameterType.Bool));
            }
            finally
            {
                Object.DestroyImmediate(clips);
            }
        }

        [Test]
        public void VaultClip_IsStretchedToTheVaultsDuration_WithinLimits()
        {
            var motor = PlayerMotorSettings.Default; // 12 ticks = 0.4 s
            Assert.That(CharacterAnimatorGenerator.VaultClipSpeed(0.8f, motor), Is.EqualTo(2f).Within(1e-5f));
            Assert.That(CharacterAnimatorGenerator.VaultClipSpeed(0.4f, motor), Is.EqualTo(1f).Within(1e-5f));
            Assert.That(CharacterAnimatorGenerator.VaultClipSpeed(5f, motor), Is.EqualTo(CharacterAnimatorGenerator.MaxVaultSpeed));
            Assert.That(CharacterAnimatorGenerator.VaultClipSpeed(0.05f, motor), Is.EqualTo(CharacterAnimatorGenerator.MinVaultSpeed));
            Assert.That(CharacterAnimatorGenerator.VaultClipSpeed(0f, motor), Is.EqualTo(1f), "no clip");
        }

        [Test]
        public void LocomotionPoints_UseTheMovementSpeeds_AndMatchClipSpeed()
        {
            var clips = ScriptableObject.CreateInstance<CharacterAnimationClipSet>();
            var made = new List<AnimationClip>();
            AnimationClip Clip(string name)
            {
                var c = new AnimationClip { name = name };
                made.Add(c);
                return c;
            }

            try
            {
                clips.Idle = Clip("idle");
                clips.Run.Forward = Clip("run_f");
                clips.Run.Right = Clip("run_r");
                clips.Run.BackLeft = Clip("run_bl");
                clips.Run.NaturalSpeed = 3f;
                clips.Walk.Forward = Clip("walk_f");
                clips.Walk.NaturalSpeed = 1.4f;
                clips.SprintForward = Clip("sprint");
                clips.SprintNaturalSpeed = 7f;

                var motor = PlayerMotorSettings.Default; // walk 2, run 4.5, sprint 7
                var points = CharacterAnimatorGenerator.LocomotionPoints(clips, motor);
                Point(points, "idle", Vector2.zero, 1f);
                Point(points, "walk_f", new Vector2(0f, 2f), 2f / 1.4f);
                Point(points, "run_f", new Vector2(0f, 4.5f), 1.5f);
                Point(points, "run_r", new Vector2(4.5f, 0f), 1.5f);
                Point(points, "run_bl", new Vector2(-1f, -1f).normalized * 4.5f, 1.5f);
                Point(points, "sprint", new Vector2(0f, 7f), 1f);
                Assert.That(points.Count, Is.EqualTo(6), "missing clips are left out");

                // The crouch tree: crouch idle at 0, the crouch ring at CrouchSpeed (2.2).
                clips.CrouchIdle = Clip("crouch_idle");
                clips.Crouch.Forward = Clip("crouch_f");
                clips.Crouch.Left = Clip("crouch_l");
                clips.Crouch.NaturalSpeed = 1.46f;
                var crouch = CharacterAnimatorGenerator.CrouchPoints(clips, motor);
                Point(crouch, "crouch_idle", Vector2.zero, 1f);
                Point(crouch, "crouch_f", new Vector2(0f, 2.2f), 2.2f / 1.46f);
                Point(crouch, "crouch_l", new Vector2(-2.2f, 0f), 2.2f / 1.46f);
                Assert.That(crouch.Count, Is.EqualTo(3));

                // The slow side and back steps: a ring at their own speed inside the walk and the crouch ring, with their phase.
                clips.Step.Left = Clip("step_l");
                clips.Step.NaturalSpeed = 0.9f;
                clips.Step.Phases = new[] { 0f, 0f, 0f, 0f, 0f, 0f, 0.5f, 0f };
                clips.CrouchStep.Back = Clip("crouch_step_b");
                clips.CrouchStep.NaturalSpeed = 0.9f;
                var slow = CharacterAnimatorGenerator.LocomotionPoints(clips, motor);
                Point(slow, "step_l", new Vector2(-0.9f, 0f), 1f);
                Assert.That(slow.Single(p => p.Clip.name == "step_l").Phase, Is.EqualTo(0.5f));
                Assert.That(slow.Count, Is.EqualTo(7));
                Point(CharacterAnimatorGenerator.CrouchPoints(clips, motor), "crouch_step_b", new Vector2(0f, -0.9f), 1f);
                clips.Step.NaturalSpeed = 1.9f;
                Assert.That(CharacterAnimatorGenerator.LocomotionPoints(clips, motor).Count, Is.EqualTo(6), "too close to the walk ring");

                clips.MatchClipSpeed = false;
                Assert.That(CharacterAnimatorGenerator.LocomotionPoints(clips, motor).All(p => p.TimeScale == 1f));
                Assert.That(CharacterAnimatorGenerator.TimeScale(4.5f, 1f, true), Is.EqualTo(CharacterAnimatorGenerator.MaxTimeScale));
                Assert.That(CharacterAnimatorGenerator.TimeScale(1f, 7f, true), Is.EqualTo(CharacterAnimatorGenerator.MinTimeScale));
                Assert.That(CharacterAnimatorGenerator.TimeScale(4.5f, 0f, true), Is.EqualTo(1f), "unknown natural speed");
            }
            finally
            {
                foreach (var c in made)
                {
                    Object.DestroyImmediate(c);
                }

                Object.DestroyImmediate(clips);
            }
        }

        private static void Point(List<CharacterAnimatorGenerator.Point> points, string clip, Vector2 position, float timeScale)
        {
            var p = points.Single(x => x.Clip.name == clip);
            Assert.That(Vector2.Distance(p.Position, position), Is.LessThan(1e-4f), clip);
            Assert.That(p.TimeScale, Is.EqualTo(timeScale).Within(1e-4f), clip);
        }
    }
}
