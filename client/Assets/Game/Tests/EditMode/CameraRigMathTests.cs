using Game.Player;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// The third-person camera rig maths (ADR 003 D3, step S6): shoulder offsets and the swap, the aim blend and the
    /// sensitivity scale, and the collision logic (limits in metres: instant in, eased out, min distance, skin, the
    /// pivot -> camera safety net) with fake casters.
    /// </summary>
    public sealed class CameraRigMathTests
    {
        private const float Dt = 1f / 60f;
        private const float Eye = 1.6f;
        private static readonly ThirdPersonCameraSettings S = ThirdPersonCameraSettings.Default;

        /// <summary>A fake level: one infinite wall (plane through <paramref name="point"/>, facing <paramref name="normal"/>).</summary>
        private static CameraSphereCast Wall(Vector3 point, Vector3 normal) =>
            (Vector3 origin, Vector3 direction, float radius, float maxDistance, out float hitDistance) =>
            {
                hitDistance = maxDistance;
                var towards = -Vector3.Dot(direction, normal);
                if (towards <= 0f)
                {
                    return false; // moving away from or along the wall
                }

                var t = (Vector3.Dot(origin - point, normal) - radius) / towards;
                if (t < 0f || t > maxDistance)
                {
                    return false;
                }

                hitDistance = t;
                return true;
            };

        /// <summary>
        /// Like <see cref="Wall"/>, but a cast whose sphere starts touching or overlapping the wall (within PhysX's
        /// default contact offset) misses it, as Physics.SphereCast does for colliders it starts in.
        /// </summary>
        private static CameraSphereCast WallMissedFromContact(Vector3 point, Vector3 normal)
        {
            var wall = Wall(point, normal);
            return (Vector3 origin, Vector3 direction, float radius, float maxDistance, out float hitDistance) =>
            {
                if (Vector3.Dot(origin - point, normal) <= radius + 0.01f)
                {
                    hitDistance = maxDistance;
                    return false;
                }

                return wall(origin, direction, radius, maxDistance, out hitDistance);
            };
        }

        /// <summary>
        /// A fake ceiling: an endless horizontal slab from <paramref name="bottom"/> to <paramref name="top"/> (the grey
        /// box's crouch tunnel roof, 1.3-1.6 m). Like Physics.SphereCast, a cast whose sphere starts touching or
        /// overlapping it (within PhysX's default contact offset) misses it.
        /// </summary>
        private static CameraSphereCast Slab(float bottom, float top) =>
            (Vector3 origin, Vector3 direction, float radius, float maxDistance, out float hitDistance) =>
            {
                hitDistance = maxDistance;
                if (origin.y + radius > bottom - 0.01f && origin.y - radius < top + 0.01f)
                {
                    return false; // starts in contact or inside
                }

                float t;
                if (origin.y < bottom)
                {
                    if (direction.y <= 0f) return false;
                    t = (bottom - radius - origin.y) / direction.y;
                }
                else
                {
                    if (direction.y >= 0f) return false;
                    t = (top + radius - origin.y) / direction.y;
                }

                if (t < 0f || t > maxDistance)
                {
                    return false;
                }

                hitDistance = t;
                return true;
            };

        private static readonly CameraSphereCast Nothing =
            (Vector3 origin, Vector3 direction, float radius, float maxDistance, out float hitDistance) =>
            {
                hitDistance = maxDistance;
                return false;
            };

        private static CameraRigInput Input(bool aiming = false, bool left = false, float yaw = 0f, float pitch = 0f,
            float eye = Eye) =>
            new CameraRigInput { Feet = Vector3.zero, EyeHeight = eye, Yaw = yaw, Pitch = pitch, Aiming = aiming, ShoulderLeft = left };

        private static CameraRigPose Run(ref CameraRigState state, CameraRigInput input, CameraSphereCast cast, float seconds)
        {
            var pose = CameraRigMath.Step(ref state, S, input, cast, Dt);
            for (var t = Dt; t < seconds - 1e-5f; t += Dt)
            {
                pose = CameraRigMath.Step(ref state, S, input, cast, Dt);
            }

            return pose;
        }

        private static float BackDistance(in CameraRigPose pose) => Vector3.Distance(pose.Shoulder, pose.Position);

        [Test]
        public void ShoulderOffset_IsMirroredBySide()
        {
            var right = CameraRigMath.ShoulderOffset(S, 1f, 0f);
            var left = CameraRigMath.ShoulderOffset(S, -1f, 0f);
            Assert.That(right, Is.EqualTo(new Vector2(0.61f, 0.225f)));
            Assert.That(left.x, Is.EqualTo(-right.x));
            Assert.That(left.y, Is.EqualTo(right.y));
            Assert.That(CameraRigMath.ShoulderOffset(S, 0f, 0f).x, Is.EqualTo(0f), "half-way through a swap: centred");
        }

        [Test]
        public void ShoulderPoint_RotatesWithYawOnly()
        {
            var pivot = new Vector3(1f, Eye, 2f);
            var offset = new Vector2(0.6f, 0.3f);
            AssertNear(CameraRigMath.ShoulderPoint(pivot, 0f, offset), pivot + new Vector3(0.6f, 0.3f, 0f));
            // Facing +X (yaw 90): the right shoulder is towards -Z.
            AssertNear(CameraRigMath.ShoulderPoint(pivot, 90f, offset), pivot + new Vector3(0f, 0.3f, -0.6f));
        }

        [Test]
        public void Step_WithoutCollision_PlacesTheCameraBehindTheRightShoulder()
        {
            var state = default(CameraRigState);
            var pose = CameraRigMath.Step(ref state, S, Input(), Nothing, Dt);
            AssertNear(pose.Pivot, new Vector3(0f, Eye, 0f));
            AssertNear(pose.Shoulder, new Vector3(0.61f, Eye + 0.225f, 0f));
            AssertNear(pose.Position, new Vector3(0.61f, Eye + 0.225f, -3.63f));
            Assert.That(pose.FieldOfView, Is.EqualTo(60f));
            Assert.That(pose.SensitivityScale, Is.EqualTo(1f).Within(1e-6f));
            Assert.That(pose.HideCharacter, Is.False);

            // Looking down 30 degrees: the camera rises behind the shoulder, the distance stays.
            pose = CameraRigMath.Step(ref state, S, Input(pitch: 30f), Nothing, Dt);
            Assert.That(pose.Position.y, Is.GreaterThan(pose.Shoulder.y));
            Assert.That(BackDistance(pose), Is.EqualTo(3.63f).Within(1e-4f));
        }

        [Test]
        public void ShoulderSwap_IsSmoothedAndEndsMirrored()
        {
            var state = default(CameraRigState);
            var right = CameraRigMath.Step(ref state, S, Input(), Nothing, Dt);

            var first = CameraRigMath.Step(ref state, S, Input(left: true), Nothing, Dt);
            Assert.That(first.Shoulder.x, Is.LessThan(right.Shoulder.x));
            Assert.That(first.Shoulder.x, Is.GreaterThan(0f), "no snap on the first frame of a swap");

            var settled = Run(ref state, Input(left: true), Nothing, 2f);
            Assert.That(settled.Shoulder.x, Is.EqualTo(-right.Shoulder.x).Within(1e-3f));
            Assert.That(settled.Position.x, Is.EqualTo(-right.Position.x).Within(1e-3f));
            Assert.That(settled.Position.z, Is.EqualTo(right.Position.z).Within(1e-4f));
        }

        [Test]
        public void AimBlend_TakesTheBlendTime_AndIsEased()
        {
            Assert.That(CameraRigMath.Ease(0f), Is.EqualTo(0f));
            Assert.That(CameraRigMath.Ease(0.5f), Is.EqualTo(0.5f));
            Assert.That(CameraRigMath.Ease(1f), Is.EqualTo(1f));
            Assert.That(CameraRigMath.Ease(0.1f), Is.LessThan(0.1f), "starts slowly");

            var blend = 0f;
            var frames = 0;
            while (blend < 1f && frames < 1000)
            {
                blend = CameraRigMath.StepAimBlend(blend, true, S.AimBlendTime, Dt);
                frames++;
            }

            Assert.That(frames * Dt, Is.EqualTo(S.AimBlendTime).Within(Dt + 1e-5f));
            Assert.That(CameraRigMath.StepAimBlend(1f, false, S.AimBlendTime, Dt), Is.LessThan(1f));
            Assert.That(CameraRigMath.StepAimBlend(0.3f, true, 0f, Dt), Is.EqualTo(1f), "zero blend time snaps");
        }

        [Test]
        public void Aiming_ZoomsDistanceShoulderAndFov()
        {
            Assert.That(CameraRigMath.Distance(S, 1f), Is.EqualTo(1.6f).Within(1e-6f));
            Assert.That(CameraRigMath.FieldOfView(S, 1f), Is.EqualTo(45f).Within(1e-6f));
            Assert.That(CameraRigMath.ShoulderOffset(S, 1f, 1f).x, Is.EqualTo(0.58f).Within(1e-6f));
            Assert.That(CameraRigMath.Distance(S, 0.5f), Is.EqualTo(2.615f).Within(1e-5f));

            var state = default(CameraRigState);
            CameraRigMath.Step(ref state, S, Input(), Nothing, Dt);
            var midway = CameraRigMath.Step(ref state, S, Input(aiming: true), Nothing, Dt);
            Assert.That(BackDistance(midway), Is.LessThan(3.63f).And.GreaterThan(1.6f));

            var aimed = Run(ref state, Input(aiming: true), Nothing, S.AimBlendTime + 2 * Dt);
            Assert.That(BackDistance(aimed), Is.EqualTo(1.6f).Within(1e-4f));
            Assert.That(aimed.FieldOfView, Is.EqualTo(45f).Within(1e-4f));
            Assert.That(aimed.Shoulder.x, Is.EqualTo(0.58f).Within(1e-4f));
            Assert.That(aimed.SensitivityScale,
                Is.EqualTo(Mathf.Tan(22.5f * Mathf.Deg2Rad) / Mathf.Tan(30f * Mathf.Deg2Rad)).Within(1e-5f));

            // Releasing follows the aim blend time, not the (slower) collision recovery.
            var released = Run(ref state, Input(), Nothing, S.AimBlendTime + 2 * Dt);
            Assert.That(BackDistance(released), Is.EqualTo(3.63f).Within(1e-4f));
        }

        [Test]
        public void SensitivityScale_IsTheTangentRatio()
        {
            Assert.That(CameraRigMath.SensitivityScale(60f, 60f), Is.EqualTo(1f).Within(1e-6f));
            Assert.That(CameraRigMath.SensitivityScale(45f, 60f), Is.EqualTo(0.71744f).Within(1e-4f));
            Assert.That(CameraRigMath.SensitivityScale(90f, 60f), Is.GreaterThan(1f));
        }

        [Test]
        public void Collision_PullsInAtOnce_AndEasesOut()
        {
            var state = default(CameraRigState);
            Run(ref state, Input(), Nothing, 0.5f);

            // A wall 2 m behind the shoulder: the sphere (r 0.2) stops at 1.8 m, minus the skin, in the same frame.
            var wall = Wall(new Vector3(0f, 0f, -2f), Vector3.forward);
            var hit = CameraRigMath.Step(ref state, S, Input(), wall, Dt);
            Assert.That(BackDistance(hit), Is.EqualTo(1.8f - CameraRigMath.CollisionSkin).Within(1e-4f));

            // Wall gone: eases back out, monotonically, never overshooting.
            var previous = BackDistance(hit);
            var next = CameraRigMath.Step(ref state, S, Input(), Nothing, Dt);
            Assert.That(BackDistance(next), Is.GreaterThan(previous).And.LessThan(S.Distance));
            Assert.That(BackDistance(next) - previous, Is.LessThan(0.5f), "no pop out");
            for (var i = 0; i < 120; i++)
            {
                previous = BackDistance(next);
                next = CameraRigMath.Step(ref state, S, Input(), Nothing, Dt);
                Assert.That(BackDistance(next), Is.GreaterThanOrEqualTo(previous - 1e-5f).And.LessThanOrEqualTo(S.Distance + 1e-5f));
            }

            Assert.That(BackDistance(next), Is.EqualTo(S.Distance).Within(0.01f), "back out after 2 s");
        }

        [Test]
        public void Collision_NeverCloserThanMinDistance_UnlessThatIsInsideGeometry()
        {
            // A thin pole right behind the shoulder, which the pivot -> camera line passes: the camera stays at the minimum.
            CameraSphereCast pole = (Vector3 origin, Vector3 direction, float radius, float maxDistance, out float hitDistance) =>
            {
                var fromShoulder = Vector3.Distance(origin, new Vector3(0.61f, Eye + 0.225f, 0f)) < 1e-3f;
                hitDistance = fromShoulder ? 0.05f : maxDistance;
                return fromShoulder;
            };
            var state = default(CameraRigState);
            var pose = CameraRigMath.Step(ref state, S, Input(), pole, Dt);
            Assert.That(BackDistance(pose), Is.EqualTo(S.MinDistance).Within(1e-5f));

            // A wall 0.25 m behind the shoulder: the minimum distance would put the camera in it; the pivot -> camera
            // check pulls it in front of the wall instead.
            state = default;
            var wallZ = -0.25f;
            pose = CameraRigMath.Step(ref state, S, Input(), Wall(new Vector3(0f, 0f, wallZ), Vector3.forward), Dt);
            Assert.That(pose.Position.z - S.CollisionRadius, Is.GreaterThanOrEqualTo(wallZ - 1e-4f), "not inside the wall");
            Assert.That(pose.HideCharacter, Is.True);

            Assert.That(CameraRigMath.CollidedDistance(4f, 0f, 0.3f), Is.EqualTo(0.3f));
            Assert.That(CameraRigMath.CollidedDistance(4f, 2f, 0.3f), Is.EqualTo(2f));
            Assert.That(CameraRigMath.CollidedDistance(4f, CameraRigMath.Unlimited, 0.3f), Is.EqualTo(4f));
            Assert.That(CameraRigMath.CollidedDistance(0.2f, 1f, 0.3f), Is.EqualTo(0.2f), "never beyond the desired distance");
        }

        [Test]
        public void AimingNearAWall_NeverDivesCloserThanTheWallRequires()
        {
            // Review finding: with fractions, a wall 2 m behind made the aim zoom dive to 0.85 m and creep back.
            foreach (var wallDistance in new[] { 2.2f, 3.2f })
            {
                var wall = Wall(new Vector3(0f, 0f, -wallDistance), Vector3.forward);
                var free = wallDistance - S.CollisionRadius - CameraRigMath.CollisionSkin;
                var state = default(CameraRigState);
                Run(ref state, Input(), wall, 1f);

                var previous = float.MaxValue;
                for (var i = 0; i < 90; i++)
                {
                    var pose = CameraRigMath.Step(ref state, S, Input(aiming: true), wall, Dt);
                    var expected = Mathf.Min(CameraRigMath.Distance(S, state.AimBlend), free);
                    Assert.That(BackDistance(pose), Is.EqualTo(expected).Within(1e-3f), $"wall {wallDistance} m, frame {i}");
                    Assert.That(BackDistance(pose), Is.LessThanOrEqualTo(previous + 1e-5f), "aiming only ever zooms in");
                    previous = BackDistance(pose);
                }

                Assert.That(previous, Is.EqualTo(S.AimDistance).Within(1e-4f));

                // Releasing: back to the wall at once (the zoom out is the aim blend), never past it.
                for (var i = 0; i < 90; i++)
                {
                    var pose = CameraRigMath.Step(ref state, S, Input(), wall, Dt);
                    var expected = Mathf.Min(CameraRigMath.Distance(S, state.AimBlend), free);
                    Assert.That(BackDistance(pose), Is.EqualTo(expected).Within(1e-3f), $"release, wall {wallDistance} m, frame {i}");
                }
            }
        }

        [Test]
        public void ShoulderAgainstAWall_TheCameraNeverEndsBehindIt()
        {
            // Turned 50 degrees away from a wall on the right: the shoulder is pulled in towards the wall, and the look
            // direction's back vector points into the same wall. A cast that starts touching the wall would miss it.
            var wallX = 0.45f;
            var wall = WallMissedFromContact(new Vector3(wallX, 0f, 0f), Vector3.left);
            foreach (var yaw in new[] { -30f, -50f, -70f })
            {
                var state = default(CameraRigState);
                var pose = CameraRigMath.Step(ref state, S, Input(yaw: yaw), wall, Dt);
                Assert.That(pose.Shoulder.x + S.CollisionRadius, Is.LessThan(wallX), $"yaw {yaw}: shoulder clear of the wall");
                Assert.That(pose.Position.x + S.CollisionRadius, Is.LessThanOrEqualTo(wallX + 1e-4f), $"yaw {yaw}: camera in front of the wall");

                pose = Run(ref state, Input(yaw: yaw), wall, 1f);
                Assert.That(pose.Position.x + S.CollisionRadius, Is.LessThanOrEqualTo(wallX + 1e-4f), $"yaw {yaw}: after 1 s");
            }
        }

        [Test]
        public void WallAtTheShoulder_PullsTheShoulderIn()
        {
            // Standing with the right side 0.4 m from a wall: the shoulder sphere stops 0.2 m from the pivot sideways
            // (0.213 m along the pivot -> shoulder line), minus the skin.
            var state = default(CameraRigState);
            var pose = CameraRigMath.Step(ref state, S, Input(), Wall(new Vector3(0.4f, 0f, 0f), Vector3.left), Dt);
            var along = S.ShoulderOffset.normalized;
            var reach = 0.2f / along.x - CameraRigMath.CollisionSkin;
            Assert.That(pose.Shoulder.x, Is.EqualTo(reach * along.x).Within(1e-4f));
            Assert.That(pose.Shoulder.y - pose.Pivot.y, Is.EqualTo(reach * along.y).Within(1e-4f), "along the pivot -> shoulder line");
            Assert.That(BackDistance(pose), Is.EqualTo(S.Distance).Within(1e-4f), "the wall is beside, not behind");

            // Swapping to the free left shoulder is not held back by the old limit.
            var left = Run(ref state, Input(left: true), Wall(new Vector3(0.4f, 0f, 0f), Vector3.left), 2f);
            Assert.That(left.Shoulder.x, Is.EqualTo(-0.61f).Within(1e-3f));
        }

        [Test]
        public void CameraInsideTheCharacter_HidesIt()
        {
            CameraSphereCast cornered = (Vector3 origin, Vector3 direction, float radius, float maxDistance, out float hitDistance) =>
            {
                // Wall at the right shoulder and right behind the player.
                var side = Wall(new Vector3(0.2f, 0f, 0f), Vector3.left);
                var back = Wall(new Vector3(0f, 0f, -0.25f), Vector3.forward);
                var sideHit = side(origin, direction, radius, maxDistance, out var sideDistance);
                var backHit = back(origin, direction, radius, maxDistance, out var backDistance);
                hitDistance = Mathf.Min(sideHit ? sideDistance : maxDistance, backHit ? backDistance : maxDistance);
                return sideHit || backHit;
            };

            var state = default(CameraRigState);
            var pose = CameraRigMath.Step(ref state, S, Input(), cornered, Dt);
            Assert.That(Vector3.Distance(pose.Position, pose.Pivot), Is.LessThan(S.HideCharacterDistance));
            Assert.That(pose.HideCharacter, Is.True);

            pose = Run(ref state, Input(), Nothing, 2f);
            Assert.That(pose.HideCharacter, Is.False);
        }

        [Test]
        public void StepLimit_IsInstantInwards_SmoothOutwards_AndDroppedWhenFree()
        {
            var velocity = 0f;
            Assert.That(CameraRigMath.StepLimit(CameraRigMath.Unlimited, ref velocity, 4f, 1.2f, 0.4f, Dt), Is.EqualTo(1.2f));
            Assert.That(velocity, Is.EqualTo(0f));

            // A farther hit: eased towards.
            var next = CameraRigMath.StepLimit(1.2f, ref velocity, 4f, 3f, 0.4f, Dt);
            Assert.That(next, Is.GreaterThan(1.2f).And.LessThan(3f));

            // The desired length shrinks below the limit (aim zoom) while nothing is hit: the limit is dropped at once.
            velocity = 0f;
            Assert.That(CameraRigMath.StepLimit(1.2f, ref velocity, 1.1f, 1.1f, 0.4f, Dt), Is.EqualTo(CameraRigMath.Unlimited));

            // Nothing hit, limit shorter than desired: eases out, then is dropped.
            velocity = 0f;
            var limit = 1.2f;
            var frames = 0;
            while (!float.IsPositiveInfinity(limit) && frames < 1000)
            {
                var stepped = CameraRigMath.StepLimit(limit, ref velocity, 4f, 4f, 0.4f, Dt);
                if (!float.IsPositiveInfinity(stepped))
                {
                    Assert.That(stepped, Is.GreaterThan(limit).And.LessThan(4f));
                }

                limit = stepped;
                frames++;
            }

            Assert.That(frames, Is.LessThan(1000));
            Assert.That(CameraRigMath.StepLimit(1.2f, ref velocity, 4f, 3f, 0f, Dt), Is.EqualTo(3f), "zero recovery time snaps");
            Assert.That(CameraRigMath.StepLimit(1.2f, ref velocity, 4f, 4f, 0f, Dt), Is.EqualTo(CameraRigMath.Unlimited));
        }

        [Test]
        public void FreeLength_IsTheLengthWithoutAHit_AndTheHitMinusTheSkinOtherwise()
        {
            var from = Vector3.zero;
            var to = new Vector3(0f, 0f, -4f);
            Assert.That(CameraRigMath.FreeLength(Nothing, from, to, 0.2f), Is.EqualTo(4f));
            Assert.That(CameraRigMath.FreeLength(Wall(new Vector3(0f, 0f, -1.2f), Vector3.forward), from, to, 0.2f),
                Is.EqualTo(1f - CameraRigMath.CollisionSkin).Within(1e-5f));
            Assert.That(CameraRigMath.FreeLength(Wall(new Vector3(0f, 0f, -0.21f), Vector3.forward), from, to, 0.2f),
                Is.EqualTo(0f), "never negative");
            Assert.That(CameraRigMath.FreeLength(Nothing, from, from, 0.2f), Is.EqualTo(0f), "zero-length segment");
        }

        [Test]
        public void EyeHeight_SnapsAtStart_ThenSmooths()
        {
            var state = default(CameraRigState);
            var pose = CameraRigMath.Step(ref state, S, Input(eye: 1.6f), Nothing, Dt);
            Assert.That(pose.Pivot.y, Is.EqualTo(1.6f));

            pose = CameraRigMath.Step(ref state, S, Input(eye: 1.1f), Nothing, Dt);
            Assert.That(pose.Pivot.y, Is.LessThan(1.6f).And.GreaterThan(1.1f));

            pose = Run(ref state, Input(eye: 1.1f), Nothing, 2f);
            Assert.That(pose.Pivot.y, Is.EqualTo(1.1f).Within(1e-3f));
        }

        [TestCase(0f)]
        [TestCase(20f)]
        [TestCase(45f)]
        [TestCase(-30f)]
        [TestCase(70f)]
        public void CrouchedUnderALowCeiling_NoPointOfTheRigEndsInsideIt(float pitch)
        {
            // The grey box's crouch tunnel: ceiling underside 1.3 m, the crouched eye 1.1 m, cast radius 0.2 m, so the
            // pivot's sphere would touch the ceiling and the shoulder (0.225 m higher) would be inside it, and every cast
            // starting there would miss it. The pivot stops below the ceiling first, so pivot, shoulder and camera all
            // stay below it, every frame, while the eye height is still coming down from standing and once settled.
            const float ceiling = 1.3f;
            var slab = Slab(ceiling, 1.6f);
            var state = default(CameraRigState);
            Run(ref state, Input(pitch: pitch, eye: 1.6f), Nothing, 1f); // standing in the open
            for (var frame = 0; frame < 120; frame++)
            {
                var pose = CameraRigMath.Step(ref state, S, Input(pitch: pitch, eye: 1.1f), slab, Dt);
                var limit = ceiling - S.CollisionRadius + 1e-4f;
                Assert.That(pose.Pivot.y, Is.LessThanOrEqualTo(limit), $"pivot, frame {frame}");
                Assert.That(pose.Shoulder.y, Is.LessThanOrEqualTo(limit), $"shoulder, frame {frame}");
                Assert.That(pose.Position.y, Is.LessThanOrEqualTo(limit), $"camera, frame {frame}");
                Assert.That(pose.Pivot.y, Is.GreaterThan(1f), "the pivot only stops below the ceiling, it does not drop");
                if (frame == 119 && pitch == 0f)
                {
                    Assert.That(BackDistance(pose), Is.EqualTo(S.Distance).Within(1e-3f), "looking level, the full distance");
                }
            }

            // Out of the tunnel the pivot eases back up to the eye (no jump), and the limit is dropped.
            var previous = CameraRigMath.Step(ref state, S, Input(pitch: pitch, eye: 1.1f), Nothing, Dt).Pivot.y;
            Assert.That(previous, Is.LessThan(1.1f - 1e-3f));
            var pivot = Run(ref state, Input(pitch: pitch, eye: 1.1f), Nothing, 2f).Pivot.y;
            Assert.That(pivot, Is.EqualTo(1.1f).Within(1e-4f));
            Assert.That(state.PivotLimit, Is.EqualTo(CameraRigMath.Unlimited));
        }

        [Test]
        public void PivotCastStart_IsLowInsideTheCharacter()
        {
            Assert.That(CameraRigMath.PivotCastStart(new Vector3(1f, 2f, 3f), 0.2f),
                Is.EqualTo(new Vector3(1f, 2f + 0.2f + CameraRigMath.CollisionSkin, 3f)));
        }

        private static void AssertNear(Vector3 actual, Vector3 expected, float tolerance = 1e-4f)
        {
            Assert.That(Vector3.Distance(actual, expected), Is.LessThan(tolerance), $"expected {expected:F4}, got {actual:F4}");
        }
    }
}
