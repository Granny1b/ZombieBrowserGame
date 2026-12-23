using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace Game.Net.FishNet.Zombies.Tests
{
    /// <summary>No zombie appears where a scope looks (ADR 038): the refill, the painted zones and the guards ask the same question.</summary>
    public sealed class ScopeSpawnTests
    {
        private static readonly Vector3 Viewer = new Vector3(5000f, 0f, 5000f);
        private readonly List<Object> _made = new List<Object>();
        private FishNetZombies _zombies;

        [SetUp]
        public void SetUp()
        {
            var host = new GameObject("zombies");
            host.SetActive(false);
            _made.Add(host);
            _zombies = host.AddComponent<FishNetZombies>();
            Field<Dictionary<int, Vector3>>("_lastPositions")[7] = Viewer;
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var made in _made) Object.DestroyImmediate(made);
            _made.Clear();
        }

        private T Field<T>(string name) => (T)typeof(FishNetZombies).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(_zombies);

        private bool Noticed(float metres, float degrees) => (bool)typeof(FishNetZombies)
            .GetMethod("NoticedAt", BindingFlags.NonPublic | BindingFlags.Instance)
            .Invoke(_zombies, new object[] { Viewer + Quaternion.Euler(0f, degrees, 0f) * Vector3.forward * metres, 20f, true });

        [Test]
        public void APlace140MetresAway_IsRefused_WhileAScopeLooksAtIt()
        {
            Assert.That(Noticed(140f, 0f), Is.False, "nobody aims: as before");
            Field<Dictionary<int, ScopeSight>>("_sights")[7] = ScopeSight.Of(true, true, 8f, Viewer, 0f);
            Assert.That(Noticed(140f, 0f) && Noticed(140f, 11f) && Noticed(159f, 0f), Is.True);
            Assert.That(Noticed(140f, 13f) || Noticed(140f, 180f) || Noticed(161f, 0f), Is.False, "beside it, behind, too far");

            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _made.Add(wall);
            wall.layer = GameLayers.Level;
            wall.transform.position = Viewer + Vector3.forward * 60f;
            wall.transform.localScale = new Vector3(30f, 10f, 1f);
            Physics.SyncTransforms();
            Assert.That(Noticed(140f, 0f), Is.False, "behind a wall");
        }
    }
}
