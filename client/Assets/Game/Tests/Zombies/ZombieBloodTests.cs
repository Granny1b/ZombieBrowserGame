using System;
using System.Linq;
using Game.Core;
using Game.Net;
using Game.Zombies;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Tests.Zombies
{
    /// <summary>The caps and placement of blood (ADR 006 Z8).</summary>
    public sealed class ZombieBloodTests
    {
        private GameObject _floor;
        private Transform _root;
        private BloodFx _blood;

        [SetUp]
        public void SetUp()
        {
            _floor = new GameObject("floor", typeof(BoxCollider)) { layer = GameLayers.Level };
            _floor.transform.position = new Vector3(500f, 99.5f, 500f); // its top is at 100 m, away from any open scene
            _floor.transform.localScale = new Vector3(20f, 1f, 20f);
            Physics.SyncTransforms();
            _root = new GameObject("root").transform;
            _blood = new BloodFx(_root, ZombieCatalog.Active.Assets);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_root.gameObject);
            Object.DestroyImmediate(_floor);
        }

        [Test]
        public void EveryKind_HasCommittedArt()
        {
            foreach (BloodBurst kind in Enum.GetValues(typeof(BloodBurst)))
            {
                Assert.That(ZombieCatalog.Active.Assets.TryGet(BloodFx.Id(kind), out var entry) && entry.Prefab != null, BloodFx.Id(kind));
            }

            foreach (BloodStain kind in Enum.GetValues(typeof(BloodStain)))
            {
                Assert.That(ZombieCatalog.Active.Assets.TryGet(BloodFx.Id(kind), out var entry) && entry.Prefab != null, BloodFx.Id(kind));
            }
        }

        [Test]
        public void TheCapsHold_AndNothingMoreIsBuilt()
        {
            void Storm()
            {
                for (var i = 0; i < 200; i++)
                {
                    _blood.Play((BloodBurst)(i % 5), new Vector3(500f, 101f, 500f), Vector3.up, null);
                    Assert.That(_blood.Mark((BloodStain)(i % 5), new Vector3(500f, 101f, 500f), Vector3.down, 3f, 30f), Is.True);
                }
            }

            Storm();
            Assert.That(_blood.LiveBursts, Is.EqualTo(BloodFx.MaxBursts));
            Assert.That(_blood.LiveStains, Is.EqualTo(BloodFx.MaxStains));
            Storm();
            var built = _blood.Built;
            Storm();
            Assert.That(_blood.Built, Is.EqualTo(built));
            Assert.That(built, Is.LessThanOrEqualTo(BloodFx.MaxStains + BloodFx.MaxBursts * 5));
            _blood.Clear();
            Assert.That(_blood.LiveBursts + _blood.LiveStains, Is.EqualTo(0));
        }

        [Test]
        public void AStain_LiesOnTheSurface_AndNeverHangsOverAnEdge()
        {
            Assert.That(_blood.Mark(BloodStain.Pool, new Vector3(500f, 101f, 500f), Vector3.down, 3f, 30f), Is.True);
            var stain = _root.GetComponentsInChildren<MeshRenderer>().Single().transform;
            Assert.That(stain.position.y, Is.EqualTo(100f).Within(0.02f));
            Assert.That(Mathf.Abs(stain.forward.y), Is.EqualTo(1f).Within(1e-3f), "the quad faces up");
            Assert.That(_blood.Mark(BloodStain.Pool, new Vector3(509.95f, 101f, 500f), Vector3.down, 3f, 30f), Is.False, "at the edge");
            Assert.That(_blood.Mark(BloodStain.Pool, new Vector3(530f, 101f, 500f), Vector3.down, 3f, 30f), Is.False, "nothing below");
        }

        [Test]
        public void BloodBehindTheCameraOrFarAway_IsNotPlayed()
        {
            var camera = new GameObject("camera", typeof(Camera)).GetComponent<Camera>();
            camera.transform.SetParent(_root, false);
            _blood.Play(BloodBurst.Burst, new Vector3(0f, 0f, -5f), Vector3.up, camera);
            _blood.Play(BloodBurst.Burst, new Vector3(0f, 0f, 45f), Vector3.up, camera);
            Assert.That(_blood.LiveBursts, Is.EqualTo(0));
            _blood.Play(BloodBurst.Burst, new Vector3(0f, 0f, 10f), Vector3.up, camera);
            Assert.That(_blood.LiveBursts, Is.EqualTo(1));
        }
    }
}
