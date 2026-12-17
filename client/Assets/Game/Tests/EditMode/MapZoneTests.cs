using System;
using System.Linq;
using Game.DevTools.Editor;
using Game.Net;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Tests.EditMode
{
    /// <summary>The parts of a map (<see cref="MapZone"/>): where it is safe, how dangerous a place is, and the hash of it all.</summary>
    public sealed class MapZoneTests
    {
        private MapInfo _map;

        [SetUp]
        public void SetUp()
        {
            _map = new GameObject("Map").AddComponent<MapInfo>();
            _map.MapId = "test";
            _map.Zones = new[]
            {
                new MapZone { Id = "camp", Name = "Camp", Centre = new Vector3(10f, 50f, 0f), Radius = 5f, IsSafe = true },
                new MapZone { Id = "farm", Name = "Farm", Centre = new Vector3(0f, 0f, 0f), Radius = 20f, Tier = 2, FirstPoint = 0, PointCount = 3 },
                new MapZone { Id = "fort", Name = "Fort", Centre = new Vector3(0f, 0f, 15f), Radius = 10f, Tier = 5, FirstPoint = 3, PointCount = 2 },
            };
        }

        [TearDown]
        public void TearDown()
        {
            MapInfo.Active = null;
            Object.DestroyImmediate(_map.gameObject);
        }

        [Test]
        public void ASafeZone_IsACircleSeenFromAbove_AndItsEdgeBelongsToIt()
        {
            MapInfo.Active = _map;
            Assert.That(MapInfo.IsSafe(new Vector3(10f, 0f, 0f)), Is.True, "far below its centre");
            Assert.That(MapInfo.IsSafe(new Vector3(15f, 0f, 0f)), Is.True, "the edge");
            Assert.That(MapInfo.IsSafe(new Vector3(15.01f, 0f, 0f)), Is.False);
            Assert.That(MapInfo.IsSafe(new Vector3(13f, 0f, 4f)), Is.True, "the edge, at an angle");
            Assert.That(MapInfo.IsSafe(new Vector3(13.6f, 0f, 3.6f)), Is.False, "the corner of a square would be safe");
            Assert.That(MapInfo.IsSafe(Vector3.zero), Is.False, "another zone");
        }

        [Test]
        public void WithoutAMap_NothingIsSafe()
        {
            MapInfo.Active = null;
            Assert.That(MapInfo.IsSafe(new Vector3(10f, 0f, 0f)), Is.False);
            Assert.That(_map.IsSafeAt(new Vector3(10f, 0f, 0f)), Is.True, "the generator asks a map that is not loaded");
        }

        [Test]
        public void AZoneWithoutARadius_HoldsNothing()
        {
            _map.Zones = new[] { new MapZone { IsSafe = true, Tier = 3 } };
            Assert.That(_map.IsSafeAt(Vector3.zero), Is.False);
            Assert.That(_map.TierAt(Vector3.zero), Is.EqualTo(0));
        }

        [Test]
        public void WhereZonesOverlap_TheHighestTierCounts()
        {
            Assert.That(_map.TierAt(new Vector3(0f, 0f, -10f)), Is.EqualTo(2));
            Assert.That(_map.TierAt(new Vector3(0f, 0f, 10f)), Is.EqualTo(5), "in both");
            Assert.That(_map.TierAt(new Vector3(0f, 0f, 24f)), Is.EqualTo(5));
            Assert.That(_map.TierAt(new Vector3(100f, 0f, 0f)), Is.EqualTo(0));
        }

        [Test]
        public void AGroundPoint_KnowsTheZoneItWasMadeFor()
        {
            foreach (var (point, id) in new[] { (0, "farm"), (2, "farm"), (3, "fort"), (4, "fort") })
            {
                Assert.That(_map.TryZoneOfPoint(point, out var zone), Is.True, $"point {point}");
                Assert.That(zone.Id, Is.EqualTo(id), $"point {point}");
            }

            Assert.That(_map.TryZoneOfPoint(5, out _), Is.False);
            Assert.That(_map.TryZoneOfPoint(-1, out _), Is.False);
            _map.Zones = Array.Empty<MapZone>();
            Assert.That(_map.TryZoneOfPoint(0, out _), Is.False, "a map made before there were zones");
        }

        [Test]
        public void TheHash_ChangesWithEveryRule_AndNotWithAName()
        {
            var hash = _map.ComputeHash();
            void Changes(string what, Action change, Action back)
            {
                change();
                Assert.That(_map.ComputeHash(), Is.Not.EqualTo(hash), what);
                back();
                Assert.That(_map.ComputeHash(), Is.EqualTo(hash), what + ", taken back");
            }

            Changes("map id", () => _map.MapId = "other", () => _map.MapId = "test");
            Changes("id", () => _map.Zones[0].Id = "x", () => _map.Zones[0].Id = "camp");
            Changes("centre", () => _map.Zones[0].Centre.x = 10.01f, () => _map.Zones[0].Centre.x = 10f);
            Changes("radius", () => _map.Zones[0].Radius = 6f, () => _map.Zones[0].Radius = 5f);
            Changes("tier", () => _map.Zones[1].Tier = 3, () => _map.Zones[1].Tier = 2);
            Changes("safe", () => _map.Zones[0].IsSafe = false, () => _map.Zones[0].IsSafe = true);
            var all = _map.Zones;
            Changes("a zone less", () => _map.Zones = all.Take(2).ToArray(), () => _map.Zones = all);

            _map.Zones[0].Name = "Coach camp";
            _map.Zones[0].Centre.x = 10.001f; // less than a centimetre: the rules do not see it either
            _map.GroundPoints = new[] { Vector3.zero }; // client builds do not have them
            Assert.That(_map.ComputeHash(), Is.EqualTo(hash));
        }

        [Test]
        public void EveryMapStep_CanBeMade() => Assert.That(() => LocalMapGenerator.Steps().ToList(), Throws.Nothing);
    }
}
