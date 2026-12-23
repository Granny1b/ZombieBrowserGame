using System.Collections.Generic;
using System.Linq;
using Game.Missions;
using Game.Missions.Editor;
using Game.Zombies;
using NUnit.Framework;
using UnityEngine;
using static Game.Tests.Missions.MissionWorld;

namespace Game.Tests.Missions
{
    /// <summary>Zombies that come for a step (ADR 039): once per run of the mission, never in the way, and nobody can farm them.</summary>
    public sealed class MissionGuardTests
    {
        private const string Sentry = "zombie.military_sentry";
        private static readonly Vector3 FarAway = new Vector3(0f, 0f, 2000f);

        private MissionWorld _world;
        private Walker _a;

        [SetUp]
        public void SetUp()
        {
            _world = new MissionWorld(0f); // no waiting time, so that a mission can be done again at once
            _a = Come();
            _world.Run(0.1f);
        }

        [TearDown]
        public void TearDown() => _world.Dispose();

        private Walker Come(bool inParty = false)
        {
            var walker = _world.Join();
            walker.Feet = FarAway;
            if (inParty)
            {
                _world.Party.Add(walker.Who);
            }

            return walker;
        }

        private void Guard(int mission, int step, int number, MissionGuardWhen when) =>
            _world.Catalog.Missions[mission].Steps[step].Guard = new MissionGuard { ZombieId = Sentry, Number = number, When = when };

        private int Came => _world.GuardsCame.Count;

        private void Approach(Walker walker, int mission, int step, float metres)
        {
            walker.Feet = _world.Places.Of(mission, step) + new Vector3(0f, 0f, metres);
            _world.Run(0.5f);
        }

        // ------------------------------------------------------------------ when they come

        [Test]
        public void OnArrival_TheyComeWhenThePlayerWhoHasTheStepComesNear()
        {
            Guard(Bell, 1, 3, MissionGuardWhen.OnArrival);
            Approach(_a, Bell, 1, 5f);
            Assert.That(Came, Is.Zero, "the mission has not begun");
            _world.Do(_a, Bell, 0);
            Approach(_a, Bell, 1, 31f);
            Assert.That(Came, Is.Zero);
            Approach(_a, Bell, 1, 29f);
            Assert.That(_world.GuardsCame, Is.EqualTo(Enumerable.Repeat((Sentry, _world.Places.Of(Bell, 1)), 3)));
        }

        [Test]
        public void OnNoise_TheyComeWhenTheWorkIsHeard()
        {
            Guard(Bell, 2, 2, MissionGuardWhen.OnNoise);
            _world.Do(_a, Bell, 0);
            _world.Do(_a, Bell, 1);
            Approach(_a, Bell, 2, 1f);
            Assert.That(Came, Is.Zero);
            _a.Client.Hold(Bell, _world.Seconds);
            _world.Run(0.5f);
            Assert.That(Came, Is.EqualTo(2));
        }

        /// <summary>They stand at the place they are set on, which can be another one than the last.</summary>
        [Test]
        public void AtTheLastStep_TheyComeAsSoonAsOnlyThatOneIsLeft()
        {
            Guard(Bell, 0, 1, MissionGuardWhen.AtLastStep);
            Guard(Bell, 2, 2, MissionGuardWhen.AtLastStep);
            _world.Do(_a, Bell, 0);
            Assert.That(Came, Is.Zero);
            _world.Do(_a, Bell, 1);
            Assert.That(_world.GuardsCame.Select(g => g.Place), Is.EquivalentTo(new[]
            {
                _world.Places.Of(Bell, 0), _world.Places.Of(Bell, 2), _world.Places.Of(Bell, 2),
            }));
        }

        [Test]
        public void EveryRun_HasItsOwn()
        {
            Guard(Bell, 1, 1, MissionGuardWhen.OnArrival);
            for (var run = 1; run <= 3; run++)
            {
                _world.DoAll(_a, Bell);
                Assert.That(Came, Is.EqualTo(run));
                _world.Guards.Clear(); // all dead
            }
        }

        // ------------------------------------------------------------------ never in the way

        [Test]
        public void WithoutRoomForThem_TheMissionGoesOn_AndNobodyAsksForEver()
        {
            foreach (var when in new[] { MissionGuardWhen.OnArrival, MissionGuardWhen.OnNoise, MissionGuardWhen.AtLastStep })
            {
                Guard(Bell, 2, 4, when);
                _world.RoomForGuards = () => false;
                _world.Crates.Clear();
                _world.GuardsAskedFor = 0;
                _world.DoAll(_a, Bell);
                Assert.That(_world.Crates.Count, Is.EqualTo(1), when.ToString());
                Assert.That(_world.GuardsAskedFor, Is.InRange(1, 8), when + ": about once a second");
                _world.Run(35f);
                var asked = _world.GuardsAskedFor;
                Assert.That(asked, Is.LessThanOrEqualTo(31));
                _world.Run(10f);
                Assert.That(_world.GuardsAskedFor, Is.EqualTo(asked));
            }
        }

        [Test]
        public void WhenThereIsRoomAgain_TheMissingOnesCome()
        {
            Guard(Bell, 1, 3, MissionGuardWhen.OnArrival);
            _world.RoomForGuards = () => _world.Guards.Count < 1;
            _world.Do(_a, Bell, 0);
            Approach(_a, Bell, 1, 25f);
            Assert.That(Came, Is.EqualTo(1));
            _world.RoomForGuards = () => true;
            _world.Run(2f);
            Assert.That(Came, Is.EqualTo(3));
        }

        /// <summary>Who was not there in time stays away: the crate is not the moment for new ones.</summary>
        [Test]
        public void WhenTheStepIsOver_NobodyAsksForThemAnyMore()
        {
            Guard(Bell, 1, 5, MissionGuardWhen.OnArrival);
            _world.RoomForGuards = () => _world.Guards.Count < 2;
            _world.Do(_a, Bell, 0);
            _world.Do(_a, Bell, 1);
            Assert.That(Came, Is.EqualTo(2));
            var asked = _world.GuardsAskedFor;
            _world.RoomForGuards = () => true;
            _world.Run(5f);
            Assert.That((Came, _world.GuardsAskedFor), Is.EqualTo((2, asked)));
        }

        // ------------------------------------------------------------------ nobody can farm them

        [TestCase(false)]
        [TestCase(true)]
        public void LeavingAndComingBack_BringsNoMore(bool isNewVisit)
        {
            _world.Catalog.Missions[Bell].Steps[0].NoiseM = 50f;
            Guard(Bell, 0, 2, MissionGuardWhen.OnNoise);
            Guard(Bell, 1, 2, MissionGuardWhen.OnArrival);
            Guard(Bell, 2, 2, MissionGuardWhen.AtLastStep);
            for (var i = 0; i < 5; i++) // calls them and never does the step
            {
                _a.GoTo(Bell, 0);
                _a.Client.Hold(Bell, _world.Seconds);
                _world.Run(0.5f);
                _a.Client.LetGo();
                _world.Guards.Clear();
                _world.Reconnect(_a, isNewVisit);
            }

            Assert.That(Came, Is.EqualTo(2));
            _world.Do(_a, Bell, 0);
            for (var i = 0; i < 5; i++)
            {
                Approach(_a, Bell, 1, 10f);
                _world.Guards.Clear();
                Approach(_a, Bell, 1, 500f);
                _world.Reconnect(_a, isNewVisit);
            }

            Assert.That(Came, Is.EqualTo(4));
            _world.Do(_a, Bell, 1);
            for (var i = 0; i < 5; i++)
            {
                _world.Guards.Clear();
                _world.Reconnect(_a, isNewVisit);
                _a.IsAlive = false;
                _world.Run(0.2f);
                _a.IsAlive = true;
            }

            Assert.That(Came, Is.EqualTo(6));
        }

        /// <summary>A mission that ended somewhere else is a new run, and so is one after the server started again.</summary>
        [Test]
        public void AfterARestart_TheStepsAreDone_AndTheGuardsOfTheRestComeAgain()
        {
            Guard(Bell, 1, 2, MissionGuardWhen.OnArrival);
            _world.Do(_a, Bell, 0);
            Approach(_a, Bell, 1, 10f);
            Assert.That(Came, Is.EqualTo(2));
            _a.Feet = FarAway;
            _world.Restart();
            Assert.That(Came, Is.EqualTo(2));
            Approach(_a, Bell, 1, 10f);
            Assert.That(Came, Is.EqualTo(4), "the zombies went with the server too");
        }

        [Test]
        public void APartyTogether_GetsThemOnce()
        {
            Guard(Bell, 1, 3, MissionGuardWhen.OnArrival);
            var b = Come(inParty: true);
            var stranger = Come();
            _world.Party.Add(_a.Who);
            b.Feet = stranger.Feet = _world.Places.Of(Bell, 0) + new Vector3(20f, 0f, 0f);
            _world.Do(_a, Bell, 0);
            Assert.That(b.Client.StepOf(Bell), Is.EqualTo(1));
            b.Feet = _world.Places.Of(Bell, 1) + new Vector3(0f, 0f, 40f);
            Approach(_a, Bell, 1, 10f);
            Assert.That(Came, Is.EqualTo(3));
            _world.Guards.Clear();
            Approach(b, Bell, 1, 5f);
            Assert.That(Came, Is.EqualTo(3));

            // Leaving the party does not bring them again, and neither does somebody new who joins those who had them.
            _world.Party.Clear();
            _a.Feet = FarAway;
            Approach(b, Bell, 1, 500f);
            Approach(b, Bell, 1, 5f);
            Assert.That(Came, Is.EqualTo(3));
            _world.Party.Add(b.Who);
            var late = Come(inParty: true);
            _world.Do(late, Bell, 0);
            Approach(late, Bell, 1, 5f);
            Assert.That(Came, Is.EqualTo(3));
        }

        /// <summary>One after the other, far apart or just dead: it is one party and one run.</summary>
        [TestCase(false)]
        [TestCase(true)]
        public void APartyThatTakesTurns_GetsThemOnce(bool isDeadMeanwhile)
        {
            Guard(Bell, 1, 3, MissionGuardWhen.OnArrival);
            _world.Party.Add(_a.Who);
            var b = Come(inParty: true);
            _world.Do(b, Bell, 0);
            b.Feet = FarAway;
            b.IsAlive = !isDeadMeanwhile;
            _world.Do(_a, Bell, 0);
            Approach(_a, Bell, 1, 10f);
            Assert.That(Came, Is.EqualTo(3));
            _a.Feet = FarAway + new Vector3(500f, 0f, 0f);
            b.IsAlive = true;
            for (var turn = 0; turn < 3; turn++)
            {
                _world.Guards.Clear();
                Approach(b, Bell, 1, 10f);
                Approach(b, Bell, 1, 300f);
                Approach(_a, Bell, 1, 10f);
                Approach(_a, Bell, 1, 300f);
            }

            Assert.That(Came, Is.EqualTo(3));
        }

        /// <summary>The other one only stands there and never begins it.</summary>
        [TestCase(true)]
        [TestCase(false)]
        public void WhoDoesItAgain_GetsThemAgain_WithAFriendWhoNeverBegins(bool leavesInBetween)
        {
            Guard(Bell, 1, 1, MissionGuardWhen.OnArrival);
            _world.Party.Add(_a.Who);
            var friend = Come(inParty: true);
            for (var run = 1; run <= 3; run++)
            {
                _world.DoAll(_a, Bell);
                Assert.That(Came, Is.EqualTo(run));
                _world.Guards.Clear();
                if (leavesInBetween)
                {
                    _world.Reconnect(_a, isNewVisit: true);
                    _world.Reconnect(friend, isNewVisit: true);
                }
            }
        }

        /// <summary>One call serves one run of each: a friend who stops half way must not keep them away for good.</summary>
        [Test]
        public void AFriendWhoCalledThem_AndNeverFinishes_TakesThemFromOneRunOnly()
        {
            Guard(Bell, 1, 1, MissionGuardWhen.OnArrival);
            _world.Party.Add(_a.Who);
            var friend = Come(inParty: true);
            _world.Do(friend, Bell, 0);
            Approach(friend, Bell, 1, 10f);
            friend.Feet = FarAway;
            Assert.That(Came, Is.EqualTo(1));
            _world.Guards.Clear();
            _world.DoAll(_a, Bell);
            Assert.That(Came, Is.EqualTo(1), "it is one party");
            for (var run = 2; run <= 4; run++)
            {
                _world.DoAll(_a, Bell);
                Assert.That(Came, Is.EqualTo(run));
                _world.Guards.Clear();
            }

            Approach(friend, Bell, 1, 10f);
            Assert.That(Came, Is.EqualTo(4), "the friend is still in its first run");
        }

        /// <summary>The party got them before this one began: that counts while they are together, and no longer.</summary>
        [TestCase(true, 1)]
        [TestCase(false, 2)]
        public void WhoHadNotBegun_GetsThem_OnceItLeftTheParty(bool staysInParty, int came)
        {
            Guard(Bell, 1, 1, MissionGuardWhen.OnArrival);
            _world.Party.Add(_a.Who);
            var b = Come(inParty: true);
            _world.DoAll(_a, Bell);
            _a.Feet = FarAway;
            Assert.That(Came, Is.EqualTo(1));
            _world.Guards.Clear();
            if (!staysInParty)
            {
                _world.Party.Remove(b.Who);
            }

            _world.DoAll(b, Bell);
            Assert.That(Came, Is.EqualTo(came));
            _world.Guards.Clear();
            _world.DoAll(b, Bell);
            Assert.That(Came, Is.EqualTo(came + 1), "the next run has its own in any case");
        }

        /// <summary>Strangers each have their own run, but the place never holds more than the number.</summary>
        [Test]
        public void ManyPlayers_NeverFillThePlace()
        {
            Guard(Bell, 1, 3, MissionGuardWhen.OnArrival);
            var most = 0;
            for (var i = 0; i < 6; i++)
            {
                var stranger = Come();
                _world.Do(stranger, Bell, 0);
                Approach(stranger, Bell, 1, 10f);
                most = Mathf.Max(most, _world.Guards.Count);
                stranger.Feet = FarAway;
            }

            Assert.That((most, Came), Is.EqualTo((3, 3)));
            _world.Guards.RemoveAt(0);
            var next = Come();
            _world.Do(next, Bell, 0);
            Approach(next, Bell, 1, 10f);
            Assert.That((_world.Guards.Count, Came), Is.EqualTo((3, 4)), "only the one that is missing");
        }

        // ------------------------------------------------------------------ the numbers

        private List<string> Problems(int mission) => _world.Catalog.Missions[mission].Validate();

        [Test]
        public void TheEditor_SaysWhatIsWrongWithAGuard()
        {
            Guard(Bell, 1, 2, MissionGuardWhen.OnArrival);
            Assert.That(Problems(Bell), Is.Empty);
            Guard(Bell, 0, 2, MissionGuardWhen.OnArrival);
            Assert.That(Problems(Bell), Has.Exactly(1).Contains("everybody who walks past"));
            Guard(Bell, 0, 2, MissionGuardWhen.OnNoise);
            Assert.That(Problems(Bell), Has.Exactly(1).Contains("zombies hear"));
            Guard(Bell, 0, MissionDefinition.MaxGuards + 1, MissionGuardWhen.AtLastStep);
            Assert.That(Problems(Bell), Has.Exactly(1).Contains("guards"));
            Guard(Bell, 0, 0, MissionGuardWhen.OnArrival);
            Assert.That(Problems(Bell), Is.Empty, "no guards, whatever else is set");
            Guard(Elsewhere, 0, 1, MissionGuardWhen.AtLastStep);
            Assert.That(Problems(Elsewhere), Has.Exactly(1).Contains("one step"));

            Guard(Bell, 1, 1, MissionGuardWhen.OnArrival);
            _world.Catalog.Missions[Bell].Steps[1].Guard.ZombieId = "zombie.none";
            Assert.That(MissionEdits.GuardProblems(_world.Catalog.Missions[Bell]), Has.Exactly(1).Contains("zombie.none"));
            _world.Catalog.Missions[Bell].Steps[1].Guard.ZombieId = Sentry;
            Assert.That(MissionEdits.GuardProblems(_world.Catalog.Missions[Bell]), Is.Empty);
        }

        [Test]
        public void AMissionWithoutGuards_KeepsItsHash_AndOneWithThemHasAnother()
        {
            var mission = _world.Catalog.Missions[Bell];
            var before = mission.ComputeHash();
            Guard(Bell, 1, 0, MissionGuardWhen.OnArrival);
            Assert.That(mission.ComputeHash(), Is.EqualTo(before));
            Guard(Bell, 1, 1, MissionGuardWhen.OnArrival);
            var one = mission.ComputeHash();
            Guard(Bell, 1, 2, MissionGuardWhen.OnArrival);
            Assert.That(new[] { before, one, mission.ComputeHash() }, Is.Unique);
        }

        /// <summary>A character with a look of its own costs every player half a megabyte: it must be met somewhere (ADR 038).</summary>
        [Test]
        public void EveryGuardWithALookOfItsOwn_GuardsTheLastStepOfOneMission()
        {
            var steps = MissionEdits.LoadCatalog().Missions.SelectMany(m => m.Steps.Select((step, i) => (Mission: m, step.Guard, IsLast: i == m.Steps.Length - 1)))
                .Where(s => s.Guard.IsSet).ToList();
            var own = ZombieCatalog.Active.Definitions.Where(d => d.SpawnWeight == 0).Select(d => d.Id).ToList();
            Assert.That(own, Has.Count.EqualTo(8));
            Assert.That(steps.Select(s => s.Guard.ZombieId), Is.EquivalentTo(own));
            Assert.That(steps, Has.All.Matches<(MissionDefinition Mission, MissionGuard Guard, bool IsLast)>(
                s => s.IsLast && s.Guard.Number == 1 && s.Guard.When == MissionGuardWhen.AtLastStep));
            Assert.That(steps.SelectMany(s => MissionEdits.Problems(s.Mission, MissionEdits.Items())), Is.Empty);
        }

        [Test]
        public void AnIdTheApiCannotSave_IsAProblem()
        {
            foreach (var (id, isFine) in new[]
                     { ("mission.t03", true), ("mission", false), ("Mission.T03", false), ("mission.", false), ("a..b", false), ("mission." + new string('x', 60), false) })
            {
                _world.Catalog.Missions[Bell].Id = id;
                Assert.That(Problems(Bell).Any(p => p.Contains("cannot be saved")), Is.EqualTo(!isFine), id);
            }
        }
    }
}
