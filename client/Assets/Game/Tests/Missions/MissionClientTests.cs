using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Game.Missions;
using Game.Missions.Editor;
using Game.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UIElements;
using static Game.Tests.Missions.MissionWorld;

namespace Game.Tests.Missions
{
    /// <summary>What the player sees, the messages, the owner's missions and the Mission Editor's rules.</summary>
    public sealed class MissionClientTests
    {
        private sealed class Sent : IMissionLink
        {
            public readonly List<MissionRequest> All = new List<MissionRequest>();
            public void Send(in MissionRequest request) => All.Add(request);
        }

        private MissionWorld _world;
        private ClientMissions _client;
        private Sent _sent;

        [SetUp]
        public void SetUp()
        {
            _world = new MissionWorld();
            _client = new ClientMissions { Link = _sent = new Sent() };
            _client.Begin(_world.Places);
        }

        [TearDown]
        public void TearDown() => _world.Dispose();

        private void Hear(float now, params MissionState[] states)
        {
            var message = new MissionMessage();
            message.States.AddRange(states);
            _client.Apply(message, now);
        }

        // ------------------------------------------------------------------ messages

        [Test]
        public void Messages_SurviveTheWire_AndAreCutShortWithoutHarm()
        {
            var message = new MissionMessage { Reset = true };
            message.States.Add(new MissionState { Mission = 0, Step = 2 });
            message.States.Add(new MissionState { Mission = 1, Step = 3, Runs = true, Progress = 3600 });
            message.States.Add(new MissionState { Mission = 2, IsFinished = true, WaitSeconds = 3600 });
            var writer = new ListWriter { Bytes = new List<byte>() };
            MissionCodec.Write(ref writer, message);
            var bytes = writer.Bytes.ToArray();
            var read = new MissionMessage();
            var reader = new ListReader { Bytes = bytes };
            Assert.That(MissionCodec.Read(ref reader, read));
            Assert.That(read.Reset);
            Assert.That(read.States, Is.EqualTo(message.States));
            Assert.That(reader.Remaining, Is.Zero);
            for (var length = 0; length < bytes.Length; length++)
            {
                reader = new ListReader { Bytes = bytes.Take(length).ToArray() };
                Assert.That(MissionCodec.Read(ref reader, read), Is.False, $"{length} bytes");
            }
        }

        [Test]
        public void RandomBytes_NeverThrow()
        {
            var random = new System.Random(3);
            var message = new MissionMessage();
            for (var i = 0; i < 20000; i++)
            {
                var bytes = new byte[random.Next(12)];
                random.NextBytes(bytes);
                var reader = new ListReader { Bytes = bytes };
                MissionCodec.ReadRequest(ref reader, out _);
                reader = new ListReader { Bytes = bytes };
                if (MissionCodec.Read(ref reader, message))
                {
                    _client.Apply(message, i);
                    MissionChoice.Find(_client, Vector3.zero);
                }
            }
        }

        // ------------------------------------------------------------------ the bar and F

        [Test]
        public void TheBar_RunsByTheClock_OnlyWhileTheServerSaysSo()
        {
            Hear(10f, new MissionState { Mission = Fort, Runs = true });
            Assert.That(_client.Progress(Fort, 13f), Is.EqualTo(0.5f).Within(0.01f));
            Assert.That(_client.Progress(Fort, 30f), Is.EqualTo(1f));
            Assert.That(_client.StepOf(Fort), Is.Zero, "a full bar is not a finished step");
            Hear(30f, new MissionState { Mission = Fort });
            Assert.That(_client.Progress(Fort, 40f), Is.Zero);
        }

        [Test]
        public void F_IsSaidOnce_AndLettingGoOnce()
        {
            _client.Hold(Bell, 1f);
            _client.Hold(Bell, 1.1f);
            _client.LetGo();
            _client.LetGo();
            Assert.That(_sent.All.Select(r => r.Holds), Is.EqualTo(new[] { true, false }));
        }

        [Test]
        public void ALateStop_DoesNotEndTheNextHold()
        {
            _client.Hold(Bell, 1f);
            Hear(1.1f, new MissionState { Mission = Bell, Runs = true });
            _client.LetGo();
            _client.Hold(Bell, 1.2f); // at once again
            Hear(1.25f, new MissionState { Mission = Bell }); // the stop from before
            Hear(1.3f, new MissionState { Mission = Bell, Runs = true });
            Assert.That(_client.Holding, Is.EqualTo(Bell));
        }

        [Test]
        public void AnOwnStep_ChangesTheFollowedMission_AlsoWhenFIsUpBeforeTheAnswer()
        {
            _client.Track(Fort);
            _client.Hold(Bell, 1f);
            Hear(1.1f, new MissionState { Mission = Bell, Runs = true });
            _client.LetGo();
            Hear(2.1f, new MissionState { Mission = Bell, Step = 1 });
            Assert.That(_client.Tracked, Is.EqualTo(Bell));
        }

        [Test]
        public void WithoutAnAnswer_ItLetsGo()
        {
            _client.Hold(Bell, 1f);
            _client.Hold(Bell, 3.5f);
            Assert.That(_client.Holding, Is.EqualTo(-1));
            Assert.That(_sent.All.Last().Holds, Is.False);
        }

        [Test]
        public void ThePrompt_ComesWhereFWorks()
        {
            int At(Vector3 feet, bool sight = true, float now = 0f) => _client.FindHold(feet, feet + Vector3.up * 1.6f, now, (_, __) => sight);
            Assert.That(At(new Vector3(1.6f, 0f, 0f)), Is.EqualTo(Bell));
            Assert.That(At(new Vector3(1.9f, 0f, 0f)), Is.EqualTo(-1), "the server's limit is a little wider");
            Assert.That(At(Vector3.zero, false), Is.EqualTo(-1));
            Assert.That(At(_world.Places.Of(Bell, 1)), Is.EqualTo(-1), "not its turn");
            Hear(0f, new MissionState { Mission = Fort, Step = 2 },
                new MissionState { Mission = Bell, IsFinished = true, WaitSeconds = 30 });
            Assert.That(At(_world.Places.Of(Fort, 2)), Is.EqualTo(-1), "staying needs no key");
            Assert.That(At(Vector3.zero, now: 10f), Is.EqualTo(-1));
            Assert.That(At(Vector3.zero, now: 31f), Is.EqualTo(Bell));
        }

        [Test]
        public void ThePanel_ShowsTheStartedMission_ElseOneCloseBy()
        {
            Assert.That(MissionChoice.Find(_client, new Vector3(0f, 0f, 200f)), Is.EqualTo(-1));
            Assert.That(MissionChoice.Find(_client, new Vector3(0f, 0f, 30f)), Is.EqualTo(Bell));
            Hear(0f, new MissionState { Mission = Fort, Step = 1 });
            Assert.That(MissionChoice.Find(_client, new Vector3(0f, 0f, 30f)), Is.EqualTo(Fort));
        }

        [Test]
        public void TheMarker_StaysOnTheScreen_AndPointsBack()
        {
            var screen = new Vector2(1920f, 1080f);
            Assert.That(MissionHud.MarkerAt(new Vector3(0.5f, 0.5f, 10f), screen), Is.EqualTo(Vector2.zero));
            Assert.That(MissionHud.MarkerAt(new Vector3(4f, 0.5f, 10f), screen).x, Is.EqualTo(890f));
            Assert.That(MissionHud.MarkerAt(new Vector3(0.9f, 0.5f, -10f), screen).x, Is.EqualTo(-890f), "behind, and mirrored");
        }

        [Test]
        public void TheWords_AreWhatThePlayerReads()
        {
            Assert.That(MissionWords.Wait(3600), Is.EqualTo("Done. You can do it again in 60 minutes"));
            Assert.That(MissionWords.Wait(45), Is.EqualTo("Done. You can do it again in 45 seconds"));
            Assert.That(MissionWords.Step(_world.Catalog.Missions[Bell], 1), Is.EqualTo("2 / 3   B2"));
        }

        // ------------------------------------------------------------------ the owner's missions

        [Test]
        public void TheCommittedMissions_Work()
        {
            Assert.That(MissionCatalog.Load(), Is.Not.Null);
            Assert.That(MissionEdits.AllProblems(), Is.Empty);
        }

        [Test]
        public void ABrokenMission_IsFound()
        {
            var bell = _world.Catalog.Missions[Bell];
            var items = MissionEdits.Items();
            Assert.That(MissionEdits.Problems(bell, items), Is.Empty);

            bell.Steps[0].Kind = MissionStepKind.Stay;
            Assert.That(MissionEdits.Problems(bell, items), Is.Not.Empty, "a mission starts with a key");
            bell.Steps[0].Kind = MissionStepKind.Hold;
            bell.Steps[1].StationId = "B1";
            Assert.That(MissionEdits.Problems(bell, items).Single(), Does.Contain("same place"));
            bell.Steps[1].StationId = "B2";
            bell.Rewards[0].ItemId = "ammo.gone";
            Assert.That(MissionEdits.Problems(bell, items).Single(), Does.Contain("ammo.gone"));
            bell.Rewards[0].ItemId = "ammo.9mm";
            foreach (var seconds in new[] { float.NaN, 0f, -1f, float.PositiveInfinity })
            {
                bell.Steps[2].Seconds = seconds;
                Assert.That(MissionEdits.Problems(bell, items), Is.Not.Empty, $"{seconds} seconds");
            }
        }

        [Test]
        public void AMap_HasThePlacesOfAllMissions_OrNone()
        {
            Assert.That(MissionEdits.MapProblems(_world.Catalog, new string[0]), Is.Empty, "a test map");
            Assert.That(MissionEdits.MapProblems(_world.Catalog, new[] { "B1", "B2", "B3", "F1", "F2", "F3", "F4" }).Single(), Does.Contain("X1"));
        }

        [Test]
        public void TheEditor_MovesAndRemoves()
        {
            var bell = _world.Catalog.Missions[Bell];
            var hash = bell.ComputeHash();
            Assert.That(MissionEdits.MoveStep(bell, 0, -1), Is.False);
            Assert.That(MissionEdits.MoveStep(bell, 0, 1));
            Assert.That(bell.Steps.Select(s => s.StationId), Is.EqualTo(new[] { "B2", "B1", "B3" }));
            Assert.That(bell.ComputeHash(), Is.Not.EqualTo(hash));
            MissionEdits.RemoveStep(bell, 1);
            MissionEdits.AddStep(bell);
            Assert.That(bell.Steps.Length, Is.EqualTo(3));
            Assert.That(bell.Steps[1].StationId, Is.EqualTo("B3"));
            Assert.That(MissionEdits.AddReward(bell, "ammo.9mm"), Is.False);
            Assert.That(MissionEdits.AddReward(bell, "helmet.combat"));
            MissionEdits.RemoveReward(bell, 0);
            Assert.That(bell.Rewards.Single().ItemId, Is.EqualTo("helmet.combat"));
        }

        [Test]
        public void TheEditorWindow_ShowsAMission_InPlainWords()
        {
            var window = ScriptableObject.CreateInstance<MissionEditorWindow>();
            try
            {
                typeof(MissionEditorWindow).GetMethod("CreateGUI", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, null);
                var mission = MissionEdits.LoadCatalog().Missions[0];
                var texts = window.rootVisualElement.Query<TextField>().ToList().Select(f => f.value).ToArray();
                Assert.That(texts, Does.Contain(mission.Title));
                foreach (var step in mission.Steps)
                {
                    Assert.That(texts, Does.Contain(step.Text));
                }

                Assert.That(window.rootVisualElement.Query<IntegerField>().ToList().Count, Is.EqualTo(mission.Rewards.Length + 1 + mission.Steps.Length),
                    "the crate, the waiting time, and the guards of every step");
                var words = window.rootVisualElement.Query<Label>().ToList().Select(l => l.text ?? string.Empty).ToArray();
                Assert.That(words, Has.Some.Contains("This mission works."));
                Assert.That(words, Has.None.Contains("ammo."), "names, never ids");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(window);
            }
        }

        [Test]
        public void TheOptions_AreRead()
        {
            var options = MissionLaunchOptions.Parse(new[] { "-missionWait", "20", "-botMission", "T03" });
            Assert.That((options.WaitSeconds, options.BotMission, options.Off), Is.EqualTo((20f, "T03", false)));
            options = MissionLaunchOptions.Parse(new[] { "-missions", "off", "-missionWait", "soon" });
            Assert.That((options.WaitSeconds, options.Off), Is.EqualTo((-1f, true)));
        }
    }
}
