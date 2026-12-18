using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
using Game.Net;
using Game.Zombies;
using Game.Zombies.Editor;
using Game.Zombies.Server;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;
using Object = UnityEngine.Object;

namespace Game.Tests.Zombies
{
    /// <summary>Which zombie appears where, whom it ignores, and that it stays out of safe zones.</summary>
    public sealed class ZombiePlacesTests
    {
        private const int PlayerId = 9;
        private readonly List<Object> _made = new List<Object>();
        private ZombieTestWorld _world;

        [SetUp]
        public void SetUp() => _world = new ZombieTestWorld();

        [TearDown]
        public void TearDown()
        {
            MapInfo.Active = null;
            _world.Dispose();
            foreach (var made in _made) Object.DestroyImmediate(made);
            _made.Clear();
        }

        private ZombieDefinition Type(int minTier, int maxTier, int weight)
        {
            var type = ScriptableObject.CreateInstance<ZombieDefinition>();
            _made.Add(type);
            (type.SpawnMinTier, type.SpawnMaxTier, type.SpawnWeight) = (minTier, maxTier, weight);
            return type;
        }

        private MapInfo SafeZone(Vector3 centre, float radius)
        {
            var go = new GameObject("Map");
            _made.Add(go);
            var map = go.AddComponent<MapInfo>();
            map.Zones = new[] { new MapZone { Id = "safe", Centre = centre, Radius = radius, IsSafe = true } };
            return map;
        }

        // ------------------------------------------------------------------ the type

        [Test]
        public void ThePlacesTier_AndTheWeights_DecideTheType()
        {
            var types = new[] { Type(0, 5, 100), Type(4, 5, 300), null, Type(5, 5, 0) };
            foreach (var random in new[] { 0f, 0.5f, 0.999f })
            {
                Assert.That(ZombieSpawnRules.Pick(types, 0, random), Is.EqualTo(0));
                Assert.That(ZombieSpawnRules.Pick(types, 3, random), Is.EqualTo(0));
            }

            var counts = new int[types.Length];
            for (var i = 0; i < 400; i++)
            {
                counts[ZombieSpawnRules.Pick(types, 5, (i + 0.5f) / 400f)]++;
            }

            Assert.That(counts, Is.EqualTo(new[] { 100, 300, 0, 0 }));
            Assert.That(ZombieSpawnRules.Pick(types, 5, 1f), Is.EqualTo(1), "a random number that should not be");
        }

        [Test]
        public void WhenNoTypeFits_ItIsTheFirst()
        {
            Assert.That(ZombieSpawnRules.Pick(new[] { Type(4, 5, 100), Type(4, 5, 100) }, 1, 0.9f), Is.EqualTo(0));
            Assert.That(ZombieSpawnRules.Pick(new[] { Type(0, 5, 0), Type(0, 5, 0) }, 1, 0.9f), Is.EqualTo(0));
            Assert.That(ZombieSpawnRules.Pick(new[] { Type(0, 5, 100) }, 0, 0.99f), Is.EqualTo(0), "one type, as it was");
        }

        [Test]
        public void TheNewValues_AreCheckedAndInTheHash()
        {
            var type = Type(0, 5, 100);
            Assert.That(type.Validate(), Is.Empty);
            var hash = type.ComputeHash();
            Assert.That(Type(1, 5, 100).ComputeHash(), Is.Not.EqualTo(hash));
            Assert.That(Type(0, 4, 100).ComputeHash(), Is.Not.EqualTo(hash));
            Assert.That(Type(0, 5, 99).ComputeHash(), Is.Not.EqualTo(hash));
            Assert.That(Type(3, 2, 100).Validate(), Has.Count.EqualTo(1), "from 3 up to 2");
            Assert.That(Type(0, 6, 100).Validate(), Has.Count.EqualTo(1));
            Assert.That(Type(0, 5, -1).Validate(), Has.Count.EqualTo(1));
        }

        [Test]
        public void TheCommittedZombie_AppearsEverywhere()
        {
            var infected = AssetDatabase.LoadAssetAtPath<ZombieDefinition>(ZombieContentGenerator.DefinitionPath);
            Assert.That((infected.SpawnMinTier, infected.SpawnMaxTier, infected.SpawnWeight), Is.EqualTo((0, ZombieSpawnRules.MaxTier, 100)));
            Assert.That(infected.Validate(), Is.Empty);
        }

        // ------------------------------------------------------------------ whom it ignores

        [Test]
        public void AnIgnoredPlayer_IsNotSeen_AndIsForgottenAtOnce()
        {
            _world.Definition.Settings.WanderRadiusCm = 0; // it stands and looks
            var index = _world.Spawn(new Vector3(0f, 0f, 8f), 180f);
            void Player(bool ignored)
            {
                _world.Players.Clear();
                _world.Players.Add(new ZombiePrey { EntityId = PlayerId, Feet = Vector3.zero, Ignored = ignored });
            }

            Player(true);
            _world.Step(60);
            Assert.That(_world.Zombie(index).Target, Is.EqualTo(-1));
            Player(false);
            _world.Step(6);
            Assert.That(_world.Zombie(index).Target, Is.EqualTo(PlayerId));
            Player(true);
            _world.Step(6);
            Assert.That(_world.Zombie(index).Target, Is.EqualTo(-1));
        }

        /// <summary>
        /// ADR 017 A5: being no prey is no protection. A blow under way lands; the damage rules then decide (in a safe zone or
        /// in god mode it does nothing). No new blow starts.
        /// </summary>
        [Test]
        public void AnAttackUnderWay_LandsOnAPlayerWhoIsIgnoredMeanwhile_AndNoOtherStarts()
        {
            var index = _world.Spawn(new Vector3(0f, 0f, 0.9f), 180f);
            _world.Players.Add(new ZombiePrey { EntityId = PlayerId, Feet = Vector3.zero });
            for (var t = 0; t < 60 && _world.Server.Stats.AttacksStarted == 0; t++) _world.Step();
            Assert.That(_world.Server.Stats.AttacksStarted, Is.EqualTo(1));
            _world.Players[0] = new ZombiePrey { EntityId = PlayerId, Feet = Vector3.zero, Ignored = true };
            _world.Step(60);
            Assert.That(_world.PlayerHits.Hits.Count, Is.EqualTo(1), "the blow under way");
            Assert.That(_world.PlayerHits.Hits[0].VictimId, Is.EqualTo(PlayerId));
            Assert.That(_world.Server.Stats.AttacksStarted, Is.EqualTo(1), "no new one");
            Assert.That(_world.Zombie(index).Target, Is.EqualTo(-1), "and it was forgotten");
        }

        /// <summary>ADR 017 A5: a shot of somebody who is no prey for a while is heard. The zombie goes to it but does not see them.</summary>
        [Test]
        public void AShotOfAPlayerWhoIsIgnored_IsHeard_ButTheyAreNotSeen()
        {
            var index = _world.Spawn(new Vector3(0f, 0f, 30f), 0f); // looks away
            _world.Players.Add(new ZombiePrey { EntityId = PlayerId, Feet = Vector3.zero, Ignored = true });
            _world.Step(30);
            Assert.That(_world.Zombie(index).Target, Is.EqualTo(-1), "not picked");
            _world.Server.OnShotResolved(new FireSubmission { ShooterId = PlayerId },
                new FireResult { Verdict = FireVerdict.Evaluated, HasOrigin = true, Origin = Vector3.up * 1.6f, NoiseRadiusCm = 9000 });
            var start = _world.Zombie(index).To.Position.z;
            _world.Step(60);
            Assert.That(_world.Zombie(index).Target, Is.EqualTo(PlayerId), "heard");
            Assert.That(_world.Zombie(index).To.Position.z, Is.LessThan(start - 1f), "on its way to the shot");
            _world.Step(30 * 60); // it gives up 10 s after it could have got there
            Assert.That(_world.PlayerHits.Hits, Is.Empty, "never seen, so never attacked");
            Assert.That(_world.Zombie(index).Target, Is.EqualTo(-1), "and given up");
        }

        // ------------------------------------------------------------------ safe zones

        [Test]
        public void AChase_StopsAtTheEdgeOfASafeZone()
        {
            MapInfo.Active = SafeZone(Vector3.zero, 4f);
            var index = _world.Spawn(new Vector3(0f, 0f, 12f), 180f);
            _world.Players.Add(new ZombiePrey { EntityId = PlayerId, Feet = Vector3.zero }); // no rule says that it is no prey
            var nearest = float.PositiveInfinity;
            for (var t = 0; t < 30 * 10; t++)
            {
                _world.Step();
                var at = _world.Zombie(index).To.Position;
                Assert.That(MapInfo.IsSafe(at), Is.False, $"tick {t}");
                nearest = Mathf.Min(nearest, at.magnitude);
            }

            Assert.That(nearest, Is.LessThan(4.6f), "it came to the edge");
        }

        [Test]
        public void AWanderingZombie_ChoosesNoGoalInASafeZone()
        {
            MapInfo.Active = SafeZone(Vector3.zero, 5f);
            var settings = _world.Definition.Settings;
            (settings.WanderPauseMinMs, settings.WanderPauseMaxMs) = (0, 300);
            var index = _world.Spawn(new Vector3(6f, 0f, 0f)); // its circle of 8 m holds much of the zone
            var goals = new HashSet<Vector3>();
            for (var t = 0; t < 30 * 120; t++)
            {
                _world.Step();
                var zombie = _world.Zombie(index);
                Assert.That(MapInfo.IsSafe(zombie.To.Position), Is.False, $"tick {t}");
                if (!zombie.HasGoal) continue;
                goals.Add(zombie.Goal);
                Assert.That(MapInfo.IsSafe(zombie.Goal), Is.False, $"tick {t}");
            }

            Assert.That(goals.Count, Is.GreaterThan(3));
        }

        /// <summary>A level with rules but nothing baked, like the grey box: the paths are built at the start, and round the zone.</summary>
        [Test]
        public void PathsBuiltAtTheStart_LeadRoundASafeZone()
        {
            var centre = new Vector3(-800f, 0f, -800f);
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _made.Add(floor);
            floor.layer = GameLayers.Level;
            floor.transform.position = centre + Vector3.down * 0.5f;
            floor.transform.localScale = new Vector3(60f, 1f, 60f);
            Physics.SyncTransforms();
            try
            {
                var paths = NavMeshZombiePaths.ForLevel(SafeZone(centre, 8f));
                Assert.That(paths, Is.Not.Null);
                Vector3 from = centre + new Vector3(0f, 0f, -20f), to = centre + new Vector3(0f, 0f, 20f);
                Assert.That(paths.Straight(from, to), Is.False, "through the zone");
                Assert.That(paths.Straight(from, centre + new Vector3(20f, 0f, -20f)), Is.True, "beside it");
                var corners = new Vector3[32];
                var count = paths.Find(from, to, corners);
                Assert.That(count, Is.GreaterThan(1));
                Assert.That((corners[count - 1] - to).magnitude, Is.LessThan(0.5f));
                foreach (var corner in corners.Take(count))
                {
                    Assert.That(new Vector2(corner.x - centre.x, corner.z - centre.z).magnitude, Is.GreaterThan(7.7f));
                }
            }
            finally
            {
                NavMesh.RemoveAllNavMeshData();
            }
        }

        // ------------------------------------------------------------------ local looks

        [Test]
        public void ApplyAllLocalLooks_FindsTheZombies() =>
            Assert.That(LocalAssetRegistrySetup.Looks().Select(l => l.GetType()), Does.Contain(typeof(ZombieLocalLook)));
    }
}
