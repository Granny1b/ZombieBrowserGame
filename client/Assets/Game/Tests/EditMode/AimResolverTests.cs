using System.Collections.Generic;
using Game.Net;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// Step S10 on the client (ADR 003, D5): the camera picks the aim point from the eye's depth on (geometry between
    /// camera and player is ignored), the eye shoots at it, and a wall between the eye and the aim point marks the shot
    /// blocked (corner peeking with the shoulder camera). Fake level boxes and drawn hitboxes, no physics.
    /// </summary>
    public sealed class AimResolverTests
    {
        private const float Range = 300f;
        private const float Margin = 0.1f;
        private const int Target = 7;

        private static readonly Vector3 Eye = new Vector3(0f, 1.6f, 0f);

        /// <summary>Right-shoulder camera: 0.6 m to the right, 0.3 m up, 4 m behind, looking along +Z.</summary>
        private static readonly Vector3 RightCamera = new Vector3(0.6f, 1.9f, -4f);

        private static readonly Bounds FarWall = FakeLevel.Box(new Vector3(-50f, 0f, 50f), new Vector3(50f, 10f, 51f));

        private sealed class DrawnPlayers : IAimTargets
        {
            private readonly List<HitboxPose> _poses = new List<HitboxPose>();

            public DrawnPlayers(params HitboxPose[] poses) => _poses.AddRange(poses);

            public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out HitboxHit hit)
            {
                hit = HitboxHit.Miss;
                foreach (var pose in _poses)
                {
                    if (HitboxLayout.Raycast(pose, origin, direction, maxDistance, out HitboxHit candidate) && candidate.Beats(hit))
                    {
                        hit = candidate;
                    }
                }

                return hit.IsHit;
            }

            public bool ZombieWithin(Vector3 place, float metres) =>
                _poses.Exists(p => CrowdIds.IsCrowd(p.EntityId) && (p.Feet - place).magnitude <= metres);
        }

        [Test]
        public void TheCameraRay_StartsAtTheEyesDepth_SoAWallBehindThePlayerIsIgnored()
        {
            // A wall between the camera (z = -4) and the player (z = 0), e.g. the player backed up against it.
            var behind = FakeLevel.Box(new Vector3(-3f, 0f, -2f), new Vector3(3f, 4f, -1.5f));
            var aim = AimResolver.Resolve(RightCamera, Vector3.forward, Eye, Range, Margin, new FakeLevel(behind, FarWall), null);

            Assert.That(aim.Surface, Is.EqualTo(AimSurface.Level));
            Assert.That(aim.Point.z, Is.EqualTo(50f).Within(1e-3f), "the far wall, not the one behind the player");
            Assert.That(aim.Point.x, Is.EqualTo(0.6f).Within(1e-4f));
            Assert.That(aim.Blocked, Is.False);
            Assert.That(Vector3.Angle(aim.Direction, aim.Point - Eye), Is.LessThan(1e-3f));
            Assert.That(aim.ShotRange, Is.EqualTo((aim.Point - Eye).magnitude).Within(0.01f));
        }

        [Test]
        public void NothingInRange_AimsAtTheMaxRangePoint()
        {
            var aim = AimResolver.Resolve(RightCamera, Vector3.forward, Eye, Range, Margin, FakeLevel.Empty, null);
            Assert.That(aim.Surface, Is.EqualTo(AimSurface.None));
            Assert.That(aim.Point, Is.EqualTo(new Vector3(0.6f, 1.9f, Range))); // from t0 = 4 (the eye's depth)
            Assert.That(aim.ShotRange, Is.EqualTo(Range));
            Assert.That(aim.Blocked, Is.False);
            Assert.That(Vector3.Angle(aim.Direction, Vector3.forward), Is.LessThan(0.2f), "almost no parallax far away");
        }

        [Test]
        public void PeekingAroundACorner_TheCameraSeesPastIt_TheEyeIsBlocked()
        {
            // A wall to the left whose corner is at x = 0.3, 2 m ahead: the right-shoulder camera (x = 0.6) looks past
            // it, the eye (x = 0) does not.
            var corner = FakeLevel.Box(new Vector3(-5f, 0f, 2f), new Vector3(0.3f, 4f, 3f));
            var level = new FakeLevel(corner, FarWall);
            var aim = AimResolver.Resolve(RightCamera, Vector3.forward, Eye, Range, Margin, level, null);

            Assert.That(aim.Point.z, Is.EqualTo(50f).Within(1e-3f), "the camera sees the far wall");
            Assert.That(aim.Blocked, Is.True);
            Assert.That(aim.BlockPoint.z, Is.EqualTo(2f).Within(1e-3f), "the shot stops at the corner");
            Assert.That(aim.ShotRange, Is.LessThan(2.1f));

            // Over the left shoulder the camera ray itself hits the wall: the aim point is on the wall, which the eye
            // reaches too, so nothing is marked blocked (the margin covers the eye reaching it a little earlier).
            var leftCamera = new Vector3(-0.6f, 1.9f, -4f);
            var left = AimResolver.Resolve(leftCamera, Vector3.forward, Eye, Range, Margin, level, null);
            Assert.That(left.Surface, Is.EqualTo(AimSurface.Level));
            Assert.That(left.Point.z, Is.EqualTo(2f).Within(1e-3f));
            Assert.That(left.Blocked, Is.False);
        }

        [Test]
        public void ADrawnPlayer_UnderTheCrosshair_IsTheAimPoint_AndTheEyesShotHitsIt()
        {
            // Standing on a 0.5 m step 10 m ahead, right in front of the right-shoulder camera (torso 1.4-2.02 m up).
            var pose = new HitboxPose { EntityId = Target, Feet = new Vector3(0.6f, 0.5f, 10f), Posture = Posture.Stand };
            var aim = AimResolver.Resolve(RightCamera, Vector3.forward, Eye, Range, Margin, new FakeLevel(FarWall),
                new DrawnPlayers(pose));

            Assert.That(aim.Surface, Is.EqualTo(AimSurface.Player));
            Assert.That(aim.TargetId, Is.EqualTo(Target));
            Assert.That(aim.Blocked, Is.False);
            Assert.That(HitboxLayout.Raycast(pose, Eye, aim.Direction, aim.ShotRange, out var region, out _), Is.True,
                "the eye's shot towards the aim point hits the player the crosshair is on");
            Assert.That(region, Is.EqualTo(HitboxRegion.Torso));

            // The eye's direction is off the camera's look by the parallax only, within what the server allows.
            var error = Vector3.Angle(aim.Direction, Vector3.forward);
            Assert.That(error, Is.LessThan(ShotRules.Default.AllowedDeviationDegrees((aim.Point - Eye).magnitude)));
        }

        [TestCase(2f)]
        [TestCase(3f)]
        public void RightAfterACrouch_TheReBasedCameraRay_StaysWithinTheServersParallax(float wallDistance)
        {
            // Crouch pressed and fired in the same tick: the predicted eye is at feet + 1.1, the rig's pivot still eases
            // down from the standing 1.6 (EyeHeightSmoothTime). Camera = pivot + shoulder (0.6 right, 0.3 up), 2.5 m back.
            var feet = Vector3.zero;
            var eye = feet + Vector3.up * HitboxLayout.Active.EyeHeight(Posture.Crouch);
            var pivot = feet + Vector3.up * HitboxLayout.Active.EyeHeight(Posture.Stand);
            var camera = pivot + new Vector3(0.6f, 0.3f, -2.5f);
            var wall = FakeLevel.Box(new Vector3(-10f, 0f, wallDistance), new Vector3(10f, 4f, wallDistance + 0.3f));
            var level = new FakeLevel(wall);
            var rules = ShotRules.Default;

            float Error(in AimResolution aim) => Vector3.Angle(aim.Direction, Vector3.forward);
            float Allowed(in AimResolution aim) => rules.AllowedDeviationDegrees((aim.Point - eye).magnitude);

            // The raw camera ray passes 1.0 m from the eye (0.6 sideways, 0.8 up): beyond the 0.8 m radius.
            var raw = AimResolver.Resolve(camera, Vector3.forward, eye, Range, Margin, level, null);
            Assert.That(Error(raw), Is.GreaterThan(Allowed(raw)), "the honest shot would fail the server's direction check");

            // Re-based on the eye: only the shoulder offset (0.67 m) is left.
            var rebased = AimResolver.Resolve(AimResolver.RebaseCamera(camera, pivot, eye), Vector3.forward, eye, Range,
                Margin, level, null);
            Assert.That(Error(rebased), Is.LessThan(Allowed(rebased)));
            Assert.That(rebased.Point.z, Is.EqualTo(wallDistance).Within(1e-3f));
            Assert.That(rebased.Point.y - eye.y, Is.EqualTo(0.3f).Within(1e-4f), "the shoulder's height above the eye, not the pivot's");
        }

        [Test]
        public void TheDefaultShoulderOffsets_FitTheDefaultParallaxRadius()
        {
            var camera = Game.Player.ThirdPersonCameraSettings.Default;
            Assert.That(Game.Player.ThirdPersonCameraDefinition.LargestShoulderOffset(camera), Is.EqualTo(0.7772f).Within(1e-3f), "crouched, half-way to the other shoulder");
            Assert.That(Game.Player.ThirdPersonCameraDefinition.ParallaxProblem(camera, ShotRules.Default), Is.Null);
            camera.ShoulderOffset = new Vector2(0.8f, 0.4f);
            Assert.That(Game.Player.ThirdPersonCameraDefinition.ParallaxProblem(camera, ShotRules.Default), Does.Contain("parallax radius"));
        }

        /// <summary>
        /// "Standing right in front of a zombie and shooting at it should damage it" (playtest 2026-12-16): a body straight
        /// ahead of the eye at 0.3-1.1 m is beside the crosshair, or the shot even starts inside it.
        /// </summary>
        [Test]
        public void ABodyRightInFront_IsHit_AndTheServerAllowsTheShot([Values(0.1f, 0.3f, 0.6f, 0.84f, 1.1f, 1.3f)] float ahead,
            [Values(-20f, 0f, 20f, 45f)] float pitch, [Values(-0.15f, 0f, 0.25f)] float side, [Values(false, true)] bool left)
        {
            var pose = new HitboxPose { EntityId = CrowdIds.First, Feet = new Vector3(side, 0f, ahead), Posture = Posture.Stand };
            var targets = new DrawnPlayers(pose);
            var forward = AimMath.Forward(0f, pitch);
            var camera = Eye + new Vector3(left ? -0.6f : 0.6f, 0.3f, 0f) - forward * 4f;
            var aim = AimResolver.Resolve(camera, forward, Eye, Range, Margin, new FakeLevel(FarWall), targets);

            if ((pitch == -20f && ahead >= 0.6f) || (pitch == 45f && ahead >= 1.3f))
            {
                return; // the look passes over the head, or between the feet: nothing to hit there
            }

            Assert.That(HitboxLayout.Raycast(pose, Eye, aim.Direction, aim.ShotRange, out var region, out var distance), Is.True);
            Assert.That(HitboxLayout.Raycast(pose, Eye, aim.Direction, aim.ShotRange, out _, out var near, ShotRules.Default.NearMissMargin));
            Assert.That(near, Is.LessThanOrEqualTo(distance));
            Assert.That(Vector3.Angle(aim.Direction, forward), Is.LessThan(ShotRules.Default.AllowedDeviationDegrees(near)),
                "the server's direction check");
            if (pitch >= 45f && ahead > 0.5f)
            {
                Assert.That(region, Is.Not.EqualTo(HitboxRegion.Head), "looking down at the body is not a headshot");
            }
        }

        [Test]
        public void TheCrosshairWins_OverABodyBesideIt_AndABodyFurtherAwayIsNotHelped()
        {
            var beside = new HitboxPose { EntityId = CrowdIds.First + 3, Feet = new Vector3(-0.2f, 0f, 1f), Posture = Posture.Stand };
            var under = new HitboxPose { EntityId = Target, Feet = new Vector3(0.6f, 0.5f, 10f), Posture = Posture.Stand };
            var aim = AimResolver.Resolve(RightCamera, Vector3.forward, Eye, Range, Margin, new FakeLevel(FarWall), new DrawnPlayers(beside, under));
            Assert.That(aim.TargetId, Is.EqualTo(Target), "what the crosshair is on");

            var away = new HitboxPose { EntityId = CrowdIds.First + 3, Feet = new Vector3(0f, 0f, 2.5f), Posture = Posture.Stand };
            aim = AimResolver.Resolve(RightCamera, Vector3.forward, Eye, Range, Margin, new FakeLevel(FarWall), new DrawnPlayers(away));
            Assert.That(aim.Surface, Is.EqualTo(AimSurface.Level), "true aim: no help once the crosshair can show it");

            var wall = FakeLevel.Box(new Vector3(-5f, 0f, 0.5f), new Vector3(5f, 4f, 0.6f));
            aim = AimResolver.Resolve(RightCamera, Vector3.forward, Eye, Range, Margin, new FakeLevel(wall), new DrawnPlayers(beside));
            Assert.That(aim.Surface, Is.EqualTo(AimSurface.Level), "never through a wall");
        }

        [Test]
        public void APlayerBesideTheCrosshair_IsNeverAimedAt([Values(-0.3f, 0f, 0.3f, 0.4f)] float side, [Values(0.4f, 0.6f, 0.9f)] float ahead)
        {
            var friend = new HitboxPose { EntityId = Target, Feet = new Vector3(side, 0f, ahead), Posture = Posture.Stand };
            var level = new FakeLevel(FarWall);
            var alone = AimResolver.Resolve(RightCamera, Vector3.forward, Eye, Range, Margin, level, new DrawnPlayers());
            var zombie = new HitboxPose { EntityId = CrowdIds.First, Feet = new Vector3(0f, 0f, 2.9f), Posture = Posture.Stand };
            var aim = AimResolver.Resolve(RightCamera, Vector3.forward, Eye, Range, Margin, level, new DrawnPlayers(friend, zombie));
            Assert.That(aim.Direction, Is.EqualTo(alone.Direction), "the crosshair alone decides between players");
        }

        [Test]
        public void TheShake_NeverMovesTheCrosshair_AndDiesOut()
        {
            var feel = default(Game.Player.CameraFeel);
            var settings = Game.Player.CameraFeelSettings.Default;
            for (var i = 0; i < 30; i++)
            {
                feel.Shot(settings, 1.5f);
                Assert.That(feel.Dip, Is.EqualTo(0f), "a shot never lifts or drops the camera");
                feel.Step(1f / 60f);
                Assert.That(feel.Push, Is.InRange(-0.02f, settings.ShotPush * 2f));
                Assert.That(Mathf.Abs(feel.Roll), Is.LessThan(6f));
            }

            for (var i = 0; i < 12; i++) feel.Hurt(settings, 1f, 1f); // a horde, or a tab that comes back
            feel.Land(settings, 12f);
            for (var i = 0; i < 60; i++)
            {
                feel.Step(1f / 60f);
                Assert.That(Mathf.Abs(feel.Roll), Is.LessThan(9f));
                Assert.That(feel.Dip, Is.InRange(-0.2f, 0.1f));
            }

            Assert.That(Mathf.Abs(feel.Roll) + Mathf.Abs(feel.Dip) + Mathf.Abs(feel.Fov) + Mathf.Abs(feel.Push), Is.LessThan(0.05f));
        }

        [Test]
        public void APlayerBehindTheCorner_IsAimedAt_ButTheShotIsBlocked()
        {
            var corner = FakeLevel.Box(new Vector3(-5f, 0f, 2f), new Vector3(0.3f, 4f, 3f));
            var pose = new HitboxPose { EntityId = Target, Feet = new Vector3(0.6f, 0.5f, 10f), Posture = Posture.Stand };
            var aim = AimResolver.Resolve(RightCamera, Vector3.forward, Eye, Range, Margin, new FakeLevel(corner, FarWall),
                new DrawnPlayers(pose));

            Assert.That(aim.Surface, Is.EqualTo(AimSurface.Player));
            Assert.That(aim.Blocked, Is.True);
            Assert.That(HitboxLayout.Raycast(pose, Eye, aim.Direction, aim.ShotRange, out _, out _), Is.False,
                "a claim within the shot range (up to the corner) does not hit the player");
        }
    }
}
