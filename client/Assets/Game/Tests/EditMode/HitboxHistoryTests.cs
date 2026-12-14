using Game.Net;
using Game.Net.Server;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// Lag compensation: hitbox shapes, the 16-tick history (rewind to whole and fractional view times, raycast,
    /// restore) and shot validation (window, clamping, rejections).
    /// </summary>
    public sealed class HitboxHistoryTests
    {
        private const int Target = 7;
        private const int Shooter = 3;

        /// <summary>A shooter at the round-trip cap (250 ms): its window is the hard limit MaxRewindTicks.</summary>
        private const double SlowRoundTrip = 8d;

        /// <summary>The target walks +X at 1 m per tick, standing at x = tick.</summary>
        private static HitboxHistory WalkingTarget(uint firstTick, uint lastTick, int capacity = HitboxHistory.DefaultCapacity)
        {
            var history = new HitboxHistory(capacity);
            for (var tick = firstTick; tick <= lastTick; tick++)
            {
                history.Record(new NetTick(tick), Target, new Vector3(tick, 0f, 10f), 0f);
                history.Record(new NetTick(tick), Shooter, new Vector3(0f, 0f, -20f), 0f);
            }

            return history;
        }

        /// <summary>A service without level geometry (the fakes in ShotValidationTests add walls).</summary>
        private static HitValidationService NewService() =>
            new HitValidationService(HitboxHistory.DefaultCapacity, FakeLevel.Empty) { LogShots = false };

        /// <summary>
        /// Validates <paramref name="request"/> as if the server had simulated its input with the shooter's eye at the
        /// request's origin, looking along its direction (step S10 rebuilds the origin from that recorded state).
        /// </summary>
        private static FireResult Validate(HitValidationService service, NetTick serverTick, double roundTrip,
            FireRequest request, FireClaim claim, IHitTargetFilter targets = null) =>
            service.ValidateFire(Shooter, 1,
                ShotValidationTests.Aimed(request.Origin, request.Direction, serverTick: serverTick.Value), serverTick,
                roundTrip, request, claim, targets);

        /// <summary>A shot along +Z at the given x and height.</summary>
        private static bool ShootAt(HitboxHistory history, float x, float height, out HitboxHit hit) =>
            history.Raycast(new Vector3(x, height, 0f), Vector3.forward, 100f, Shooter, out hit);

        private static HitboxPose At(Vector3 feet, Posture posture = Posture.Stand, int id = Target) =>
            new HitboxPose { EntityId = id, Feet = feet, Posture = posture };

        // Stand: head 1.52-1.80, torso 0.90-1.52 (r 0.25), legs 0-0.90. Crouch: head 1.00-1.26, torso 0.50-1.06 (r 0.26),
        // legs 0-0.50. Prone is reserved and uses Stand's capsules.
        [TestCase(Posture.Stand, 1.65f, HitboxRegion.Head)]
        [TestCase(Posture.Stand, 1.20f, HitboxRegion.Torso)]
        [TestCase(Posture.Stand, 0.50f, HitboxRegion.Legs)]
        [TestCase(Posture.Stand, 1.95f, HitboxRegion.None)]
        [TestCase(Posture.Crouch, 1.65f, HitboxRegion.None)] // over a crouched player's head
        [TestCase(Posture.Crouch, 1.35f, HitboxRegion.None)]
        [TestCase(Posture.Crouch, 1.15f, HitboxRegion.Head)]
        [TestCase(Posture.Crouch, 0.80f, HitboxRegion.Torso)]
        [TestCase(Posture.Crouch, 0.30f, HitboxRegion.Legs)]
        [TestCase(Posture.Prone, 1.65f, HitboxRegion.Head)]
        public void Layout_RegionByHeight(Posture posture, float height, HitboxRegion expected)
        {
            var hit = HitboxLayout.Raycast(At(Vector3.zero, posture), new Vector3(0f, height, -10f), Vector3.forward, 50f,
                out var region, out var distance);
            Assert.That(region, Is.EqualTo(expected));
            Assert.That(hit, Is.EqualTo(expected != HitboxRegion.None));
            if (expected == HitboxRegion.Torso)
            {
                var radius = HitboxLayout.Active.Values(posture).Torso.Radius;
                Assert.That(distance, Is.EqualTo(10f - radius).Within(1e-3f)); // front of the torso capsule
            }
        }

        [Test]
        public void Layout_EyeAndTorsoCentre_FollowThePosture()
        {
            var feet = new Vector3(3f, 1f, -2f);
            Assert.That(HitboxLayout.Eye(feet, Posture.Stand).y, Is.EqualTo(2.6f).Within(1e-5f));
            Assert.That(HitboxLayout.Eye(feet, Posture.Crouch).y, Is.EqualTo(2.1f).Within(1e-5f));
            Assert.That(HitboxLayout.TorsoCentre(At(feet)).y, Is.EqualTo(1f + 1.21f).Within(1e-5f));
            Assert.That(HitboxLayout.TorsoCentre(At(feet, Posture.Crouch)).y, Is.EqualTo(1f + 0.78f).Within(1e-5f));

            // A bot aiming at the torso centre of the drawn posture hits the torso in both postures.
            foreach (var posture in new[] { Posture.Stand, Posture.Crouch })
            {
                var target = At(new Vector3(0f, 0f, 20f), posture);
                var eye = HitboxLayout.Eye(Vector3.zero, Posture.Stand);
                var direction = (HitboxLayout.TorsoCentre(target) - eye).normalized;
                Assert.That(HitboxLayout.Raycast(target, eye, direction, 100f, out var region, out _), Is.True);
                Assert.That(region, Is.EqualTo(HitboxRegion.Torso), posture.ToString());
            }
        }

        [Test]
        public void Rewind_ACrouchedTarget_UsesTheCrouchedHitboxes()
        {
            // A head shot at 1.15 m: the crouched head (1.00-1.26) is there; standing it would be the torso.
            var history = new HitboxHistory();
            history.Record(new NetTick(10), At(new Vector3(0f, 0f, 10f)));
            history.Record(new NetTick(11), At(new Vector3(0f, 0f, 10f), Posture.Crouch));
            using (history.Rewind(new ViewTime(10, 0f)))
            {
                Assert.That(ShootAt(history, 0f, 1.15f, out var hit), Is.True);
                Assert.That(hit.Region, Is.EqualTo(HitboxRegion.Torso));
            }

            using (history.Rewind(new ViewTime(11, 0f)))
            {
                Assert.That(ShootAt(history, 0f, 1.15f, out var hit), Is.True);
                Assert.That(hit.Region, Is.EqualTo(HitboxRegion.Head));
                Assert.That(ShootAt(history, 0f, 1.45f, out _), Is.False, "over the crouched head");
            }
        }

        [Test]
        public void Layout_RayStraightDown_HitsTheHeadCap()
        {
            Assert.That(HitboxLayout.Raycast(At(Vector3.zero), new Vector3(0f, 5f, 0f), Vector3.down, 10f,
                out var region, out var distance), Is.True);
            Assert.That(region, Is.EqualTo(HitboxRegion.Head));
            Assert.That(distance, Is.EqualTo(5f - 1.8f).Within(1e-3f));
        }

        [Test]
        public void Layout_ShortRange_Misses()
        {
            Assert.That(HitboxLayout.Raycast(At(Vector3.zero), new Vector3(0f, 1.2f, -10f), Vector3.forward, 5f,
                out _, out _), Is.False);
        }

        [Test]
        public void Record_KeepsOnlyTheLastCapacityTicks()
        {
            var history = WalkingTarget(1, 40, capacity: 16); // a small ring: the oldest ticks drop out
            Assert.That(history.FrameCount, Is.EqualTo(16));
            Assert.That(history.NewestTick.Value, Is.EqualTo(40u));
            Assert.That(history.OldestTick.Value, Is.EqualTo(25u));
            Assert.That(history.TryGetPose(new NetTick(24), Target, out _), Is.False);
            Assert.That(history.TryGetPose(new NetTick(30), Target, out var pose), Is.True);
            Assert.That(pose.Feet.x, Is.EqualTo(30f));
        }

        [Test]
        public void Record_AfterTheTickGoesBackwards_StartsOver_WithoutThrowing()
        {
            // A server restarted in the same process (editor: Host, Disconnect, Host) counts ticks from 0 again.
            var history = WalkingTarget(500, 540);
            Assert.DoesNotThrow(() => history.Record(new NetTick(3), Target, new Vector3(-5f, 0f, 10f), 0f));
            Assert.That(history.Restarts, Is.EqualTo(1));
            Assert.That(history.FrameCount, Is.EqualTo(1));
            Assert.That(history.NewestTick.Value, Is.EqualTo(3u));
            Assert.That(history.TryGetPose(new NetTick(540), Target, out _), Is.False, "old poses dropped");

            history.Record(new NetTick(3), Shooter, Vector3.zero, 0f); // same tick: same frame
            history.Record(new NetTick(4), Target, new Vector3(-4f, 0f, 10f), 0f);
            Assert.That(history.FrameCount, Is.EqualTo(2));
            Assert.That(history.Restarts, Is.EqualTo(1));
            Assert.That(ShootAt(history, -4f, 1.2f, out var hit), Is.True);
            Assert.That(hit.EntityId, Is.EqualTo(Target));
        }

        [Test]
        public void Service_Reset_ForgetsPosesAndTotals()
        {
            var service = NewService();
            for (var tick = 100u; tick < 110u; tick++)
            {
                service.RecordPose(new NetTick(tick), Shooter, Vector3.zero, 0f);
            }

            var eye = new Vector3(0f, HitboxLayout.EyeHeight, 0f);
            var shot = new FireRequest { Origin = eye, Direction = Vector3.forward, Tick = 109 };
            Validate(service, new NetTick(110), SlowRoundTrip, shot, FireClaim.Miss);
            Assert.That(service.Stats.Shots, Is.EqualTo(1));

            service.Reset();
            Assert.That(service.History.FrameCount, Is.EqualTo(0));
            Assert.That(service.Stats.Shots, Is.EqualTo(0));
            // The next server's clock starts at 0 again: recording must work without a warning or exception.
            service.RecordPose(new NetTick(1), Shooter, Vector3.zero, 0f);
            Assert.That(service.History.Restarts, Is.EqualTo(0));
            Assert.That(service.History.NewestTick.Value, Is.EqualTo(1u));
        }

        [Test]
        public void Rewind_UsesThePastPose_AndDisposeRestoresTheNewest()
        {
            var history = WalkingTarget(1, 40);

            // Now the target stands at x = 40: a shot at x = 33 misses...
            Assert.That(ShootAt(history, 33f, 1.2f, out _), Is.False);

            // ...but at tick 33 it stood there.
            using (var scope = history.Rewind(new NetTick(33)))
            {
                Assert.That(scope.Exact, Is.True);
                Assert.That(history.ActiveTick.Value, Is.EqualTo(33u));
                Assert.That(ShootAt(history, 33f, 1.2f, out var hit), Is.True);
                Assert.That(hit.EntityId, Is.EqualTo(Target));
                Assert.That(hit.Region, Is.EqualTo(HitboxRegion.Torso));
                Assert.That(ShootAt(history, 40f, 1.2f, out _), Is.False);
            }

            Assert.That(history.IsRewound, Is.False);
            Assert.That(history.ActiveTick.Value, Is.EqualTo(40u));
            Assert.That(ShootAt(history, 40f, 1.2f, out _), Is.True);
        }

        [Test]
        public void Rewind_ClampsToTheRecordedRange()
        {
            var history = WalkingTarget(1, 40, capacity: 16); // a small ring: the oldest ticks drop out
            using (var old = history.Rewind(new NetTick(3)))
            {
                Assert.That(old.Exact, Is.False);
                Assert.That(old.Tick.Value, Is.EqualTo(25u));
            }

            using (var future = history.Rewind(new NetTick(99)))
            {
                Assert.That(future.Exact, Is.False);
                Assert.That(future.Tick.Value, Is.EqualTo(40u));
            }
        }

        [Test]
        public void TryFindClosestTick_FindsWhereTheTargetWas()
        {
            var history = WalkingTarget(1, 40);
            Assert.That(history.TryFindClosestTick(Target, new Vector3(31.2f, 0f, 10f), out var tick, out var distance), Is.True);
            Assert.That(tick.Value, Is.EqualTo(31u));
            Assert.That(distance, Is.EqualTo(0.2f).Within(1e-4f));
            Assert.That(history.TryFindClosestTick(99, Vector3.zero, out _, out _), Is.False);
        }

        [Test]
        public void Raycast_IgnoresTheShooter()
        {
            var history = new HitboxHistory();
            history.Record(new NetTick(1), Shooter, new Vector3(0f, 0f, 0f), 0f);
            // From inside the shooter's own capsule, straight through it.
            Assert.That(history.Raycast(new Vector3(0f, 1.6f, -1f), Vector3.forward, 50f, Shooter, out _), Is.False);
            Assert.That(history.Raycast(new Vector3(0f, 1.2f, -5f), Vector3.forward, 50f, -1, out var hit), Is.True);
            Assert.That(hit.EntityId, Is.EqualTo(Shooter));
        }

        private sealed class OnlyEntity : IHitTargetFilter
        {
            private readonly int _id;
            public OnlyEntity(int id) => _id = id;
            public ViewTime LastView { get; private set; }

            public bool CanHit(int entityId, ViewTime view)
            {
                LastView = view;
                return entityId == _id;
            }
        }

        [Test]
        public void Raycast_PassesTheRewoundViewTimeToTheFilter()
        {
            var history = WalkingTarget(1, 20);
            var filter = new OnlyEntity(Target);
            using (history.Rewind(new ViewTime(14, 0.6f)))
            {
                history.Raycast(new Vector3(14.6f, 1.2f, -5f), Vector3.forward, 50f, Shooter, out _, filter);
                Assert.That(filter.LastView, Is.EqualTo(new ViewTime(14, 0.6f)));
            }

            history.Raycast(new Vector3(20f, 1.2f, -5f), Vector3.forward, 50f, Shooter, out _, filter);
            Assert.That(filter.LastView, Is.EqualTo(new ViewTime(20, 0f)), "not rewound: the newest tick");
        }

        [Test]
        public void Validate_TheWindowFollowsTheShootersRoundTrip()
        {
            var service = NewService();
            for (uint tick = 100; tick <= 120; tick++)
            {
                service.RecordPose(new NetTick(tick), Shooter, Vector3.zero, 0f);
            }

            var eye = new Vector3(0f, HitboxLayout.EyeHeight, 0f);
            FireResult Check(double roundTrip, uint viewTick, float alpha) => Validate(service, new NetTick(121), roundTrip, new FireRequest { Origin = eye, Direction = Vector3.forward, Tick = viewTick, Alpha = alpha },
                FireClaim.Miss);

            // 10 ms (0.3 ticks): 0.3 + 3 interpolation + 3 alignment = 6.3 ticks.
            Assert.That(HitValidationService.MaxAgeTicks(0.3d), Is.EqualTo(6.3d).Within(1e-9));
            Assert.That(Check(0.3d, 115, 0f).Verdict, Is.EqualTo(FireVerdict.Evaluated)); // age 6
            var old = Check(0.3d, 114, 0.5f); // age 6.5
            Assert.That(old.Verdict, Is.EqualTo(FireVerdict.RejectedTooOld));
            Assert.That(old.MaxAgeTicks, Is.EqualTo(6.3d).Within(1e-9));
            // A cheater on that connection asking for 13 ticks back is refused; a 250 ms shooter may.
            Assert.That(Check(0.3d, 108, 0f).Verdict, Is.EqualTo(FireVerdict.RejectedTooOld));
            Assert.That(Check(SlowRoundTrip, 108, 0f).Verdict, Is.EqualTo(FireVerdict.Evaluated));
            // The round trip is capped at 250 ms; negative counts as 0.
            Assert.That(HitValidationService.MaxAgeTicks(100d), Is.EqualTo(HitValidationService.MaxRewindTicks));
            Assert.That(HitValidationService.MaxAgeTicks(-1d), Is.EqualTo(6d));
        }

        [Test]
        public void Validate_BeforeTheFirstPong_TheWindowIsTheCap()
        {
            // A 150 ms client (4.5 ticks) that fires right after it spawned: its view is about 8.5-10 ticks old. With
            // "unknown = 0" (6 ticks) every honest shot was rejected until the first pong.
            Assert.That(HitValidationService.MaxAgeTicks(RoundTripEstimate.NotMeasured),
                Is.EqualTo(HitValidationService.MaxRewindTicks));
            var rtt = new RoundTripEstimate();
            Assert.That(double.IsNaN(rtt.TicksOrNotMeasured), Is.True);

            var service = NewService();
            for (uint tick = 100; tick <= 120; tick++)
            {
                service.RecordPose(new NetTick(tick), Shooter, Vector3.zero, 0f);
            }

            var eye = new Vector3(0f, HitboxLayout.EyeHeight, 0f);
            var shot = new FireRequest { Origin = eye, Direction = Vector3.forward, Tick = 111, Alpha = 0.5f }; // age 9.5
            Assert.That(Validate(service, new NetTick(121), rtt.TicksOrNotMeasured, shot,
                FireClaim.Miss).Verdict, Is.EqualTo(FireVerdict.Evaluated));

            // Once measured, the shooter's own round trip applies.
            rtt.OnPingSent(100);
            rtt.OnPong(100, 101);
            Assert.That(rtt.TicksOrNotMeasured, Is.EqualTo(1d));
            Assert.That(Validate(service, new NetTick(121), rtt.TicksOrNotMeasured, shot,
                FireClaim.Miss).Verdict, Is.EqualTo(FireVerdict.RejectedTooOld));
        }

        [Test]
        public void RoundTripEstimate_TakesTheLargestRecentPong_AndOnlyRealPings()
        {
            var rtt = new RoundTripEstimate();
            Assert.That(rtt.HasSample, Is.False);
            Assert.That(rtt.Ticks, Is.EqualTo(0d));

            rtt.OnPingSent(100);
            Assert.That(rtt.OnPong(100, 105), Is.True);
            Assert.That(rtt.Ticks, Is.EqualTo(5d));
            Assert.That(rtt.OnPong(100, 130), Is.False, "answered already");
            Assert.That(rtt.OnPong(50, 130), Is.False, "never sent: a client cannot invent an old ping");
            Assert.That(rtt.Ticks, Is.EqualTo(5d));

            rtt.OnPingSent(115);
            rtt.OnPingSent(130);
            Assert.That(rtt.OnPong(130, 133), Is.True, "a later pong also settles the earlier, lost one");
            Assert.That(rtt.OnPong(115, 140), Is.False);
            Assert.That(rtt.Ticks, Is.EqualTo(5d), "largest of the recent samples");

            // Older samples drop out after SampleCount newer ones.
            for (uint i = 0; i < RoundTripEstimate.SampleCount; i++)
            {
                var sent = 200u + i * 15u;
                rtt.OnPingSent(sent);
                rtt.OnPong(sent, sent + 2u);
            }

            Assert.That(rtt.Ticks, Is.EqualTo(2d));
            rtt.Reset();
            Assert.That(rtt.HasSample, Is.False);
        }

        [Test]
        public void SentStateLog_CoversOnlyTicksSentInOneRun()
        {
            const int client = 4;
            var log = new SentStateLog();
            Assert.That(log.WasSent(client, new ViewTime(10, 0f)), Is.False);

            for (uint tick = 10; tick <= 20; tick++)
            {
                log.OnSent(client, tick);
            }

            Assert.That(log.WasSent(client, new ViewTime(15, 0f)), Is.False, "the client has not acknowledged any state");
            log.OnAcknowledged(client, 10);
            Assert.That(log.WasSent(client, new ViewTime(10, 0f)), Is.True);
            Assert.That(log.WasSent(client, new ViewTime(19, 0.5f)), Is.True);
            Assert.That(log.WasSent(client, new ViewTime(20, 0f)), Is.True);
            Assert.That(log.WasSent(client, new ViewTime(20, 0.5f)), Is.False, "21 was not sent (yet)");
            Assert.That(log.WasSent(client, new ViewTime(9, 0.5f)), Is.False, "before it came into view");
            Assert.That(log.WasSent(5, new ViewTime(15, 0f)), Is.False, "another client");

            // Out of interest for 21-29, back from 30: both runs count, the gap does not.
            for (uint tick = 30; tick <= 35; tick++)
            {
                log.OnSent(client, tick);
            }

            Assert.That(log.WasSent(client, new ViewTime(30, 0.5f)), Is.False, "re-spawned, not acknowledged yet");
            log.OnAcknowledged(client, 30);
            Assert.That(log.WasSent(client, new ViewTime(15, 0f)), Is.True, "left interest after the view time");
            Assert.That(log.WasSent(client, new ViewTime(25, 0f)), Is.False);
            Assert.That(log.WasSent(client, new ViewTime(29, 0.5f)), Is.False);
            Assert.That(log.WasSent(client, new ViewTime(30, 0.5f)), Is.True);

            log.Prune(35);
            Assert.That(log.ConnectionCount, Is.EqualTo(1), "still sent at 35");
            log.Prune(40);
            Assert.That(log.ConnectionCount, Is.EqualTo(0));
        }

        [Test]
        public void SentStateLog_CountsARunOnlyFromTheAcknowledgedTick()
        {
            // Sent from 10, but the client spawned the player late (UDP: the reliable spawn was resent) and kept
            // states only from 14 on: it hid the player before 14, so no shot may hit it there.
            const int client = 4;
            var log = new SentStateLog();
            for (uint tick = 10; tick <= 20; tick++)
            {
                log.OnSent(client, tick);
            }

            log.OnAcknowledged(client, 14);
            Assert.That(log.WasSent(client, new ViewTime(12, 0f)), Is.False);
            Assert.That(log.WasSent(client, new ViewTime(13, 0.5f)), Is.False, "needs 13, which it never drew");
            Assert.That(log.WasSent(client, new ViewTime(14, 0f)), Is.True);
            Assert.That(log.WasSent(client, new ViewTime(16, 0.25f)), Is.True);

            // A reordered, older state that arrived later lowers it; a later acknowledgement does not raise it.
            log.OnAcknowledged(client, 13);
            log.OnAcknowledged(client, 18);
            Assert.That(log.WasSent(client, new ViewTime(13, 0.5f)), Is.True);
            Assert.That(log.WasSent(client, new ViewTime(12, 0f)), Is.False);

            // Ticks that were never sent, or another client's, change nothing.
            log.OnAcknowledged(client, 5);
            log.OnAcknowledged(client, 40);
            log.OnAcknowledged(7, 10);
            Assert.That(log.WasSent(client, new ViewTime(12, 0f)), Is.False);
            Assert.That(log.WasSent(7, new ViewTime(12, 0f)), Is.False);

            // Out of interest, back again: the new run waits for its own acknowledgement, the old one keeps its own.
            for (uint tick = 30; tick <= 35; tick++)
            {
                log.OnSent(client, tick);
            }

            Assert.That(log.WasSent(client, new ViewTime(32, 0f)), Is.False);
            Assert.That(log.WasSent(client, new ViewTime(15, 0f)), Is.True);
            log.OnAcknowledged(client, 31);
            Assert.That(log.WasSent(client, new ViewTime(30, 0f)), Is.False);
            Assert.That(log.WasSent(client, new ViewTime(31, 0f)), Is.True);

            // A late acknowledgement for the previous run still applies to it.
            log.OnAcknowledged(client, 12);
            Assert.That(log.WasSent(client, new ViewTime(12, 0f)), Is.True);
        }

        [Test]
        public void SentStateLog_ForgetsAcknowledgementsWhenTheClientStopsDrawing()
        {
            // Sent and acknowledged 50-100; the client draws 3 ticks behind, so it despawned the player (left its
            // interest) while its view was about 97: 98-100 were received but never drawn, and from then on nothing is.
            const int client = 4;
            var log = new SentStateLog();
            for (uint tick = 50; tick <= 100; tick++)
            {
                log.OnSent(client, tick);
            }

            log.OnAcknowledged(client, 50);
            Assert.That(log.WasSent(client, new ViewTime(97, 0.5f)), Is.True, "drawn, before the despawn report");
            Assert.That(log.WasSent(client, new ViewTime(99, 0f)), Is.True);

            log.OnStoppedDrawing(client);
            Assert.That(log.WasSent(client, new ViewTime(98, 0f)), Is.False, "sent, never drawn");
            Assert.That(log.WasSent(client, new ViewTime(100, 0f)), Is.False, "sent, never drawn");
            Assert.That(log.WasSent(client, new ViewTime(97, 0f)), Is.False, "no longer drawn at all");
            log.OnStoppedDrawing(7); // another client, nothing recorded: ignored

            // Back in interest at once: the old run is the previous one and stays forgotten; the new one counts from
            // its own acknowledgement.
            for (uint tick = 102; tick <= 110; tick++)
            {
                log.OnSent(client, tick);
            }

            Assert.That(log.WasSent(client, new ViewTime(99, 0f)), Is.False);
            Assert.That(log.WasSent(client, new ViewTime(105, 0f)), Is.False, "re-spawned, not acknowledged yet");
            log.OnAcknowledged(client, 104);
            Assert.That(log.WasSent(client, new ViewTime(99, 0f)), Is.False);
            Assert.That(log.WasSent(client, new ViewTime(103, 0.5f)), Is.False);
            Assert.That(log.WasSent(client, new ViewTime(104, 0f)), Is.True);

            // Despawned again: both runs forgotten. A run that is acknowledged again (same run, re-spawned) counts only
            // from the new acknowledgement, not from the forgotten one.
            log.OnStoppedDrawing(client);
            Assert.That(log.WasSent(client, new ViewTime(106, 0f)), Is.False);
            log.OnAcknowledged(client, 108);
            Assert.That(log.WasSent(client, new ViewTime(106, 0f)), Is.False);
            Assert.That(log.WasSent(client, new ViewTime(108, 0.5f)), Is.True);
        }

        [Test]
        public void Rewind_QuantizedStates_MatchTheClientPoseBufferExactly()
        {
            // The server records the quantized states it sends; the client rebuilds them from the grid values it
            // receives. Both interpolate the same floats: bit-identical poses.
            var history = new HitboxHistory();
            var buffer = new PoseBuffer();
            var random = new System.Random(11);
            for (uint tick = 200; tick < 216; tick++)
            {
                var raw = new Vector3((float)random.NextDouble() * 900f - 450f, (float)random.NextDouble() * 30f,
                    (float)random.NextDouble() * 900f - 450f);
                var yaw = PoseQuantization.PackYaw((float)random.NextDouble() * 720f - 360f);
                var grid = PoseQuantization.ToGrid(raw);
                history.Record(new NetTick(tick), Target, PoseQuantization.Quantize(raw), PoseQuantization.UnpackYaw(yaw));
                buffer.Add(tick, PoseQuantization.FromGrid(grid), PoseQuantization.UnpackYaw(yaw)); // as received
            }

            foreach (var view in new[] { new ViewTime(203, 0f), new ViewTime(205, 0.37f), new ViewTime(213, 0.999f) })
            {
                Assert.That(buffer.TrySample(view, out var drawn, out _, out var exact), Is.True);
                Assert.That(exact, Is.True);
                using (history.Rewind(view))
                {
                    Assert.That(history.TryGetActivePose(Target, out var rewound), Is.True);
                    Assert.That(rewound.Feet.x, Is.EqualTo(drawn.x), view.ToString());
                    Assert.That(rewound.Feet.y, Is.EqualTo(drawn.y), view.ToString());
                    Assert.That(rewound.Feet.z, Is.EqualTo(drawn.z), view.ToString());
                }
            }
        }

        [Test]
        public void Rewind_PitchAndPosture_MatchTheClientPoseBufferExactly_AcrossAPostureChange()
        {
            // The broadcast's pitch and posture: the server records the dequantized entry it sends, the client the one it
            // receives; at alpha 0.49 and 0.51 across a posture change both pick the same posture (the shared discrete
            // rule) and lerp the same pitch, bit for bit.
            var history = new HitboxHistory();
            var buffer = new PoseBuffer();
            var random = new System.Random(17);
            for (uint tick = 300; tick < 316; tick++)
            {
                var posture = (tick / 2) % 2 == 0 ? Posture.Stand : Posture.Crouch; // changes every second tick
                var wire = new QuantizedPose
                {
                    ObjectId = Target,
                    Feet = PoseQuantization.ToGrid(new Vector3((float)random.NextDouble() * 80f, 0f, 10f)),
                    Yaw = PoseQuantization.PackYaw((float)random.NextDouble() * 360f),
                    Pitch = PoseQuantization.PackPitch((float)random.NextDouble() * 130f - 60f),
                    Flags = PoseFlagBits.Pack(posture, aiming: tick % 3 == 0, airborne: false, vaulting: false, sprinting: false),
                };
                history.Record(new NetTick(tick), HitboxPose.FromSample(Target, PoseQuantization.Dequantize(tick, wire)));
                buffer.Add(PoseQuantization.Dequantize(tick, wire)); // as the client stores it
            }

            var checkedChanges = 0;
            for (uint tick = 300; tick < 315; tick++)
            {
                foreach (var alpha in new[] { 0f, 0.49f, 0.5f, 0.51f, 0.999f })
                {
                    var view = new ViewTime(tick, alpha);
                    Assert.That(buffer.TrySample(view, out PoseSample drawn, out var exact), Is.True);
                    Assert.That(exact, Is.True);
                    using (history.Rewind(view))
                    {
                        Assert.That(history.TryGetActivePose(Target, out var rewound), Is.True);
                        Assert.That(rewound.Feet.x, Is.EqualTo(drawn.Feet.x), view.ToString());
                        Assert.That(rewound.Yaw, Is.EqualTo(drawn.Yaw), view.ToString());
                        Assert.That(rewound.Pitch, Is.EqualTo(drawn.Pitch), view.ToString());
                        Assert.That(rewound.Posture, Is.EqualTo(drawn.Posture), view.ToString());
                    }

                    buffer.TrySample(new ViewTime(tick + 1u, 0f), out PoseSample next, out _);
                    buffer.TrySample(new ViewTime(tick, 0f), out PoseSample current, out _);
                    if (current.Posture != next.Posture)
                    {
                        Assert.That(drawn.Posture, Is.EqualTo(alpha < 0.5f ? current.Posture : next.Posture), view.ToString());
                        checkedChanges++;
                    }
                }
            }

            Assert.That(checkedChanges, Is.GreaterThan(10), "posture changes were crossed");
        }

        [Test]
        public void Rewind_PostureHitboxes_MatchTheClientClaimExactly_AcrossAPostureChange()
        {
            // Step S9: the client claims against the posture it drew (PoseBuffer, shared discrete rule), the server
            // raycasts the rewound pose with the same posture's capsules. Across a crouch and a stand-up, at alpha 0.49
            // and 0.51, a shot at 1.15 m (crouched head, standing torso) and one at 1.45 m (standing torso, over a
            // crouched head) give the same region and the same distance, bit for bit, on both sides.
            var history = new HitboxHistory();
            var buffer = new PoseBuffer();
            for (uint tick = 400; tick < 410; tick++)
            {
                var posture = tick >= 403 && tick < 406 ? Posture.Crouch : Posture.Stand; // crouch at 403, stand at 406
                var wire = new QuantizedPose
                {
                    ObjectId = Target,
                    Feet = PoseQuantization.ToGrid(new Vector3(0.3f * (tick - 400), 0f, 10f)),
                    Yaw = PoseQuantization.PackYaw(90f),
                    Pitch = PoseQuantization.PackPitch(10f),
                    Flags = PoseFlagBits.Pack(posture, aiming: false, airborne: false, vaulting: false, sprinting: false),
                };
                history.Record(new NetTick(tick), HitboxPose.FromSample(Target, PoseQuantization.Dequantize(tick, wire)));
                buffer.Add(PoseQuantization.Dequantize(tick, wire));
            }

            var regions = new System.Collections.Generic.HashSet<HitboxRegion>();
            foreach (var tick in new uint[] { 402, 405 })
            {
                foreach (var alpha in new[] { 0.49f, 0.51f })
                {
                    var view = new ViewTime(tick, alpha);
                    Assert.That(buffer.TrySample(view, out PoseSample drawn, out _), Is.True);
                    var drawnPose = HitboxPose.FromSample(Target, drawn);
                    var expected = tick == 402 ? (alpha < 0.5f ? Posture.Stand : Posture.Crouch)
                        : (alpha < 0.5f ? Posture.Crouch : Posture.Stand);
                    Assert.That(drawnPose.Posture, Is.EqualTo(expected), view.ToString());
                    foreach (var height in new[] { 1.15f, 1.45f })
                    {
                        var origin = new Vector3(drawnPose.Feet.x, height, 0f);
                        var client = HitboxLayout.Raycast(drawnPose, origin, Vector3.forward, 100f, out var clientRegion,
                            out var clientDistance);
                        using (history.Rewind(view))
                        {
                            history.Raycast(origin, Vector3.forward, 100f, Shooter, out var server);
                            Assert.That(server.IsHit, Is.EqualTo(client), $"{view} at {height} m");
                            Assert.That(server.Region, Is.EqualTo(clientRegion), $"{view} at {height} m");
                            if (client)
                            {
                                Assert.That(server.Distance, Is.EqualTo(clientDistance), $"{view} at {height} m");
                            }
                        }

                        regions.Add(clientRegion);
                    }
                }
            }

            Assert.That(regions, Is.EquivalentTo(new[] { HitboxRegion.Head, HitboxRegion.Torso, HitboxRegion.None }),
                "both postures' capsules were hit and missed");
        }

        [Test]
        public void Raycast_OnlyHitsPlayersTheShooterCanSee()
        {
            var history = new HitboxHistory();
            history.Record(new NetTick(1), Target, new Vector3(0f, 0f, 10f), 0f);
            history.Record(new NetTick(1), 9, new Vector3(0f, 0f, 20f), 0f); // behind the target, same line
            var origin = new Vector3(0f, 1.2f, 0f);
            Assert.That(history.Raycast(origin, Vector3.forward, 50f, Shooter, out var hit, new OnlyEntity(9)), Is.True);
            Assert.That(hit.EntityId, Is.EqualTo(9), "the unseen target in front does not block or take the shot");
            Assert.That(history.Raycast(origin, Vector3.forward, 50f, Shooter, out _, new OnlyEntity(42)), Is.False);
        }

        [Test]
        public void Validate_ConfirmsAClientHitOnTheRewoundPose()
        {
            var service = NewService();
            for (uint tick = 1; tick <= 20; tick++)
            {
                service.RecordPose(new NetTick(tick), Target, new Vector3(tick, 0f, 10f), 0f);
                service.RecordPose(new NetTick(tick), Shooter, new Vector3(15f, 0f, -20f), 0f);
            }

            // The client saw the target at x = 15 (tick 15) and shot from the eye of a shooter at x = 15.
            var request = new FireRequest
            {
                Origin = new Vector3(15f, HitboxLayout.EyeHeight, -20f),
                Direction = (new Vector3(15f, 1.2f, 10f) - new Vector3(15f, HitboxLayout.EyeHeight, -20f)).normalized,
                Tick = 15,
            };
            var claim = new FireClaim { TargetId = Target, Region = HitboxRegion.Torso, TargetPose = new HitboxPose { EntityId = Target, Feet = new Vector3(15f, 0f, 10f) } };
            var result = Validate(service, new NetTick(20), SlowRoundTrip, request, claim);

            Assert.That(result.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(result.Rewound, Is.EqualTo(new ViewTime(15, 0f)));
            Assert.That(result.Hit.EntityId, Is.EqualTo(Target));
            Assert.That(result.Hit.Region, Is.EqualTo(HitboxRegion.Torso));
            Assert.That(result.RewindMicroseconds, Is.GreaterThanOrEqualTo(0d));
            Assert.That(service.Stats.Confirmed, Is.EqualTo(1));
            Assert.That(service.History.IsRewound, Is.False, "restored after the shot");
        }

        [Test]
        public void Validate_RejectsOldViewTicks_AndIgnoresTheClientOrigin()
        {
            var service = NewService();
            service.RecordPose(new NetTick(100), Shooter, Vector3.zero, 0f);
            var eye = new Vector3(0f, HitboxLayout.EyeHeight, 0f);
            // The shot arrives in server tick 101 and its input ran then: tick 100 (recorded) is the newest view it can have drawn.
            var shooter = ShotValidationTests.Aimed(eye, Vector3.forward, serverTick: 101);

            var old = new FireRequest { Origin = eye, Direction = Vector3.forward, Tick = (uint)(101 - HitValidationService.MaxRewindTicks - 1) };
            Assert.That(service.ValidateFire(Shooter, 1, shooter, new NetTick(101), SlowRoundTrip, old, FireClaim.Miss).Verdict,
                Is.EqualTo(FireVerdict.RejectedTooOld));

            // Step S10: the origin is the shooter's recorded eye; the client's is only logged (no 3 m check any more).
            var far = new FireRequest { Origin = eye + Vector3.right * 10f, Direction = Vector3.forward, Tick = 100 };
            var farResult = service.ValidateFire(Shooter, 1, shooter, new NetTick(101), SlowRoundTrip, far, FireClaim.Miss);
            Assert.That(farResult.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(farResult.Origin, Is.EqualTo(eye));

            var zero = new FireRequest { Origin = eye, Direction = Vector3.zero, Tick = 100 };
            Assert.That(service.ValidateFire(Shooter, 1, shooter, new NetTick(101), SlowRoundTrip, zero, FireClaim.Miss).Verdict,
                Is.EqualTo(FireVerdict.RejectedInvalid));

            Assert.That(service.Stats.Shots, Is.EqualTo(3));
            Assert.That(service.Stats.Rejected, Is.EqualTo(2));
        }

        [Test]
        public void Rewind_Fractional_BlendsTheTwoTicks()
        {
            var history = WalkingTarget(1, 40);

            // View 33 + 0.25: the target stood at x = 33.25.
            using (var scope = history.Rewind(new ViewTime(33, 0.25f)))
            {
                Assert.That(scope.Exact, Is.True);
                Assert.That(scope.View, Is.EqualTo(new ViewTime(33, 0.25f)));
                Assert.That(history.TryGetActivePose(Target, out var pose), Is.True);
                Assert.That(pose.Feet, Is.EqualTo(new Vector3(33.25f, 0f, 10f)));
                Assert.That(ShootAt(history, 33.25f, 1.2f, out var hit), Is.True);
                Assert.That(hit.EntityId, Is.EqualTo(Target));
                // Half a metre beside the blended pose is outside every capsule (torso radius 0.25 m).
                Assert.That(ShootAt(history, 33.75f, 1.2f, out _), Is.False);
            }

            Assert.That(history.IsRewound, Is.False);
            Assert.That(history.TryGetActivePose(Target, out var newest), Is.True);
            Assert.That(newest.Feet.x, Is.EqualTo(40f));
        }

        [Test]
        public void Rewind_Fractional_MatchesTheClientPoseBufferExactly()
        {
            // The client draws from the same states with the same interpolation: bit-identical poses.
            var history = new HitboxHistory();
            var buffer = new PoseBuffer();
            var random = new System.Random(5);
            for (uint tick = 100; tick < 116; tick++)
            {
                var feet = new Vector3((float)random.NextDouble() * 50f, (float)random.NextDouble(), (float)random.NextDouble() * 50f);
                var yaw = (float)random.NextDouble() * 360f;
                history.Record(new NetTick(tick), Target, feet, yaw);
                buffer.Add(tick, feet, yaw);
            }

            foreach (var view in new[] { new ViewTime(104, 0f), new ViewTime(104, 0.37f), new ViewTime(110, 0.999f), new ViewTime(114, 0.5f) })
            {
                Assert.That(buffer.TrySample(view, out var drawn, out _, out var exact), Is.True);
                Assert.That(exact, Is.True);
                using (history.Rewind(view))
                {
                    Assert.That(history.TryGetActivePose(Target, out var rewound), Is.True);
                    Assert.That(rewound.Feet.x, Is.EqualTo(drawn.x), view.ToString());
                    Assert.That(rewound.Feet.y, Is.EqualTo(drawn.y), view.ToString());
                    Assert.That(rewound.Feet.z, Is.EqualTo(drawn.z), view.ToString());
                }
            }
        }

        [Test]
        public void Rewind_Fractional_PlayerMissingFromTheNextTick_KeepsItsPose()
        {
            var history = new HitboxHistory();
            history.Record(new NetTick(10), Target, new Vector3(1f, 0f, 0f), 0f);
            history.Record(new NetTick(10), Shooter, new Vector3(5f, 0f, 0f), 0f);
            history.Record(new NetTick(11), Shooter, new Vector3(6f, 0f, 0f), 0f); // the target despawned
            using (history.Rewind(new ViewTime(10, 0.5f)))
            {
                Assert.That(history.TryGetActivePose(Target, out var target), Is.True);
                Assert.That(target.Feet.x, Is.EqualTo(1f));
                Assert.That(history.TryGetActivePose(Shooter, out var shooter), Is.True);
                Assert.That(shooter.Feet.x, Is.EqualTo(5.5f));
            }
        }

        [Test]
        public void Rewind_Fractional_ClampsOutsideTheRecordedRange()
        {
            var history = WalkingTarget(1, 40, capacity: 16); // a small ring: the oldest ticks drop out
            using (var future = history.Rewind(new ViewTime(40, 0.5f)))
            {
                Assert.That(future.Exact, Is.False);
                Assert.That(future.View, Is.EqualTo(new ViewTime(40, 0f)));
            }

            using (var old = history.Rewind(new ViewTime(10, 0.5f)))
            {
                Assert.That(old.Exact, Is.False);
                Assert.That(old.View, Is.EqualTo(new ViewTime(25, 0f)));
            }
        }

        [Test]
        public void Validate_ConfirmsAHitAtAFractionalViewTime()
        {
            var service = NewService();
            for (uint tick = 1; tick <= 20; tick++)
            {
                service.RecordPose(new NetTick(tick), Target, new Vector3(tick, 0f, 10f), 0f);
                service.RecordPose(new NetTick(tick), Shooter, new Vector3(15f, 0f, -20f), 0f);
            }

            // Drawn at 14.6: the target stood at x = 14.6, 0.4 m from tick 15 and 0.6 m from tick 14, so only an exact
            // fractional rewind hits the torso (radius 0.25 m) of a shot aimed at x = 14.6.
            var origin = new Vector3(14.6f, 1.2f, -20f);
            var request = new FireRequest { Origin = origin + Vector3.up * 0.4f, Direction = Vector3.forward, Tick = 14, Alpha = 0.6f };
            var claim = new FireClaim { TargetId = Target, Region = HitboxRegion.Torso, TargetPose = new HitboxPose { EntityId = Target, Feet = new Vector3(14.6f, 0f, 10f) } };
            var result = Validate(service, new NetTick(21), SlowRoundTrip, request, claim);
            Assert.That(result.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(result.Rewound, Is.EqualTo(new ViewTime(14, 0.6f)));
            Assert.That(result.AgeTicks, Is.EqualTo(21d - 14.6d).Within(1e-5));
            Assert.That(result.Hit.EntityId, Is.EqualTo(Target));
            Assert.That(service.Stats.Confirmed, Is.EqualTo(1));

            var wholeTick = request;
            wholeTick.Alpha = 0f; // tick 14: the target stood 0.6 m to the left
            Assert.That(Validate(service, new NetTick(21), SlowRoundTrip, wholeTick, FireClaim.Miss).Hit.IsHit,
                Is.False);
        }

        [Test]
        public void Validate_ClampsTheViewTime_ToTheRecordedWindow()
        {
            var service = NewService();
            for (uint tick = 100; tick <= 120; tick++)
            {
                service.RecordPose(new NetTick(tick), Shooter, Vector3.zero, 0f);
            }

            var eye = new Vector3(0f, HitboxLayout.EyeHeight, 0f);
            FireVerdict Check(uint viewTick, float alpha) => Validate(service, new NetTick(121),
                SlowRoundTrip, new FireRequest { Origin = eye, Direction = Vector3.forward, Tick = viewTick, Alpha = alpha },
                FireClaim.Miss).Verdict;

            // Newest recorded tick is 120 (121 is being simulated): 120 + 0 is the newest possible view.
            Assert.That(Check(120, 0f), Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(Check(120, 0.1f), Is.EqualTo(FireVerdict.RejectedFuture));
            Assert.That(Check(121, 0f), Is.EqualTo(FireVerdict.RejectedFuture));

            // Oldest accepted view for a 250 ms shooter: MaxRewindTicks before the server tick.
            var oldest = (uint)(121 - HitValidationService.MaxRewindTicks);
            Assert.That(Check(oldest, 0f), Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(Check(oldest - 1, 0.5f), Is.EqualTo(FireVerdict.RejectedTooOld));

            Assert.That(Check(110, 1f), Is.EqualTo(FireVerdict.RejectedInvalid));
            Assert.That(Check(110, -0.1f), Is.EqualTo(FireVerdict.RejectedInvalid));
            Assert.That(Check(110, float.NaN), Is.EqualTo(FireVerdict.RejectedInvalid));

            Assert.That(service.Stats.Shots, Is.EqualTo(8));
            Assert.That(service.Stats.Rejected, Is.EqualTo(6));
        }

        [Test]
        public void Window_FitsTheHistory()
        {
            // A view MaxRewindTicks old (counted from the tick the shot arrived in) needs its tick and the next one, and
            // the shot may wait up to the largest buffer timeout for its input before it is rewound.
            Assert.That(HitboxHistory.DefaultCapacity,
                Is.GreaterThanOrEqualTo(HitValidationService.MaxRewindTicks + 2 + ShotRules.MaxBufferTimeoutTicks));
            // 250 ms round trip + interpolation delay + alignment at 30 Hz.
            Assert.That(HitValidationService.MaxRewindTicks, Is.EqualTo(14));
        }

        [Test]
        public void NetServices_FindsTheServerImplementationByName()
        {
            // NetServices creates the service by type name (nothing may reference Game.Net.Server): guard renames.
            Assert.That(System.Type.GetType(NetServices.HitValidationTypeName), Is.EqualTo(typeof(HitValidationService)));
        }

        [Test]
        public void DurationSamples_NearestRankPercentiles()
        {
            var samples = new DurationSamples();
            for (var i = 1; i <= 100; i++)
            {
                samples.Add(i);
            }

            var summary = samples.Summarize();
            Assert.That(summary.Count, Is.EqualTo(100));
            Assert.That(summary.P50, Is.EqualTo(50f));
            Assert.That(summary.P99, Is.EqualTo(99f));
            Assert.That(summary.Max, Is.EqualTo(100f));
            Assert.That(summary.Mean, Is.EqualTo(50.5f).Within(1e-4f));
        }

        [Test]
        public void TrafficRateMeter_ReportsPerSecondRates()
        {
            var meter = new TrafficRateMeter();
            var totals = new TrafficTotals();
            meter.Update(totals, 10f);
            for (var i = 0; i < 30; i++)
            {
                totals.AddIn(100);
            }

            totals.AddOut(500);
            meter.Update(totals, 10.5f); // window not complete yet
            Assert.That(meter.Rates.BytesInPerSecond, Is.EqualTo(0f));
            meter.Update(totals, 12f);
            Assert.That(meter.Rates.BytesInPerSecond, Is.EqualTo(1500f).Within(1e-3f));
            Assert.That(meter.Rates.PacketsInPerSecond, Is.EqualTo(15f).Within(1e-3f));
            Assert.That(meter.Rates.BytesOutPerSecond, Is.EqualTo(250f).Within(1e-3f));
        }
    }
}
