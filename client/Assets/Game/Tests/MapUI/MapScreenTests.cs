using System;
using System.Text.RegularExpressions;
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
