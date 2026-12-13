using Game.Net;
using Game.Net.Server;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>Lag compensation: hitbox shapes, the 16-tick history (rewind, raycast, restore) and shot validation.</summary>
    public sealed class HitboxHistoryTests
    {
        private const int Target = 7;
        private const int Shooter = 3;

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

        /// <summary>A shot along +Z at the given x and height.</summary>
        private static bool ShootAt(HitboxHistory history, float x, float height, out HitboxHit hit) =>
            history.Raycast(new Vector3(x, height, 0f), Vector3.forward, 100f, Shooter, out hit);

        [TestCase(1.65f, HitboxRegion.Head)]
        [TestCase(1.20f, HitboxRegion.Torso)]
        [TestCase(0.50f, HitboxRegion.Legs)]
        [TestCase(1.95f, HitboxRegion.None)]
        public void Layout_RegionByHeight(float height, HitboxRegion expected)
        {
            var hit = HitboxLayout.Raycast(Vector3.zero, new Vector3(0f, height, -10f), Vector3.forward, 50f,
                out var region, out var distance);
            Assert.That(region, Is.EqualTo(expected));
            Assert.That(hit, Is.EqualTo(expected != HitboxRegion.None));
            if (expected == HitboxRegion.Torso)
            {
                Assert.That(distance, Is.EqualTo(10f - 0.25f).Within(1e-3f)); // front of the torso capsule
            }
        }

        [Test]
        public void Layout_RayStraightDown_HitsTheHeadCap()
        {
            Assert.That(HitboxLayout.Raycast(Vector3.zero, new Vector3(0f, 5f, 0f), Vector3.down, 10f,
                out var region, out var distance), Is.True);
            Assert.That(region, Is.EqualTo(HitboxRegion.Head));
            Assert.That(distance, Is.EqualTo(5f - 1.8f).Within(1e-3f));
        }

        [Test]
        public void Layout_ShortRange_Misses()
        {
            Assert.That(HitboxLayout.Raycast(Vector3.zero, new Vector3(0f, 1.2f, -10f), Vector3.forward, 5f,
                out _, out _), Is.False);
        }

        [Test]
        public void Record_KeepsOnlyTheLastCapacityTicks()
        {
            var history = WalkingTarget(1, 40);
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
            var service = new HitValidationService { LogShots = false };
            for (var tick = 100u; tick < 110u; tick++)
            {
                service.RecordPose(new NetTick(tick), Shooter, Vector3.zero, 0f);
            }

            var eye = new Vector3(0f, HitboxLayout.EyeHeight, 0f);
            var shot = new FireRequest { Origin = eye, Direction = Vector3.forward, Tick = 109 };
            service.ValidateFire(Shooter, 1, Vector3.zero, new NetTick(109), shot, FireClaim.Miss);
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
            var history = WalkingTarget(1, 40);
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

        [Test]
        public void Validate_ConfirmsAClientHitOnTheRewoundPose()
        {
            var service = new HitValidationService { LogShots = false };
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
            var claim = new FireClaim { TargetId = Target, Region = HitboxRegion.Torso, TargetFeet = new Vector3(15f, 0f, 10f) };
            var result = service.ValidateFire(Shooter, 1, new Vector3(15f, 0f, -20f), new NetTick(20), request, claim);

            Assert.That(result.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(result.RewoundTick.Value, Is.EqualTo(15u));
            Assert.That(result.Hit.EntityId, Is.EqualTo(Target));
            Assert.That(result.Hit.Region, Is.EqualTo(HitboxRegion.Torso));
            Assert.That(result.RewindMicroseconds, Is.GreaterThanOrEqualTo(0d));
            Assert.That(service.Stats.Confirmed, Is.EqualTo(1));
            Assert.That(service.History.IsRewound, Is.False, "restored after the shot");
        }

        [Test]
        public void Validate_RejectsOldViewTicks_AndFarOrigins()
        {
            var service = new HitValidationService { LogShots = false };
            service.RecordPose(new NetTick(100), Shooter, Vector3.zero, 0f);
            var eye = new Vector3(0f, HitboxLayout.EyeHeight, 0f);

            var old = new FireRequest { Origin = eye, Direction = Vector3.forward, Tick = (uint)(100 - HitValidationService.MaxRewindTicks - 1) };
            Assert.That(service.ValidateFire(Shooter, 1, Vector3.zero, new NetTick(100), old, FireClaim.Miss).Verdict,
                Is.EqualTo(FireVerdict.RejectedTooOld));

            var far = new FireRequest { Origin = eye + Vector3.right * 10f, Direction = Vector3.forward, Tick = 100 };
            Assert.That(service.ValidateFire(Shooter, 1, Vector3.zero, new NetTick(100), far, FireClaim.Miss).Verdict,
                Is.EqualTo(FireVerdict.RejectedOrigin));

            var zero = new FireRequest { Origin = eye, Direction = Vector3.zero, Tick = 100 };
            Assert.That(service.ValidateFire(Shooter, 1, Vector3.zero, new NetTick(100), zero, FireClaim.Miss).Verdict,
                Is.EqualTo(FireVerdict.RejectedInvalid));

            Assert.That(service.Stats.Shots, Is.EqualTo(3));
            Assert.That(service.Stats.Rejected, Is.EqualTo(3));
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
