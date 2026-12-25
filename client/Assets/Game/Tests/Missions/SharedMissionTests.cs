using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using static Game.Tests.Missions.MissionWorld;

namespace Game.Tests.Missions
{
    /// <summary>A step that one member of a party does counts for the members close by (ADR 019 G7).</summary>
    public sealed class SharedMissionTests
    {
        private static readonly Vector3 FarAway = new Vector3(0f, 0f, 2000f);

        private MissionWorld _world;
        private Walker _a, _b, _stranger;

        [SetUp]
        public void SetUp() => Begin();

        [TearDown]
        public void TearDown()
        {
            _world.Dispose();
            _world = null;
        }

        private void Begin(float wait = -1f, bool otherWayRound = false)
        {
            _world?.Dispose();
            _world = new MissionWorld(wait);
            _a = _world.Join();
            _b = _world.Join();
            _stranger = _world.Join();
            _world.Party.Add(_a.Who);
            _world.Party.Add(_b.Who);
            _a.Feet = _b.Feet = _stranger.Feet = FarAway;
            if (otherWayRound)
            {
                _world.Walkers.Reverse();
            }

            _world.Run(0.1f);
        }

        private static int StepOf(Walker walker, int mission = Bell) => walker.Client.StepOf(mission);

        /// <summary>Near enough to share it, too far to do it.</summary>
        private void StandClose(Walker walker, int mission, int step) => walker.Feet = _world.Places.Of(mission, step) + new Vector3(20f, 0f, 0f);

        [TestCase(false)]
        [TestCase(true)]
        public void OneDoesIt_AndAllOfThePartyNearbyHaveIt_WithACrateEach(bool otherWayRound)
        {
            Begin(otherWayRound: otherWayRound);
            for (var step = 0; step < 3; step++)
            {
                StandClose(_b, Bell, step);
                StandClose(_stranger, Bell, step);
                _world.Do(_a, Bell, step);
                Assert.That(StepOf(_b), Is.EqualTo(StepOf(_a)), step.ToString());
                Assert.That(StepOf(_stranger), Is.Zero);
            }

            Assert.That(_world.Crates.Select(c => c.Who), Is.EquivalentTo(new[] { _a.Who, _b.Who }));
            Assert.That(_world.Crates.Single(c => c.Who == _b.Who).Feet, Is.EqualTo(_b.Feet), "where it stands itself");
            Assert.That(_b.Client.WaitSeconds(Bell, _world.Seconds), Is.InRange(58, 60));
            Assert.That(_stranger.Client.WaitSeconds(Bell, _world.Seconds), Is.Zero);
        }

        /// <summary>
        /// Every step of the fort, held and stayed at: what a friend does leaves the followed mission alone, what the player does
        /// itself changes to the fort (ADR 020 Z7).
        /// </summary>
        [Test]
        public void AStepOfAFriend_DoesNotChangeTheFollowedMission_AnOwnOneDoes()
        {
            var steps = _world.Catalog.Missions[Fort].Steps;
            for (var step = 0; step < steps.Length - 1; step++)
            {
                _b.Client.Track(Bell);
                StandClose(_b, Fort, step);
                _world.Do(_a, Fort, step);
                Assert.That(StepOf(_b, Fort), Is.EqualTo(step + 1));
                Assert.That(_b.Client.Tracked, Is.EqualTo(Bell), $"step {step + 1}, {steps[step].Kind}, by the friend");
            }

            Begin();
            for (var step = 0; step < steps.Length - 1; step++)
            {
                _b.Client.Track(Bell);
                _world.Do(_b, Fort, step);
                Assert.That(StepOf(_b, Fort), Is.EqualTo(step + 1));
                Assert.That(_b.Client.Tracked, Is.EqualTo(Fort), $"step {step + 1}, {steps[step].Kind}, by the player");
            }
        }

        [Test]
        public void AStepOfAFriend_AfterThePlayerWalkedAwayFromIt_ChangesNothing()
        {
            _b.Client.Track(Bell);
            _b.GoTo(Fort, 0);
            _b.Client.Hold(Fort, _world.Seconds);
            _world.Run(1f);
            Assert.That(_b.Client.Runs(Fort));
            _b.Client.LetGo();
            StandClose(_b, Fort, 0);
            _world.Do(_a, Fort, 0);
            Assert.That(StepOf(_b, Fort), Is.EqualTo(1));
            Assert.That(_b.Client.Tracked, Is.EqualTo(Bell));
        }

        [Test]
        public void TheFollowedMission_IsCleared_WhenItIsFinished_AlsoByAFriend_ButNotByTheEndOfAnother()
        {
            _b.Client.Track(Bell);
            _stranger.Client.Track(Fort);
            _world.Party.Add(_stranger.Who);
            for (var step = 0; step < 3; step++)
            {
                StandClose(_b, Bell, step);
                StandClose(_stranger, Bell, step);
                _world.Do(_a, Bell, step);
                Assert.That(_b.Client.Tracked, Is.EqualTo(step < 2 ? Bell : -1));
                Assert.That(_stranger.Client.Tracked, Is.EqualTo(Fort));
            }

            Assert.That(_world.Crates, Has.Count.EqualTo(3));
        }

        [Test]
        public void WhoIsBehind_CatchesUp_AndWhoIsFurtherOn_KeepsWhatItHas()
        {
            _world.Do(_a, Bell, 0);
            Assert.That(StepOf(_b), Is.Zero, "too far away");
            StandClose(_b, Bell, 1);
            _world.Do(_a, Bell, 1);
            Assert.That(StepOf(_a), Is.EqualTo(2));
            Assert.That(StepOf(_b), Is.EqualTo(2));

            var late = _world.Join();
            _world.Party.Add(late.Who);
            StandClose(_a, Bell, 0);
            _world.Do(late, Bell, 0);
            Assert.That(StepOf(_a), Is.EqualTo(2));
            Assert.That(StepOf(late), Is.EqualTo(1));
        }

        [Test]
        public void OnlyWithinSixtyMetres_SeenFromAbove()
        {
            _b.Feet = _world.Places.Of(Bell, 0) + new Vector3(59f, 300f, 0f);
            _stranger.Feet = _world.Places.Of(Bell, 0) + new Vector3(61f, 0f, 0f);
            _world.Party.Add(_stranger.Who);
            _world.Do(_a, Bell, 0);
            Assert.That(StepOf(_b), Is.EqualTo(1));
            Assert.That(StepOf(_stranger), Is.Zero);
        }

        [Test]
        public void TheDead_ThoseBetweenTwoLives_AndThoseWhoWait_GetNothing()
        {
            StandClose(_b, Bell, 0);
            _b.IsAlive = false;
            _world.Do(_a, Bell, 0);
            Assert.That(StepOf(_b), Is.Zero);

            Begin();
            StandClose(_b, Bell, 0);
            _b.IsHere = false;
            _world.Do(_a, Bell, 0);
            _b.IsHere = true;
            _world.Run(0.1f);
            Assert.That(StepOf(_b), Is.Zero);

            Begin();
            _world.DoAll(_b, Bell);
            StandClose(_b, Bell, 0);
            _world.Do(_a, Bell, 0);
            Assert.That(StepOf(_b), Is.Zero);
            Assert.That(_b.Client.WaitSeconds(Bell, _world.Seconds), Is.GreaterThan(0));
        }

        [Test]
        public void TheTimeOfAStay_IsNotCarriedIntoTheNextStep()
        {
            for (var step = 0; step < 2; step++)
            {
                StandClose(_b, Fort, step);
                _world.Do(_a, Fort, step);
            }

            Assert.That(StepOf(_b, Fort), Is.EqualTo(2));
            _b.GoTo(Fort, 2);
            StandClose(_a, Fort, 2);
            _world.Run(4.5f); // B has done 4.5 of 12 seconds, A none
            _a.GoTo(Fort, 2);
            StandClose(_b, Fort, 2);
            _world.Run(12.1f);
            Assert.That(StepOf(_a, Fort), Is.EqualTo(3));
            Assert.That(StepOf(_b, Fort), Is.EqualTo(3));
            _a.Feet = FarAway;
            _b.GoTo(Fort, 3);
            _world.Run(4.8f);
            Assert.That(_world.Crates, Is.Empty, "the whole five seconds, not half a second");
            _world.Run(0.4f);
            Assert.That(_world.Crates.Select(c => c.Who), Is.EqualTo(new[] { _b.Who }));
        }

        [Test]
        public void BothInTheSameTick_GetOneCrateEach()
        {
            for (var step = 0; step < 3; step++)
            {
                _b.GoTo(Bell, step);
                _b.Client.Hold(Bell, _world.Seconds);
                _world.Do(_a, Bell, step);
                _b.Client.LetGo();
            }

            Assert.That(_world.Crates.Select(c => c.Who), Is.EquivalentTo(new[] { _a.Who, _b.Who }));
        }

        [TestCase(false, 0)]
        [TestCase(true, 0)]
        [TestCase(false, 1)]
        [TestCase(true, 1)]
        public void WithoutAWait_NobodyBeginsTheNextRound_InTheTickThatEndedThisOne(bool otherWayRound, int stepOfB)
        {
            // The last step of A (5 s) and an earlier one of B (1 s), 50 m away, end in the same tick.
            Begin(0f, otherWayRound);
            for (var step = 0; step < stepOfB; step++)
            {
                _world.Do(_b, Bell, step);
                _b.Feet = FarAway;
            }

            for (var step = 0; step < 2; step++)
            {
                _world.Do(_a, Bell, step);
                _a.Feet = FarAway;
            }

            _world.Run(0.1f);
            _a.GoTo(Bell, 2);
            _a.Client.Hold(Bell, _world.Seconds);
            _world.Run(4f);
            _b.GoTo(Bell, stepOfB);
            _b.Client.Hold(Bell, _world.Seconds);
            for (var i = 0; i < 90 && _world.Crates.Count == 0; i++)
            {
                _world.Tick();
            }

            Assert.That(_world.Crates.Select(c => c.Who), Is.EquivalentTo(new[] { _a.Who, _b.Who }));
            Assert.That(StepOf(_a), Is.Zero);
            Assert.That(StepOf(_b), Is.Zero);
        }

        [Test]
        public void WithoutACrate_AMemberKeepsItsStep_AndOneThatFinishesWithoutACrate_SharesNothing()
        {
            for (var step = 0; step < 2; step++)
            {
                StandClose(_b, Bell, step);
                _world.Do(_a, Bell, step);
            }

            StandClose(_b, Bell, 2);
            _world.CrateFor = who => who != _b.Who;
            LogAssert.Expect(LogType.Error, new Regex("no reward crate"));
            _world.Do(_a, Bell, 2);
            Assert.That(_world.Crates.Select(c => c.Who), Is.EqualTo(new[] { _a.Who }));
            Assert.That(StepOf(_b), Is.EqualTo(2), "it can do the last step itself");

            _world.Crates.Clear();
            var late = _world.Join();
            _world.Party.Add(late.Who);
            StandClose(late, Bell, 2);
            LogAssert.Expect(LogType.Error, new Regex("no reward crate"));
            _world.Do(_b, Bell, 2);
            Assert.That(_world.Crates, Is.Empty);
            Assert.That(StepOf(late), Is.Zero);
        }
    }
}
