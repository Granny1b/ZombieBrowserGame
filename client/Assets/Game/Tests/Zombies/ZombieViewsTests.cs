using System.Linq;
using Game.Core;
using Game.Net;
using Game.Zombies;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Tests.Zombies
{
    /// <summary>The bodies and blood behind a client's crowd, with whatever look this machine has.</summary>
    public sealed class ZombieViewsTests
    {
        private ZombieTestWorld _world;
        private ZombieViews _views;

        [SetUp]
        public void SetUp()
        {
            _world = new ZombieTestWorld();
            _views = new ZombieViews(ZombieCatalog.Active, forceGreyBox: true);
            _world.Crowd.Listener = _views;
        }

        [TearDown]
        public void TearDown()
        {
            _world.Crowd.Clear();
            _views.Dispose();
            _world.Dispose();
        }

        private void Frame()
        {
            _world.Step();
            _world.Crowd.Advance(new ViewTime(_world.Tick - 1, 0f));
            _views.Update(_world.Crowd);
        }

        [Test]
        public void TheShootersOwnPuff_ReplacesTheServersBurst_ButNotSomebodyElses()
        {
            var index = _world.Spawn(new Vector3(0f, 0f, 5f));
            Frame();
            Frame();
            _world.Crowd.OwnShot(CrowdIds.ToEntity(index), new Vector3(0f, 1f, 4.8f), Vector3.forward);
            Assert.That(_views.Blood.LiveBursts, Is.EqualTo(1), "at once");
            _world.Hit(index, ZombiePart.Torso, 5);
            Frame();
            Frame();
            Assert.That(_views.Blood.LiveBursts, Is.EqualTo(1), "not a second time when the server agrees");
            _world.Hit(index, ZombiePart.Torso, 5, client: 2);
            Frame();
            Frame();
            Assert.That(_views.Blood.LiveBursts, Is.EqualTo(2), "another player's hit");
            _world.Hit(index, ZombiePart.HandL, 15);
            Frame();
            Frame();
            Assert.That(_views.Blood.LiveBursts, Is.GreaterThanOrEqualTo(3), "a cut always shows");
        }

        [Test]
        public void AHitWithoutAPuff_ShowsTheServersBurst()
        {
            var index = _world.Spawn(new Vector3(0f, 0f, 5f));
            Frame();
            Frame();
            _world.Hit(index, ZombiePart.Torso, 5); // an axe or a flying bullet
            Frame();
            Frame();
            Assert.That(_views.Blood.LiveBursts, Is.EqualTo(1));
        }

        private sealed class Probe : IZombieView
        {
            public bool Full;
            public ZombieDraw How;
            public void Show(ZombieGhost ghost) { }
            public void Place(ZombieGhost ghost, in ZombieDraw how) => Full = (How = how).FullMotion;
            public bool InView => true;
            public bool Settled => false;
            public bool Low => false;
            public void Happened(ZombieGhost ghost, in ZombieEvent what) { }
            public void Flinch(Vector3 direction, float strength) { }
            public void Count() { }
            public void Hide() { }
            public void Destroy() { }
        }

        [Test]
        public void OnlyTheNearestLivingMoveAtTheFullFrameRate()
        {
            _world.Definition.Settings.WanderRadiusCm = 0;
            for (var i = 0; i < 30; i++) _world.Spawn(new Vector3(0f, 0f, 3f + i * 0.7f));
            Frame();
            Frame();
            _world.Hit(0, ZombiePart.Head, 500);
            for (var i = 0; i < 20; i++) Frame(); // they enter a few at a time
            foreach (var ghost in _world.Crowd.Ghosts) ghost.View = new Probe();
            _views.Update(_world.Crowd);
            var living = 0;
            foreach (var ghost in _world.Crowd.Ghosts)
            {
                var full = ((Probe)ghost.View).Full;
                if (ghost.Dead) Assert.That(full, Is.True, "a fall is shown in full");
                else if (full) living++;
            }

            Assert.That(_world.Crowd.Ghosts.Count, Is.EqualTo(30));
            Assert.That(living, Is.EqualTo(ZombieLookSettings.Active.FullMotionCount));
        }

        /// <summary>In an 8x scope one at 72 m is as large as one at 9 m, so it gets the same motion and shadow.</summary>
        [Test]
        public void ThroughAScope_AFarOneIsDrawnLikeANearOne([Values(1f, 8f)] float zoom)
        {
            var crowd = new ZombieCrowd { Listener = _views };
            try
            {
                CameraZoom.Set(zoom);
                var key = new ZombieKey { Tick = 10, Feet = PoseQuantization.ToGrid(new Vector3(0f, 0f, 9f * 8f)) };
                var message = new ZombieMessage { Tick = 10 };
                message.Enters.Add(new ZombieEnter { Index = 4, From = key, To = key });
                crowd.Apply(message);
                crowd.Advance(new ViewTime(10, 0f));
                Assert.That(crowd.TryGet(4, out var ghost));
                var probe = new Probe();
                ghost.View = probe;
                _views.Update(crowd);
                Assert.That(probe.How.Distance, Is.EqualTo(72f / zoom).Within(0.1f));
                Assert.That((probe.How.FullMotion, probe.How.Shadow), Is.EqualTo((zoom > 1f, zoom > 1f)));
            }
            finally
            {
                CameraZoom.Set(1f);
                crowd.Clear();
            }
        }

        [Test]
        public void EachFrameIsCounted_ForTheFrameLog()
        {
            _world.Definition.Settings.WanderRadiusCm = 0;
            for (var i = 0; i < 6; i++) _world.Spawn(new Vector3(0f, 0f, 3f + i));
            Frame();
            Frame();
            _world.Hit(2, ZombiePart.HandL, 15);
            Frame();
            Frame();
            Assert.That(CrowdDrawStats.Bodies, Is.EqualTo(6));
            Assert.That(CrowdDrawStats.FullMotion + CrowdDrawStats.Frozen, Is.EqualTo(6));
            Assert.That(CrowdDrawStats.Cut, Is.EqualTo(1));
            Assert.That(CrowdDrawStats.PerDetail.Sum(), Is.EqualTo(6));
            _world.Crowd.Clear();
            _views.Update(_world.Crowd);
            Assert.That(CrowdDrawStats.Bodies + CrowdDrawStats.PerDetail.Sum(), Is.EqualTo(0));
        }

        [Test]
        public void BodiesAreReused_AndANewConnectionStartsClean()
        {
            _world.Definition.Settings.WanderRadiusCm = 0;
            for (var i = 0; i < 5; i++) _world.Spawn(new Vector3(i, 0f, 5f));
            Frame();
            Frame();
            Assert.That(_views.Built, Is.EqualTo(5));
            for (var round = 0; round < 3; round++)
            {
                _world.ClientAt = new Vector3(500f, 0f, 0f);
                for (var i = 0; i < 6; i++) Frame();
                Assert.That(_world.Crowd.Ghosts.Count, Is.EqualTo(0));
                _world.ClientAt = Vector3.zero;
                for (var i = 0; i < 6; i++) Frame();
                Assert.That(_world.Crowd.Ghosts.Count, Is.EqualTo(5));
            }

            Assert.That(_views.Built, Is.EqualTo(5));
            _world.Hit(0, ZombiePart.Torso, 5);
            Frame();
            Frame();
            Assert.That(_views.Blood.LiveBursts, Is.GreaterThan(0));
            _views.Clear();
            Assert.That(_views.Blood.LiveBursts + _views.Blood.LiveStains, Is.EqualTo(0));
        }
    }
}
