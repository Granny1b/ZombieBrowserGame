using System.Collections.Generic;
using System.Linq;
using Game.Net;
using Game.Net.Combat;
using Game.Zombies;
using Game.Zombies.Server;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.Zombies
{
    /// <summary>Zombies with nobody around sleep (ADR 025): they cost nothing, and nobody can tell.</summary>
    public sealed class ZombieSleepTests
    {
        private static readonly Vector3 Away = new Vector3(1000f, 0f, 0f);
        private ZombieTestWorld _world;

        [SetUp]
        public void SetUp() => _world = new ZombieTestWorld(256) { ClientAt = Away };

        [TearDown]
        public void TearDown() => _world.Dispose();

        private void Player(Vector3 feet, bool sprinting = false)
        {
            _world.Players.Clear();
            _world.Players.Add(new ZombiePrey { EntityId = ZombieTestWorld.Shooter, Feet = feet, Sprinting = sprinting });
            _world.ClientAt = feet;
        }

        private bool Recorded(int index, uint tick) =>
            _world.Validation.History.TryGetPose(new NetTick(tick), CrowdIds.ToEntity(index), out _);

        [Test]
        public void WithNobodyAround_TheySleep_AndLeaveTheHistory()
        {
            for (var i = 0; i < 40; i++) _world.Spawn(new Vector3(i * 2f, 0f, 0f));
            _world.Step(4);
            Assert.That(_world.Server.Stats.Alive, Is.EqualTo(40));
            _world.Step(30 * 30); // one that had set out first walks to the end of its way
            Assert.That(_world.Server.Stats.Awake, Is.Zero);
            Assert.That(Recorded(3, _world.Tick), Is.False);
            var decisions = _world.Server.Stats.Decisions;
            _world.Step(300);
            Assert.That(_world.Server.Stats.Decisions, Is.EqualTo(decisions));
        }

        [Test]
        public void SomeoneWhoWalksUp_NeverMeetsASleepingOne_AndEveryOneIsHittableFromTheFirstTickItIsShown()
        {
            var random = new System.Random(4);
            for (var i = 0; i < 200; i++) _world.Spawn(new Vector3(random.Next(-250, 250), 0f, random.Next(-60, 60)));
            _world.Step(300);
            Assert.That(_world.Server.Stats.Awake, Is.LessThan(40));
            var most = 0;
            for (var t = 0; t < 1200; t++)
            {
                Player(new Vector3(-420f + t * 0.24f, 0f, 0f)); // a little faster than anyone sprints
                _world.Step();
                most = Mathf.Max(most, _world.Crowd.Ghosts.Count);
                foreach (var enter in _world.In.Enters)
                {
                    Assert.That(Recorded(enter.Index, _world.Tick), Is.True, "in the history from its first tick");
                }

                foreach (var ghost in _world.Crowd.Ghosts) Assert.That(_world.Zombie(ghost.Index).Asleep, Is.False);
                for (var i = 0; i < 200; i++)
                {
                    var way = _world.Zombie(i).To.Position - _world.ClientAt;
                    if (_world.Zombie(i).Asleep) Assert.That(new Vector2(way.x, way.z).magnitude, Is.GreaterThan(119f), "farther than any client is sent");
                }
            }

            Assert.That(most, Is.GreaterThan(20));
        }

        [Test]
        public void ARespawnAmongSleepers_HasThemWithinTwoUpdates()
        {
            for (var i = 0; i < 30; i++) _world.Spawn(new Vector3(i, 0f, 20f), 180f);
            _world.Step(1200);
            Assert.That(_world.Server.Stats.Awake, Is.Zero);
            Player(Vector3.zero);
            _world.Step(9);
            Assert.That(_world.Crowd.Ghosts.Count, Is.GreaterThanOrEqualTo(16));
            foreach (var ghost in _world.Crowd.Ghosts) Assert.That(Recorded(ghost.Index, _world.Tick), Is.True);
        }

        /// <summary>A dead player's client still looks at the place: the zombies there must not freeze before its eyes.</summary>
        [Test]
        public void WhoLooksOn_WithoutAPlayer_KeepsThemAwake()
        {
            for (var i = 0; i < 10; i++) _world.Spawn(new Vector3(i, 0f, 20f));
            _world.ClientAt = Vector3.zero;
            _world.Step(900);
            Assert.That(_world.Server.Stats.Awake, Is.EqualTo(10));
        }

        [Test]
        public void ASleeper_WakesFromAShotItHears_AndFromAHit()
        {
            var hears = _world.Spawn(new Vector3(0f, 0f, 30f));
            var hit = _world.Spawn(new Vector3(300f, 0f, 0f));
            var neither = _world.Spawn(new Vector3(-300f, 0f, 0f));
            _world.Step(1200);
            Assert.That(_world.Server.Stats.Awake, Is.Zero);
            var slept = _world.Zombie(hears).To.Position;
            Assert.That(slept.magnitude, Is.InRange(20f, 40f), "it may have walked a little before it slept");
            // Who made it is far off by now.
            _world.Players.Add(new ZombiePrey { EntityId = ZombieTestWorld.Shooter, Feet = Away });
            _world.Server.MakeNoise(ZombieTestWorld.Shooter, Vector3.zero, 150f);
            _world.Hit(hit, ZombiePart.UpperArmL, 60);
            _world.Step(1);
            Assert.That((_world.Zombie(hears).Asleep, _world.Zombie(hit).Asleep, _world.Zombie(neither).Asleep), Is.EqualTo((false, false, true)));
            Assert.That(_world.Zombie(hit).Loss, Is.Not.EqualTo(LimbLoss.None));
            _world.Step(90);
            Assert.That(_world.Zombie(hears).To.Position.magnitude, Is.LessThan(slept.magnitude - 1f), "it goes to look");
            _world.Hit(neither, ZombiePart.Head, 500, input: 2);
            _world.Step(1);
            Assert.That(_world.Zombie(neither).Alive, Is.False);
            _world.Step(30 * 25);
            Assert.That(_world.Zombie(neither).Active, Is.False, "its corpse goes away though nobody is near");
        }

        [Test]
        public void TwoAtTheSamePlace_StepApart_BeforeTheySleep()
        {
            var a = _world.Spawn(Vector3.zero);
            var b = _world.Spawn(Vector3.zero);
            _world.Step(1200);
            Assert.That(_world.Server.Stats.Awake, Is.Zero);
            Assert.That(Vector3.Distance(_world.Zombie(a).To.Position, _world.Zombie(b).To.Position), Is.GreaterThan(0.5f));
        }

        [Test]
        public void ASlotUsedAgain_StartsAwake()
        {
            _world.Definition.Settings.CorpseMs = 100;
            var index = _world.Spawn(Vector3.zero);
            _world.Step(900);
            Assert.That(_world.Zombie(index).Asleep, Is.True);
            _world.Hit(index, ZombiePart.Head, 500);
            _world.Step(70);
            Assert.That(_world.Spawn(Vector3.zero), Is.EqualTo(index));
            Assert.That(_world.Zombie(index).Asleep, Is.False);
        }

        [Test]
        public void TheGrid_FindsEverybodyWithinReach()
        {
            var random = new System.Random(8);
            var grid = new ZombieGrid();
            grid.Begin(300);
            var at = new Vector3[300];
            var near = new int[300];
            for (var round = 0; round < 20; round++)
            {
                grid.Clear();
                for (var i = 0; i < at.Length; i++)
                {
                    at[i] = new Vector3((float)random.NextDouble() * 40f - 20f, 0f, (float)random.NextDouble() * 40f - 20f);
                    grid.Add(i, at[i]);
                }

                foreach (var place in at)
                {
                    var count = grid.Near(place, 0.8f, near);
                    var found = near.Take(count).ToList();
                    Assert.That(found.Distinct().Count(), Is.EqualTo(count), "nobody twice");
                    for (var i = 0; i < at.Length; i++)
                    {
                        if (Vector3.Distance(at[i], place) < 1.8f) Assert.That(found, Does.Contain(i));
                    }
                }
            }
        }
    }
}
