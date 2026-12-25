using System;
using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
using Game.Net;
using Game.Player;
using NUnit.Framework;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// The Hunter's legs (ADR 046, K8): slow steps in eight directions, hills, landings and stops in the generated controller,
    /// and what the driver feeds it. In-memory clips and a skeleton made here: no bought art.
    /// </summary>
    public sealed class HunterLegsTests
    {
        private const float Dt = 1f / 60f;
        private readonly List<Object> _made = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            _made.ForEach(Object.DestroyImmediate);
            _made.Clear();
        }

        [Test]
        public void Stop_BeginsOnce_AndEndsAtTheFirstStep()
        {
            var stop = new StopDetector();
            Assert.That(stop.Update(7f, 3f, true, Dt, out _), Is.False);
            Assert.That(stop.Update(3f, 3f, true, Dt, out _), Is.False, "slower, but not standing");
            Assert.That(stop.Update(0f, 3f, true, Dt, out var from), Is.True);
            Assert.That(from, Is.EqualTo(7f), "the speed it was stopped from");
            Assert.That(stop.Stopping, Is.True);
            Assert.That(stop.Update(0f, 3f, true, Dt, out _), Is.False, "once a stop");
            stop.Update(1f, 3f, true, Dt, out _);
            Assert.That(stop.Stopping, Is.False, "the player goes on: nothing holds him back");

            stop.Update(5f, 3f, true, Dt, out _);
            Assert.That(stop.Update(0f, 3f, true, Dt, out _), Is.True);
            for (var t = 0f; t < 0.5f; t += Dt)
            {
                Assert.That(stop.Update(0f, 3f, true, Dt, out _), Is.False);
            }

            Assert.That(stop.Stopping, Is.False, "settled");
        }

        [Test]
        public void Stop_NotFromAWalk_NotInTheAir_NotAfterSlowingDown()
        {
            var stop = new StopDetector();
            stop.Update(2f, 3f, true, Dt, out _);
            Assert.That(stop.Update(0f, 3f, true, Dt, out _), Is.False, "from a walk");
            stop.Update(7f, 3f, false, Dt, out _);
            Assert.That(stop.Update(0f, 3f, false, Dt, out _), Is.False, "in the air");

            stop = new StopDetector();
            stop.Update(7f, 3f, true, Dt, out _);
            for (var t = 0f; t < 0.5f; t += Dt)
            {
                stop.Update(2f, 3f, true, Dt, out _);
            }

            Assert.That(stop.Update(0f, 3f, true, Dt, out _), Is.False, "he walked in between");
        }

        [Test]
        public void Slope_IsTheRiseAlongTheWay()
        {
            var rise = CharacterAnimationMath.Rise(Quaternion.Euler(-15f, 0f, 0f) * Vector3.up); // rises to the north
            Assert.That(CharacterAnimationMath.SlopeAlong(rise, Vector3.forward * 3f), Is.EqualTo(15f).Within(0.01f));
            Assert.That(CharacterAnimationMath.SlopeAlong(rise, Vector3.back), Is.EqualTo(-15f).Within(0.01f));
            Assert.That(CharacterAnimationMath.SlopeAlong(rise, Vector3.right), Is.EqualTo(0f).Within(0.01f), "across the hill");
            Assert.That(CharacterAnimationMath.SlopeAlong(rise, Vector3.zero), Is.EqualTo(0f));
            Assert.That(CharacterAnimationMath.Rise(Vector3.up), Is.EqualTo(Vector2.zero));
            Assert.That(CharacterAnimationMath.Rise(Vector3.right), Is.EqualTo(Vector2.zero), "a wall is no hill");
        }

        [Test]
        public void SlowSteps_ShowAtASlowPace_NotInAStart()
        {
            var s = CharacterAnimationSettings.Default;
            var motor = PlayerMotorSettings.Default;
            Assert.That(CharacterAnimationMath.IsSlow(motor.WalkSpeed * motor.AimSpeedMultiplier, 0f, s), Is.True, "aiming at a walk");
            Assert.That(CharacterAnimationMath.IsSlow(motor.CrouchSpeed * motor.AimSpeedMultiplier, 0f, s), Is.True, "aiming crouched");
            Assert.That(CharacterAnimationMath.IsSlow(motor.WalkSpeed - 0.115f, 0f, s), Is.False, "a remote walker, as rounded by the net");
            Assert.That(CharacterAnimationMath.IsSlow(1.2f, 30f, s), Is.False, "passing through on the way to a run");
        }

        [Test]
        public void Generator_WithAllClips_HasTheStates_AndEachStepAtItsOwnSpeed()
        {
            var clips = Clips();
            var controller = Generate(clips);
            Assert.That(controller.parameters.Select(p => p.name), Is.EquivalentTo(CharacterAnimatorParameters.All.Concat(CharacterAnimatorParameters.Optional)));

            var points = CharacterAnimatorGenerator.LocomotionPoints(clips, PlayerMotorSettings.Default);
            var forward = points.Single(p => p.Clip == clips.Step.Forward);
            Assert.That(forward.Position, Is.EqualTo(new Vector2(0f, 1.2f)));
            Assert.That(forward.TimeScale, Is.EqualTo(1f));
            Assert.That(points.Single(p => p.Clip == clips.Step.ForwardLeft).Position.magnitude, Is.EqualTo(1.112f).Within(1e-4f));
            Assert.That(points.Single(p => p.Clip == clips.Step.BackRight).Position.magnitude, Is.EqualTo(0.9f).Within(1e-4f));

            var machine = controller.layers[0].stateMachine;
            var standing = Child(Child(machine.defaultState.motion, 0), 1); // standing, slow
            var hill = (BlendTree)standing.children.Single(c => c.position == new Vector2(0f, 1.2f)).motion;
            Assert.That(hill.blendParameter, Is.EqualTo("Slope"));
            Assert.That(hill.children.Select(c => (c.motion, c.threshold, c.cycleOffset)), Is.EqualTo(new (Motion, float, float)[]
                { (clips.Step.Downhill, -15f, 0.9f), (clips.Step.Forward, 0f, 0f), (clips.Step.Uphill, 15f, 0.8f) }));
            Assert.That(Child(Child(machine.defaultState.motion, 0), 0).children.Any(c => c.motion is BlendTree), Is.False, "no slow steps in a start");

            var land = Child(machine.states.Single(s => s.state.name == "Land").state.motion, 1);
            Assert.That(land.blendParameter, Is.EqualTo("LandHard"));
            Assert.That(land.children.Select(c => c.motion), Is.EqualTo(new Motion[] { clips.Crouched.LandSoft, clips.Crouched.LandHard }));

            var stop = machine.states.Single(s => s.state.name == "Stop").state;
            var out_ = stop.transitions.Single(t => t.destinationState == machine.defaultState);
            Assert.That(out_.hasExitTime, Is.False, "can be left at any moment");
            Assert.That((out_.conditions.Single().parameter, out_.conditions.Single().mode), Is.EqualTo(("Stopping", AnimatorConditionMode.IfNot)));
            Assert.That(machine.defaultState.transitions.Single(t => t.destinationState == stop).interruptionSource, Is.EqualTo(TransitionInterruptionSource.Destination), "also half way in");
        }

        [Test]
        public void Generator_AMissingClip_LeavesThatPartAsItWas()
        {
            var clips = Clips();
            clips.Crouched.LandHard = clips.Standing.SprintBrake = clips.Step.Uphill = clips.CrouchStep.Downhill = clips.Step.Forward = null;
            var controller = Generate(clips);
            Assert.That(controller.parameters.Select(p => p.name), Is.EquivalentTo(CharacterAnimatorParameters.All));
            var machine = controller.layers[0].stateMachine;
            Assert.That(machine.states.Select(s => s.state.name), Is.EquivalentTo(new[] { "Locomotion", "Jump", "Fall", "Land", "Vault" }));
            Assert.That(machine.states.Single(s => s.state.name == "Land").state.motion, Is.SameAs(clips.Land));
            Assert.That(Child(machine.defaultState.motion, 0).blendType, Is.EqualTo(BlendTreeType.FreeformDirectional2D));
            Assert.That(machine.defaultState.transitions.All(t => t.interruptionSource == TransitionInterruptionSource.None));
        }

        [Test]
        public void Steps_StartInTimeWithTheClipOutside_AndWithEachOther()
        {
            // Eight outer curves in time but for one, and steps that all start a quarter cycle late.
            var outside = Enumerable.Range(0, 8).Select(i => Wave(i == 4 ? 6 : 0)).ToArray();
            var starts = LocalFootworkSetup.InTime(Enumerable.Range(0, 8).Select(_ => Wave(-10)).ToArray(), outside);
            Assert.That(starts[1], Is.EqualTo(10));
            Assert.That(starts[4], Is.GreaterThan(10).And.LessThan(16), "between the clip outside it and the steps beside it");
            Assert.That(LocalFootworkSetup.InTime(Enumerable.Range(0, 8).Select(_ => new float[40]).ToArray(), outside), Is.All.EqualTo(0), "no clips");
        }

        [Test]
        public void Feet_StandOnTheHill()
        {
            var (root, animator, feet) = Body();
            Transform left = animator.GetBoneTransform(HumanBodyBones.LeftToes), right = animator.GetBoneTransform(HumanBodyBones.RightToes);
            feet.MoveHips(new Vector3(0f, -0.1f, 0f), 0f, 0f);
            feet.Stand(new Vector2(0.25f, 0f), 0f); // rises to the east, where the right foot is
            feet.Update(true, 0f, Dt);
            Assert.That(right.position.y - left.position.y, Is.EqualTo(0.25f * (right.position.x - left.position.x)).Within(0.002f));
            Assert.That(right.position.y, Is.EqualTo(0.02f + 0.25f * right.position.x).Within(0.003f));
            Assert.That(root.position, Is.EqualTo(Vector3.zero));
        }

        [Test]
        public void Driver_StandsOnTheHillAtOnce_LeavesItWithoutAJerk_AndNotWhenDead()
        {
            var (root, animator, _) = Body();
            animator.runtimeAnimatorController = Generate(Clips());
            var hill = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _made.Add(hill);
            hill.layer = GameLayers.Level;
            hill.transform.localScale = new Vector3(20f, 1f, 20f);
            hill.transform.rotation = Quaternion.Euler(-25f, 0f, 0f);
            hill.transform.position = hill.transform.rotation * new Vector3(0f, -0.5f, 0f);
            Physics.SyncTransforms();

            var driver = root.gameObject.AddComponent<PlayerAnimationDriver>();
            driver.Animator = animator;
            var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
            var pose = animator.GetComponentsInChildren<Transform>().Skip(1).Select(t => (t, t.localPosition, t.localRotation)).ToArray();
            var level = hips.position.y;
            float Frame(CharacterAnimInput input)
            {
                foreach (var (t, p, r) in pose) // what the Animator does in every frame
                {
                    t.localPosition = p;
                    t.localRotation = r;
                }

                driver.Drive(input, Dt);
                return hips.position.y;
            }

            var stands = new CharacterAnimInput { Grounded = true };
            var down = Frame(stands);
            Assert.That(level - down, Is.InRange(0.08f, 0.1f), "from the first frame he is seen");
            Assert.That(Frame(stands), Is.EqualTo(down).Within(1e-3f));

            float Largest(CharacterAnimInput input, float from)
            {
                var largest = 0f;
                for (var i = 0; i < 60; i++)
                {
                    var now = Frame(input);
                    (largest, from) = (Mathf.Max(largest, Mathf.Abs(now - from)), now);
                }

                Assert.That(from, Is.EqualTo(level).Within(2e-3f), "the clip's own pose in the end");
                return largest;
            }

            Assert.That(Largest(new CharacterAnimInput { Velocity = Vector3.up * 5f }, down), Is.LessThan(0.025f), "a jump off the hill (it was 0.092)");
            driver.Animator = animator; // starts anew
            down = Frame(stands);
            Assert.That(level - down, Is.GreaterThan(0.08f));
            Assert.That(Largest(new CharacterAnimInput { Grounded = true, Dead = true }, down), Is.LessThan(0.025f), "dead: he does not stand any more");
        }

        [TestCase(-90f, HumanBodyBones.RightToes, HumanBodyBones.LeftToes)]
        [TestCase(90f, HumanBodyBones.LeftToes, HumanBodyBones.RightToes)]
        public void Turn_TheFootAcrossTheTurnStepsFirst(float turn, HumanBodyBones first, HumanBodyBones second)
        {
            var (root, animator, feet) = Body();
            feet.Update(true, 0f, Dt);
            var pose = animator.GetComponentsInChildren<Transform>().Skip(1).Select(t => (t, t.localPosition, t.localRotation)).ToArray();
            Transform a = animator.GetBoneTransform(first), b = animator.GetBoneTransform(second);
            Vector3 from = a.position, stays = b.position;
            root.rotation = Quaternion.Euler(0f, turn, 0f);
            for (var i = 0; i < 6; i++)
            {
                foreach (var (t, p, r) in pose) // what the Animator does in every frame
                {
                    t.localPosition = p;
                    t.localRotation = r;
                }

                feet.Update(true, 0f, Dt);
            }

            Assert.That(Vector3.Distance(a.position, from), Is.GreaterThan(0.06f), "steps");
            Assert.That(Vector3.Distance(b.position, stays), Is.LessThan(0.02f), "waits (as far as the straight leg reaches)");
        }

        private (Transform, Animator, FootPlanter) Body()
        {
            var root = new GameObject("Body");
            _made.Add(root);
            var animator = TestHuman.Build(root, _made, toes: true);
            var feet = new FootPlanter(animator);
            Assert.That(feet.Valid);
            return (root.transform, animator, feet);
        }

        private AnimatorController Generate(CharacterAnimationClipSet clips)
        {
            var controller = new AnimatorController();
            _made.Add(controller);
            CharacterAnimatorGenerator.Populate(controller, clips, PlayerMotorSettings.Default);
            return controller;
        }

        private CharacterAnimationClipSet Clips()
        {
            var clips = ScriptableObject.CreateInstance<CharacterAnimationClipSet>();
            _made.Add(clips);
            foreach (var ring in new[] { clips.Step, clips.CrouchStep })
            {
                (ring.Forward, ring.ForwardRight, ring.Right, ring.BackRight) = (Clip(), Clip(), Clip(), Clip());
                (ring.Back, ring.BackLeft, ring.Left, ring.ForwardLeft) = (Clip(), Clip(), Clip(), Clip());
                (ring.Uphill, ring.Downhill) = (Clip(), Clip());
                ring.NaturalSpeed = 0.9f;
                ring.Speeds = new[] { 1.2f, 1.112f, 0.9f, 0.9f, 0.9f, 0.9f, 0.9f, 1.112f };
                ring.Phases = new[] { 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0.8f, 0.9f };
            }

            foreach (var once in new[] { clips.Standing, clips.Crouched })
            {
                (once.LandSoft, once.LandHard, once.StopLeft, once.StopRight, once.SprintBrake) = (Clip(), Clip(), Clip(), Clip(), Clip());
            }

            clips.Land = Clip();
            return clips;
        }

        private AnimationClip Clip()
        {
            var clip = new AnimationClip();
            _made.Add(clip);
            return clip;
        }

        [Test]
        public void WithoutBothStepsForward_NoneLiesInTheWayOfAStart()
        {
            var clips = Clips();
            clips.CrouchStep.Forward = null;
            var points = CharacterAnimatorGenerator.LocomotionPoints(clips, PlayerMotorSettings.Default);
            Assert.That(points.Select(p => p.Clip), Has.No.Member(clips.Step.Forward).And.No.Member(clips.Step.ForwardLeft).And.Member(clips.Step.Left).And.Member(clips.Step.Back));
        }

        private static BlendTree Child(Motion tree, int i) => (BlendTree)((BlendTree)tree).children[i].motion;

        private static float[] Wave(int late) => Enumerable.Range(0, 40).Select(i => Mathf.Sin((i + late) * Mathf.PI / 20f)).ToArray();
    }
}
