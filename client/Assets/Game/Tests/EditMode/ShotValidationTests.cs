using System.Collections.Generic;
using Game.Net;
using Game.Net.Server;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// Level geometry for the pure aim and shot code: axis-aligned boxes, ray test by slabs. Like Physics.Raycast, a ray
    /// that starts inside a box does not hit it.
    /// </summary>
    public sealed class FakeLevel : ILevelRaycaster
    {
        private readonly List<Bounds> _boxes = new List<Bounds>();

        public static FakeLevel Empty => new FakeLevel();

        public FakeLevel(params Bounds[] boxes) => _boxes.AddRange(boxes);

        /// <summary>A box from its minimum and maximum corners.</summary>
        public static Bounds Box(Vector3 min, Vector3 max)
        {
            var b = new Bounds();
            b.SetMinMax(min, max);
            return b;
        }

        public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out float distance)
        {
            distance = maxDistance;
            var hit = false;
            foreach (var box in _boxes)
            {
                if (box.Contains(origin) || !Slab(box, origin, direction, maxDistance, out var t) || t > distance)
                {
                    continue;
                }

                distance = t;
                hit = true;
            }

            return hit;
        }

        private static bool Slab(Bounds box, Vector3 o, Vector3 d, float max, out float t)
        {
            var tMin = 0f;
            var tMax = max;
            for (var i = 0; i < 3; i++)
            {
                if (Mathf.Abs(d[i]) < 1e-9f)
                {
                    if (o[i] < box.min[i] || o[i] > box.max[i])
                    {
                        t = 0f;
                        return false;
                    }

                    continue;
                }

                var t1 = (box.min[i] - o[i]) / d[i];
                var t2 = (box.max[i] - o[i]) / d[i];
                if (t1 > t2)
                {
                    (t1, t2) = (t2, t1);
                }

                tMin = Mathf.Max(tMin, t1);
                tMax = Mathf.Min(tMax, t2);
                if (tMin > tMax)
                {
                    t = 0f;
                    return false;
                }
            }

            t = tMin;
            return true;
        }
    }

    /// <summary>
    /// Step S10 (ADR 003, D5) on the server, as pure code with fake geometry: the origin rebuilt from the shooter's
    /// recorded state of the shot's input tick (crouched eye included), the direction checked against that input's look
    /// within the parallax tolerance, the shot clamped at the first level surface (WORLD_BLOCKED), and the input-tick
    /// rules: future, too old, not a Fire press, lost, duplicate, buffered until simulated, bounded and timed out.
    /// Review round 4: the view time must be before the server tick of the shot's input (causality), a miss outside the
    /// direction bound is an evaluated miss (only hits are rejected), the bound uses the near-miss distance, and a
    /// waiting shot keeps the target filter it had when it arrived.
    /// </summary>
    public sealed class ShotValidationTests
    {
        private const int Shooter = 3;
        private const int Target = 7;
        private const double RoundTrip = 8d;

        private static readonly Vector3 StandEye = new Vector3(0f, 1.6f, 0f);

        /// <summary>The target stands 20 m ahead: torso 0.9-1.52 m, head 1.52-1.80 m at z = 20.</summary>
        private static readonly Vector3 TargetFeet = new Vector3(0f, 0f, 20f);

        [TearDown]
        public void RestoreLayout() => HitboxLayout.SetActive(null);

        /// <summary>
        /// A recorded shooter state whose eye is at <paramref name="eye"/> and whose input looked along
        /// <paramref name="direction"/>, with Fire pressed, simulated in server tick <paramref name="serverTick"/> (the
        /// view time of a shot from it must be before that tick).
        /// </summary>
        public static ShooterSnapshot Aimed(Vector3 eye, Vector3 direction, uint inputTick = 1,
            Posture posture = Posture.Stand, uint serverTick = 20)
        {
            AimMath.YawPitch(direction, out var yaw, out var pitch);
            return new ShooterSnapshot
            {
                InputTick = inputTick,
                ServerTick = serverTick,
                Feet = eye - Vector3.up * HitboxLayout.Active.EyeHeight(posture),
                Posture = posture,
                Yaw = yaw,
                Pitch = pitch,
                Fire = true,
            };
        }

        /// <summary>Target and shooter recorded for ticks 1..20 (the shooter's feet at the origin).</summary>
        private static HitValidationService NewService(FakeLevel level = null)
        {
            var service = new HitValidationService(HitboxHistory.DefaultCapacity, level ?? FakeLevel.Empty)
            {
                LogShots = false,
            };
            for (uint tick = 1; tick <= 20; tick++)
            {
                service.RecordPose(new NetTick(tick), Target, TargetFeet, 180f);
                service.RecordPose(new NetTick(tick), Shooter, Vector3.zero, 0f);
            }

            return service;
        }

        private static FireRequest Shot(Vector3 direction, uint inputTick = 1) => new FireRequest
        {
            Direction = direction, InputTick = inputTick, Tick = 19, Alpha = 0f,
        };

        private static FireResult Validate(HitValidationService service, in ShooterSnapshot shooter, in FireRequest request) =>
            Validate(service, shooter, request, FireClaim.Miss);

        private static FireResult Validate(HitValidationService service, in ShooterSnapshot shooter, in FireRequest request,
            in FireClaim claim) =>
            service.ValidateFire(Shooter, 1, shooter, new NetTick(20), RoundTrip, request, claim);

        private static Vector3 Yawed(float degrees) => Quaternion.Euler(0f, degrees, 0f) * Vector3.forward;

        [Test]
        public void AllowedDeviation_IsTheExactParallaxBound_PlusTheTolerance()
        {
            var rules = ShotRules.Default;
            Assert.That(rules.ParallaxRadius, Is.EqualTo(0.8f));
            Assert.That(rules.DirectionToleranceDegrees, Is.EqualTo(3f));
            // A camera ray passing r from the eye reaches a point d away at asin(r / d) off the eye's line of sight.
            Assert.That(rules.AllowedDeviationDegrees(2f), Is.EqualTo(Mathf.Asin(0.4f) * Mathf.Rad2Deg + 3f).Within(1e-4f));
            Assert.That(rules.AllowedDeviationDegrees(300f), Is.EqualTo(3.153f).Within(1e-3f));
            // Within the radius anything goes (90 + tolerance), and it shrinks with distance.
            Assert.That(rules.AllowedDeviationDegrees(0.5f), Is.EqualTo(93f).Within(1e-4f));
            Assert.That(rules.AllowedDeviationDegrees(10f), Is.LessThan(rules.AllowedDeviationDegrees(3f)));
        }

        [Test]
        public void Direction_NothingHit_UsesTheMaxRange_ToleranceEdges()
        {
            var service = NewService();
            var shooter = Aimed(StandEye, Vector3.forward);
            var allowed = ShotRules.Default.AllowedDeviationDegrees(ShotRules.Default.MaxRange); // 3.153 degrees

            // Yawed by about 3 degrees the shot passes the target 1 m to the side: nothing hit, range = max range.
            var inside = Validate(service, shooter, Shot(Yawed(allowed - 0.02f)));
            Assert.That(inside.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(inside.Hit.IsHit, Is.False);
            Assert.That(inside.AllowedDegrees, Is.EqualTo(allowed).Within(1e-4f));
            Assert.That(inside.DirectionErrorDegrees, Is.EqualTo(allowed - 0.02f).Within(0.01f));

            // Outside the bound and hitting nobody: an evaluated miss (no effect, nothing to reject, no cheat signal).
            var outside = Validate(service, shooter, Shot(Yawed(-(allowed + 0.02f))));
            Assert.That(outside.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(outside.Hit.IsHit, Is.False);
            Assert.That(outside.OutsideTolerance, Is.True);
            Assert.That(service.Stats.DirectionMissed, Is.EqualTo(1));
            Assert.That(service.Stats.DirectionRejected, Is.EqualTo(0));
            Assert.That(service.Stats.Rejected, Is.EqualTo(0));
        }

        [Test]
        public void Direction_AHitOutsideTheBound_IsRejected()
        {
            // The input looks 10 degrees to the left of the target 20 m ahead, the shot goes straight at it: at 20 m the
            // bound is asin(0.8 / 20) + 3 = 5.3 degrees.
            var service = NewService();
            var toTarget = (new Vector3(0f, 1.2f, 20f) - StandEye).normalized;
            var shooter = Aimed(StandEye, Quaternion.Euler(0f, -10f, 0f) * toTarget);
            var result = Validate(service, shooter, Shot(toTarget));
            Assert.That(result.Verdict, Is.EqualTo(FireVerdict.RejectedDirection));
            Assert.That(result.Hit.IsHit, Is.False);
            Assert.That(result.AllowedDegrees, Is.EqualTo(ShotRules.Default.AllowedDeviationDegrees(19.75f)).Within(0.1f));
            Assert.That(service.Stats.DirectionRejected, Is.EqualTo(1));
            Assert.That(service.Stats.Rejected, Is.EqualTo(1));
        }

        /// <summary>
        /// A shot 19.6 degrees right of the look (a right-shoulder camera's aim point about 2 m ahead) that passes 5 cm
        /// beside the head of a player 2 m ahead (head capsule r 0.13 at eye height), a wall at 30 m.
        /// </summary>
        private const float NearMissYaw = 19.6f;

        private static Vector3 NearMissTargetFeet()
        {
            var a = NearMissYaw * Mathf.Deg2Rad;
            return new Vector3((2f * Mathf.Sin(a) + 0.18f) / Mathf.Cos(a), 0f, 2f);
        }

        private static HitValidationService NearMissService(bool secondPlayerBehind)
        {
            var wall = FakeLevel.Box(new Vector3(-50f, 0f, 30f), new Vector3(50f, 10f, 31f));
            var service = new HitValidationService(HitboxHistory.DefaultCapacity, new FakeLevel(wall)) { LogShots = false };
            var behind = Quaternion.Euler(0f, NearMissYaw, 0f) * Vector3.forward * 20f; // on the shot's line, 20 m out
            for (uint tick = 1; tick <= 20; tick++)
            {
                service.RecordPose(new NetTick(tick), Target, NearMissTargetFeet(), 180f);
                if (secondPlayerBehind)
                {
                    service.RecordPose(new NetTick(tick), Target + 1, new Vector3(behind.x, 0f, behind.z), 180f);
                }

                service.RecordPose(new NetTick(tick), Shooter, Vector3.zero, 0f);
            }

            return service;
        }

        [Test]
        public void Direction_ANearMiss_IsJudgedAtTheNearPlayersDistance_NotTheWallBehind()
        {
            var service = NearMissService(secondPlayerBehind: false);
            var shooter = Aimed(StandEye, Vector3.forward);
            var result = Validate(service, shooter, Shot(Yawed(NearMissYaw)));
            Assert.That(result.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(result.Hit.IsHit, Is.False, "5 cm beside the head");
            Assert.That(result.OutsideTolerance, Is.False);
            Assert.That(result.AllowedDegrees, Is.GreaterThan(NearMissYaw), "bounded at about 2 m, not at the wall (4.4 deg)");
            Assert.That(service.Stats.DirectionRejected + service.Stats.DirectionMissed, Is.EqualTo(0));

            // Without the near-miss margin the wall at 30 m bounds it: still not a rejection, an evaluated miss.
            HitboxLayout.SetActive(new HitboxLayoutSettings(HitboxLayoutSettings.DefaultStand, HitboxLayoutSettings.DefaultCrouch,
                WithNearMissMargin(0f)));
            var strict = NearMissService(secondPlayerBehind: false);
            var far = Validate(strict, shooter, Shot(Yawed(NearMissYaw)));
            Assert.That(far.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(far.OutsideTolerance, Is.True);
            Assert.That(strict.Stats.DirectionMissed, Is.EqualTo(1));
            Assert.That(strict.Stats.DirectionRejected, Is.EqualTo(0));
        }

        [Test]
        public void Direction_ANearMiss_GoesOnToAPlayerBehind_AndHitsHim()
        {
            // The honest shot aimed at the near player's head misses it by 5 cm and flies on; the player 20 m behind is
            // on its line. Bounded at the near miss, the hit stands (bounded at 20 m it would be rejected).
            var service = NearMissService(secondPlayerBehind: true);
            var result = Validate(service, Aimed(StandEye, Vector3.forward), Shot(Yawed(NearMissYaw)));
            Assert.That(result.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(result.Hit.EntityId, Is.EqualTo(Target + 1));

            // Nobody near the line: the same direction at the far player is the cheat case.
            var alone = new HitValidationService(HitboxHistory.DefaultCapacity, FakeLevel.Empty) { LogShots = false };
            var behind = Quaternion.Euler(0f, NearMissYaw, 0f) * Vector3.forward * 20f;
            for (uint tick = 1; tick <= 20; tick++)
            {
                alone.RecordPose(new NetTick(tick), Target + 1, new Vector3(behind.x, 0f, behind.z), 180f);
            }

            Assert.That(Validate(alone, Aimed(StandEye, Vector3.forward), Shot(Yawed(NearMissYaw))).Verdict,
                Is.EqualTo(FireVerdict.RejectedDirection));
        }

        private static ShotRules WithNearMissMargin(float margin)
        {
            var rules = ShotRules.Default;
            rules.NearMissMargin = margin;
            return rules;
        }

        [Test]
        public void Direction_ANearAimPoint_AllowsTheParallaxAngle()
        {
            // A wall 1.85 m ahead: a shot 25 degrees off the look reaches it after 2.04 m, where a camera ray 0.8 m off the
            // eye's line allows asin(0.8 / 2.04) + 3 = 26.1 degrees (atan2(0.8, 2.04) + 3 = 24.4 would reject it).
            var wall = FakeLevel.Box(new Vector3(-10f, 0f, 1.85f), new Vector3(10f, 4f, 2.3f));
            var service = NewService(new FakeLevel(wall));
            var shooter = Aimed(StandEye, Vector3.forward);

            var near = Validate(service, shooter, Shot(Yawed(25f)));
            Assert.That(near.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(near.OutsideTolerance, Is.False);
            Assert.That(near.LevelDistance, Is.EqualTo(1.85f / Mathf.Cos(25f * Mathf.Deg2Rad)).Within(1e-3f));
            Assert.That(near.AllowedDegrees, Is.GreaterThan(25f));
            Assert.That(Mathf.Atan2(0.8f, near.LevelDistance) * Mathf.Rad2Deg + 3f, Is.LessThan(25f));

            // Further off, the wall is reached outside the bound: a miss either way (only a hit is rejected).
            var outside = Validate(service, shooter, Shot(Yawed(32f)));
            Assert.That(outside.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(outside.OutsideTolerance, Is.True);
        }

        [Test]
        public void ATargetBehindAWall_IsWorldBlocked_InFrontOfIt_IsHit()
        {
            var shooter = Aimed(StandEye, (new Vector3(0f, 1.2f, 20f) - StandEye).normalized);
            var request = Shot(shooter.Look);

            var open = NewService();
            var hit = Validate(open, shooter, request);
            Assert.That(hit.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(hit.Hit.EntityId, Is.EqualTo(Target));
            Assert.That(hit.Blocked, Is.False);

            var wallBetween = FakeLevel.Box(new Vector3(-5f, 0f, 10f), new Vector3(5f, 3f, 11f));
            var walled = NewService(new FakeLevel(wallBetween));
            var blocked = Validate(walled, shooter, request);
            Assert.That(blocked.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(blocked.Blocked, Is.True);
            Assert.That(blocked.Hit.IsHit, Is.False);
            Assert.That(blocked.LevelDistance, Is.EqualTo(10f).Within(0.01f));
            Assert.That(walled.Stats.Blocked, Is.EqualTo(1));
            Assert.That(walled.Stats.ServerHits, Is.EqualTo(0));

            var wallBehind = FakeLevel.Box(new Vector3(-5f, 0f, 25f), new Vector3(5f, 3f, 26f));
            var backed = NewService(new FakeLevel(wallBehind));
            var through = Validate(backed, shooter, request);
            Assert.That(through.Hit.EntityId, Is.EqualTo(Target));
            Assert.That(through.Blocked, Is.False);
        }

        [Test]
        public void Origin_IsTheRecordedEye_OfTheInputTicksPosture_NotTheClients()
        {
            var service = NewService();
            var level = Vector3.forward; // pitch 0: the shot stays at the eye's height

            // Crouched: the eye is 1.1 m up, so a level shot hits the torso (0.9-1.52 m) of the standing target, even
            // though the client's debug claim says it shot from a standing eye (1.6 m, the head's height).
            var crouched = new ShooterSnapshot
            {
                InputTick = 1, ServerTick = 20, Feet = Vector3.zero, Posture = Posture.Crouch, Yaw = 0f, Pitch = 0f, Fire = true,
            };
            var result = Validate(service, crouched, Shot(level), new FireClaim { TargetId = -1, ClientOrigin = StandEye });
            Assert.That(result.Origin, Is.EqualTo(new Vector3(0f, 1.1f, 0f)));
            Assert.That(result.Hit.Region, Is.EqualTo(HitboxRegion.Torso));

            var standing = crouched;
            standing.Posture = Posture.Stand;
            result = Validate(service, standing, Shot(level),
                new FireClaim { TargetId = -1, ClientOrigin = new Vector3(0f, 1.1f, 0f) });
            Assert.That(result.Origin, Is.EqualTo(StandEye));
            Assert.That(result.Hit.Region, Is.EqualTo(HitboxRegion.Head));
        }

        /// <summary>
        /// A request for <paramref name="inputTick"/>. Its view time defaults to the newest one an honest client can have
        /// drawn: before the input's server tick (= the input tick here), before the arrival, and recorded (ticks 1..20).
        /// </summary>
        private static FireSubmission Submit(uint inputTick, uint senderTick, uint arrivalTick = 20, uint? view = null,
            IHitTargetFilter targets = null)
        {
            var request = Shot(Vector3.forward, inputTick);
            request.Tick = view ?? System.Math.Min(System.Math.Min(inputTick, arrivalTick) - 1u, 19u);
            return new FireSubmission
            {
                ShooterId = Shooter,
                ShooterClientId = 1,
                ArrivalTick = arrivalTick,
                SenderTick = senderTick,
                RoundTripTicks = RoundTrip,
                Request = request,
                Claim = FireClaim.Miss,
                Targets = targets,
            };
        }

        /// <summary>Inputs <paramref name="first"/>..<paramref name="last"/> simulated (server tick = input tick); Fire on <paramref name="fired"/>.</summary>
        private static void RecordInputs(HitValidationService service, uint first, uint last, params uint[] fired)
        {
            for (var tick = first; tick <= last; tick++)
            {
                var snapshot = Aimed(StandEye, Vector3.forward, tick, serverTick: tick);
                snapshot.Fire = System.Array.IndexOf(fired, tick) >= 0;
                service.RecordShooterInput(Shooter, snapshot);
            }
        }

        [Test]
        public void InputTick_FutureNotFiredOldMissingAndDuplicate_AreRejected()
        {
            var service = NewService();
            RecordInputs(service, 1, 17, 15);
            RecordInputs(service, 19, 20, 19); // tick 18's input never arrived

            // Later than the client's own tick when it sent the request.
            Assert.That(service.SubmitFire(Submit(25, 24), out var result), Is.EqualTo(FireSubmitStatus.Rejected));
            Assert.That(result.Verdict, Is.EqualTo(FireVerdict.RejectedInputFuture));

            // Simulated and fired: validated at once from the recorded state.
            Assert.That(service.SubmitFire(Submit(15, 20), out result), Is.EqualTo(FireSubmitStatus.Validated));
            Assert.That(result.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(result.InputTick, Is.EqualTo(15u));

            // Simulated without Fire (as every D8 fallback tick is).
            service.SubmitFire(Submit(16, 20), out result);
            Assert.That(result.Verdict, Is.EqualTo(FireVerdict.RejectedNotFired));

            // Not later than the previous shot's input tick.
            service.SubmitFire(Submit(16, 20), out result);
            Assert.That(result.Verdict, Is.EqualTo(FireVerdict.RejectedDuplicate));

            // Newer inputs ran, this one never did: lost.
            service.SubmitFire(Submit(18, 20), out result);
            Assert.That(result.Verdict, Is.EqualTo(FireVerdict.RejectedInputMissing));

            Assert.That(service.Stats.Shots, Is.EqualTo(5));
            Assert.That(service.Stats.InputTickRejected, Is.EqualTo(4));

            // More than the input window behind the newest simulated input.
            var late = NewService();
            RecordInputs(late, 1, 30, 15, 20);
            var window = (uint)ShotRules.Default.InputWindowTicks;
            late.SubmitFire(Submit(30 - window - 1, 30, 30), out result);
            Assert.That(result.Verdict, Is.EqualTo(FireVerdict.RejectedInputOld));
            Assert.That(late.SubmitFire(Submit(20, 30, 30), out result), Is.EqualTo(FireSubmitStatus.Validated));
        }

        [Test]
        public void ARequestBeforeItsInput_IsBuffered_ThenValidated_OrRejected()
        {
            var service = NewService();
            RecordInputs(service, 1, 20);

            // The request arrives in server tick 20, its input (tick 22) runs in server tick 22.
            Assert.That(service.SubmitFire(Submit(22, 22), out _), Is.EqualTo(FireSubmitStatus.Buffered));
            Assert.That(service.PendingCount(Shooter), Is.EqualTo(1));
            Assert.That(service.Stats.Shots, Is.EqualTo(0));

            RecordInputs(service, 21, 21);
            Assert.That(service.PendingCount(Shooter), Is.EqualTo(1), "an older input does not release it");
            RecordInputs(service, 22, 22, 22);
            Assert.That(service.PendingCount(Shooter), Is.EqualTo(0));
            Assert.That(service.Stats.Shots, Is.EqualTo(1));
            Assert.That(service.Stats.Rejected, Is.EqualTo(0));
            Assert.That(service.Stats.Buffered, Is.EqualTo(1));
            Assert.That(service.Stats.BufferedTicksMax, Is.EqualTo(2));

            // A waiting shot whose input tick is skipped (lost) is rejected when a later input runs; one whose input ran
            // without Fire is rejected as not fired.
            service.SubmitFire(Submit(24, 24, 22), out _);
            RecordInputs(service, 23, 23);
            RecordInputs(service, 25, 25);
            service.SubmitFire(Submit(26, 26, 25), out _);
            RecordInputs(service, 26, 26);
            Assert.That(service.PendingCount(Shooter), Is.EqualTo(0));
            Assert.That(service.Stats.InputTickRejected, Is.EqualTo(2));
        }

        [Test]
        public void TheBuffer_IsBounded_AndTimesOut()
        {
            var service = NewService();
            RecordInputs(service, 1, 20);
            var rules = ShotRules.Default;
            for (var i = 0; i < rules.MaxPendingShots; i++)
            {
                Assert.That(service.SubmitFire(Submit((uint)(30 + i), 60), out _), Is.EqualTo(FireSubmitStatus.Buffered));
            }

            service.SubmitFire(Submit((uint)(30 + rules.MaxPendingShots), 60), out var overflow);
            Assert.That(overflow.Verdict, Is.EqualTo(FireVerdict.RejectedOverflow));
            Assert.That(service.PendingCount(Shooter), Is.EqualTo(rules.MaxPendingShots));

            service.UpdateShooter(Shooter, (uint)(20 + rules.BufferTimeoutTicks));
            Assert.That(service.PendingCount(Shooter), Is.EqualTo(rules.MaxPendingShots), "not yet: waited exactly the timeout");
            service.UpdateShooter(Shooter, (uint)(20 + rules.BufferTimeoutTicks + 1));
            Assert.That(service.PendingCount(Shooter), Is.EqualTo(0));
            Assert.That(service.Stats.TimedOut, Is.EqualTo(rules.MaxPendingShots));

            // A despawned shooter's waiting shots are dropped too.
            // (After every earlier shot's input tick, so it is not a duplicate whatever MaxPendingShots is.)
            var later = (uint)(40 + rules.MaxPendingShots);
            Assert.That(service.SubmitFire(Submit(later, later + 10, 21), out _), Is.EqualTo(FireSubmitStatus.Buffered));
            service.ForgetShooter(Shooter);
            Assert.That(service.PendingCount(Shooter), Is.EqualTo(0));
            Assert.That(service.Stats.TimedOut, Is.EqualTo(rules.MaxPendingShots + 1));
        }

        [Test]
        public void ADelayedRequest_CannotPairAnOldFirePress_WithALaterView()
        {
            // Fire pressed in input 12, simulated in server tick 12. A modified client waits, watches, and sends the shot
            // with its current view time (18): within the input window and the age window, but after the input ran.
            var service = NewService();
            RecordInputs(service, 1, 19, 12);
            service.SubmitFire(Submit(12, 19, arrivalTick: 20, view: 18), out var late);
            Assert.That(late.Verdict, Is.EqualTo(FireVerdict.RejectedFuture));

            // The newest view an honest client can have drawn before that input: 11 (+ alpha 0), or 10 + alpha.
            var honest = NewService();
            RecordInputs(honest, 1, 19, 12);
            Assert.That(honest.SubmitFire(Submit(12, 19, arrivalTick: 20, view: 11), out var ok), Is.EqualTo(FireSubmitStatus.Validated));
            Assert.That(ok.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            FireVerdict Blended(uint viewTick)
            {
                var service2 = NewService();
                RecordInputs(service2, 1, 19, 12);
                var request = Submit(12, 19, arrivalTick: 20, view: viewTick);
                request.Request.Alpha = 0.5f;
                service2.SubmitFire(request, out var r);
                return r.Verdict;
            }

            Assert.That(Blended(11), Is.EqualTo(FireVerdict.RejectedFuture), "blended towards 12, sent after input 12 ran");
            Assert.That(Blended(10), Is.EqualTo(FireVerdict.Evaluated));

            // A waiting request is checked against its arrival tick at once (a view at or after it is rejected, not
            // buffered), and against its input's server tick when that input runs.
            var waiting = NewService();
            RecordInputs(waiting, 1, 20);
            Assert.That(waiting.SubmitFire(Submit(22, 22, arrivalTick: 20, view: 20), out var atArrival), Is.EqualTo(FireSubmitStatus.Rejected));
            Assert.That(atArrival.Verdict, Is.EqualTo(FireVerdict.RejectedFuture));
            Assert.That(waiting.SubmitFire(Submit(23, 23, arrivalTick: 20, view: 19), out _), Is.EqualTo(FireSubmitStatus.Buffered));
            RecordInputs(waiting, 21, 23, 23);
            Assert.That(waiting.Stats.Rejected, Is.EqualTo(1));
            Assert.That(waiting.Stats.Shots, Is.EqualTo(2));
        }

        private sealed class SwitchableFilter : IHitTargetFilter
        {
            public bool Allow = true;
            public int Calls;

            public bool CanHit(int entityId, ViewTime view)
            {
                Calls++;
                return Allow;
            }
        }

        [Test]
        public void AWaitingShot_KeepsTheTargetsItHadWhenItArrived()
        {
            // The shot at the target 20 m ahead waits for its input; meanwhile the client reports that it stopped drawing
            // the target (or the server despawned it): the live filter says no, the shot still hits.
            var service = NewService();
            RecordInputs(service, 1, 20);
            var filter = new SwitchableFilter();
            var toTarget = (new Vector3(0f, 1.2f, 20f) - StandEye).normalized;
            var submission = Submit(22, 22, arrivalTick: 20, targets: filter);
            submission.Request.Direction = toTarget;
            Assert.That(service.SubmitFire(submission, out _), Is.EqualTo(FireSubmitStatus.Buffered));
            Assert.That(filter.Calls, Is.GreaterThan(0), "decided on arrival");
            filter.Allow = false;
            var calls = filter.Calls;

            var hit = Aimed(StandEye, toTarget, 22, serverTick: 22);
            service.RecordShooterInput(Shooter, Unfired(Aimed(StandEye, Vector3.forward, 21, serverTick: 21)));
            service.RecordShooterInput(Shooter, hit);
            Assert.That(filter.Calls, Is.EqualTo(calls), "not asked again");
            Assert.That(service.Stats.ServerHits, Is.EqualTo(1));

            // Not allowed when it arrived: a miss, whatever the filter says later.
            var denied = NewService();
            RecordInputs(denied, 1, 20);
            var no = new SwitchableFilter { Allow = false };
            var other = Submit(22, 22, arrivalTick: 20, targets: no);
            other.Request.Direction = toTarget;
            denied.SubmitFire(other, out _);
            no.Allow = true;
            denied.RecordShooterInput(Shooter, hit);
            Assert.That(denied.Stats.ServerHits, Is.EqualTo(0));
            Assert.That(denied.Stats.Shots, Is.EqualTo(1));
        }

        private static ShooterSnapshot Unfired(ShooterSnapshot snapshot)
        {
            snapshot.Fire = false;
            return snapshot;
        }

        [Test]
        public void ShotRules_AreValidatedAndHashed()
        {
            var definition = ScriptableObject.CreateInstance<HitboxLayoutDefinition>();
            try
            {
                Assert.That(definition.Validate(), Is.Empty);
                var defaultHash = definition.Bake().ComputeHash();
                definition.Shots.ParallaxRadius = 0.9f;
                Assert.That(definition.Bake().ComputeHash(), Is.Not.EqualTo(defaultHash));
                var parallaxHash = definition.Bake().ComputeHash();
                definition.Shots.NearMissMargin = 0.2f;
                Assert.That(definition.Bake().ComputeHash(), Is.Not.EqualTo(parallaxHash), "the near-miss margin is hashed");
                definition.Shots.NearMissMargin = 0.6f;
                Assert.That(definition.Validate(), Has.Some.Contains("near-miss margin"));
                definition.Shots.NearMissMargin = 0.1f;
                definition.Shots.BufferTimeoutTicks = ShotRules.MaxBufferTimeoutTicks + 1;
                Assert.That(definition.Validate(), Has.Some.Contains("buffer timeout"));
                Assert.That(definition.Bake().Shots.BufferTimeoutTicks, Is.EqualTo(ShotRules.Default.BufferTimeoutTicks),
                    "out-of-range values are never used at run time");
            }
            finally
            {
                Object.DestroyImmediate(definition);
            }
        }
    }
}
