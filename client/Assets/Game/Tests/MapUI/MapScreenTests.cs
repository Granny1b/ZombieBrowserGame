using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Missions;
using Game.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using UnityEngine.UI;
using Input = Game.MapUI.MapScreen.Input;
using Is = NUnit.Framework.Is;

namespace Game.MapUI.Tests
{
    public sealed class MapScreenTests
    {
        private sealed class Teleport : IMapAction
        {
            public bool Offered = true, Throws;
            public Vector2 Went = new Vector2(float.NaN, 0f);
            public string Label => "Teleport here";
            public bool IsOffered => Offered;

            public void Run(float x, float z)
            {
                Went = new Vector2(x, z);
                if (Throws)
                {
                    throw new InvalidOperationException("no");
                }
            }
        }

        private sealed class OtherScreen : IGameScreen
        {
            public void OnClosed()
            {
            }
        }

        private MapFixture _world;
        private MapScreen _screen;

        [SetUp]
        public void SetUp()
        {
            _world = new MapFixture();
            _world.Put(new Vector3(120f, 0f, 60f), 30f);
            _screen = _world.Screen();
        }

        [TearDown]
        public void TearDown() => _world.Dispose();

        private void Step(Input input = default) => _screen.Step(_world.Frame(), input);

        private void Open()
        {
            Step(new Input { Toggle = true });
            Assert.That(_screen.IsOpen);
        }

        private static Input Mouse(Vector2 at, bool down = false, bool held = false, bool up = false, bool right = false, float wheel = 0f) =>
            new Input { HasMouse = true, At = at, Down = down, Held = held, Up = up, Right = right, Wheel = wheel };

        private void Click(Vector2 at)
        {
            Step(Mouse(at, down: true, held: true));
            Step(Mouse(at, up: true));
        }

        /// <summary>Where a place of the world is on the screen.</summary>
        private Vector2 At(float x, float z)
        {
            var uv = new MapArea(Vector2.zero, 1000f).ToUv(new Vector3(x, 0f, z));
            return _world.Find("Chart").TransformPoint(_screen.View.ToView(uv));
        }

        private Vector2 Button(string text)
        {
            foreach (var label in _world.Find("Map").GetComponentsInChildren<Text>())
            {
                if (label.text == text && label.transform.parent.name == "Button")
                {
                    var rect = (RectTransform)label.transform.parent;
                    return rect.TransformPoint(rect.rect.center);
                }
            }

            throw new InvalidOperationException("no button " + text);
        }

        private Vector2 Centre => _world.Find("Chart").position;

        private string Shown(string name) => _world.Find(name).GetComponent<Text>().text;

        [Test]
        public void M_OpensAndCloses_AndOnlyWhenTheKeysAreFree()
        {
            _world.KeysAreFree = false;
            Step(new Input { Toggle = true });
            Assert.That(_screen.IsOpen, Is.False, "somebody types, or another screen was open");
            Assert.That(_world.Find("Map"), Is.Null, "nothing is built before it is needed");

            _world.KeysAreFree = true;
            Open();
            Assert.That(_world.Find("Map").gameObject.activeSelf);
            Step(new Input { Toggle = true });
            Assert.That(_screen.IsOpen, Is.False);
            Assert.That(_world.Find("Map").gameObject.activeSelf, Is.False);
            Open();
            Step(new Input { Escape = true });
            Assert.That(_screen.IsOpen, Is.False);
        }

        [Test]
        public void ItCloses_WhenThePlayerIsGone_AndWhenAnotherScreenOpens()
        {
            Open();
            _world.HasMotor = false;
            Step();
            Assert.That(_screen.IsOpen, Is.False);

            _world.HasMotor = true;
            Open();
            var other = new OtherScreen();
            GameScreens.Open(other);
            Assert.That(_world.Find("Map").gameObject.activeSelf, Is.False);
            Step(new Input { Toggle = true, Escape = true });
            Assert.That(GameScreens.Current, Is.SameAs(other), "its keys are not ours");
        }

        [Test]
        public void You_AreWhereYouAre_AndLookWhereTheCameraLooks()
        {
            Open();
            var you = _world.Find("You");
            Assert.That(Vector2.Distance(you.position, At(120f, 60f)), Is.LessThan(0.2f));
            var look = new Vector3(Mathf.Sin(30f * Mathf.Deg2Rad), Mathf.Cos(30f * Mathf.Deg2Rad));
            Assert.That(Vector3.Angle(you.up, look), Is.LessThan(0.1f), "30 degrees is right of north");
        }

        [Test]
        public void EveryPlace_HasAPinWithItsName_AndASafeOneItsRealSize()
        {
            Open();
            var names = string.Join("|", Array.ConvertAll(_world.Find("Names").GetComponentsInChildren<Text>(true), t => t.text));
            Assert.That(names, Is.EqualTo("Old Town|Zone camp|Zone fort"), "a zone without a line keeps its own name");
            var ring = (RectTransform)_world.Find("Ring");
            Assert.That(ring.sizeDelta.x, Is.EqualTo(94.6f).Within(0.5f), "100 m across on a map of 1000 m");
        }

        [Test]
        public void TheWheel_ZoomsAtThePointer_AndTheMapStopsFollowing()
        {
            Open();
            var at = At(-300f, 200f);
            Step(Mouse(at, wheel: 1f));
            Assert.That(_screen.View.Zoom, Is.GreaterThan(1.2f));
            Assert.That(Vector2.Distance(At(-300f, 200f), at), Is.LessThan(0.5f));
            Assert.That(_screen.Follows, Is.False);
            for (var i = 0; i < 30; i++)
            {
                Step(Mouse(at, wheel: 1f));
            }

            Assert.That(_screen.View.Zoom, Is.EqualTo(MapCamera.MaxZoom));
        }

        [Test]
        public void Dragging_Moves_AndToMeComesBack()
        {
            Open();
            for (var i = 0; i < 4; i++)
            {
                Click(Button("+"));
            }

            Assert.That(_screen.Follows);
            Assert.That(Vector2.Distance(At(120f, 60f), Centre), Is.LessThan(1f), "the player is in the middle");

            Step(Mouse(Centre, down: true, held: true));
            Step(Mouse(Centre + new Vector2(2f, 0f), held: true));
            Assert.That(_screen.Follows, "two pixels are no drag");
            Step(Mouse(Centre + new Vector2(90f, -40f), held: true));
            Step(Mouse(Centre + new Vector2(90f, -40f), up: true));
            Assert.That(_screen.Follows, Is.False);
            Assert.That(Vector2.Distance(At(120f, 60f), Centre + new Vector2(90f, -40f)), Is.LessThan(1f));

            _world.Put(new Vector3(-50f, 0f, -20f));
            Click(Button("To me"));
            Assert.That(Vector2.Distance(At(-50f, -20f), Centre), Is.LessThan(1f));
        }

        [Test]
        public void AClickOnAPlace_TellsAboutIt_UntilAClickBesideIt()
        {
            Open();
            var beside = Centre + new Vector2(0f, -300f);
            Step(Mouse(beside));
            Assert.That(Shown("Where"), Does.Contain("You are here"));
            Click(At(350f, 350f));
            Step(Mouse(beside));
            Assert.That(Shown("Where"), Does.Contain("370 m"));
            Click(beside);
            Step(Mouse(beside));
            Assert.That(Shown("Where"), Does.Contain("You are here"));
        }

        [Test]
        public void TheCross_ClosesIt_WhenTheButtonGoesDown()
        {
            Open();
            var cross = Button("X");
            Step(Mouse(cross, down: true, held: true));
            Assert.That(_screen.IsOpen, Is.False, "the button coming up is when a browser takes the mouse back");
            Step(Mouse(cross, up: true));
            Open();
            Step(Mouse(cross));
            Assert.That(_screen.IsOpen, "nothing is left of the click");
        }

        [Test]
        public void WhereZonesOverlap_TheSafeOneCounts_ThenTheHighestRisk()
        {
            _world.Map.Zones = new[]
            {
                MapFixture.Zone("low", 0f, 0f, 2), MapFixture.Zone("high", 10f, 0f, 4), MapFixture.Zone("more", 400f, 0f, 1),
                MapFixture.Zone("risky", 400f, 10f, 5), MapFixture.Zone("haven", 410f, 0f, 0, true),
            };
            _world.Put(Vector3.zero);
            Open();
            var risk = _world.Find("Panel").Find("Risk").GetComponent<Text>();
            Assert.That(risk.text, Does.Contain("RISK 4"));
            _world.Put(new Vector3(400f, 0f, 0f));
            Step();
            Assert.That(risk.text, Does.Contain("SAFE"));
        }

        [Test]
        public void TheWholeMap_GoesOnFollowing_WhenThereIsNothingToMove()
        {
            Open();
            Step(Mouse(Centre, wheel: -1f));
            Step(Mouse(Centre, down: true, held: true));
            Step(Mouse(Centre + new Vector2(60f, 0f), held: true));
            Step(Mouse(Centre + new Vector2(60f, 0f), up: true));
            Assert.That(_screen.Follows);
        }

        [Test]
        public void ClosedInTheMiddleOfADrag_ItOpensAgainWithoutIt()
        {
            Open();
            Click(Button("+"));
            Step(Mouse(Centre, down: true, held: true));
            Step(Mouse(Centre + new Vector2(50f, 0f), held: true));
            Step(new Input { Toggle = true });
            Open();
            Assert.That(_screen.View.Zoom, Is.GreaterThan(1.2f), "the last zoom stays");
            Step(Mouse(Centre + new Vector2(200f, 0f), held: true));
            Assert.That(_screen.Follows);
        }

        [Test]
        public void AnotherMap_IsDrawnAnew()
        {
            Open();
            Step(new Input { Toggle = true });
            var other = new GameObject("Another map").AddComponent<Net.MapInfo>();
            try
            {
                other.MapId = "other";
                other.Zones = new[] { MapFixture.Zone("harbour", 0f, 0f, 1) };
                Net.MapInfo.Active = other;
                Open();
                var names = Array.ConvertAll(_world.Find("Map").GetComponentsInChildren<Text>(), t => t.text);
                Assert.That(names, Does.Contain("Zone harbour"));
            }
            finally
            {
                Net.MapInfo.Active = null;
                UnityEngine.Object.DestroyImmediate(other.gameObject);
            }
        }

        // ---- the list of missions (ADR 029) ----

        /// <summary>One mission every 60 m from west to east; the first two lie in the fort (risk 5) and the town (risk 3).</summary>
        private void BeginMissions(int count, params Vector3[] atTown)
        {
            var catalog = ScriptableObject.CreateInstance<MissionCatalog>();
            catalog.Missions = new MissionDefinition[count];
            var places = new Dictionary<string, Vector3>();
            for (var i = 0; i < count; i++)
            {
                var mission = catalog.Missions[i] = ScriptableObject.CreateInstance<MissionDefinition>();
                (mission.Id, mission.Title, mission.Place) = ("mission." + i, "Mission " + i, "Place " + i);
                mission.Steps = new[] { new MissionStep { StationId = i + "a", Text = "Find it" }, new MissionStep { StationId = i + "b", Text = "Bring it" } };
                places[i + "a"] = i == 0 ? new Vector3(350f, 0f, 350f) : i <= atTown.Length ? atTown[i - 1] : i == 1 ? new Vector3(-300f, 0f, 200f) : new Vector3(-470f + i % 16 * 60f, 0f, -300f - i / 16 * 60f);
                places[i + "b"] = places[i + "a"] + new Vector3(0f, 0f, 20f);
            }

            _world.Missions.Begin(new MissionPlaces(catalog, places));
        }

        private void Hear(params MissionState[] states)
        {
            var message = new MissionMessage();
            message.States.AddRange(states);
            _world.Missions.Apply(message, _world.Now);
        }

        private string[] Rows(string part)
        {
            var texts = new List<string>();
            foreach (var label in _world.Find("Panel").GetComponentsInChildren<Text>())
            {
                if (label.name == part && label.transform.parent.name is "MissionRow" or "Mark")
                {
                    texts.Add(label.text);
                }
            }

            return texts.ToArray();
        }

        private Vector2 Row(string title)
        {
            foreach (var label in _world.Find("Panel").GetComponentsInChildren<Text>())
            {
                if (label.text == title && label.transform.parent.name == "MissionRow")
                {
                    var rect = (RectTransform)label.transform.parent;
                    return rect.TransformPoint(rect.rect.center);
                }
            }

            throw new InvalidOperationException("no row " + title);
        }

        [Test]
        public void TheList_SaysHowRisky_Where_AndHowFarThePlayerIs()
        {
            BeginMissions(3);
            Open();
            Assert.That(Rows("Title"), Is.EqualTo(new[] { "Mission 1", "Mission 0", "Mission 2" }), "the low risk first, the unknown last");
            Assert.That(Rows("Risk"), Is.EqualTo(new[] { "3", "5", "?" }));
            Assert.That(Rows("Step")[0], Is.EqualTo("Place 1 B3   1 / 2   Find it"));
            Assert.That(Rows("Distance")[0], Is.EqualTo("443 m"));
            Hear(new MissionState { Mission = 0, Step = 1 }, new MissionState { Mission = 1, WaitSeconds = 1800, IsFinished = true });
            Step();
            Assert.That(Rows("Title"), Is.EqualTo(new[] { "Mission 0", "Mission 2", "Mission 1" }), "started, open, done");
            Assert.That(Rows("Step")[0], Does.EndWith("2 / 2   Bring it"));
            Assert.That(Rows("Step")[2], Does.EndWith("Again in 30 minutes"));
            Assert.That(Rows("Distance")[2], Is.EqualTo("Done"));
            _world.Now += 1200f;
            Step();
            Assert.That(Rows("Step")[2], Does.EndWith("Again in 10 minutes"), "the clock of the frame, which a hidden tab does not stop");
        }

        /// <summary>A text that is higher than its box is not drawn at all, and nothing says so.</summary>
        [TestCase(1920f)]
        [TestCase(1080f)]
        public void TheList_IsReallyDrawn(float width)
        {
            BeginMissions(12);
            _world.Size(width, 1080f);
            Open();
            if (width < 1500f)
            {
                Click(Button("Missions"));
            }

            Click(Row("Mission 0"));
            var seen = 0;
            foreach (var label in _world.Find("Panel").GetComponentsInChildren<Text>())
            {
                if (label.transform.parent.name is "MissionRow" or "Mark" && label.text.Length > 0)
                {
                    var made = new TextGenerator();
                    made.Populate(label.text, label.GetGenerationSettings(label.rectTransform.rect.size));
                    Assert.That(made.characterCountVisible, Is.GreaterThan(label.text.Length / 2), label.name + ": " + label.text);
                    seen++;
                }
            }

            Assert.That(seen, Is.EqualTo(4 * MapScreen.MissionRows + 1));
        }

        /// <summary>No step is cut off and no title runs into the distance beside it, in the wide panel and in the narrow one.</summary>
        [TestCase(1920f)]
        [TestCase(1620f)]
        [TestCase(1080f)]
        public void AllMissionsOfTheGame_FitIntoTheRows(float width)
        {
            var catalog = MissionCatalog.Load();
            var places = new Dictionary<string, Vector3>();
            var most = 0;
            foreach (var mission in catalog.Missions)
            {
                most = Mathf.Max(most, mission.Steps.Length);
                foreach (var step in mission.Steps)
                {
                    places[step.StationId] = new Vector3(-300f, 0f, 200f);
                }
            }

            _world.Missions.Begin(new MissionPlaces(catalog, places));
            _world.Size(width, 1080f);
            Open();
            if (width < 1500f)
            {
                Click(Button("Missions"));
            }

            var cut = new HashSet<string>();
            var seen = new HashSet<string>();
            for (var page = 0; page < most * (catalog.Missions.Length / MapScreen.MissionRows + 1); page++)
            {
                if (page % (catalog.Missions.Length / MapScreen.MissionRows + 1) == 0)
                {
                    var at = page / (catalog.Missions.Length / MapScreen.MissionRows + 1);
                    Hear(Enumerable.Range(0, catalog.Missions.Length).Select(i => new MissionState
                    {
                        Mission = (byte)i, Step = (byte)Mathf.Min(at, catalog.Missions[i].Steps.Length - 1),
                    }).ToArray());
                    Step();
                }

                foreach (var label in _world.Find("Panel").GetComponentsInChildren<Text>())
                {
                    if (label.transform.parent.name != "MissionRow")
                    {
                        continue;
                    }

                    if (label.name == "Title") // it is never cut off: only its width tells
                    {
                        var room = label.rectTransform.rect.width - DistanceRoom(label);
                        if (label.preferredWidth > room)
                        {
                            cut.Add($"{label.text} ({label.preferredWidth:0} in {room:0})");
                        }

                        seen.Add(label.text);
                    }
                    else if (label.name == "Step")
                    {
                        var made = new TextGenerator();
                        made.Populate(label.text, label.GetGenerationSettings(label.rectTransform.rect.size));
                        if (made.characterCountVisible < label.text.Length || made.lineCount != 1)
                        {
                            cut.Add($"{label.text} ({label.preferredWidth:0} in {label.rectTransform.rect.width:0})");
                        }

                        seen.Add(label.text);
                    }
                }

                Click(Button("More"));
            }

            Assert.That(seen, Has.Count.EqualTo(catalog.Missions.Length + catalog.Missions.Sum(m => m.Steps.Length)));
            Assert.That(cut, Is.Empty, string.Join("\n", cut));

            // The longest distance on the island, with some air.
            float DistanceRoom(Text title)
            {
                var distance = title.transform.parent.Find("Distance").GetComponent<Text>();
                return distance.cachedTextGeneratorForLayout.GetPreferredWidth("1888 m", distance.GetGenerationSettings(Vector2.zero)) / distance.pixelsPerUnit + 20f;
            }
        }

        [Test]
        public void AClickOnAMission_FollowsIt_OnceMoreNoLonger()
        {
            BeginMissions(3);
            Open();
            Click(Row("Mission 0"));
            Assert.That(_world.Missions.Tracked, Is.Zero);
            Assert.That(Rows("Followed"), Is.EqualTo(new[] { "Following" }));
            Click(Row("Mission 2"));
            Assert.That(_world.Missions.Tracked, Is.EqualTo(2));
            Click(Row("Mission 2"));
            Assert.That(_world.Missions.Tracked, Is.EqualTo(-1));
            Assert.That(Rows("Followed"), Is.Empty);
            Assert.That(_screen.IsOpen);

            Hear(new MissionState { Mission = 0, WaitSeconds = 1800, IsFinished = true });
            Step();
            Click(Row("Mission 0"));
            Assert.That(_world.Missions.Tracked, Is.EqualTo(-1), "it has to wait");
        }

        [Test]
        public void ARowThatChangesUnderTheMouse_FollowsNothing()
        {
            BeginMissions(3);
            Open();
            var at = Row("Mission 1");
            Step(Mouse(at, down: true, held: true));
            Hear(new MissionState { Mission = 2, Step = 1 }); // now it is the first one
            Step(Mouse(at, held: true));
            Step(Mouse(at, up: true));
            Assert.That(Row("Mission 2"), Is.EqualTo(at));
            Assert.That(_world.Missions.Tracked, Is.EqualTo(-1));
        }

        [Test]
        public void MoreThanFit_WheelAndButtonShowThem_AndTheMapStaysAsItIs()
        {
            BeginMissions(12);
            Open();
            Assert.That(Rows("Title"), Has.Length.EqualTo(MapScreen.MissionRows));
            Assert.That(Shown("MissionsRange"), Is.EqualTo("1-7 of 12"));
            var list = Row("Mission 0");
            Step(Mouse(list, wheel: -1f));
            Step(Mouse(list));
            Step();
            Assert.That(Shown("MissionsRange"), Is.EqualTo("2-8 of 12"));
            Assert.That(_screen.View.Zoom, Is.EqualTo(1f));
            Click(Button("More"));
            Assert.That(Shown("MissionsRange"), Is.EqualTo("6-12 of 12"));
            Assert.That(Rows("Title")[6], Is.EqualTo("Mission 11"));
            Click(Row("Mission 11"));
            Assert.That(_world.Missions.Tracked, Is.EqualTo(11));
            Click(Button("More"));
            Assert.That(Shown("MissionsRange"), Is.EqualTo("1-7 of 12"));
        }

        [Test]
        public void APlace_ShowsOnlyItsOwnMissions()
        {
            BeginMissions(12);
            Open();
            Click(At(350f, 350f));
            Step(Mouse(Centre + new Vector2(0f, -300f)));
            Assert.That(Rows("Title"), Is.EqualTo(new[] { "Mission 0" }));
            Click(Row("Mission 0"));
            Assert.That(_world.Missions.Tracked, Is.Zero);
            Assert.That(Rows("Title"), Has.Length.EqualTo(1), "the place stays chosen");
        }

        [Test]
        public void ANarrowWindow_LaysTheListOverTheMap()
        {
            BeginMissions(12);
            _world.Size(1080f, 1080f);
            Open();
            var panel = _world.Find("Panel").gameObject;
            Assert.That(panel.activeSelf, Is.False);
            Click(Button("Missions"));
            Assert.That(panel.activeSelf);
            Click(Row("Mission 1"));
            Assert.That(_world.Missions.Tracked, Is.EqualTo(1));
            Assert.That(_screen.Follows, "the map behind it was not clicked");
            foreach (var button in new[] { "X", "+", "-", "To me", "Names", "Missions" })
            {
                Assert.That(RectTransformUtility.RectangleContainsScreenPoint((RectTransform)panel.transform, Button(button), null), Is.False, button);
            }

            Click(Button("Missions"));
            Assert.That(panel.activeSelf, Is.False);
            Click(Button("Missions"));
            Step(new Input { Toggle = true });
            Open();
            Assert.That(panel.activeSelf, Is.False, "the map comes first");
            _world.Size(1920f, 1080f);
            Step();
            Assert.That(panel.activeSelf);
        }

        [Test]
        public void AllSignsFit_AndOnlyTheOneThatMattersIsNamed()
        {
            var count = MissionCatalog.Load().Missions.Length;
            BeginMissions(count);
            _world.Markers.Add(Vector3.zero, onCompass: false, shape: HudMarkerShape.Npc);
            for (var i = 0; i < 3; i++)
            {
                _world.Markers.Add(new Vector3(i * 20f, 0f, 0f), shape: HudMarkerShape.Person);
            }

            var source = new MissionMarkers(_world.Missions);
            source.Build(_world.Context);
            source.Update(_world.Frame());
            Assert.That(count + 4, Is.LessThanOrEqualTo(MapScreen.MostSigns), "raise it before there are more missions");
            _world.Missions.Track(5);
            Open();
            Step();
            Assert.That(Signs(), Is.EqualTo(count + 4));
            Assert.That(Names(), Is.EqualTo("Mission 5|here|here|here|here"), "with a group the legend does not tell who the quest giver is");
            Step(Mouse(Row("Mission 3")));
            Step(Mouse(Row("Mission 3")));
            Assert.That(Names(), Does.Contain("Mission 3").And.Contain("Mission 5"), "where is it?");
            for (var i = 0; i < 4; i++)
            {
                Click(Button("+"));
            }

            Assert.That(Names(), Does.Contain("Mission 7"), "from close by");
            Assert.That(Names().Split('|'), Has.Exactly(4).EqualTo("here"), "the quest giver too");

            int Signs()
            {
                var shown = 0;
                foreach (Transform sign in _world.Find("Signs"))
                {
                    shown += sign.name == "Sign" && sign.gameObject.activeSelf ? 1 : 0;
                }

                return shown;
            }

            string Names()
            {
                var names = new List<string>();
                foreach (var label in _world.Find("Signs").GetComponentsInChildren<Text>())
                {
                    if (label.text.Length > 0)
                    {
                        names.Add(label.text);
                    }
                }

                names.Sort(StringComparer.Ordinal);
                return string.Join("|", names);
            }
        }

        [Test]
        public void AMissionAtAPlace_SitsAtTheCornerOfItsSign_AndHidesNeitherSignNorName()
        {
            BeginMissions(4, new Vector3(-300f, 0f, 200f), new Vector3(-290f, 0f, 205f));
            var source = new MissionMarkers(_world.Missions);
            source.Build(_world.Context);
            _world.Missions.Track(3);
            source.Update(_world.Frame());
            Open();
            Step();
            var signs = SignPlaces();
            Assert.That(signs, Has.Count.EqualTo(4));
            var names = _world.Find("Names");
            var pins = _world.Find("Pins");
            foreach (var (mission, zone) in new[] { (0, 2), (1, 0) })
            {
                var pin = ((RectTransform)pins.GetChild(zone)).anchoredPosition;
                var name = ((RectTransform)names.GetChild(zone)).anchoredPosition;
                Assert.That((signs[mission] - pin).magnitude, Is.InRange(24f, 30f));
                Assert.That((signs[mission].y - pin.y) * (name.y - pin.y), Is.Negative, "on the other side than the name");
            }

            Assert.That((signs[2] - signs[1]).magnitude, Is.GreaterThan(35f), "two at one place: the other corner");
            var far = At(-470f + 3 * 60f, -300f) - Centre;
            Assert.That((signs[3] - far).magnitude, Is.LessThan(0.5f), "away from every place it is where it is");
        }

        /// <summary>At Western pasture a mission of the next place comes first in the catalog, 22 units away (review of ADR 033).</summary>
        [TestCase(23f, -1)]
        [TestCase(34f, 0)]
        public void TheNearestMission_GetsTheCorner_WhateverTheOrder(float metres, int cornerOfTheOther)
        {
            BeginMissions(3, new Vector3(-300f + metres, 0f, 200f), new Vector3(-298f, 0f, 200f));
            var source = new MissionMarkers(_world.Missions);
            source.Build(_world.Context);
            source.Update(_world.Frame());
            Open();
            Step();
            var pin = ((RectTransform)_world.Find("Pins").GetChild(0)).anchoredPosition;
            var signs = SignPlaces(); // in the order of the catalog
            Assert.That(signs[2].x - pin.x, Is.EqualTo(20f).Within(0.5f), "the nearest");
            Assert.That(Mathf.Abs(signs[2].y - pin.y), Is.EqualTo(16f).Within(0.5f));
            Assert.That(signs[1].x - pin.x, Is.EqualTo(cornerOfTheOther < 0 ? -20f : metres * _screen.View.Scale / 1000f).Within(0.5f));
        }

        private List<Vector2> SignPlaces()
        {
            var signs = new List<Vector2>();
            foreach (RectTransform sign in _world.Find("Signs"))
            {
                if (sign.name == "Sign" && sign.gameObject.activeSelf)
                {
                    signs.Add(sign.anchoredPosition);
                }
            }

            return signs;
        }

        [TestCase(1920f, false)]
        [TestCase(1920f, true)]
        [TestCase(1080f, false)]
        public void TheQuestGiversName_IsHiddenOnlyWhereTheLegendTellsWhoItIs(float width, bool inAGroup)
        {
            _world.Markers.Add(Vector3.zero, onCompass: false, shape: HudMarkerShape.Npc);
            if (inAGroup)
            {
                _world.Markers.Add(new Vector3(200f, 0f, 0f), shape: HudMarkerShape.Person);
            }

            _world.Size(width, 1080f);
            Open();
            Step();
            Step();
            var label = _world.Find("Signs").Find("Sign").Find("Label").GetComponent<Text>();
            Assert.That(label.text, Is.EqualTo(width > 1500f && !inAGroup ? string.Empty : "here"));
        }

        [Test]
        public void ANameBesideTheButtons_StandsToTheLeft_SoTheyDoNotCoverIt()
        {
            _world.Markers.Add(new Vector3(-100f, 0f, 300f));
            _world.Markers.Add(new Vector3(400f, 0f, -300f));
            _world.Markers.Add(new Vector3(400f, 0f, 300f));
            Open();
            Step();
            var names = new List<Text>();
            foreach (var label in _world.Find("Signs").GetComponentsInChildren<Text>())
            {
                if (label.text == "here")
                {
                    names.Add(label);
                }
            }

            Assert.That(names, Has.Count.EqualTo(3));
            Assert.That(names[0].rectTransform.anchoredPosition.x, Is.Positive);
            Assert.That(names[1].rectTransform.anchoredPosition.x, Is.Positive, "below the buttons there is nothing in the way");
            Assert.That(names[2].rectTransform.anchoredPosition.x, Is.Negative);
            Assert.That(names[2].alignment, Is.EqualTo(TextAnchor.MiddleRight));
        }

        // ---- the menu ----

        [Test]
        public void RightClick_OffersTheActions_AndRunsTheChosenOneThere()
        {
            var go = new Teleport();
            var hidden = new Teleport { Offered = false };
            MapActions.Register(hidden);
            MapActions.Register(go);
            Open();
            var menu = _world.Find("Menu").gameObject;
            Step(Mouse(At(-200f, 150f), right: true));
            Assert.That(menu.activeSelf);
            Assert.That(float.IsNaN(go.Went.x), "the right click alone does nothing");
            _world.Put(new Vector3(130f, 0f, 60f));
            Click(Button("Teleport here"));
            Assert.That((go.Went - new Vector2(-200f, 150f)).magnitude, Is.LessThan(0.5f));
            Assert.That(float.IsNaN(hidden.Went.x));
            Assert.That(menu.activeSelf, Is.False);
            Assert.That(_screen.IsOpen);
        }

        [Test]
        public void Escape_ClosesTheMenuFirst_AndAClickBesideItToo()
        {
            MapActions.Register(new Teleport());
            Open();
            var menu = _world.Find("Menu").gameObject;
            Step(Mouse(At(0f, 0f), right: true));
            Step(new Input { Escape = true });
            Assert.That(menu.activeSelf, Is.False);
            Assert.That(_screen.IsOpen);

            Step(Mouse(At(450f, -450f), right: true));
            Assert.That(menu.activeSelf);
            var corners = new Vector3[4];
            ((RectTransform)menu.transform).GetWorldCorners(corners);
            Assert.That(corners[0].y, Is.GreaterThan(Centre.y - 474f), "it does not hang out of the map");
            Assert.That(corners[2].x, Is.LessThan(Centre.x + 474f));
            Click(At(-400f, 0f));
            Assert.That(menu.activeSelf, Is.False);
        }

        [Test]
        public void TheMenu_LetsNoClickThrough()
        {
            MapActions.Register(new Teleport());
            Open();
            Click(Button("+"));
            var zoom = _screen.View.Zoom;
            Step(Mouse(Button("X") + new Vector2(-50f, 14f), right: true)); // its head covers the cross
            var menu = _world.Find("Menu").gameObject;
            Assert.That(menu.activeSelf);
            Click(Button("X"));
            Assert.That(_screen.IsOpen, "the head of the menu was clicked");
            Assert.That(menu.activeSelf);
            Assert.That(_screen.View.Zoom, Is.EqualTo(zoom));
        }

        [Test]
        public void WithoutAnAction_RightClickOpensNothing_AndOneThatFailsHurtsNobody()
        {
            Open();
            Step(Mouse(At(0f, 0f), right: true));
            Assert.That(_world.Find("Menu").gameObject.activeSelf, Is.False);
            MapActions.Register(new Teleport { Throws = true });
            Step(Mouse(At(0f, 0f), right: true));
            LogAssert.Expect(LogType.Exception, new Regex("no"));
            Click(Button("Teleport here"));
            Assert.That(_screen.IsOpen);
        }

        // ---- windows, maps and cost ----

        [TestCase(1920f, 1080f, true)]
        [TestCase(1620f, 1080f, true)]
        [TestCase(1440f, 1080f, false)]
        [TestCase(1080f, 1080f, false)]
        [TestCase(2560f, 1080f, true)]
        [TestCase(700f, 1080f, false)]
        public void ItFitsInEveryWindow(float width, float height, bool hasPanel)
        {
            _world.Size(width, height);
            Open();
            Assert.That(_world.Find("Panel").gameObject.activeSelf, Is.EqualTo(hasPanel));
            foreach (var name in hasPanel ? new[] { "Frame", "Panel" } : new[] { "Frame" })
            {
                var corners = new Vector3[4];
                ((RectTransform)_world.Find(name)).GetWorldCorners(corners);
                Assert.That(corners[0].x, Is.GreaterThanOrEqualTo(-width / 2f), name);
                Assert.That(corners[2].x, Is.LessThanOrEqualTo(width / 2f), name);
            }
        }

        [Test]
        public void ANarrowWindow_SaysTheSameBelowTheMap()
        {
            _world.Size(1080f, 1080f);
            Open();
            Assert.That(_world.Find("Tip").gameObject.activeSelf, Is.False);
            Step(Mouse(At(350f, 350f)));
            Assert.That(_world.Find("Tip").gameObject.activeSelf);
            Assert.That(_world.Find("Tip").GetComponentInChildren<Text>().text, Is.EqualTo("Zone fort"));
        }

        [Test]
        public void AMapNobodyKnows_IsAPlainSquareWithAGrid()
        {
            Net.MapInfo.Active = null;
            _world.Put(new Vector3(100f, 0f, 0f));
            Open();
            Assert.That(_world.Find("You").localPosition.x, Is.EqualTo(946f / 4f).Within(0.5f), "400 m wide around zero");
            Assert.That(_world.Find("Picture").GetComponent<RawImage>().texture, Is.Null);
            Step(Mouse(Centre));
        }

        [Test]
        public void AnotherMap_ClosesIt()
        {
            Open();
            Net.MapInfo.Active = null;
            Step();
            Assert.That(_screen.IsOpen, Is.False);
        }

        private bool LegendShows(string text)
        {
            foreach (var label in _world.Find("Map").GetComponentsInChildren<Text>(true)) // hidden rows too
            {
                if (label.text == text && label.transform.parent.name == "Legend")
                {
                    return label.gameObject.activeInHierarchy;
                }
            }

            throw new InvalidOperationException("no legend row " + text);
        }

        [Test]
        public void AQuestGiver_IsNotYourGroup()
        {
            _world.Markers.Add(new Vector3(-50f, 0f, 50f), shape: HudMarkerShape.Npc);
            Open();
            Step();
            Assert.That(LegendShows("Your group"), Is.False);
            Assert.That(LegendShows("Quest giver"), Is.True);
        }

        [Test]
        public void AGroupMember_ShowsYourGroup_InTheGroupsGreen()
        {
            _world.Markers.Add(new Vector3(-50f, 0f, 50f), shape: HudMarkerShape.Npc);
            _world.Markers.Add(new Vector3(50f, 0f, 50f), shape: HudMarkerShape.Person);
            Open();
            Step();
            Assert.That(LegendShows("Your group"), Is.True);
            Assert.That(LegendShows("Quest giver"), Is.False, "one place for both: the group wins");
            Assert.That(MapSkin.SignOf(HudMarkerShape.Npc), Is.EqualTo(MapShapes.Person));
        }

        [Test]
        public void AnOpenMap_MakesNoGarbage_WhileWalking()
        {
            BeginMissions(12);
            _world.Missions.Track(3);
            _world.Markers.Add(new Vector3(50f, 0f, 50f));
            _world.Markers.Add(new Vector3(-50f, 0f, 50f), shape: HudMarkerShape.Person);
            Open();
            Click(Button("+"));
            var centre = Centre; // looking for it makes garbage
            void Walk()
            {
                for (var i = 0; i < 40; i++)
                {
                    _world.Put(new Vector3(120f + i * 0.01f, 0f, 60f), i * 9f);
                    Step(Mouse(centre + Vector2.one * i));
                }
            }

            Walk();
            Assert.That(Walk, ConstraintExtensions.AllocatingGCMemory(Is.Not));
        }
    }
}
