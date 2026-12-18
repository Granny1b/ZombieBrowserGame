using System;
using System.Linq;
using Game.Core;
using Game.Inventory;
using Game.Net;
using Game.SafeZone;
using Game.SafeZone.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Game.Tests.SafeZone
{
    /// <summary>The safe zones of a map: the owner's file, what the builder makes of it, and the committed grey box.</summary>
    public sealed class SafeZoneMapTests
    {
        private const string GreyBox = "Assets/Game/Scenes/GreyBox.unity";

        private SafeZoneLayout _layout;

        [SetUp]
        public void SetUp()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single); // first: it unloads what nobody holds
            _layout = ScriptableObject.CreateInstance<SafeZoneLayout>();
            _layout.Zones = new[] { Zone() };
        }

        [TearDown]
        public void TearDown() => UnityEngine.Object.DestroyImmediate(_layout);

        private static SafeZoneLayout.Zone Zone() => new SafeZoneLayout.Zone
        {
            Id = "safe.a", Name = "Camp", Centre = new Vector3(100f, 5f, 0f), Radius = 20f, QuestGiverName = "Marta",
            Stash = new SafeZoneLayout.Spot { Position = new Vector3(104f, 5f, 0f) },
            QuestGiver = new SafeZoneLayout.Spot { Position = new Vector3(96f, 5f, 0f) },
        };

        [Test]
        public void AGoodLayout_HasNoProblems_AndEveryMistakeIsTold()
        {
            Assert.That(_layout.Problems(), Is.Empty);
            foreach (var (break_, word) in new (Action<SafeZoneLayout.Zone>, string)[]
                     {
                         (z => z.Id = " ", "id"),
                         (z => z.Name = string.Empty, "name"),
                         (z => z.QuestGiverName = string.Empty, "name"),
                         (z => z.Radius = 5f, "radius"),
                         (z => z.Radius = float.NaN, "radius"),
                         (z => z.Stash.Position.x = 117f, "stash"),
                         (z => z.QuestGiver.Position.x = 200f, "quest giver"),
                         (z => z.QuestGiver.Position.x = 102f, "closer"),
                     })
            {
                var zone = Zone();
                break_(zone);
                _layout.Zones = new[] { zone };
                Assert.That(_layout.Problems().Single(), Does.Contain(word));
            }

            _layout.Zones = new[] { Zone(), Zone() };
            Assert.That(_layout.Problems(), Has.Count.EqualTo(2), "the same id twice");
        }

        [Test]
        public void AMapMadeBeforeAChange_IsFound()
        {
            var go = new GameObject("Map");
            var chest = new GameObject("Chest");
            var giver = new GameObject("Giver");
            try
            {
                var map = go.AddComponent<MapInfo>();
                var zone = _layout.Zones[0];
                Assert.That(SafeZoneLayout.Differences(null, map), Is.Empty);
                Assert.That(SafeZoneLayout.Differences(_layout, map), Has.Count.EqualTo(3), "the zone, the chest, the quest giver");
                chest.AddComponent<StashChest>();
                giver.AddComponent<QuestGiver>();
                map.Zones = new[] { new MapZone { Id = "west", Radius = 50f, Tier = 2 }, SafeZoneBuilder.ZoneOf(zone) };
                chest.name = SafeZoneBuilder.StashName(zone);
                chest.transform.position = zone.Stash.Position + Vector3.down; // the height is the ground's
                giver.name = SafeZoneBuilder.QuestGiverName(zone);
                giver.transform.SetPositionAndRotation(zone.QuestGiver.Position, Quaternion.Euler(0f, 359.9999f, 0f));
                giver.GetComponent<QuestGiver>().Name = zone.QuestGiverName;
                Assert.That(SafeZoneLayout.Differences(_layout, map), Is.Empty);
                Assert.That(SafeZoneLayout.Differences(null, map), Has.Count.EqualTo(3));
                zone.Radius = 21f;
                Assert.That(SafeZoneLayout.Differences(_layout, map), Has.Count.EqualTo(2));
                zone.Radius = 20f;
                zone.Stash.Position.x += 0.1f;
                Assert.That(SafeZoneLayout.Differences(_layout, map), Has.Count.EqualTo(1));
                zone.QuestGiver.Yaw = 90f;
                Assert.That(SafeZoneLayout.Differences(_layout, map), Has.Count.EqualTo(2));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(chest);
                UnityEngine.Object.DestroyImmediate(giver);
            }
        }

        [Test]
        public void TheCommittedLayouts_AreGood()
        {
            var all = AssetDatabase.FindAssets("t:SafeZoneLayout").Select(AssetDatabase.GUIDToAssetPath).ToArray();
            Assert.That(all, Is.SupersetOf(new[] { $"{SafeZoneLayout.Folder}/greybox.asset", $"{SafeZoneLayout.Folder}/aldervale.asset" }));
            foreach (var path in all)
            {
                Assert.That(AssetDatabase.LoadAssetAtPath<SafeZoneLayout>(path).Problems(), Is.Empty, path);
            }
        }

        /// <summary>The committed scene is what players of a clean clone get.</summary>
        [Test]
        public void TheGreyBox_HasItsZone_TheChest_AndTheQuestGiver()
        {
            EditorSceneManager.OpenScene(GreyBox, OpenSceneMode.Single);
            try
            {
                var map = UnityEngine.Object.FindFirstObjectByType<MapInfo>();
                Assert.That(SafeZoneLayout.Differences(SafeZoneLayout.Load(map.MapId), map), Is.Empty);
                var chest = UnityEngine.Object.FindObjectsByType<StashChest>(FindObjectsSortMode.None).Single();
                var giver = UnityEngine.Object.FindObjectsByType<QuestGiver>(FindObjectsSortMode.None).Single();
                Assert.That(giver.Name, Is.Not.Empty);
                Physics.SyncTransforms();
                foreach (var thing in new[] { chest.transform, giver.transform })
                {
                    Assert.That(map.IsSafeAt(thing.position), thing.name);
                    Assert.That(thing.GetComponents<Collider>(), Has.Length.EqualTo(1), "one collider, on the object that both builds have");
                    Assert.That(thing.GetComponentsInChildren<Collider>(true), Has.Length.EqualTo(1));
                    Assert.That(thing.gameObject.layer, Is.EqualTo(GameLayers.Level));
                    Assert.That(thing.GetComponent<SafeZoneProp>().Placeholder.activeSelf);

                    Assert.That(SafeZoneBuilder.RoomProblem(thing.gameObject), Is.Null);
                }
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            }
        }

        [Test]
        public void BoughtArt_TakesThePlaceOfTheShape_AndIsOnlyToLookAt()
        {
            var prefab = new GameObject("Model");
            prefab.AddComponent<MeshRenderer>();
            var root = new GameObject("Stash");
            var shape = new GameObject("Placeholder");
            shape.transform.SetParent(root.transform, false);
            try
            {
                var prop = root.AddComponent<SafeZoneProp>();
                (prop.AssetId, prop.Placeholder) = (SafeZoneProp.StashId, shape);
                Assert.That(prop.Show(null), Is.Null);
                Assert.That(prop.Show(new AssetRegistry.Entry { Id = SafeZoneProp.StashId }), Is.Null);
                Assert.That(shape.activeSelf);
                var look = prop.Show(new AssetRegistry.Entry { Id = SafeZoneProp.StashId, Prefab = prefab, Scale = 2f, Rotation = new Vector3(0f, 90f, 0f) });
                Assert.That(look.transform.localScale, Is.EqualTo(Vector3.one * 2f));
                Assert.That(shape.activeSelf, Is.False);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(prefab);
            }
        }
    }
}
