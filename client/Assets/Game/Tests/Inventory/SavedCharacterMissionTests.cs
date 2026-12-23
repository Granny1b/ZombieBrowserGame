using System;
using System.Linq;
using Game.Contracts.GameServer;
using Game.Contracts.Items;
using Game.Net;
using Game.Persistence;
using NUnit.Framework;
using UnityEngine;

namespace Game.Inventory.Tests
{
    /// <summary>How far a character is with its missions goes with it (ADR 039). The rules are in <c>SavedMissionTests</c>.</summary>
    public sealed partial class SavedCharacterTests
    {
        private static MissionProgressDto Step(int step) =>
            new MissionProgressDto { missionId = "mission.t03", started = true, step = step, openAgainAt = string.Empty };

        private static MissionProgressDto Done() =>
            new MissionProgressDto { missionId = "mission.t03", openAgainAt = "2026-12-24T00:29:00.0000000Z" };

        private static readonly (string, int)[] Reward = { ("ammo.9mm", 30), ("helmet.combat", 1) };

        [Test]
        public void AStep_IsSaved_AndComesWithTheCharacterOnce()
        {
            var character = _api.NewCharacter();
            var player = Join(character);
            Assert.That(_match.Server.TakeMissions(player.ClientId), Is.Empty, "the API has none, and says so");
            Assert.That(_match.Server.SaveMission(Guid.Parse(character), Step(2)));
            Run(60);
            Assert.That(_api.Missions[(character, "mission.t03")].step, Is.EqualTo(2));

            // The server is killed: nobody left, nothing was said.
            _api.Restart();
            StartServer();
            Assert.That(Ask(++_lastClient, character), Is.EqualTo(JoinRefusal.None));
            var came = _match.Server.TakeMissions(_lastClient);
            Assert.That(came.Select(m => (m.missionId, m.started, m.step)), Is.EqualTo(new[] { ("mission.t03", true, 2) }));
            Assert.That(_match.Server.TakeMissions(_lastClient), Is.Null, "from now on this server knows better");
        }

        /// <summary>It comes back to its body: the ticket's answer is older than what the server has.</summary>
        [Test]
        public void WhoComesBackToItsBody_BringsNoMissions()
        {
            var character = _api.NewCharacter();
            var player = Join(character);
            Assert.That(_match.Server.TakeMissions(player.ClientId), Is.Not.Null);
            _match.Server.ForgetClient(player.ClientId); // the connection is gone, the body still stands there
            Assert.That(Ask(++_lastClient, character, automatic: true), Is.EqualTo(JoinRefusal.None));
            Assert.That(_match.Server.TakeMissions(_lastClient), Is.Null);
        }

        [Test]
        public void TheCrate_AndTheEndOfTheMission_FollowEachOther_InTheJournal()
        {
            var character = _api.NewCharacter();
            var player = Join(character);
            Run(60);
            var before = _api.Entries.Count;
            Assert.That(_match.Server.DropCrate(player, Reward, Done(), out var isSaved));
            Assert.That(isSaved);
            Run(60);
            var entries = _api.Entries.Skip(before).Where(e => e.kind != JournalKinds.State).ToArray();
            Assert.That(entries.Select(e => e.kind), Is.EqualTo(new[] { JournalKinds.Item, JournalKinds.Item, JournalKinds.Mission }));
            Assert.That(entries.Take(2).Select(e => e.item.reason), Is.All.EqualTo(ItemReasons.LootSpawn));
            Assert.That(entries[2].mission.openAgainAt, Is.EqualTo(Done().openAgainAt));
        }

        [Test]
        public void WithoutACrate_TheEndIsNotSaved()
        {
            var character = _api.NewCharacter();
            var player = Join(character);
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            Assert.That(_match.Server.DropCrate(player, new[] { ("no.such_thing", 1) }, Done(), out var isSaved), Is.False);
            Assert.That(isSaved, Is.False);
            Run(60);
            Assert.That(_api.Missions, Is.Empty);
        }

        /// <summary>Whose visit is over is not in the server's hands any more: another one may have it.</summary>
        [Test]
        public void ACharacterThatLeft_IsNotSpokenOf()
        {
            var character = _api.NewCharacter();
            Leave(Join(character));
            Assert.That(_match.Server.SaveMission(Guid.Parse(character), Step(1)), Is.False);
            Run(60);
            Assert.That(_api.Kinds.Last(), Is.EqualTo(JournalKinds.Left));
        }

        // ------------------------------------------------------------------ an older API must never get such an entry

        /// <summary>
        /// It knows the parts on weapons but not the missions: everything else is saved as before. With one from before the parts
        /// no run starts at all (<see cref="AnApiFromBeforeTheParts_StopsTheServer_BeforeAnybodyJoins"/>).
        /// </summary>
        [Test]
        public void AnApiFromBefore_GetsNoMission_AndSavingGoesOn()
        {
            _api.ExtraKinds = Array.Empty<string>();
            _api.Restart();
            StartServer();
            var character = _api.NewCharacter();
            var player = Join(character);
            Assert.That(_match.Server.TakeMissions(player.ClientId), Is.Null, "it does not say that there are none");
            Assert.That(_match.Server.SaveMission(Guid.Parse(character), Step(1)), Is.False);
            Assert.That(_match.Server.DropCrate(player, Reward, Done(), out var isSaved), "the reward is given all the same");
            Assert.That(isSaved, Is.False);
            Leave(player);
            Assert.That(_api.Kinds, Has.No.Member(JournalKinds.Mission));
            Assert.That(_api.StateOf(character), Is.Not.Null);
        }

        /// <summary>The API is rolled back under a running server: from its first answer on, no more missions.</summary>
        [Test]
        public void AnApiThatWasRolledBack_GetsNoMission_AfterItsFirstAnswer()
        {
            var character = _api.NewCharacter();
            var player = Join(character);
            Assert.That(_match.Server.SaveMission(Guid.Parse(character), Step(1)));
            Run(60);
            _api.ExtraKinds = Array.Empty<string>();
            Assert.That(_match.Server.DropCrate(player, Reward)); // something for it to answer
            Run(60);
            Assert.That(_match.Server.SaveMission(Guid.Parse(character), Step(2)), Is.False);
            Leave(player);
            Assert.That(_api.Kinds.Count(k => k == JournalKinds.Mission), Is.EqualTo(1));
            Assert.That(_api.StateOf(character), Is.Not.Null);
        }

        /// <summary>
        /// Unity's JSON writes every field of a class: an ordinary entry would carry an empty mission, and an API from before
        /// refuses the batch for a field it does not know.
        /// </summary>
        [Test]
        public void AnOrdinaryBatch_DoesNotMentionMissions_InUnitysJson()
        {
            var character = _api.NewCharacter();
            Leave(Join(character));
            var link = JournalEntries.Left(Guid.Parse(character));
            var request = new JournalRequest { firstSeq = 4, entries = new[] { link } };
            Assert.That(JsonUtility.ToJson(request), Does.Contain("\"mission\""), "which is why the plain form is there");
            var text = JsonUtility.ToJson(PlainJournalRequest.Of(request));
            Assert.That(text, Does.Not.Contain("mission"));
            Assert.That(text, Does.Contain("\"firstSeq\":4").And.Contain(character).And.Contain("\"left\""));

            request.entries[0] = JournalEntries.Mission(Guid.Parse(character), Step(2));
            Assert.That(JsonUtility.ToJson(PlainJournalRequest.Of(request)), Does.Contain("\"mission.t03\"").And.Contain("\"step\":2"));
        }
    }
}
