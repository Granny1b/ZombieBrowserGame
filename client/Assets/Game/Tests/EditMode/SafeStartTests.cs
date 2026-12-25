using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.DevTools.Editor;
using Game.Net;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>Where players begin and come back (ADR 047).</summary>
    public sealed class SafeStartTests
    {
        private static readonly Vector3[] Nobody = new Vector3[0];
        private static readonly MapZone[] Quiet = new MapZone[0];

        private StartRules _rules;

        [SetUp]
        public void SetUp()
        {
            _rules = ScriptableObject.CreateInstance<StartRules>();
            (_rules.ZombiesM, _rules.PlayersM, _rules.KillerM, _rules.DangerTier, _rules.DangerM) = (60f, 90f, 250f, 3, 90f);
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_rules);

        private float Rate(float zombieM = float.PositiveInfinity, Vector3[] others = null, Vector3? killer = null, MapZone[] zones = null) =>
            SafeStarts.Rate(_rules, Vector3.zero, zombieM, others ?? Nobody, killer, zones ?? Quiet);

        [Test]
        public void AQuietStart_IsSafe_AndEachDangerTakesFromIt()
        {
            Assert.That(Rate(), Is.EqualTo(1f));
            Assert.That(Rate(zombieM: 60f), Is.EqualTo(1f));
            Assert.That(Rate(zombieM: 30f), Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(Rate(others: new[] { new Vector3(500f, 0f, 0f), new Vector3(0f, 40f, 45f) }), Is.EqualTo(0.5f).Within(1e-4f), "height does not count");
            Assert.That(Rate(killer: new Vector3(0f, 0f, 125f)), Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(Rate(zombieM: 30f, killer: new Vector3(0f, 0f, 25f)), Is.EqualTo(0.1f).Within(1e-4f), "the worst one counts");
        }

        [Test]
        public void ADangerousPlace_CountsFromItsEdge_AndQuietOnesNotAtAll()
        {
            MapZone Zone(int tier, bool safe = false) => new MapZone { Id = "z", Centre = new Vector3(100f, 0f, 0f), Radius = 55f, Tier = tier, IsSafe = safe };
            Assert.That(Rate(zones: new[] { Zone(2) }), Is.EqualTo(1f));
            Assert.That(Rate(zones: new[] { Zone(5, true) }), Is.EqualTo(1f));
            Assert.That(Rate(zones: new[] { Zone(2), Zone(3) }), Is.EqualTo(0.5f).Within(1e-4f));
        }

        [Test]
        public void ANumberOfZero_SwitchesARuleOff()
        {
            _rules.ZombiesM = _rules.PlayersM = 0f;
            Assert.That(Rate(zombieM: 0f, others: new[] { Vector3.zero }), Is.EqualTo(1f));
        }

        [Test]
        public void AnyOfTheSafeOnes_IsChosen_AndNoOther()
        {
            var safety = new List<float> { 1f, 0.4f, 0.95f, 0f, 1f };
            var chosen = Enumerable.Range(0, 101).Select(i => SafeStarts.Choose(safety, i / 100f)).ToList();
            Assert.That(chosen.Distinct().OrderBy(i => i), Is.EqualTo(new[] { 0, 2, 4 }));
            Assert.That(chosen.GroupBy(i => i).Min(g => g.Count()), Is.GreaterThan(30));
        }

        [Test]
        public void WhereNoneIsSafe_ItIsTheLeastBad()
        {
            Assert.That(SafeStarts.Choose(new List<float> { 0.1f, 0.6f, 0.3f }, 0.99f), Is.EqualTo(1));
            Assert.That(SafeStarts.Choose(new List<float> { 0f, 0f }, 0.99f), Is.EqualTo(1));
            Assert.That(SafeStarts.Choose(new List<float>(), 0f), Is.EqualTo(-1));
        }

        [Test]
        public void TheSavedRules_AreThere() =>
            Assert.That(AssetDatabase.GetAssetPath(StartRules.Active), Is.EqualTo("Assets/Game/Content/Map/Resources/StartRules.asset"));

        /// <summary>On the island itself: enough safe starts for a full evening, before anybody or anything moves.</summary>
        [Test]
        public void TheIsland_HasManySafeStarts()
        {
            var path = LocalMapGenerator.ScenePath(LocalMapGenerator.AlderVale);
            if (!File.Exists(path)) Assert.Ignore("No local map here.");
            var roots = EditorSceneManager.OpenScene(path, OpenSceneMode.Single).GetRootGameObjects();
            try
            {
                var zones = roots.Select(r => r.GetComponent<MapInfo>()).First(m => m != null).Zones;
                var starts = roots.First(r => r.name == "SpawnPoints").transform.Cast<Transform>().ToList();
                var safe = starts.Where(s => SafeStarts.Rate(StartRules.Active, s.position, float.PositiveInfinity, Nobody, null, zones) >= 1f).ToList();
                Debug.Log($"[Starts] {safe.Count} of {starts.Count} are safe; not {string.Join(", ", starts.Except(safe).Select(s => s.name))}");
                Assert.That(safe.Count, Is.GreaterThanOrEqualTo(15));
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
            }
        }
    }
}
