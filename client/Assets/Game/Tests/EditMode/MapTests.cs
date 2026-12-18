using System;
using System.Linq;
using Game.DevTools.Editor;
using Game.Net;
using Game.Net.Combat;
using Game.UI;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Tests.EditMode
{
    /// <summary>Playable maps (ADR 008): the rules around the generated scene. They need no map, so clean clones run them too.</summary>
    public sealed class MapTests
    {
        [TestCase("Residential", 1, "loot.house", 1, 0)]
        [TestCase("Food", 5, "loot.house", 3, 0)]
        [TestCase("Medical", 3, "loot.clinic", 2, 0)]
        [TestCase("Medical", 4, "loot.clinic", 3, 6)]
        [TestCase("Industrial", 5, "loot.house", 3, 6)]
        [TestCase("Rare", 3, "loot.military", 2, 8)]
        [TestCase("Military", 5, "loot.military", 4, 8)]
        public void ASearchMarkerBecomesALootSpot(string goods, int risk, string table, int tier, int slots) =>
            Assert.That(LocalMapGenerator.LootFor(goods, risk), Is.EqualTo((table, tier, slots)));

        [Test]
        public void AServerBuildOfAMap_MayOnlyHaveItsShapes()
        {
            const string map = "Assets/AssetRegistry/Local/Maps/aldervale.unity";
            const string wall = "Assets/Synty/Pack/Wall.fbx";
            Assert.That(LocalAssetBuildRules.IsMapCollision(map, typeof(Object), map), Is.True, "the scene itself");
            foreach (var shape in new[] { typeof(Mesh), typeof(TerrainData), typeof(PhysicsMaterial) })
            {
                Assert.That(LocalAssetBuildRules.IsMapCollision(wall, shape, map), Is.True, shape.Name);
                Assert.That(LocalAssetBuildRules.IsMapCollision(wall, shape, null), Is.False, $"{shape.Name} without a map");
            }

            foreach (var look in new[] { typeof(Texture2D), typeof(Material), typeof(GameObject), typeof(Shader), typeof(AudioClip), null })
            {
                Assert.That(LocalAssetBuildRules.IsMapCollision(wall, look, map), Is.False, look?.Name);
            }
        }

        [Test]
        public void TheServersMap_KeepsTheCollidersAndNothingElse()
        {
            var root = new GameObject("World");
            try
            {
                Transform Child(Transform parent, string name, params Type[] with)
                {
                    var child = new GameObject(name, with).transform;
                    child.SetParent(parent, false);
                    return child;
                }

                var house = Child(root.transform, "House", typeof(MeshFilter), typeof(MeshRenderer), typeof(LODGroup));
                Child(house, "Wall", typeof(MeshFilter), typeof(MeshRenderer), typeof(BoxCollider));
                Child(house, "Curtain", typeof(MeshFilter), typeof(MeshRenderer));
                Child(house, "Off", typeof(BoxCollider)).gameObject.SetActive(false);
                Child(house, "Disabled", typeof(BoxCollider)).GetComponent<Collider>().enabled = false;
                Child(root.transform, "Sign", typeof(TextMesh));
                Child(root.transform, "Sun", typeof(Light));

                MapSceneProcessor.Strip(root.transform);

                Assert.That(root.GetComponentsInChildren<Component>(true).Where(c => !(c is Transform)).Select(c => c.name + " " + c.GetType().Name),
                    Is.EqualTo(new[] { "Wall BoxCollider" }));
                Assert.That(root.GetComponentsInChildren<Transform>(true).Select(t => t.name).Where(n => n != "Disabled"),
                    Is.EqualTo(new[] { "World", "House", "Wall" }));
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void APlayerDrowns_AfterThreeSecondsUnderWater_NotBefore()
        {
            const float level = 10.3f;
            var water = new Drowning();
            for (var i = 1; i < Drowning.Ticks; i++)
            {
                Assert.That(water.Step(7, level - 0.1f, level), Is.False, $"tick {i}");
                Assert.That(water.Step(8, level, level), Is.False, "wading");
            }

            Assert.That(water.Step(7, level + 0.1f, level), Is.False, "came up for air");
            for (var i = 1; i < Drowning.Ticks; i++)
            {
                Assert.That(water.Step(7, level - 5f, level), Is.False, $"tick {i} of the second dive");
            }

            Assert.That(water.Step(7, level - 5f, level), Is.True);
            Assert.That(water.Step(7, level - 5f, level), Is.False, "once: the next life counts from the start");
        }

        [Test]
        public void ADrownedPlayer_IsNamedInTheKillFeedAndOnTheDeathScreen()
        {
            var line = KillFeed.FromWire(KillFeed.ToWire(new DeathEvent
            {
                KillerClientId = KillFeed.WaterClientId, VictimClientId = 4, WeaponIndex = -1, Region = HitboxRegion.Torso,
            }));
            Assert.That(line.KillerClientId, Is.EqualTo(KillFeed.WaterClientId));
            Assert.That(HudText.KillFeedText(line, 9, null), Is.EqualTo("Player 4 drowned"));
            Assert.That(HudText.KillFeedText(line, 4, null), Is.EqualTo("You drowned"));
            Assert.That(HudText.DeathLine(new LocalDeathInfo { KillerClientId = KillFeed.WaterClientId }), Is.EqualTo("You drowned"));
        }

        [Test]
        public void SpawnNear_IsACircleOrAWarning()
        {
            LaunchOptions Parse(params string[] args) => LaunchOptions.Parse(args, null, true);
            Assert.That(Parse().SpawnNear, Is.Null);
            var set = Parse("-spawnNear", "-20,-60.5,60");
            Assert.That(set.SpawnNear, Is.EqualTo((-20f, -60.5f, 60f)));
            Assert.That(set.Describe(), Does.Contain("spawnNear=-20,-60.5,60"));
            foreach (var wrong in new[] { "1,2", "1,2,x", "1,2,0", "1,2,-5", "1,2,NaN", "1,2,3,4" })
            {
                var options = Parse("-spawnNear", wrong);
                Assert.That(options.SpawnNear, Is.Null, wrong);
                Assert.That(options.Warnings, Has.Count.EqualTo(1), wrong);
            }
        }

        [Test]
        public void PointsNear_IsTheCircleSeenFromAbove()
        {
            var go = new GameObject("Map");
            try
            {
                var info = go.AddComponent<MapInfo>();
                info.GroundPoints = new[] { new Vector3(0f, 50f, 0f), new Vector3(3f, 0f, 4f), new Vector3(3f, 0f, 4.1f) };
                Assert.That(info.PointsNear(0f, 0f, 5f), Is.EqualTo(new[] { info.GroundPoints[0], info.GroundPoints[1] }));
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }
    }
}
