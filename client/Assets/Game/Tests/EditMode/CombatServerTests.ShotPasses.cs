using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// ADR 024 W4: the air a server-confirmed attack crossed. One pass per pellet up to what stopped it, one per projectile
    /// chord, one per melee sweep with its radius; none for a shot outside the direction bound.
    /// </summary>
    public sealed partial class CombatServerTests
    {
        private sealed class PassRecorder : IShotPassSink
        {
            public readonly List<ShotPass> Passes = new List<ShotPass>();

            public void OnPass(in ShotPass pass) => Passes.Add(pass);
        }

        private PassRecorder _passes;

        [SetUp]
        public void ListenForPasses()
        {
            _passes = new PassRecorder();
            ShotPasses.Sink = _passes;
        }

        [TearDown]
        public void StopListeningForPasses() => ShotPasses.Sink = null;

        [Test]
        public void ShotPass_ABullet_CrossesTheAirUpToThePlayerItStopsIn()
        {
            var service = NewService(new Vector3(0f, 0f, 20f), out var sink);
            var result = Validate(service, Armed(Rifle(), Vector3.forward), Request(Vector3.forward));
            Assert.That(result.Verdict, Is.EqualTo(FireVerdict.Evaluated));
            Assert.That(sink.Hits, Has.Count.EqualTo(1));
            Assert.That(_passes.Passes, Has.Count.EqualTo(1));
            var pass = _passes.Passes[0];
            Assert.That(pass.Origin, Is.EqualTo(StandEye));
            Assert.That(Vector3.Angle(pass.Direction, Vector3.forward), Is.LessThan(1e-3f));
            Assert.That(pass.Distance, Is.EqualTo(sink.Hits[0].DistanceCm / 100f).Within(0.01f));
            Assert.That(pass.Distance, Is.LessThan(20f));
            Assert.That(pass.Radius, Is.Zero);
            Assert.That((pass.ShooterId, pass.ShooterClientId, pass.Kind), Is.EqualTo((Shooter, 1, ShotKind.Bullet)));
        }

        [Test]
        public void ShotPass_AMiss_CrossesTheAirUpToTheWeaponsRange_OrTheLevel()
        {
            var open = NewService(new Vector3(5f, 0f, 20f), out _);
            Validate(open, Armed(Rifle(), Vector3.forward), Request(Vector3.forward));
            Assert.That(_passes.Passes, Has.Count.EqualTo(1));
            Assert.That(_passes.Passes[0].Distance, Is.EqualTo(Rifle().MaxRangeCm / 100f).Within(1e-3f));

            _passes.Passes.Clear();
            var wall = FakeLevel.Box(new Vector3(-2f, 0f, 8f), new Vector3(2f, 3f, 8.5f));
            var walled = NewService(new Vector3(0f, 0f, 20f), out var walledSink, new FakeLevel(wall));
            Validate(walled, Armed(Rifle(), Vector3.forward), Request(Vector3.forward));
            Assert.That(walledSink.Hits, Is.Empty);
            Assert.That(_passes.Passes, Has.Count.EqualTo(1));
            Assert.That(_passes.Passes[0].Distance, Is.EqualTo(8f).Within(1e-3f), "it stops at the wall, not at the player behind it");
        }

        [Test]
        public void ShotPass_NoneForAShotOutsideTheDirectionBound_HitOrMiss()
        {
            // The input looked 20 degrees to the side: a modified client cannot sweep glass with shots it did not aim.
            var miss = NewService(new Vector3(5f, 0f, 20f), out _);
            var missed = Validate(miss, Armed(Rifle(), Yawed(-20f)), Request(Vector3.forward));
            Assert.That(missed.OutsideTolerance, Is.True);
            var hit = NewService(new Vector3(0f, 0f, 20f), out _);
            Assert.That(Validate(hit, Armed(Rifle(), Yawed(-20f)), Request(Vector3.forward)).Verdict,
                Is.EqualTo(FireVerdict.RejectedDirection));
            Assert.That(_passes.Passes, Is.Empty);
        }

        [Test]
        public void ShotPass_AShotgun_GivesOnePassPerPellet()
        {
            var service = NewService(new Vector3(20f, 0f, 0f), out _);
            Validate(service, Armed(Shotgun(), Vector3.forward), Request(Vector3.forward));
            Assert.That(_passes.Passes, Has.Count.EqualTo(8));
            Assert.That(_passes.Passes.TrueForAll(p => p.Kind == ShotKind.Pellets), Is.True);
        }

        [Test]
        public void ShotPass_AProjectile_GivesOnePassPerChord_EndingWhereItStops()
        {
            var wall = FakeLevel.Box(new Vector3(-2f, 0f, 30f), new Vector3(2f, 3f, 31f));
            var service = NewService(new Vector3(40f, 0f, 0f), out _, new FakeLevel(wall));
            Validate(service, Armed(Projectile(30000), Vector3.forward), Request(Vector3.forward));
            Assert.That(_passes.Passes, Is.Empty, "nothing has flown yet");
            Fly(service, 21, 40);

            // 300 m/s: 10 m per tick, so chords to 10, 20 and the wall at 30 m.
            Assert.That(_passes.Passes, Has.Count.EqualTo(3));
            var travelled = 0f;
            foreach (var pass in _passes.Passes)
            {
                Assert.That(pass.Kind, Is.EqualTo(ShotKind.Projectile));
                travelled += pass.Distance;
            }

            Assert.That(travelled, Is.EqualTo(30f).Within(0.01f));
        }

        [Test]
        public void ShotPass_AMeleeSweep_CarriesTheSweepRadius_AndItsReach()
        {
            var service = NewService(new Vector3(0f, 0f, 10f), out var sink); // nobody in reach
            service.RecordShooterInput(Shooter, Swing(21, true, false));
            service.SubmitFire(Submit(21, 22, 22, 19), out _);
            Assert.That(_passes.Passes, Is.Empty, "the swing's start crosses nothing yet");
            service.RecordShooterInput(Shooter, Swing(22, false, true));
            service.RecordShooterInput(Shooter, Swing(23, false, true));
            Assert.That(sink.Hits, Is.Empty);
            Assert.That(_passes.Passes, Has.Count.EqualTo(2));
            foreach (var pass in _passes.Passes)
            {
                Assert.That(pass.Kind, Is.EqualTo(ShotKind.Melee));
                Assert.That(pass.Radius, Is.EqualTo(Axe().SweepRadiusCm / 100f).Within(1e-4f));
                Assert.That(pass.Distance, Is.EqualTo(Axe().ReachCm / 100f).Within(1e-4f));
            }
        }
    }
}
