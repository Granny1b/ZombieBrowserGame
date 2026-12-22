using System;
using System.Collections.Generic;
using Game.Net;
using Game.Zombies;
using Game.Zombies.Server;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.AI;
using Object = UnityEngine.Object;

namespace Game.Tests.Zombies
{
    /// <summary>The way around walls, and what zombies hear (playtest 2026-12-16).</summary>
    public sealed class ZombieSensesTests
    {
        private const int PlayerId = 9;
        private ZombieTestWorld _world;

        /// <summary>One wall across z = 5 whose only ways round are at x = +-<see cref="Half"/>.</summary>
        private sealed class AroundOneWall : IZombiePaths
        {
            public const float Half = 6f;
            public int Asked;

            public bool Straight(Vector3 from, Vector3 to)
            {
                if ((from.z - 5f) * (to.z - 5f) > 0f && Mathf.Abs(from.z - 5f) > 0.5f) return true;
                if (Mathf.Abs(to.z - from.z) < 1e-3f) return Mathf.Abs(from.x) > Half;
                var x = Mathf.Lerp(from.x, to.x, (5f - from.z) / (to.z - from.z));
                return Mathf.Abs(x) > Half + 0.5f;
            }

            public int Find(Vector3 from, Vector3 to, Vector3[] corners)
            {
                Asked++;
                var x = (from.x + to.x >= 0f ? 1f : -1f) * (Half + 0.8f);
                var side = Mathf.Sign(from.z - 5f);
                corners[0] = new Vector3(x, 0f, 5f + side);
                corners[1] = new Vector3(x, 0f, 5f - side);
                corners[2] = to;
                return 3;
            }
        }

        [SetUp]
        public void SetUp() => _world = new ZombieTestWorld();

        [TearDown]
        public void TearDown() => _world.Dispose();

        private void Player(Vector3 feet)
        {
            _world.Players.Clear();
            _world.Players.Add(new ZombiePrey { EntityId = PlayerId, Feet = feet });
        }

        private void Wall() => _world.Level.Walls.Add(
            new Bounds(new Vector3(0f, 1.5f, 5f), new Vector3(AroundOneWall.Half * 2f, 3f, 0.5f)));

        private void Shot(Vector3 feet, int noiseCm, FireVerdict verdict = FireVerdict.Evaluated) => _world.Server.OnShotResolved(
            new FireSubmission { ShooterId = PlayerId },
            new FireResult { Verdict = verdict, HasOrigin = true, Origin = feet + Vector3.up * 1.6f, NoiseRadiusCm = noiseCm });

        [TestCase(false)]
        [TestCase(true)]
        public void APlayerWhoRunsBehindAWall_IsFollowedRoundIt(bool withPaths)
        {
            var paths = new AroundOneWall();
            if (withPaths) _world.Server.Paths = paths;
            Wall();
            var index = _world.Spawn(new Vector3(0f, 0f, 9f), 0f);
            Player(new Vector3(0f, 0f, 11f));
            _world.Step(6);
            Assert.That(_world.Zombie(index).Target, Is.EqualTo(PlayerId));
            Player(new Vector3(0f, 0f, 1f));
            _world.Step(30 * 12);
            Assert.That(_world.PlayerHits.Hits.Count > 0, Is.EqualTo(withPaths), "without paths it stands at the wall");
            Assert.That(paths.Asked, Is.LessThan(40), "it does not ask for a path in every decision");
        }

        [Test]
        public void AShot_DrawsTheOnesNearEnough_AndAQuietOneNobody()
        {
            _world.Level.Walls.Add(new Bounds(new Vector3(0f, 1.5f, 5f), new Vector3(400f, 3f, 0.5f))); // nobody sees the player
            var near = _world.Spawn(new Vector3(0f, 0f, 20f));
            var far = _world.Spawn(new Vector3(0f, 0f, 35f));
            var hearing = _world.Zombie(near).Settings;
            var pistol = 6000; // 60 m, of which a zombie hears the permille
            Assert.That(pistol * 0.01f * hearing.HearingPermille * 0.001f, Is.InRange(21f, 34f));
            Player(Vector3.zero);

            Shot(Vector3.zero, 800);
            _world.Step(40);
            Assert.That(_world.Zombie(near).Target, Is.EqualTo(-1), "an axe");
            Shot(Vector3.zero, pistol, FireVerdict.RejectedNotFired);
            _world.Step(40);
            Assert.That(_world.Zombie(near).Target, Is.EqualTo(-1), "a request the server refused was never a shot");

            var before = _world.Zombie(near).To.Position.z;
            Shot(Vector3.zero, pistol);
            _world.Step(40);
            Assert.That(_world.Zombie(near).Target, Is.EqualTo(PlayerId));
            Assert.That(_world.Zombie(near).To.Position.z, Is.LessThan(before - 0.5f), "it runs towards the sound");
            Assert.That(_world.Zombie(far).Target, Is.EqualTo(-1));
        }

        [Test]
        public void RunningFeet_AreHeardNearby_ButNotWalkingOnes_NorTheOnesTheyIgnore_NorFarOff()
        {
            _world.Level.Walls.Add(new Bounds(new Vector3(0f, 1.5f, 5f), new Vector3(400f, 3f, 0.5f))); // nobody sees the player
            var near = _world.Spawn(new Vector3(0f, 0f, 10f));
            var far = _world.Spawn(new Vector3(0f, 0f, 20f));
            Assert.That(_world.Zombie(near).Settings.SprintHeardCm, Is.InRange(1001, 1999), "the distances here assume 10 to 20 m");

            void Run(bool sprinting, bool ignored, int ticks)
            {
                _world.Players.Clear();
                _world.Players.Add(new ZombiePrey { EntityId = PlayerId, Feet = Vector3.zero, Sprinting = sprinting, Ignored = ignored });
                _world.Step(ticks);
            }

            Run(false, false, 40);
            Assert.That(_world.Zombie(near).Target, Is.EqualTo(-1), "walking is quiet");
            Run(true, true, 40);
            Assert.That(_world.Zombie(near).Target, Is.EqualTo(-1), "a player they ignore (safe zone, god mode) is not heard");
            Assert.That(_world.Server.Stats.SprintHeard, Is.Zero);

            var before = _world.Zombie(near).To.Position.z;
            Run(true, false, 40);
            Assert.That(_world.Zombie(near).Target, Is.EqualTo(PlayerId));
            Assert.That(_world.Zombie(near).To.Position.z, Is.LessThan(before - 0.5f), "it goes to look");
            Assert.That(_world.Zombie(far).Target, Is.EqualTo(-1), "beyond its sprint hearing");
            Assert.That(_world.Server.Stats.SprintHeard, Is.GreaterThan(0));
        }

        [Test]
        public void AZombieThatSawTheSprinter_KeepsTrackingTheirFeet_AndRunningFeetDoNotCutThatShort()
        {
            Wall();
            var index = _world.Spawn(new Vector3(0f, 0f, 9f), 0f);
            var z = _world.Zombie(index);
            Assert.That(z.Settings.TrackMs, Is.GreaterThan(1500), "the steps below assume a few seconds of tracking");

            void Sprinter(Vector3 feet, bool sprinting)
            {
                _world.Players.Clear();
                _world.Players.Add(new ZombiePrey { EntityId = PlayerId, Feet = feet, Sprinting = sprinting });
            }

            Sprinter(new Vector3(0f, 0f, 11f), true);
            _world.Step(6);
            Assert.That(z.Target, Is.EqualTo(PlayerId), "it sees them");
            var heardBefore = _world.Server.Stats.SprintHeard; // it may have heard them in the ticks before it saw them

            Sprinter(new Vector3(0f, 0f, 1f), true); // behind the wall, within its sprint hearing
            _world.Step(30); // longer than any hearing delay
            Sprinter(new Vector3(3f, 0f, 1f), false); // and now walking
            _world.Step(6);
            Assert.That(z.Target, Is.EqualTo(PlayerId));
            Assert.That((z.TargetFeet - new Vector3(3f, 0f, 1f)).magnitude, Is.LessThan(0.01f),
                "within its tracking time it knows where they are, not only where it heard them run");
            Assert.That(_world.Server.Stats.SprintHeard, Is.EqualTo(heardBefore), "a zombie that tracks them does not need its ears");
        }

        [Test]
        public void ANoiseOfTheWorld_LikeABell_DrawsThemToItsPlace()
        {
            _world.Level.Walls.Add(new Bounds(new Vector3(0f, 1.5f, -20f), new Vector3(400f, 3f, 0.5f)));
            var near = _world.Spawn(new Vector3(0f, 0f, 20f));
            var far = _world.Spawn(new Vector3(0f, 0f, 90f));
            Player(new Vector3(0f, 0f, -30f)); // hidden by the wall
            _world.Server.MakeNoise(PlayerId, Vector3.zero, 60f);
            _world.Step(40);
            Assert.That(_world.Zombie(near).Target, Is.EqualTo(PlayerId));
            Assert.That(_world.Zombie(near).To.Position.z, Is.LessThan(19.5f));
            Assert.That(_world.Zombie(far).Target, Is.EqualTo(-1));
        }

        [Test]
        public void AfterASound_ItGoesThere_AndNotWhereThePlayerWentSince_AndGivesUp()
        {
            _world.Level.Walls.Add(new Bounds(new Vector3(0f, 1.5f, -20f), new Vector3(400f, 3f, 0.5f)));
            var index = _world.Spawn(new Vector3(0f, 0f, 10f), 0f);
            var settings = _world.Zombie(index).Settings;
            Player(new Vector3(0f, 0f, -30f)); // hidden by the wall
            Shot(new Vector3(6f, 0f, 10f), 6000);
            var closest = float.PositiveInfinity;
            for (var t = 0; t < 30 * 5; t++)
            {
                _world.Step();
                closest = Mathf.Min(closest, (_world.Zombie(index).To.Position - new Vector3(6f, 0f, 10f)).magnitude);
            }

            Assert.That(closest, Is.LessThan(0.6f));
            _world.Step(30 * 8);
            Assert.That(_world.Zombie(index).Target, Is.EqualTo(-1));
            Assert.That(settings.LoseTargetMs, Is.GreaterThanOrEqualTo(settings.TrackMs));
        }

        [Test]
        public void AHit_TurnsItOnTheShooter_FromOutsideItsSight()
        {
            var index = _world.Spawn(new Vector3(0f, 0f, 40f), 0f); // looks away, and 40 m is beyond its sight
            _world.Players.Clear();
            _world.Players.Add(new ZombiePrey { EntityId = ZombieTestWorld.Shooter, Feet = new Vector3(0f, 0f, -10f) });
            _world.Step(6);
            Assert.That(_world.Zombie(index).Target, Is.EqualTo(-1));
            _world.Hit(index, ZombiePart.Torso, 20);
            _world.Step(45);
            Assert.That(_world.Zombie(index).Target, Is.EqualTo(ZombieTestWorld.Shooter));
            Assert.That(_world.Zombie(index).To.Position.z, Is.LessThan(40f));
        }

        [Test]
        public void NoiseWithoutEnd_DoesNotPutOffTheReaction_AndAHitIsFeltAtOnce()
        {
            _world.Level.Walls.Add(new Bounds(new Vector3(0f, 1.5f, 5f), new Vector3(400f, 3f, 0.5f)));
            var index = _world.Spawn(new Vector3(0f, 0f, 20f));
            Player(Vector3.zero);
            _world.Players.Add(new ZombiePrey { EntityId = PlayerId + 1, Feet = Vector3.right });
            var most = Game.Net.Combat.CombatUnits.MsToTicks(_world.Zombie(index).Settings.HearingDelayMs);
            for (var t = 0; t < most + 6 && _world.Zombie(index).Target < 0; t++) // two players fire in turn
            {
                _world.Server.OnShotResolved(new FireSubmission { ShooterId = PlayerId + t % 2 },
                    new FireResult { Verdict = FireVerdict.Evaluated, HasOrigin = true, Origin = Vector3.up * 1.6f, NoiseRadiusCm = 9000 });
                _world.Step();
            }

            Assert.That(_world.Zombie(index).Target, Is.GreaterThanOrEqualTo(PlayerId));

            var z = new ZombieInstance { Settings = _world.Zombie(index).Settings };
            ZombieBrain.Hear(z, PlayerId, Vector3.zero, 100u, false);
            ZombieBrain.Hear(z, PlayerId, Vector3.zero, 100u, true);
            Assert.That(z.HeardTick, Is.EqualTo(100u), "the second shot hit it");
            ZombieBrain.Hear(z, PlayerId + 1, Vector3.one, 101u, false);
            Assert.That(z.HeardFrom, Is.EqualTo(PlayerId), "a noise does not beat a hit");
        }

        /// <summary>Somebody who cannot be reached must not use up the paths of all others.</summary>
        [Test]
        public void WhereNoWayLeads_TheySeldomAsk()
        {
            var nowhere = new NoWay();
            _world.Server.Paths = nowhere;
            for (var i = 0; i < 8; i++) _world.Spawn(new Vector3(i * 2f - 8f, 0f, 14f), 180f);
            _world.Level.Walls.Add(new Bounds(new Vector3(0f, 0.3f, 5f), new Vector3(400f, 0.6f, 0.5f))); // they see over it
            Player(Vector3.zero);
            _world.Step(30 * 10);
            Assert.That(nowhere.Asked, Is.InRange(8, 8 * 12), "each at most once per second");
        }

        private sealed class Open : IZombiePaths
        {
            public int Looked;

            public bool Straight(Vector3 from, Vector3 to)
            {
                Looked++;
                return true;
            }

            public int Find(Vector3 from, Vector3 to, Vector3[] corners) => 0;
        }

        /// <summary>ADR 025: the answer to "can it walk straight there?" is kept while it can still be the same.</summary>
        [Test]
        public void Straight_IsLookedUpAgain_OnlyWhenItCanHaveChanged()
        {
            var world = new ZombieTestWorld();
            var paths = new Open();
            world.Server.Paths = paths;
            var z = world.Zombie(world.Spawn(Vector3.zero));
            int walking = 0, looked = 0;
            for (var t = 0; t < 1800; t++)
            {
                var before = world.Server.Stats.Decisions;
                paths.Looked = 0;
                world.Step();
                if (world.Server.Stats.Decisions > before && z.State == ZombieState.Wander) walking++;
                looked += paths.Looked;
            }

            Assert.That(z.Target, Is.LessThan(0));
            Assert.That(walking, Is.GreaterThan(50));
            Assert.That(looked, Is.InRange(1, walking / 3), "a wanderer asks now and then");

            // One that is after a player asks at every decision, as before.
            world.Players.Add(new ZombiePrey { EntityId = ZombieTestWorld.Shooter, Feet = z.To.Position + Quaternion.Euler(0f, z.Yaw, 0f) * Vector3.forward * 20f });
            world.Step(12);
            Assert.That(z.Target, Is.EqualTo(ZombieTestWorld.Shooter));
            paths.Looked = 0;
            world.Step(30);
            Assert.That(paths.Looked, Is.EqualTo(10));
            world.Dispose();
        }

        private sealed class NoWay : IZombiePaths
        {
            public int Asked;

            public bool Straight(Vector3 from, Vector3 to) => false;

            public int Find(Vector3 from, Vector3 to, Vector3[] corners)
            {
                Asked++;
                return 0;
            }
        }

        /// <summary>A floor over a floor: what lies straight above is not reached by walking straight on below it.</summary>
        [Test]
        public void Straight_KnowsTheFloors()
        {
            var boxes = new List<GameObject>();
            var centre = new Vector3(-800f, 0f, 800f);
            void Box(Vector3 at, Vector3 size, float tilt = 0f)
            {
                var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
                box.layer = GameLayers.Level;
                box.transform.SetPositionAndRotation(centre + at, Quaternion.Euler(tilt, 0f, 0f));
                box.transform.localScale = size;
                boxes.Add(box);
            }

            try
            {
                Box(new Vector3(0f, -0.5f, 0f), new Vector3(60f, 1f, 60f));
                Box(new Vector3(0f, 2.9f, 10f), new Vector3(10f, 0.2f, 10f)); // its top is at 3 m, from z = 5 to 15
                Box(new Vector3(0f, 1.38f, -0.2f), new Vector3(4f, 0.2f, 11.2f), -16.1f); // the ramp up to it
                Physics.SyncTransforms();
                var paths = NavMeshZombiePaths.ForLevel(null);
                Assert.That(paths, Is.Not.Null);
                var corners = new Vector3[12];
                var up = centre + new Vector3(0f, 3f, 10f);
                var below = centre + new Vector3(0f, 0f, 10f);
                Assert.That(paths.Straight(centre + new Vector3(15f, 0f, 10f), up), Is.False, "under the floor it stands on");
                Assert.That(paths.Straight(up, centre + new Vector3(15f, 0f, 10f)), Is.False, "over the edge");
                Assert.That(paths.Straight(centre + new Vector3(15f, 0f, 10f), below), Is.True);
                Assert.That(paths.Straight(centre + new Vector3(15f, 0f, -20f), centre + new Vector3(-20f, 0f, -15f)), Is.True);
                var count = paths.Find(centre + new Vector3(15f, 0f, 10f), up, corners);
                Assert.That(count, Is.GreaterThan(1), "up the ramp");
                Assert.That((corners[count - 1] - up).magnitude, Is.LessThan(0.5f));
                Assert.That(paths.Straight(centre + new Vector3(0f, 0f, -12f), up), Is.True, "a ramp is a straight way too");
                NavMeshZombiePaths.ForLevel(null); // a second start in the same process
            }
            finally
            {
                NavMesh.RemoveAllNavMeshData();
                foreach (var box in boxes) Object.DestroyImmediate(box);
            }
        }

        /// <summary>The real thing: a navigation mesh from colliders, and a room whose only door is on the far side.</summary>
        [Test]
        public void TheRealPaths_LeadOutOfARoom_ThroughItsDoor_AndUpAStep()
        {
            var boxes = new List<GameObject>();
            var centre = new Vector3(800f, 0f, 800f);
            void Box(float x, float y, float z, float sx, float sy, float sz)
            {
                var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
                box.layer = GameLayers.Level;
                box.transform.position = centre + new Vector3(x, y, z);
                box.transform.localScale = new Vector3(sx, sy, sz);
                boxes.Add(box);
            }

            var definition = ScriptableObject.CreateInstance<ZombieDefinition>();
            try
            {
                Box(0f, -0.5f, 0f, 30f, 1f, 30f);
                Box(0f, 1.5f, -4f, 8f, 3f, 0.3f);
                Box(-4f, 1.5f, 0f, 0.3f, 3f, 8f);
                Box(4f, 1.5f, 0f, 0.3f, 3f, 8f);
                Box(-2.4f, 1.5f, 4f, 3.2f, 3f, 0.3f); // a door 1.6 m wide in the far wall
                Box(2.4f, 1.5f, 4f, 3.2f, 3f, 0.3f);
                Box(0f, 0.15f, -9f, 6f, 0.3f, 4f); // the player stands on a step behind the room
                Physics.SyncTransforms();

                ZombieCatalog.RegisterHitShapes(new[] { definition });
                var server = new ZombieServer();
                server.Begin(new[] { definition }, 4, 3u);
                Assert.That(server.TrySpawn(0, centre + new Vector3(0f, 0f, -1f), 0f, 10u, out var index), Is.True);
                var shooter = centre + new Vector3(0f, 0.3f, -9f);
                var players = new List<ZombiePrey> { new ZombiePrey { EntityId = PlayerId, Feet = shooter } };
                var hits = new HitLog();
                server.OnShotResolved(new FireSubmission { ShooterId = PlayerId },
                    new FireResult { Verdict = FireVerdict.Evaluated, HasOrigin = true, Origin = shooter + Vector3.up * 1.6f, NoiseRadiusCm = 6000 });
                var door = false;
                for (var tick = 11u; tick < 11u + 30u * 20u && hits.Hits.Count == 0; tick++)
                {
                    server.Step(tick, players, null, hits);
                    var at = server.Zombies[index].To.Position - centre;
                    door |= at.z > 4f && Mathf.Abs(at.x) < 1.6f;
                }

                Assert.That(door, Is.True, "through the door");
                Assert.That(hits.Hits, Is.Not.Empty, "and round the room to the player");
            }
            finally
            {
                NavMesh.RemoveAllNavMeshData();
                Object.DestroyImmediate(definition);
                foreach (var box in boxes) Object.DestroyImmediate(box);
            }
        }
    }
}
