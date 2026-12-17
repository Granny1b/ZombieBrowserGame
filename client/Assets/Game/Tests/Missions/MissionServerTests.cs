using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Missions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using static Game.Tests.Missions.MissionWorld;

namespace Game.Tests.Missions
{
    /// <summary>Progress and rewards (ADR 013), and what a cheating client gets: nothing.</summary>
    public sealed class MissionServerTests
    {
        private MissionWorld _world;
        private Walker _a;

        [SetUp]
        public void SetUp()
        {
            _world = new MissionWorld();
            _a = _world.Join();
            _world.Run(0.1f);
        }

        [TearDown]
        public void TearDown() => _world.Dispose();

        private static int StepOf(Walker walker, int mission) => walker.Client.StepOf(mission);

        // ------------------------------------------------------------------ as it should go

        [Test]
        public void AMission_StepByStep_GivesOneCrateWhereThePlayerStands()
        {
            var done = new List<(int, bool)>();
            _a.Client.StepDone += (mission, last) => done.Add((mission, last));
            _world.Do(_a, Bell, 0);
            Assert.That(StepOf(_a, Bell), Is.EqualTo(1));
            _world.Do(_a, Bell, 1);
            Assert.That(StepOf(_a, Bell), Is.EqualTo(2));
            Assert.That(_world.Crates, Is.Empty);
            _world.Do(_a, Bell, 2);
            Assert.That(_world.Crates, Is.EqualTo(new[] { (_a.Who, "mission.bell", _world.Places.Of(Bell, 2)) }));
            Assert.That(done, Is.EqualTo(new[] { (Bell, false), (Bell, false), (Bell, true) }));
            Assert.That(_a.Client.WaitSeconds(Bell, _world.Seconds), Is.InRange(58, 60));
            Assert.That(StepOf(_a, Bell), Is.Zero);
        }

        [Test]
        public void TheFort_HoldsTwice_ThenStaysTwice()
        {
            _world.DoAll(_a, Fort);
            Assert.That(_world.Crates.Select(c => c.Mission), Is.EqualTo(new[] { "mission.fort" }));
        }

        [Test]
        public void TwoPlayers_SideBySide_EachGetTheirOwnCrate()
        {
            var b = _world.Join();
            for (var step = 0; step < 3; step++)
            {
                b.GoTo(Bell, step);
                b.Client.Hold(Bell, _world.Seconds);
                _world.Do(_a, Bell, step);
                b.Client.LetGo();
            }

            Assert.That(_world.Crates.Select(c => c.Who), Is.EquivalentTo(new[] { _a.Who, b.Who }));
        }

        [Test]
        public void OnePlayersProgress_IsNotAnothers()
        {
            var b = _world.Join();
            _world.Do(_a, Bell, 0);
            _world.Do(b, Bell, 1);
            Assert.That(StepOf(_a, Bell), Is.EqualTo(1));
            Assert.That(StepOf(b, Bell), Is.Zero);
        }

        [Test]
        public void TwoMissions_CanBeUnderWayTogether()
        {
            _world.Do(_a, Bell, 0);
            _world.DoAll(_a, Fort);
            Assert.That(StepOf(_a, Bell), Is.EqualTo(1));
            _world.Do(_a, Bell, 1);
            _world.Do(_a, Bell, 2);
            Assert.That(_world.Crates.Count, Is.EqualTo(2));
        }

        [Test]
        public void LettingGo_StartsTheBarAgain()
        {
            _world.Do(_a, Bell, 0);
            _world.Do(_a, Bell, 1);
            _a.GoTo(Bell, 2);
            for (var i = 0; i < 4; i++)
            {
                _a.Client.Hold(Bell, _world.Seconds);
                _world.Run(4.5f); // of 5
                Assert.That(_a.Client.Progress(Bell, _world.Seconds), Is.InRange(0.85f, 0.95f));
                _a.Client.LetGo();
                _world.Run(0.1f);
                Assert.That(_a.Client.Progress(Bell, _world.Seconds), Is.Zero);
            }

            Assert.That(_world.Crates, Is.Empty);
        }

        [Test]
        public void HoldingOn_DoesNotCarryIntoTheNextStep()
        {
            _a.GoTo(Bell, 0);
            _a.Client.Hold(Bell, _world.Seconds);
            _world.Run(3f);
            Assert.That(_a.Client.Holding, Is.EqualTo(-1));
            Assert.That(StepOf(_a, Bell), Is.EqualTo(1));
            _a.GoTo(Bell, 1);
            _world.Run(3f);
            Assert.That(StepOf(_a, Bell), Is.EqualTo(1), "F has to be pressed again");
        }

        [Test]
        public void Staying_PausesOutside_AndGoesOnInside()
        {
            _world.Do(_a, Fort, 0);
            _world.Do(_a, Fort, 1);
            _a.GoTo(Fort, 2);
            _world.Run(8f);
            _a.Feet += Vector3.right * 7f;
            _world.Run(20f);
            Assert.That(StepOf(_a, Fort), Is.EqualTo(2));
            Assert.That(_a.Client.Progress(Fort, _world.Seconds), Is.InRange(0.6f, 0.7f));
            _a.Feet += Vector3.left * 3f;
            _world.Run(3.5f);
            Assert.That(StepOf(_a, Fort), Is.EqualTo(2));
            _world.Run(1f);
            Assert.That(StepOf(_a, Fort), Is.EqualTo(3));
        }

        [Test]
        public void Death_StopsTheBar_AndKeepsTheSteps()
        {
            _world.Do(_a, Bell, 0);
            _a.GoTo(Bell, 1);
            _a.Client.Hold(Bell, _world.Seconds);
            _world.Run(0.5f);
            _a.IsAlive = false;
            _world.Run(2f);
            Assert.That(StepOf(_a, Bell), Is.EqualTo(1));
            Assert.That(_a.Client.Runs(Bell), Is.False);
            _a.IsHere = false; // until the respawn
            _world.Run(1f);
            (_a.IsHere, _a.IsAlive) = (true, true);
            _world.Run(2f);
            Assert.That(StepOf(_a, Bell), Is.EqualTo(1), "what it held before its death does not count");
            _a.Client.LetGo();
            _world.Do(_a, Bell, 1);
            _world.Do(_a, Bell, 2);
            Assert.That(_world.Crates.Count, Is.EqualTo(1));
        }

        [Test]
        public void ANewConnection_FindsItsProgressAndItsWaitingTime()
        {
            _world.DoAll(_a, Bell);
            _world.Do(_a, Fort, 0);
            _world.Server.Leave(_a.Who);
            _a.IsHere = false;
            _world.Run(10f);
            _a.Client.Begin(_world.Places); // the page was loaded again
            _a.IsHere = true;
            _world.Server.Join(_a.Who);
            _world.Tick();
            Assert.That(StepOf(_a, Fort), Is.EqualTo(1));
            Assert.That(_a.Client.WaitSeconds(Bell, _world.Seconds), Is.InRange(35, 55));
        }

        [Test]
        public void LoudSteps_AreHeardWhileTheyRun_AndOnlyThen()
        {
            _world.Do(_a, Fort, 0); // 6 s, a sound every 2 s
            Assert.That(_world.Noises, Is.EqualTo(Enumerable.Repeat((1, _world.Places.Of(Fort, 0), 80f), 3)));
            _world.Do(_a, Fort, 1);
            Assert.That(_world.Noises.Count, Is.EqualTo(3));
        }

        // ------------------------------------------------------------------ cheating

        [Test]
        public void ClaimsFromFarAway_OrInTheWrongOrder_DoNothing()
        {
            _world.Run(10f, () => _a.Claim(Bell));
            _a.GoTo(Bell, 2); // the bell first
            _world.Run(10f, () => _a.Claim(Bell));
            _a.GoTo(Bell, 1);
            _world.Run(10f, () => _a.Claim(Bell));
            Assert.That(StepOf(_a, Bell), Is.Zero);
            Assert.That(_world.Noises, Is.Empty);
            Assert.That(_world.Crates, Is.Empty);
        }

        [TestCase(1.9f, 0f, true)]
        [TestCase(2.1f, 0f, false)]
        [TestCase(0f, 3f, false)] // on the floor above
        [TestCase(0f, -3f, false)]
        public void OnlyWhoIsCloseEnough(float beside, float above, bool counts)
        {
            _a.Feet = new Vector3(beside, above, 0f);
            _a.Claim(Bell);
            _world.Run(1.2f);
            Assert.That(StepOf(_a, Bell), Is.EqualTo(counts ? 1 : 0));
        }

        [Test]
        public void ThroughAWall_DoesNotCount()
        {
            _world.Sight = (_, __) => false;
            _a.GoTo(Bell, 0);
            _world.Run(5f, () => _a.Claim(Bell));
            Assert.That(StepOf(_a, Bell), Is.Zero);
        }

        [Test]
        public void WalkingOff_EndsIt_AndComingBackDoesNotGoOn()
        {
            _a.GoTo(Bell, 0);
            _a.Claim(Bell);
            _world.Run(0.9f);
            _a.Feet = Vector3.right * 5f;
            _world.Tick();
            _a.GoTo(Bell, 0);
            _world.Run(5f);
            Assert.That(StepOf(_a, Bell), Is.Zero);
        }

        [Test]
        public void ADeadPlayer_CanDoNothing()
        {
            _a.GoTo(Bell, 0);
            _a.IsAlive = false;
            _world.Run(5f, () => _a.Claim(Bell));
            Assert.That(StepOf(_a, Bell), Is.Zero);
        }

        [Test]
        public void MoreMessages_AreNotFaster()
        {
            _a.GoTo(Bell, 0);
            _world.Run(0.9f, () =>
            {
                for (var i = 0; i < 50; i++) _a.Claim(Bell);
            });
            Assert.That(StepOf(_a, Bell), Is.Zero);
            _world.Run(0.2f);
            Assert.That(StepOf(_a, Bell), Is.EqualTo(1));
        }

        [Test]
        public void TwoBodiesOfOneCharacter_AreNotFaster()
        {
            var twin = _world.Join();
            twin.Who = _a.Who;
            _a.GoTo(Bell, 0);
            twin.GoTo(Bell, 0);
            _a.Claim(Bell);
            _world.Run(0.9f);
            Assert.That(StepOf(_a, Bell), Is.Zero);
        }

        [Test]
        public void AfterTheReward_NothingCountsUntilTheWaitIsOver()
        {
            _world.DoAll(_a, Bell);
            for (var step = 0; step < 3; step++)
            {
                _a.GoTo(Bell, step);
                _world.Run(15f, () => _a.Claim(Bell));
            }

            Assert.That(StepOf(_a, Bell), Is.Zero);
            Assert.That(_world.Crates.Count, Is.EqualTo(1), "a minute has not passed");
            _a.Claim(Bell, false);
            _world.Run(20f);
            Assert.That(_a.Client.WaitSeconds(Bell, _world.Seconds), Is.Zero);
            _world.DoAll(_a, Bell);
            Assert.That(_world.Crates.Count, Is.EqualTo(2));
        }

        [Test]
        public void ComingBack_DoesNotShortenTheWait()
        {
            _world.DoAll(_a, Bell);
            _world.Server.Leave(_a.Who);
            _world.Server.Join(_a.Who);
            _a.GoTo(Bell, 0);
            _world.Run(10f, () => _a.Claim(Bell));
            Assert.That(StepOf(_a, Bell), Is.Zero);
        }

        [Test]
        public void MissionsThatAreNotHere_AndStrangers_AreIgnored()
        {
            Assert.That(_world.Places.Available, Is.EqualTo(2));
            foreach (var mission in new[] { Elsewhere, 3, 255 })
            {
                _a.Claim(mission);
                _world.Run(2f);
            }

            _world.Server.Receive(Guid.NewGuid(), new MissionRequest { Holds = true });
            Assert.That(_world.Server.Compose(Guid.NewGuid(), new MissionMessage()), Is.False);
            Assert.That(_world.Crates, Is.Empty);
        }

        [Test]
        public void WithoutACrate_TheMissionIsNotOver()
        {
            _world.Do(_a, Bell, 0);
            _world.Do(_a, Bell, 1);
            _world.CratesWork = false;
            LogAssert.ignoreFailingMessages = true; // it says so in the log; how often is not the point here
            _world.Do(_a, Bell, 2);
            LogAssert.ignoreFailingMessages = false;
            Assert.That(StepOf(_a, Bell), Is.EqualTo(2));
            _world.CratesWork = true;
            _world.Do(_a, Bell, 2);
            Assert.That(_world.Crates.Count, Is.EqualTo(1));
        }

        /// <summary>
        /// Clients that send anything at any time and jump about: nobody ever gets a crate sooner than the steps and the wait
        /// take, and nobody skips one.
        /// </summary>
        [Test]
        public void RandomCheats_NeverBeatTheClock([NUnit.Framework.Range(1, 6)] int seed)
        {
            var random = new System.Random(seed);
            var walkers = new List<Walker> { _a, _world.Join(), _world.Join() };
            var lastStep = new Dictionary<(Guid, int), (int Step, float At)>();
            var lastCrate = new Dictionary<(Guid, string), float>();
            var crates = 0;
            for (var tick = 0; tick < 30 * 60 * 10; tick++)
            {
                foreach (var walker in walkers)
                {
                    if (random.Next(150) == 0)
                    {
                        var mission = random.Next(2);
                        // Mostly where it helps, so that missions do get done.
                        var step = random.Next(6) == 0 ? random.Next(_world.Catalog.Missions[mission].Steps.Length) : StepOf(walker, mission);
                        walker.GoTo(mission, step);
                        walker.Feet += new Vector3(random.Next(-3, 4), 0f, 0f) * 0.9f;
                        walker.Claim(mission);
                    }

                    if (random.Next(300) == 0) walker.Claim(random.Next(256), random.Next(8) != 0);
                    if (random.Next(1500) == 0) walker.IsAlive = false;
                    else if (random.Next(60) == 0) walker.IsAlive = true;
                    if (random.Next(1500) == 0)
                    {
                        _world.Server.Leave(walker.Who);
                        _world.Server.Join(walker.Who);
                    }
                }

                _world.Tick();
                foreach (var walker in walkers)
                {
                    for (var mission = 0; mission < 2; mission++)
                    {
                        var steps = _world.Catalog.Missions[mission].Steps;
                        var step = StepOf(walker, mission);
                        lastStep.TryGetValue((walker.Who, mission), out var before);
                        if (step == before.Step) continue;
                        Assert.That(step, Is.EqualTo((before.Step + 1) % steps.Length), "in order");
                        Assert.That(_world.Seconds - before.At, Is.GreaterThanOrEqualTo(steps[before.Step].Seconds - 0.04f), "not faster");
                        lastStep[(walker.Who, mission)] = (step, _world.Seconds);
                    }
                }

                for (; crates < _world.Crates.Count; crates++)
                {
                    var key = (_world.Crates[crates].Who, _world.Crates[crates].Mission);
                    if (lastCrate.TryGetValue(key, out var at)) Assert.That(_world.Seconds - at, Is.GreaterThan(60f), "one a minute");
                    lastCrate[key] = _world.Seconds;
                }
            }

            Assert.That(crates, Is.GreaterThan(0), "the test did something");
        }
    }
}
