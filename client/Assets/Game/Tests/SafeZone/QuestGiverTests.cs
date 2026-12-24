using System.Collections.Generic;
using System.Linq;
using Game.Missions;
using Game.Player;
using Game.SafeZone;
using Game.SafeZone.UI;
using Game.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Tests.SafeZone
{
    /// <summary>The quest giver (ADR 020 Z7): its list, following a mission, and what the mission panel then shows.</summary>
    public sealed class QuestGiverTests
    {
        private readonly List<Object> _created = new List<Object>();
        private ClientMissions _missions;
        private QuestGiverScreen _screen;
        private Transform _over;

        [SetUp]
        public void SetUp()
        {
            GameScreens.Close(GameScreens.Current, false);
            _missions = new ClientMissions();
            _missions.Begin(Places(2, 1));
            var hud = New("HUD", typeof(RectTransform), typeof(Canvas));
            _over = New("Over", typeof(RectTransform)).transform;
            _over.SetParent(hud.transform, false);
            _screen = new QuestGiverScreen(_missions);
            _screen.Build(new HudContext { Over = (RectTransform)_over, Font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf") });
        }

        [TearDown]
        public void TearDown()
        {
            _screen.Dispose();
            foreach (var o in _created)
            {
                Object.DestroyImmediate(o);
            }

            _created.Clear();
            PlayerInputSampler.SetScreen(this, false);
        }

        private GameObject New(string name, params System.Type[] parts)
        {
            var go = new GameObject(name, parts);
            _created.Add(go);
            return go;
        }

        /// <summary>Missions whose places are all 100 m apart; of the last ones the map has no places.</summary>
        private MissionPlaces Places(int here, int elsewhere)
        {
            var catalog = ScriptableObject.CreateInstance<MissionCatalog>();
            _created.Add(catalog);
            catalog.Missions = Enumerable.Range(0, here + elsewhere).Select(i =>
            {
                var mission = ScriptableObject.CreateInstance<MissionDefinition>();
                _created.Add(mission);
                (mission.Id, mission.Title, mission.Place) = ("mission." + i, "Mission " + i, "Town " + i);
                mission.Steps = new[] { new MissionStep { StationId = i + "-1", Text = "Find it" }, new MissionStep { StationId = i + "-2", Text = "Bring it" } };
                return mission;
            }).ToArray();
            return new MissionPlaces(catalog, Enumerable.Range(0, here).SelectMany(i => new[]
            {
                (Id: i + "-1", At: new Vector3(i * 100f, 0f, 0f)), (Id: i + "-2", At: new Vector3(i * 100f, 0f, 50f)),
            }).ToDictionary(s => s.Id, s => s.At));
        }

        private QuestGiver Giver(Vector3 at)
        {
            var giver = New("Giver").AddComponent<QuestGiver>();
            giver.Name = "Marta";
            giver.transform.position = at;
            return giver;
        }

        private void Hear(params MissionState[] states)
        {
            var message = new MissionMessage();
            message.States.AddRange(states);
            _missions.Apply(message, 0f);
        }

        private string[] Texts(string name) => _over.GetComponentsInChildren<Text>().Where(t => t.name == name).Select(t => t.text).ToArray();

        [Test]
        public void TheList_HasTheMissionsOfThisMap_AndHowFarThePlayerIs()
        {
            Hear(new MissionState { Mission = 0, Step = 1 }, new MissionState { Mission = 1, WaitSeconds = 45 });
            _screen.Open(Giver(Vector3.zero), 0f);
            Assert.That(_screen.IsOpen && PlayerInputSampler.ScreenOpen);
            Assert.That(Texts("Name"), Is.EqualTo(new[] { "Marta" }));
            Assert.That(Texts("Title"), Is.EqualTo(new[] { "Mission 0   (Town 0)", "Mission 1   (Town 1)" }), "not the one this map has no places for");
            Assert.That(Texts("State"), Is.EqualTo(new[] { "Started.  2 / 2   Bring it", "Done. You can do it again in 45 seconds" }));
            _screen.Choose(1);
            Assert.That(_missions.Tracked, Is.EqualTo(-1), "nothing to follow while it waits");
            Hear(new MissionState { Mission = 0, Step = 0 });
            _screen.Refresh(50f);
            Assert.That(Texts("State"), Is.EqualTo(new[] { "2 steps.  First: Find it", "2 steps.  First: Find it" }));
            GameScreens.Close(_screen, false);
            Assert.That(Texts("Name"), Is.Empty, "hidden");
            Assert.That(PlayerInputSampler.ScreenOpen, Is.False);
        }

        [Test]
        public void AWait_RunsOnTheClockOfTheFrame_WhichAHiddenTabDoesNotStop()
        {
            _missions.Begin(Places(1, 0));
            var message = new MissionMessage();
            message.States.Add(new MissionState { Mission = 0, WaitSeconds = 600 });
            _missions.Apply(message, 100f);
            _screen.Open(Giver(Vector3.zero), 100f);
            Assert.That(Texts("State"), Is.EqualTo(new[] { MissionWords.Wait(600) }));
            _screen.Update(new HudFrame(null, null, true, true, 500f)); // the tab was hidden for long
            Assert.That(Texts("State"), Is.EqualTo(new[] { MissionWords.Wait(200) }));
            _screen.Update(new HudFrame(null, null, true, true, 701f));
            Assert.That(Texts("State")[0], Does.Not.StartWith("Done."));
        }

        [Test]
        public void ManyMissions_HavePages_AndNoneSaysSo()
        {
            _missions.Begin(Places(QuestGiverScreen.RowsPerPage + 2, 0));
            _screen.Open(Giver(Vector3.zero), 0f);
            Assert.That(Texts("Title"), Has.Length.EqualTo(QuestGiverScreen.RowsPerPage));
            _screen.NextPage();
            _screen.Refresh(0f);
            Assert.That(Texts("Title"), Is.EqualTo(new[] { "Mission 8   (Town 8)", "Mission 9   (Town 9)" }));
            _screen.Choose(1);
            Assert.That(_missions.Tracked, Is.EqualTo(9));
            _screen.NextPage();
            _screen.Refresh(0f);
            Assert.That(_screen.Page, Is.Zero);

            _missions.Begin(null);
            _screen.Refresh(0f);
            Assert.That(Texts("Title"), Is.Empty);
            Assert.That(Texts("Says"), Is.EqualTo(new[] { QuestWords.Nothing }));
            _screen.Choose(0);
            Assert.That(_missions.Tracked, Is.EqualTo(-1));
        }

        /// <summary>
        /// The panel is on a screen 1080 high, and no text of the owner's runs into its neighbour, at any step. The labels do not
        /// cut anything off, so only their widths tell.
        /// </summary>
        [Test]
        public void AllMissionsOfTheGame_FitIntoTheRows()
        {
            var catalog = MissionCatalog.Load();
            _missions.Begin(new MissionPlaces(catalog, catalog.Missions.SelectMany(m => m.Steps).ToDictionary(s => s.StationId, _ => Vector3.zero)));
            var map = New("Map of the test").AddComponent<Game.Net.MapInfo>();
            map.Zones = new[] { new Game.Net.MapZone { Id = "z", Radius = 40f, Tier = 5 } }; // the longest word for a risk
            Game.Net.MapInfo.Active = map;
            try
            {
                var tooWide = new List<string>();
                var seen = new HashSet<string>();
                for (var step = 0; step < catalog.Missions.Max(m => m.Steps.Length); step++)
                {
                    Hear(catalog.Missions.Select((m, i) => new MissionState { Mission = (byte)i, Step = (byte)Mathf.Min(step, m.Steps.Length - 1) }).ToArray());
                    _screen.Open(Giver(Vector3.zero), 0f);
                    var panel = (RectTransform)_over.GetComponentsInChildren<Transform>().Single(t => t.name == "Panel");
                    Assert.That(panel.rect.height, Is.LessThan(1040f));
                    do
                    {
                        foreach (var row in panel.Cast<Transform>().Where(t => t.name == "Mission" && t.gameObject.activeSelf))
                        {
                            Text Part(string name) => row.Find(name).GetComponent<Text>();
                            Check(Part("Title"), Part("Risk").preferredWidth + 20f);
                            Check(Part("State"), 0f);
                        }

                        _screen.NextPage();
                        _screen.Refresh(0f);
                    }
                    while (_screen.Page > 0);
                }

                Assert.That(seen, Has.Count.EqualTo(catalog.Missions.Length + catalog.Missions.Sum(m => m.Steps.Length)));
                Assert.That(tooWide, Is.Empty, string.Join("\n", tooWide));

                void Check(Text label, float beside)
                {
                    seen.Add(label.text);
                    if (label.preferredWidth + beside > label.rectTransform.rect.width)
                    {
                        tooWide.Add($"{label.text}: {label.preferredWidth:0} + {beside:0} in {label.rectTransform.rect.width:0}");
                    }
                }
            }
            finally
            {
                Game.Net.MapInfo.Active = null;
            }
        }

        [Test]
        public void TheEasyOnes_ComeFirst_AndTheRiskIsSaid()
        {
            var map = New("Map of the test").AddComponent<Game.Net.MapInfo>();
            map.Zones = Enumerable.Range(0, 6).Select(i => new Game.Net.MapZone
            {
                Id = "z" + i, Centre = new Vector3(i * 100f, 0f, 25f), Radius = 40f, Tier = i < 5 ? 5 - i : 2,
            }).ToArray();
            Game.Net.MapInfo.Active = map;
            try
            {
                _missions.Begin(Places(QuestGiverScreen.RowsPerPage + 1, 0)); // from number 6 on nobody knows the risk
                _screen.Open(Giver(Vector3.zero), 0f);
                Assert.That(Texts("Title").Take(6).Select(t => t.Substring(0, 9)), Is.EqualTo(new[] { "Mission 4", "Mission 3", "Mission 5", "Mission 2", "Mission 1", "Mission 0" }));
                Assert.That(Texts("Risk")[0], Is.EqualTo("RISK 1   LOW"));
                Assert.That(Texts("Text"), Does.Contain("More   (1 / 2)"));
                _screen.Choose(0);
                Assert.That(_missions.Tracked, Is.EqualTo(4), "the row, not the number in the catalog");
            }
            finally
            {
                Game.Net.MapInfo.Active = null;
            }
        }

        [Test]
        public void TheFollowedMission_IsTheOneOnTheScreen()
        {
            var far = new Vector3(0f, 0f, 1000f);
            Assert.That(MissionChoice.Find(_missions, far), Is.EqualTo(-1));
            _screen.Open(Giver(Vector3.zero), 0f);
            _screen.Choose(1);
            _screen.Refresh(0f);
            Assert.That(Texts("Text").Take(2), Is.EqualTo(new[] { QuestWords.Follow, QuestWords.StopFollowing }));
            Assert.That(MissionChoice.Find(_missions, far), Is.EqualTo(1));
            Hear(new MissionState { Mission = 0, Step = 1 });
            _missions.Track(1);
            Assert.That(MissionChoice.Find(_missions, Vector3.zero), Is.EqualTo(1), "also before a nearer one that is started");
            Hear(new MissionState { Mission = 0, Step = 1, Runs = true });
            Assert.That(MissionChoice.Find(_missions, Vector3.zero), Is.EqualTo(0), "but not before the one whose bar fills up");
            Hear(new MissionState { Mission = 0, Step = 1 });

            _screen.Refresh(0f);
            _screen.Choose(1);
            Assert.That(_missions.Tracked, Is.EqualTo(-1), "once more: no longer");
            Assert.That(MissionChoice.Find(_missions, Vector3.zero), Is.Zero);

            _missions.Track(1);
            Hear(new MissionState { Mission = 1, IsFinished = true, WaitSeconds = 60 });
            Assert.That(_missions.Tracked, Is.EqualTo(-1), "done");
            _missions.Track(1);
            Hear(new MissionState { Mission = 0, Step = 0 });
            Assert.That(_missions.Tracked, Is.EqualTo(1));
            Hear(new MissionState { Mission = 0, Step = 1 });
            Assert.That(_missions.Tracked, Is.EqualTo(1), "a step of the party");
            Hear(new MissionState { Mission = 0, Step = 0 });
            Hear(new MissionState { Mission = 0, Step = 0, Runs = true });
            Hear(new MissionState { Mission = 0, Step = 1 });
            Assert.That(_missions.Tracked, Is.Zero, "the player has turned to another one");
            Hear(new MissionState { Mission = 1, IsFinished = true, WaitSeconds = 60 });
            Assert.That(_missions.Tracked, Is.Zero);
            _missions.Track(2);
            Assert.That(_missions.Tracked, Is.EqualTo(-1), "not on this map");
            _missions.Track(0);
            _missions.Clear();
            Assert.That(_missions.Tracked, Is.EqualTo(-1), "another connection");
        }

        [Test]
        public void TheNearestOne_IsOffered()
        {
            Assert.That(QuestWords.Prompt("Marta"), Is.EqualTo("[F]  Talk to Marta"));
            Assert.That(_screen.TryOffer(new HudFrame(null, null, true, true, 0f), out _, out _), Is.False, "no body");
            var all = new[] { Giver(new Vector3(2f, 0f, 0f)), Giver(new Vector3(0f, 0f, 1.5f)), Giver(new Vector3(0f, 5f, 0f)) };
            Assert.That(QuestGiverScreen.Nearest(all, Vector3.zero, out var metres), Is.SameAs(all[1]));
            Assert.That(metres, Is.EqualTo(1.5f));
            Assert.That(QuestGiverScreen.Nearest(all, new Vector3(0f, 5f, 0f), out _), Is.SameAs(all[2]), "another floor");
            Assert.That(QuestGiverScreen.Nearest(all, new Vector3(9f, 0f, 0f), out _), Is.Null);
        }
    }
}
