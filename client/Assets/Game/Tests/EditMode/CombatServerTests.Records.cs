using System;
using Game.Net;
using Game.Net.Combat;
using Game.Net.Server;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Is = NUnit.Framework.Is;

namespace Game.Tests.EditMode
{
    /// <summary>ADR 042: what the server counts about each account. Each number must land on the right player.</summary>
    public sealed partial class CombatServerTests
    {
        private static readonly Guid Asa = new Guid("aaaaaaaa-0000-4000-8000-000000000001");
        private static readonly Guid Bo = new Guid("bbbbbbbb-0000-4000-8000-000000000002");

        private static PlayerDirectory Players => PlayerServices.Directory;

        [SetUp, TearDown]
        public void NobodyPlays() => Players.Clear();

        private static void ComeIn(Guid account, int client, int body)
        {
            Players.Join(client, new PlayerIdentity(account, Guid.NewGuid(), "x", default));
            Players.SetBody(body, client);
        }

        private static ShooterNumbers NumbersOf(HitValidationService service, Guid account)
        {
            service.TryGetNumbers(account, out var numbers);
            return numbers;
        }

        [Test]
        public void EveryVerdict_IsCountedAsWhatItIs([Values] FireVerdict verdict)
        {
            var record = new ShooterRecord();
            record.Count(new FireResult { Verdict = verdict, AgeTicks = 20d }, RoundTrip);
            var n = record.Numbers;
            Assert.That(n.Shots, Is.EqualTo(1));
            Assert.That(n.Refused, Is.EqualTo(verdict == FireVerdict.Evaluated || verdict == FireVerdict.RejectedDead ? 0 : 1));
            Assert.That(n.WrongDirection, Is.EqualTo(verdict == FireVerdict.RejectedDirection ? 1 : 0));
            Assert.That(n.LateView, Is.EqualTo(verdict == FireVerdict.RejectedTooOld ? 1 : 0));
            Assert.That(n.NotFired, Is.EqualTo(verdict == FireVerdict.RejectedNotFired || verdict == FireVerdict.RejectedDuplicate ? 1 : 0));

        }

        [TestCase(12d, 5u, 0, TestName = "AShotIsLate_OnlyWhenTheConnectionDoesNotExplainIt(steady 400 ms)")]
        [TestCase(double.NaN, 4u, 0, TestName = "AShotIsLate_OnlyWhenTheConnectionDoesNotExplainIt(not measured yet)")]
        [TestCase(3d, 6u, 100, TestName = "AShotIsLate_OnlyWhenTheConnectionDoesNotExplainIt(100 ms, 14 ticks old)")]
        [TestCase(3d, 4u, 100, TestName = "AShotIsLate_OnlyWhenTheConnectionDoesNotExplainIt(100 ms, 16 ticks old)")]
        public void AShotIsLate_OnlyWhenTheConnectionDoesNotExplainIt(double roundTrip, uint view, int late)
        {
            var service = NewService(new Vector3(0f, 0f, 20f), out _);
            ComeIn(Asa, 1, Shooter);
            for (uint i = 0; i < 100; i++)
            {
                var shot = Submit(30 + i, 30 + i, 20, view);
                shot.RoundTripTicks = roundTrip;
                service.SubmitFire(shot, out var result);
                Assert.That(result.Verdict, Is.EqualTo(FireVerdict.RejectedTooOld), "the hit rules stay as they are");
            }

            var n = NumbersOf(service, Asa);
            Assert.That((n.Shots, n.Refused, n.LateView), Is.EqualTo((100, 100, late)));
            Assert.That(ShooterRecord.Signs(n), Is.EqualTo(late > 0 ? OddSigns.LateView : OddSigns.None));
        }

        [Test]
        public void RefusedShots_LandOnTheirShooter_AlsoAfterAReconnect_AndNeverOnWhoGetsItsNumbers()
        {
            var service = NewService(new Vector3(0f, 0f, 20f), out _);
            service.ZeroSpread = true;
            ComeIn(Asa, 1, Shooter);
            ComeIn(Bo, 2, Target);
            Validate(service, Armed(Rifle(), Yawed(-20f)), Request(Vector3.forward)); // would hit, but looks elsewhere
            Validate(service, Armed(Rifle(), Vector3.forward), Request(Vector3.forward, view: 2)); // 18 ticks ago
            Assert.That(service.SubmitFire(Submit(30, 30, 20, 18), out _), Is.EqualTo(FireSubmitStatus.Buffered));
            var n = NumbersOf(service, Asa);
            Assert.That((n.Shots, n.Refused, n.WrongDirection, n.LateView, n.PlayerHits), Is.EqualTo((2, 2, 1, 1, 0)));

            // It leaves, and its body with it, before the third shot is decided.
            Players.ClientLeft(1);
            Players.BodyGone(Shooter);
            service.ForgetShooter(Shooter);
            n = NumbersOf(service, Asa);
            Assert.That((n.Shots, n.Refused), Is.EqualTo((3, 3)), "the waiting one too");

            // Client and body numbers go to Bo; Asa comes back under others.
            Players.ClientLeft(2);
            Players.BodyGone(Target);
            ComeIn(Bo, 1, Shooter);
            Validate(service, Armed(Rifle(), Yawed(-20f)), Request(Vector3.forward));
            Assert.That(NumbersOf(service, Bo).WrongDirection, Is.EqualTo(1));
            Assert.That(NumbersOf(service, Asa).Shots, Is.EqualTo(3));
            ComeIn(Asa, 5, Other);
            var late = Submit(31, 40, 20, 18);
            late.ShooterId = Other;
            service.SubmitFire(late, out _);
            service.ForgetShooter(Other);
            Assert.That(NumbersOf(service, Asa).Shots, Is.EqualTo(4), "goes on where it was");
            Assert.That(NumbersOf(service, Bo).Shots, Is.EqualTo(1));
        }

        [Test]
        public void HitsOnPlayers_CountOnce_WithPelletsBulletsAndSwings_AndZombiesDoNot()
        {
            ComeIn(Asa, 1, Shooter);
            var service = NewService(new Vector3(0f, 0f, 20f), out var sink);
            Validate(service, Armed(Shotgun(), Vector3.forward), Request(Vector3.forward));
            Assert.That(sink.Hits.Count, Is.GreaterThan(1), "several pellets");
            var n = NumbersOf(service, Asa);
            Assert.That((n.PlayerHits, n.HitMetres), Is.EqualTo((1, 19)));

            var flying = NewService(new Vector3(0f, 0f, 10f), out _);
            Validate(flying, Armed(Projectile(5000), Vector3.forward), Request(Vector3.forward));
            Assert.That(NumbersOf(flying, Asa).PlayerHits, Is.Zero, "still in the air");
            Fly(flying, 21, 40);
            n = NumbersOf(flying, Asa);
            Assert.That((n.Shots, n.PlayerHits, n.Headshots), Is.EqualTo((1, 1, 1)));

            var melee = NewService(new Vector3(0f, 0f, 1.5f), out _);
            melee.RecordShooterInput(Shooter, Swing(21, true, false));
            melee.SubmitFire(Submit(21, 22, 22, 19), out _);
            melee.RecordShooterInput(Shooter, Swing(22, false, true));
            Assert.That(NumbersOf(melee, Asa).PlayerHits, Is.EqualTo(1));

            var crowd = new HitValidationService(HitboxHistory.DefaultCapacity, FakeLevel.Empty) { LogShots = false, ZeroSpread = true };
            for (uint tick = 1; tick <= 20; tick++)
            {
                crowd.RecordPose(new NetTick(tick), CrowdIds.ToEntity(1), new Vector3(0f, 0f, 20f), 180f);
                crowd.RecordPose(new NetTick(tick), Shooter, Vector3.zero, 0f);
            }

            var zombie = Validate(crowd, Armed(Rifle(), Vector3.forward), Request(Vector3.forward));
            n = NumbersOf(crowd, Asa);
            Assert.That((zombie.Hit.IsHit, n.Shots, n.PlayerHits), Is.EqualTo((true, 1, 0)));
        }

        [Test]
        public void KillsAndInputs_AreCountedByBody_AndNobodysBodyIsIgnored()
        {
            var service = NewService(Vector3.forward, out _);
            ComeIn(Asa, 1, Shooter);
            service.CountKill(Shooter);
            service.CountThrottled(Shooter, 12);
            service.CountKill(KillFeed.ZombieClientId);
            service.CountKill(CrowdIds.ToEntity(3));
            service.CountThrottled(77, 5);
            var n = NumbersOf(service, Asa);
            Assert.That((n.Kills, n.Throttled, n.Shots), Is.EqualTo((1, 12, 0)));

            Players.ClientLeft(1);
            Players.BodyGone(Shooter);
            ComeIn(Bo, 2, Shooter);
            service.CountKill(Shooter);
            Assert.That((NumbersOf(service, Asa).Kills, NumbersOf(service, Bo).Kills), Is.EqualTo((1, 1)), "the same number, another body");
            service.Reset();
            Assert.That(service.TryGetNumbers(Asa, out _), Is.False, "another run of the server");
        }

        // ------------------------------------------------------------------ who is worth a look

        [Test]
        public void EachSign_NeedsItsLimit()
        {
            void At(ShooterNumbers below, ShooterNumbers at, OddSigns sign)
            {
                Assert.That(ShooterRecord.Signs(below), Is.EqualTo(OddSigns.None), sign + " just below");
                Assert.That(ShooterRecord.Signs(at), Is.EqualTo(sign));
            }

            At(new ShooterNumbers { WrongDirection = ShooterRecord.MaxWrongDirection - 1 }, new ShooterNumbers { WrongDirection = ShooterRecord.MaxWrongDirection }, OddSigns.WrongDirection);
            At(new ShooterNumbers { NotFired = ShooterRecord.MaxNotFired - 1 }, new ShooterNumbers { NotFired = ShooterRecord.MaxNotFired }, OddSigns.NotFired);
            At(new ShooterNumbers { Throttled = ShooterRecord.MaxThrottled - 1 }, new ShooterNumbers { Throttled = ShooterRecord.MaxThrottled }, OddSigns.Throttled);
            At(new ShooterNumbers { Shots = 1000, LateView = 599 }, new ShooterNumbers { Shots = 1000, LateView = 600 }, OddSigns.LateView);
            At(new ShooterNumbers { Shots = 59, LateView = 59 }, new ShooterNumbers { Shots = 60, LateView = 60 }, OddSigns.LateView);
            At(new ShooterNumbers { PlayerHits = 29, Headshots = 29 }, new ShooterNumbers { PlayerHits = 30, Headshots = 21 }, OddSigns.Headshots);
            Assert.That(ShooterRecord.Signs(new ShooterNumbers { PlayerHits = 100, Headshots = 69 }), Is.EqualTo(OddSigns.None));
        }

        [Test]
        public void Judge_SaysItOnceInTenMinutes_AndForgetsWhatIsOlder()
        {
            const uint second = NetworkTimings.ServerTickRate;
            const uint minute = 60 * second;
            var record = new ShooterRecord();
            var tick = uint.MaxValue - 5 * minute; // the ticks start over in the middle
            void Wrong(int shots)
            {
                for (var i = 0; i < shots; i++)
                {
                    record.Count(new FireResult { Verdict = FireVerdict.RejectedDirection }, RoundTrip);
                }
            }

            Assert.That(record.Judge(tick, out _), Is.EqualTo(OddSigns.None));
            Wrong(ShooterRecord.MaxWrongDirection);
            Assert.That(record.Judge(tick += second, out var recent), Is.EqualTo(OddSigns.WrongDirection));
            Assert.That(recent.WrongDirection, Is.EqualTo(ShooterRecord.MaxWrongDirection));

            var said = 0;
            for (var i = 0; i < 30 * 60; i++)
            {
                Wrong(1);
                said += record.Judge(tick += second, out _) != OddSigns.None ? 1 : 0;
            }

            Assert.That(said, Is.EqualTo(3), "half an hour of it");

            // A few now and then, never enough in ten minutes: nobody is asked to look.
            var slow = new ShooterRecord();
            record = slow;
            for (var i = 0; i < 6 * 60; i++)
            {
                Wrong(i % 3 == 0 ? 1 : 0);
                Assert.That(slow.Judge(tick += minute, out _), Is.EqualTo(OddSigns.None), $"minute {i}");
            }

            Assert.That(slow.Numbers.WrongDirection, Is.EqualTo(120), "the sum stays");
        }

        [Test]
        public void Counting_AllocatesNothing()
        {
            ComeIn(Asa, 1, Shooter);
            var service = NewService(new Vector3(0f, 0f, 20f), out _);
            service.ResultSink = null;
            service.ZeroSpread = true;
            var shooter = Armed(Rifle(), Vector3.forward);
            var request = Request(Vector3.forward);
            Validate(service, shooter, request);
            Assert.That(() =>
            {
                Validate(service, shooter, request);
                service.Judge(Asa, 1000, out _);
            }, UnityEngine.TestTools.Constraints.Is.Not.AllocatingGCMemory());
            Assert.That(NumbersOf(service, Asa).PlayerHits, Is.GreaterThanOrEqualTo(2));
        }
    }
}
