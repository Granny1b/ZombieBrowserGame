using System;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Contracts.GameServer;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using static Game.Tests.Missions.MissionWorld;

namespace Game.Tests.Missions
{
    /// <summary>Steps and waiting times outlive the server (ADR 039).</summary>
    public sealed class SavedMissionTests
    {
        private MissionWorld _world;
        private Walker _a;

        [SetUp]
        public void SetUp() => Begin();

        [TearDown]
        public void TearDown() => _world.Dispose();

        private void Begin(float wait = -1f)
        {
            _world?.Dispose();
            _world = new MissionWorld(wait);
            _a = _world.Join();
            _world.Run(0.1f);
        }

        private static int StepOf(Walker walker, int mission = Bell) => walker.Client.StepOf(mission);

        private int WaitOf(Walker walker, int mission = Bell) => walker.Client.WaitSeconds(mission, _world.Seconds);

        private MissionProgressDto SavedOf(Walker walker, string mission = "mission.bell") => _world.Saved[(walker.Who, mission)];

        private void Save(string mission, int step, string openAgainAt = "") => _world.Saved[(_a.Who, mission)] = new MissionProgressDto
        {
            missionId = mission, started = step >= 0, step = step, openAgainAt = openAgainAt,
        };

        [Test]
        public void AStep_IsStillDone_AfterTheServerWasKilled()
        {
            _world.Do(_a, Bell, 0);
            _world.Do(_a, Fort, 0);
            _world.Do(_a, Fort, 1);
            _world.Restart();
            Assert.That((StepOf(_a), StepOf(_a, Fort)), Is.EqualTo((1, 2)));
            _world.Do(_a, Bell, 1);
            _world.Do(_a, Bell, 2);
            Assert.That(_world.Crates.Select(c => c.Mission), Is.EqualTo(new[] { "mission.bell" }));
        }

        /// <summary>The day changes in between: the test world starts a minute before midnight.</summary>
        [Test]
        public void TheWait_GoesOnWhileTheServerIsOff()
        {
            _world.DoAll(_a, Bell);
            var before = WaitOf(_a);
            Assert.That(before, Is.InRange(58, 60));
            _world.Restart(secondsLater: 20f);
            Assert.That(WaitOf(_a), Is.InRange(before - 21, before - 19));
            _world.Do(_a, Bell, 0);
            Assert.That(StepOf(_a), Is.Zero, "not yet");

            _world.Restart(secondsLater: 60f);
            Assert.That(WaitOf(_a), Is.Zero);
            _world.Do(_a, Bell, 0);
            Assert.That(StepOf(_a), Is.EqualTo(1));
            Assert.That(_world.Crates.Count, Is.EqualTo(1), "a restart pays nobody again");
        }

        [Test]
        public void TheEndIsSavedWithTheCrate_AndNotWithoutOne()
        {
            _world.Do(_a, Bell, 0);
            _world.Do(_a, Bell, 1);
            _world.CratesWork = false;
            LogAssert.Expect(LogType.Error, new Regex("no reward crate"));
            _world.Do(_a, Bell, 2);
            Assert.That((SavedOf(_a).started, SavedOf(_a).step), Is.EqualTo((true, 2)));
            _world.CratesWork = true;
            _world.Do(_a, Bell, 2);
            Assert.That((SavedOf(_a).started, SavedOf(_a).step), Is.EqualTo((false, 0)));
            Assert.That(SavedOf(_a).openAgainAt, Does.EndWith("Z"));
        }

        [Test]
        public void WithoutAWait_TheEndIsSavedAsNotBegun()
        {
            Begin(0f);
            _world.DoAll(_a, Bell);
            Assert.That((SavedOf(_a).started, SavedOf(_a).openAgainAt), Is.EqualTo((false, string.Empty)));
        }

        [Test]
        public void ASharedStep_IsSavedForEverybodyWhoGotIt()
        {
            var b = _world.Join();
            _world.Party.Add(_a.Who);
            _world.Party.Add(b.Who);
            b.Feet = _world.Places.Of(Bell, 0) + new Vector3(20f, 0f, 0f);
            _world.Do(_a, Bell, 0);
            _world.Restart();
            Assert.That((StepOf(_a), StepOf(b)), Is.EqualTo((1, 1)));
        }

        /// <summary>A mission or a step that is no longer there, or never was, starts anew. Nobody is kept out.</summary>
        [Test]
        public void WhatThisBuildDoesNotKnow_StartsAnew()
        {
            Save("mission.gone", 1);
            Save("mission.bell", 3); // it has three steps: 0, 1 and 2
            Save("mission.fort", -5);
            Save("mission.elsewhere", 0);
            _world.Restart();
            Assert.That((StepOf(_a), StepOf(_a, Fort), WaitOf(_a), WaitOf(_a, Fort)), Is.EqualTo((0, 0, 0, 0)));
            _world.Do(_a, Bell, 0);
            Assert.That(StepOf(_a), Is.EqualTo(1));

            Save("mission.bell", -1, "tomorrow");
            _world.Restart();
            Assert.That((StepOf(_a), WaitOf(_a)), Is.EqualTo((0, 0)));
        }

        /// <summary>The owner made it shorter, or the clock of a machine was wrong.</summary>
        [Test]
        public void AWait_IsNeverLongerThanTodaysRule()
        {
            Save("mission.bell", -1, "2031-01-01T00:00:00.0000000Z");
            _world.Restart();
            Assert.That(WaitOf(_a), Is.InRange(59, 60));
        }

        /// <summary>The shorter time is saved: it goes on from visit to visit, and over a restart.</summary>
        [TestCase(false)]
        [TestCase(true)]
        public void AShortenedWait_DoesNotBeginAgain_WithEveryVisit(bool isRestart)
        {
            void Return()
            {
                if (isRestart) _world.Restart();
                else _world.Reconnect(_a, isNewVisit: true);
            }

            Save("mission.bell", -1, "2031-01-01T00:00:00.0000000Z");
            Return();
            Assert.That(WaitOf(_a), Is.InRange(59, 60));
            _world.Run(20f);
            Return();
            Assert.That(WaitOf(_a), Is.InRange(38, 41));
            _world.Run(20f);
            Return();
            Assert.That(WaitOf(_a), Is.InRange(18, 21));

            _a.IsHere = false; // it is away when the time is over
            _world.Run(25f);
            _a.IsHere = true;
            Return();
            Assert.That(WaitOf(_a), Is.Zero);
            _world.Do(_a, Bell, 0);
            Assert.That(StepOf(_a), Is.EqualTo(1));
        }

        /// <summary>The ticket was made before the API had the shorter time.</summary>
        [Test]
        public void ATicketOlderThanTheShortenedWait_DoesNotMakeItLonger()
        {
            Save("mission.bell", -1, "2031-01-01T00:00:00.0000000Z");
            _world.Reconnect(_a, isNewVisit: true);
            _world.Run(20f);
            Save("mission.bell", -1, "2031-01-01T00:00:00.0000000Z");
            _world.Reconnect(_a, isNewVisit: true);
            Assert.That(WaitOf(_a), Is.InRange(38, 41));
        }

        /// <summary>The API stopped keeping missions in between: then the server's memory counts.</summary>
        [Test]
        public void AShortenedWaitThatCannotBeSaved_StaysInMemory()
        {
            Save("mission.bell", -1, "2031-01-01T00:00:00.0000000Z");
            _world.SavingWorks = false;
            _world.Reconnect(_a, isNewVisit: true);
            _world.Run(20f);
            _world.Reconnect(_a, isNewVisit: true);
            Assert.That(WaitOf(_a), Is.InRange(38, 41));
            _world.Run(45f);
            _world.Reconnect(_a, isNewVisit: true);
            Assert.That(WaitOf(_a), Is.Zero);
        }

        /// <summary>The wait here was over, and it did the mission on another server since: that wait counts, not the old one.</summary>
        [Test]
        public void AWaitFromAnotherServer_Counts_WhenTheOwnOneIsOver()
        {
            _world.DoAll(_a, Bell);
            _a.IsHere = false;
            _world.Run(70f);
            _a.IsHere = true;
            var now = _world.Started.AddSeconds(_world.Seconds);
            Save("mission.bell", -1, now.AddSeconds(50d).ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'"));
            _world.Reconnect(_a, isNewVisit: true);
            Assert.That(WaitOf(_a), Is.InRange(48, 50));
        }

        // ------------------------------------------------------------------ who knows better

        /// <summary>It never left the world, so its ticket says nothing: what the server has in memory counts.</summary>
        [Test]
        public void WhoComesBackToItsBody_KeepsWhatTheServerHas()
        {
            _world.Do(_a, Fort, 0);
            _world.Do(_a, Fort, 1);
            _a.GoTo(Fort, 2);
            _world.Run(8f); // of 12
            _world.Saved.Clear();
            _world.Reconnect(_a, isNewVisit: false);
            Assert.That(StepOf(_a, Fort), Is.EqualTo(2));
            Assert.That(_a.Client.Progress(Fort, _world.Seconds), Is.GreaterThan(0.6f));
        }

        /// <summary>It was on another server in between: what the API says counts, both forwards and back to nothing.</summary>
        [Test]
        public void ANewVisit_TakesWhatTheApiHas()
        {
            _world.Do(_a, Bell, 0);
            Save("mission.bell", 2);
            _world.Reconnect(_a, isNewVisit: true);
            Assert.That(StepOf(_a), Is.EqualTo(2));

            _world.Saved.Clear();
            _world.Reconnect(_a, isNewVisit: true);
            Assert.That(StepOf(_a), Is.Zero);
        }

        [Test]
        public void ANewVisit_WithTheSameStep_KeepsTheTimeOfAStay()
        {
            _world.Do(_a, Fort, 0);
            _world.Do(_a, Fort, 1);
            _a.GoTo(Fort, 2);
            _world.Run(8f);
            _world.Reconnect(_a, isNewVisit: true);
            Assert.That(_a.Client.Progress(Fort, _world.Seconds), Is.GreaterThan(0.6f));
        }

        /// <summary>The API was not told (it was rolled back): then the server's memory is the newer one, until it is told.</summary>
        [Test]
        public void WhatTheApiWasNotTold_StaysInMemory()
        {
            _world.Do(_a, Bell, 0);
            _world.Saves = false;
            _world.Do(_a, Bell, 1);
            _world.Saves = true;
            Assert.That(SavedOf(_a).step, Is.EqualTo(1));
            _world.Reconnect(_a, isNewVisit: true);
            Assert.That(StepOf(_a), Is.EqualTo(2));

            _world.Do(_a, Bell, 2);
            Assert.That(SavedOf(_a).started, Is.False);
            _world.Saved.Clear(); // now it is the API's to say again
            _world.Reconnect(_a, isNewVisit: true);
            Assert.That(WaitOf(_a), Is.Zero);
        }

        /// <summary>A server that saves nothing, or whose API is older: as it was before ADR 039.</summary>
        [Test]
        public void WithoutSaving_ProgressLastsAsLongAsTheServer()
        {
            _world.Saves = false;
            _world.Do(_a, Bell, 0);
            _world.Reconnect(_a, isNewVisit: true);
            Assert.That(StepOf(_a), Is.EqualTo(1));
            _world.Restart();
            Assert.That(StepOf(_a), Is.Zero);
            Assert.That(_world.Saved, Is.Empty);
        }
    }
}
