using System.Linq;
using Game.DevTools.Editor;
using Game.Net;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Game.Inventory.Tests
{
    /// <summary>Loot spots in a safe zone give nothing in the game, and stay in the map's scene and layout.</summary>
    public sealed class SafeZoneLootTests
    {
        [Test]
        public void ASafeZone_LeavesOutItsLootSpots_AndNothingElse()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            try
            {
                var map = new GameObject("Map").AddComponent<MapInfo>();
                var root = new GameObject(LootLayout.RootName).transform;
                LootSpot Spot(string name, float x)
                {
                    var spot = new GameObject(name).AddComponent<LootSpot>();
                    spot.transform.SetParent(root, false);
                    spot.transform.position = new Vector3(x, 0f, 0f);
                    return spot;
                }

                Spot("Inside", 1f);
                Spot("Outside", 20f);
                var house = Spot("House", 2f).gameObject;
                house.AddComponent<BoxCollider>();

                Assert.That(MapSceneProcessor.LeaveOutLoot(scene, map), Is.EqualTo(0), "no zones");
                map.Zones = new[] { new MapZone { Centre = Vector3.zero, Radius = 100f, Tier = 3 } };
                Assert.That(MapSceneProcessor.LeaveOutLoot(scene, map), Is.EqualTo(0), "a zone that is not safe");
                map.Zones = new[] { new MapZone { Centre = Vector3.zero, Radius = 10f, IsSafe = true } };
                Assert.That(MapSceneProcessor.LeaveOutLoot(scene, map), Is.EqualTo(2));
                Assert.That(LootLayout.SpotsIn(scene).Select(s => s.name), Is.EqualTo(new[] { "Outside" }));
                Assert.That(house != null && house.GetComponent<BoxCollider>() != null, Is.True, "what else is on the object stays");
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            }
        }
    }
}
