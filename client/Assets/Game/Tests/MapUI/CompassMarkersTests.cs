using System.Collections.Generic;
using Game.Missions;
using Game.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Is = NUnit.Framework.Is;

namespace Game.MapUI.Tests
{
    public sealed class CompassMarkersTests
    {
        private MapFixture _world;
        private CompassMarkers _compass;

        [SetUp]
        public void SetUp()
        {
            _world = new MapFixture();
            _world.Put(Vector3.zero);
            _compass = new CompassMarkers(new MapSkin(null));
            _compass.Build(_world.Context);
        }

        [TearDown]
        public void TearDown() => _world.Dispose();

        [Test]
        public void AMarker_StandsWhereItIs_AndSaysHowFar()
        {
            _world.Markers.Add(new Vector3(0f, 0f, 100f));
            _world.Markers.Add(new Vector3(-40f, 0f, 40f));
            _world.Markers.Add(new Vector3(5f, 0f, -300f));
            _compass.Update(_world.Frame());
            Assert.That(_compass.Shown, Is.EqualTo(3));
            Assert.That(_compass.Read(0).At.x, Is.EqualTo(-180f).Within(0.1f), "45 degrees to the left, 4 units each");
            Assert.That(_compass.Read(0).Text, Is.EqualTo("57 m"));
            Assert.That(_compass.Read(1).At.x, Is.Zero.Within(0.01f));
            Assert.That(_compass.Read(1).Text, Is.EqualTo("100 m"));
            Assert.That(_compass.Read(2).Edge, Is.EqualTo(1), "behind, a little to the right");
        }

        [Test]
        public void TheDirection_IsTheCameras_AndTheDistanceTheFeets()
        {
            _world.Markers.Add(new Vector3(0f, 0f, 10f));
            _world.Camera.SetPositionAndRotation(new Vector3(3f, 2f, -4f), Quaternion.Euler(0f, Mathf.Atan2(-3f, 14f) * Mathf.Rad2Deg, 0f));
            _compass.Update(_world.Frame());
            Assert.That(_compass.Read(0).At.x, Is.Zero.Within(0.05f), "in the middle of the picture");
            Assert.That(_compass.Read(0).Text, Is.EqualTo("10 m"));
        }

        [Test]
        public void OnlyTheNearestEight_AndNoTextOnAnother()
        {
            for (var i = 12; i > 0; i--)
            {
                _world.Markers.Add(new Vector3(0f, 0f, i * 10f));
            }

            _world.Markers.Add(new Vector3(0f, 0f, 1f), onCompass: false);
            _compass.Update(_world.Frame());
            Assert.That(_compass.Shown, Is.EqualTo(CompassMarkers.Most));
            Assert.That(_compass.Read(0).Text, Is.EqualTo("10 m"));
            for (var i = 1; i < CompassMarkers.Most; i++)
            {
                Assert.That(_compass.Read(i).Text, Is.Empty);
            }
        }

        [Test]
        public void ItHangsOnTheHudsOwnCompass_WhenThereIsOne()
        {
            var area = HudBuilder.Rect("Strip", _world.Context.Under, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            CompassStrip.Current = new CompassStrip { Area = area, UnitsPerDegree = 2f, HalfWidth = 100f };
            _world.Markers.Add(new Vector3(100f, 0f, 100f));
            _compass.Update(_world.Frame());
            Assert.That(_compass.Read(0).At.x, Is.EqualTo(90f).Within(0.1f));
            Assert.That(area.childCount, Is.EqualTo(CompassMarkers.Most));
            Assert.That(_world.Find("Compass"), Is.Null, "no second compass");
        }

        [Test]
        public void WithoutAPlayer_ThereIsNothing()
        {
            _world.Markers.Add(Vector3.one);
            _compass.Update(_world.Frame());
            Assert.That(_world.Find("Compass").gameObject.activeSelf);
            _world.HasMotor = false;
            _compass.Update(_world.Frame());
            Assert.That(_world.Find("Compass").gameObject.activeSelf, Is.False);
        }

        [Test]
        public void Turning_MakesNoGarbage()
        {
            for (var i = 0; i < 10; i++)
            {
                _world.Markers.Add(new Vector3(i * 30f, 0f, 90f - i * 20f));
            }

            void Turn()
            {
                for (var yaw = 0f; yaw < 360f; yaw += 15f)
                {
                    _world.Put(Vector3.right * (yaw * 0.1f), yaw);
                    _compass.Update(_world.Frame());
                }
            }

            Turn();
            Assert.That(Turn, ConstraintExtensions.AllocatingGCMemory(Is.Not));
        }

        [Test]
        public void Missions_OneOnTheCompass_AllOnTheMap_AndNoneThatIsDone()
        {
            var catalog = ScriptableObject.CreateInstance<MissionCatalog>();
            catalog.Missions = new[] { Mission("A"), Mission("B") };
            var places = new Dictionary<string, Vector3> { ["A"] = new Vector3(10f, 0f, 0f), ["B"] = new Vector3(500f, 0f, 0f) };
            _world.Missions.Begin(new MissionPlaces(catalog, places));
            var source = new MissionMarkers(_world.Missions);
            source.Build(_world.Context);
            var found = new List<HudMarker>();

            HudMarkers.Collect(found);
            Assert.That(found, Is.Empty, "not in the game yet");

            source.Update(_world.Frame());
            HudMarkers.Collect(found);
            Assert.That(found.Count, Is.EqualTo(2));
            Assert.That(found.FindAll(m => m.OnCompass).Count, Is.EqualTo(1));
            Assert.That(found.Find(m => m.OnCompass).Place, Is.EqualTo(places["A"]));
            Assert.That(found.TrueForAll(m => m.OnMap));

            var done = new MissionMessage();
            done.States.Add(new MissionState { Mission = 0, WaitSeconds = 600, IsFinished = true });
            _world.Missions.Apply(done, _world.Now);
            HudMarkers.Collect(found);
            Assert.That(found.Count, Is.EqualTo(1));
            Assert.That(found[0].Label, Is.EqualTo("Mission B"));
            _world.Now += 601f;
            source.Update(_world.Frame());
            HudMarkers.Collect(found);
            Assert.That(found.Count, Is.EqualTo(2), "the wait is over by the clock of the frame, which a hidden tab does not stop");

            source.Dispose();
            HudMarkers.Collect(found);
            Assert.That(found, Is.Empty);
        }

        private static MissionDefinition Mission(string station)
        {
            var mission = ScriptableObject.CreateInstance<MissionDefinition>();
            (mission.Id, mission.Title, mission.Place) = ("mission." + station, "Mission " + station, "Somewhere");
            mission.Steps = new[] { new MissionStep { StationId = station, Text = "Do it", Seconds = 1f, RadiusM = 2f } };
            return mission;
        }
    }
}
