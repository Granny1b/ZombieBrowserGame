using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
using Game.Net;
using Game.Player;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// The camera's own picture of each weapon (ADR 046, K2). The server refuses a shot whose camera ray passes the eye farther
    /// than <see cref="ShotRules.ParallaxRadius"/>, so what the camera does between two shoulders is tested as a rule of the game.
    /// </summary>
    public sealed class WeaponCameraTests
    {
        private const float Dt = 1f / 60f;
        private static readonly ThirdPersonCameraSettings S = ThirdPersonCameraSettings.Default;

        private static WeaponFeel[] Feels =>
            AssetDatabase.LoadAssetAtPath<WeaponVisualDefinition>("Assets/Game/Content/Weapons/WeaponVisuals.asset").Feels;

        private static WeaponFeel Feel(string id) => WeaponVisualsGenerator.StarterFeel("weapon." + id);

        private static WeaponCameraInput With(string id) => new WeaponCameraInput { HasFeel = true, Feel = Feel(id) };

        private static ThirdPersonCameraSettings Run(ref WeaponCameraState state, in WeaponCameraInput input, float seconds)
        {
            var s = S;
            for (var t = 0f; t < seconds; t += Dt)
            {
                s = WeaponCamera.Step(ref state, S, input, Dt);
            }

            return s;
        }

        // ------------------------------------------------------------------ the picture

        [Test]
        public void EachWeapon_BringsItsOwnPicture_AndEmptyHandsTheDefinitions()
        {
            foreach (var feel in Feels)
            {
                var state = default(WeaponCameraState);
                var s = WeaponCamera.Step(ref state, S, new WeaponCameraInput { HasFeel = true, Feel = feel }, Dt);
                Assert.AreEqual((feel.AimDistance, feel.AimFieldOfView, feel.AimShoulder, feel.AimSeconds), (s.AimDistance, s.AimFieldOfView, s.AimShoulderOffset, s.AimBlendTime), feel.ModelId);
                Assert.AreEqual((feel.ShotFov, feel.ShotPush, feel.ShotRoll), (s.Feel.ShotFov, s.Feel.ShotPush, s.Feel.ShotRoll), feel.ModelId);
                Assert.AreEqual((S.Distance, S.FieldOfView, S.ShoulderOffset), (s.Distance, s.FieldOfView, s.ShoulderOffset), "not aiming all are alike");
                Assert.IsEmpty(ThirdPersonCameraDefinition.Validate(s));
            }

            var none = default(WeaponCameraState);
            var empty = WeaponCamera.Step(ref none, S, default, Dt);
            Assert.AreEqual((S.AimDistance, S.AimFieldOfView, S.AimShoulderOffset, S.AimBlendTime), (empty.AimDistance, empty.AimFieldOfView, empty.AimShoulderOffset, empty.AimBlendTime));
        }

        [Test]
        public void Crouching_AReload_AndAWall_MoveItBack_LikeTheArtist()
        {
            var state = default(WeaponCameraState);
            var input = With("ar_carbine");
            var plain = Run(ref state, input, 0.1f);
            (input.Crouched, input.Reloading, input.Fold) = (true, true, 1f);
            var s = Run(ref state, input, 1f);
            Assert.AreEqual(plain.AimDistance + 0.13f + 0.33f + 0.16f, s.AimDistance, 1e-4f);
            Assert.AreEqual(plain.AimFieldOfView + 2.25f, s.AimFieldOfView, 1e-4f);
            Assert.AreEqual(plain.AimShoulderOffset.y + 0.045f, s.AimShoulderOffset.y, 1e-4f);
            Assert.AreEqual(plain.Feel.ShotFov * 0.76f, s.Feel.ShotFov, 1e-4f);
            Assert.AreEqual(S.Feel.HurtRoll, s.Feel.HurtRoll, "pain is no matter of the weapon");
        }

        [Test]
        public void NothingJumps_WhenTheWeaponChanges_AgainAndAgain()
        {
            var ids = new[] { "ar_carbine", "melee_fireaxe", "pistol_light", "sniper_bolt" };
            var state = default(WeaponCameraState);
            var last = Run(ref state, With(ids[0]), 0.1f);
            for (var frame = 0; frame < 240; frame++)
            {
                // The first changes come before the last one is over.
                var input = With(ids[frame < 40 ? frame / 7 % 4 : 3]);
                (input.Crouched, input.Reloading) = (frame / 13 % 2 == 1, frame / 17 % 2 == 1);
                if (frame > 150)
                {
                    input.HasFeel = false;
                }

                var s = WeaponCamera.Step(ref state, S, input, Dt);
                Assert.Less(Mathf.Abs(s.AimDistance - last.AimDistance), 0.12f, $"frame {frame}");
                Assert.Less(Mathf.Abs(s.AimFieldOfView - last.AimFieldOfView), 1.2f, $"frame {frame}");
                Assert.Less(Vector2.Distance(s.AimShoulderOffset, last.AimShoulderOffset), 0.02f, $"frame {frame}");
                last = s;
            }

            Assert.AreEqual(S.AimFieldOfView, Run(ref state, default, 0.5f).AimFieldOfView, 1e-3f, "empty hands");
        }

        [Test]
        public void WithAScope_TheWayIntoIt_AndItsPicture_AreAsBefore()
        {
            var input = With("sniper_bolt");
            input.Scoped = true;
            var weapon = default(WeaponCameraState);
            var state = default(CameraRigState);
            var before = default(CameraRigState);
            var look = new CameraRigInput { EyeHeight = 1.6f, ScopeZoom = 4f };
            for (var frame = 0; frame < 90; frame++)
            {
                look.Aiming = frame > 2;
                var s = WeaponCamera.Step(ref weapon, S, input, Dt);
                var pose = CameraRigMath.Step(ref state, s, look, null, Dt);
                var old = CameraRigMath.Step(ref before, S, look, null, Dt);
                Assert.AreEqual(old.Scope, pose.Scope, 1e-5f, $"frame {frame}");
                if (old.Scope > 0f)
                {
                    Assert.AreEqual(old.FieldOfView, pose.FieldOfView, 1e-4f);
                    Assert.AreEqual(old.SensitivityScale, pose.SensitivityScale, 1e-5f);
                    Assert.Less(Vector3.Distance(old.Position, pose.Position), 1e-4f);
                }
            }

            Assert.AreEqual(1f, state.ScopeBlend);
        }

        [Test]
        public void TheMouse_FollowsThePictureOfEachWeapon()
        {
            foreach (var feel in Feels)
            {
                var weapon = default(WeaponCameraState);
                var state = default(CameraRigState);
                var s = WeaponCamera.Step(ref weapon, S, new WeaponCameraInput { HasFeel = true, Feel = feel }, Dt);
                var pose = CameraRigMath.Step(ref state, s, new CameraRigInput { EyeHeight = 1.6f, Aiming = true }, null, Dt);
                Assert.AreEqual(feel.AimFieldOfView, pose.FieldOfView, 1e-4f, feel.ModelId);
                Assert.AreEqual(Mathf.Tan(feel.AimFieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Tan(S.FieldOfView * 0.5f * Mathf.Deg2Rad), pose.SensitivityScale, 1e-5f, feel.ModelId);
            }
        }

        [Test]
        public void AFrame_CostsNoMemory()
        {
            var visuals = AssetDatabase.LoadAssetAtPath<WeaponVisualDefinition>("Assets/Game/Content/Weapons/WeaponVisuals.asset");
            var weapon = default(WeaponCameraState);
            var state = default(CameraRigState);
            var look = new CameraRigInput { EyeHeight = 1.6f, Aiming = true };
            for (var i = 0; i < 5; i++)
            {
                Frame(); // what the first calls set up does not count
            }

            Assert.That(Frame, Is.Not.AllocatingGCMemory());

            void Frame()
            {
                var has = visuals.TryFindFeel("weapon.pistol_heavy", WeaponHold.Pistol, out var feel);
                var s = WeaponCamera.Step(ref weapon, S, new WeaponCameraInput { HasFeel = has, Feel = feel }, Dt);
                CameraRigMath.Step(ref state, s, look, null, Dt);
            }
        }

        // ------------------------------------------------------------------ over the head, and the server's limit

        [Test]
        public void BetweenTheShoulders_ItGoesOverTheHead()
        {
            Assert.AreEqual(0f, CameraRigMath.SwapRise(S, 1f));
            Assert.AreEqual(0f, CameraRigMath.SwapRise(S, -1f));
            Assert.AreEqual(S.SwapRise + S.CrouchSwapRise, CameraRigMath.SwapRise(S, 0f), 1e-5f);
            Assert.AreEqual(CameraRigMath.SwapRise(S, 0.4f), CameraRigMath.SwapRise(S, -0.4f), 1e-6f);
            var standing = WeaponCamera.With(S, With("ar_carbine"), 0f);
            Assert.AreEqual(S.SwapRise, CameraRigMath.SwapRise(standing, 0f), 1e-5f);
            Assert.AreEqual(standing.AimShoulderOffset.y + S.SwapRise, CameraRigMath.ShoulderOffset(standing, 0f, 1f).y, 1e-5f);
        }

        [Test]
        public void EveryWeapon_StaysWithinTheServersLimit()
        {
            var radius = ShotRules.Default.ParallaxRadius;
            foreach (var feel in Feels)
            {
                Assert.Less(ThirdPersonCameraDefinition.LargestShoulderOffset(S, feel), radius, feel.ModelId);
            }

            Assert.IsNull(ThirdPersonCameraDefinition.ParallaxProblem(S, ShotRules.Default, Feels));
            var wide = Feel("ar_carbine");
            wide.ModelId = "weapon.wide";
            wide.AimShoulder = new Vector2(0.9f, 0.1f);
            Assert.That(ThirdPersonCameraDefinition.ParallaxProblem(S, ShotRules.Default, new[] { wide }), Does.Contain("weapon.wide").And.Contain("parallax radius"));
            var high = Feel("ar_carbine");
            high.AimShoulder = new Vector2(0.3f, 0.4f); // fine at the shoulder, too high over the head
            Assert.IsNotNull(ThirdPersonCameraDefinition.ParallaxProblem(S, ShotRules.Default, new[] { high }));
        }

        [TestCase(30f)]
        [TestCase(60f)]
        [TestCase(144f)]
        public void EveryMomentOfEveryChange_StaysWithinTheServersLimit(float hertz)
        {
            // The ray of the shot against the eye it is re-based on, while everything changes at odd moments.
            var dt = 1f / hertz;
            var radius = ShotRules.Default.ParallaxRadius - MostRise();
            var feels = Feels;
            var largest = 0f;
            var random = new System.Random(46);
            var weapon = default(WeaponCameraState);
            var state = default(CameraRigState);
            var input = new WeaponCameraInput();
            var look = new CameraRigInput();
            var held = -1;
            for (var frame = 0; frame < 60000; frame++)
            {
                if (Now(0.4f)) look.ShoulderLeft = !look.ShoulderLeft;
                if (Now(1f)) look.Aiming = !look.Aiming;
                if (Now(0.9f)) input.Crouched = !input.Crouched;
                if (Now(1.3f)) input.Reloading = !input.Reloading;
                if (Now(0.8f)) held = random.Next(-1, feels.Length);
                if (Now(0.5f)) input.Fold = (float)random.NextDouble();
                if (Now(0.3f)) (look.Yaw, look.Pitch) = (random.Next(360), random.Next(-70, 70));
                (input.HasFeel, input.Feel) = held >= 0 ? (true, feels[held]) : (false, default);
                look.EyeHeight = input.Crouched ? 1.1f : 1.6f;

                var pose = CameraRigMath.Step(ref state, WeaponCamera.Step(ref weapon, S, input, dt), look, null, dt);
                var beside = Vector3.Cross(pose.Position - pose.Pivot, pose.Rotation * Vector3.forward).magnitude;
                largest = Mathf.Max(largest, beside);
                Assert.LessOrEqual(beside, radius, $"frame {frame}, weapon {held}, side {state.Side}, aim {state.AimBlend}, crouched {input.Crouched}");
            }

            Assert.Greater(largest, 0.7f, "the changes were really met");
            TestContext.WriteLine($"largest {largest:0.0000} m at {hertz} Hz, the shake can add {MostRise():0.0000} m");

            bool Now(float every) => random.NextDouble() < dt / every;
        }

        /// <summary>The most a landing or a hit swings the camera up, which comes on top.</summary>
        private static float MostRise()
        {
            var most = 0f;
            foreach (var hits in new[] { 1, 3 })
            {
                var feel = default(CameraFeel);
                for (var i = 0; i < hits; i++)
                {
                    feel.Hurt(S.Feel, 1f, 1f);
                    feel.Land(S.Feel, 12f);
                    feel.Footfall(S.Feel, 1f);
                }

                for (var i = 0; i < 480; i++)
                {
                    feel.Step(1f / 240f);
                    most = Mathf.Max(most, feel.Dip);
                }
            }

            return most;
        }

        [Test]
        public void ChangingTheShoulder_UnderALowCeiling_StaysBelowIt()
        {
            // The crouch tunnel, 1.3 m high: the way over the head is shut there.
            const float ceiling = 1.3f;
            CameraSphereCast slab = (Vector3 origin, Vector3 direction, float radius, float maxDistance, out float hitDistance) =>
            {
                hitDistance = maxDistance;
                if (direction.y <= 0f || origin.y + radius > ceiling - 0.01f)
                {
                    return false; // a cast that starts in contact misses it, like Physics.SphereCast
                }

                var t = (ceiling - radius - origin.y) / direction.y;
                hitDistance = t <= maxDistance ? t : maxDistance;
                return t <= maxDistance;
            };
            foreach (var aiming in new[] { false, true })
            {
                var weapon = default(WeaponCameraState);
                var state = default(CameraRigState);
                var input = With("ar_battle");
                input.Crouched = true;
                for (var frame = 0; frame < 300; frame++)
                {
                    var look = new CameraRigInput { EyeHeight = 1.1f, Aiming = aiming, ShoulderLeft = frame / 40 % 2 == 1, Pitch = frame % 90 - 45 };
                    var pose = CameraRigMath.Step(ref state, WeaponCamera.Step(ref weapon, S, input, Dt), look, slab, Dt);
                    var limit = ceiling - S.CollisionRadius + 1e-4f;
                    Assert.LessOrEqual(pose.Shoulder.y, limit, $"shoulder, frame {frame}");
                    Assert.LessOrEqual(pose.Position.y, limit, $"camera, frame {frame}");
                }
            }
        }

        // ------------------------------------------------------------------ what a shot does

        [Test]
        public void AShotAfterAKick_NeverPullsThePictureBack()
        {
            var feel = default(CameraFeel);
            feel.Shot(S.Feel, 1.6f); // a kick of the definition's size
            var (fov, push) = (feel.Fov, feel.Push);
            var carbine = WeaponCamera.With(S, With("ar_carbine"), 0f).Feel;
            feel.Shot(carbine, 0.5f);
            Assert.GreaterOrEqual(feel.Fov, fov);
            Assert.GreaterOrEqual(feel.Push, push);

            feel = default;
            for (var i = 0; i < 20; i++)
            {
                feel.Shot(carbine, 1f);
            }

            Assert.LessOrEqual(feel.Fov, carbine.ShotFov * 2f + 1e-5f, "automatic fire stays limited");
        }

        [Test]
        public void TheDefinition_KnowsBrokenValuesWithAWeapon()
        {
            var s = S;
            s.SwapRise = -0.1f;
            s.Feel.CrouchCalm = 1.2f;
            Assert.AreEqual(2, ThirdPersonCameraDefinition.Validate(s).Count);
        }
    }
}
