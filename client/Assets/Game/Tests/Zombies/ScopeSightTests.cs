using System.Linq;
using Game.Net;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Game.Tests.Zombies
{
    /// <summary>What a player gets through a scope (ADR 038).</summary>
    public sealed class ScopeSightTests
    {
        private static ScopeSight Open(float yaw = 0f) => ScopeSight.Of(true, true, 8f, Vector3.zero, yaw);
        private static Vector3 At(float metres, float degrees, float up = 0f) => Quaternion.Euler(0f, degrees, 0f) * new Vector3(0f, 0f, metres) + Vector3.up * up;

        [TestCase(true, true, 8f, true)]
        [TestCase(true, true, 4f, true)]
        [TestCase(true, true, 2.5f, false)]
        [TestCase(true, true, 0f, false)]
        [TestCase(true, false, 8f, false)]
        [TestCase(false, true, 8f, false)]
        public void OnlyALivingPlayer_ThatAims_WithAStrongSight(bool alive, bool aiming, float zoom, bool open)
        {
            var sight = ScopeSight.Of(alive, aiming, zoom, Vector3.zero, 0f);
            Assert.That(sight.IsOpen, Is.EqualTo(open));
            Assert.That(sight.Sees(At(100f, 0f)), Is.EqualTo(open));
        }

        [Test]
        public void TheEdges([Values(0f, 77f, 180f, -135f)] float yaw)
        {
            var sight = Open(yaw);
            Assert.That(sight.Sees(At(159.9f, yaw)) && sight.Sees(At(150f, yaw + 11.9f)) && sight.Sees(At(150f, yaw - 11.9f)), Is.True);
            Assert.That(sight.Sees(At(160.1f, yaw)) || sight.Sees(At(150f, yaw + 12.1f)) || sight.Sees(At(150f, yaw - 12.1f)) || sight.Sees(At(20f, yaw + 180f)), Is.False);
            Assert.That(sight.Sees(At(150f, yaw, 60f)), Is.True, "seen from above: a hill does not matter");
        }

        [Test]
        public void WhoWasSeen_IsKeptForThreeSeconds()
        {
            uint until = 0;
            Assert.That(default(ScopeSight).Keeps(At(100f, 0f), 1000, ref until), Is.False);
            Assert.That(Open().Keeps(At(100f, 0f), 1000, ref until), Is.True);
            Assert.That(default(ScopeSight).Keeps(At(100f, 0f), 1089, ref until), Is.True, "lowered");
            Assert.That(Open(90f).Keeps(At(100f, 0f), 1089, ref until), Is.True, "turned away");
            Assert.That(default(ScopeSight).Keeps(At(100f, 0f), 1090, ref until), Is.False);
        }

        // ------------------------------------------------------------------ zombies

        [Test]
        public void AScope_BringsTheSleepingZombieThere_AndItLeavesAfterTheHold()
        {
            var world = new ZombieTestWorld();
            try
            {
                var ahead = world.Spawn(At(150f, 0f));
                var beside = world.Spawn(At(150f, 40f));
                world.Step(400);
                Assert.That(world.Zombie(ahead).Asleep && world.Zombie(beside).Asleep, Is.True);
                Assert.That(world.Crowd.Ghosts, Is.Empty);
                world.Sight = Open();
                world.Step(8);
                Assert.That(world.Crowd.Ghosts.Select(g => g.Index), Is.EqualTo(new[] { ahead }));
                Assert.That(world.Zombie(beside).Asleep, Is.True);
                world.Sight = default;
                world.Step(80);
                Assert.That(world.Crowd.Ghosts.Count, Is.EqualTo(1));
                world.Step(20);
                Assert.That(world.Crowd.Ghosts, Is.Empty);
            }
            finally
            {
                world.Dispose();
            }
        }

        [Test]
        public void TheScope_TakesAtMostTwentyPlaces_AndTheNearestStay()
        {
            var world = new ZombieTestWorld(200);
            try
            {
                var near = Enumerable.Range(0, 70).Select(i => world.Spawn(At(20f + i * 0.25f, 90f + i * 2.5f))).ToList();
                var far = Enumerable.Range(0, 40).Select(i => world.Spawn(At(125f + i * 0.8f, i % 9 - 4f))).ToList();
                world.Step(30);
                Assert.That(world.Crowd.Ghosts.Count, Is.EqualTo(60));
                Assert.That(world.Crowd.Ghosts.Any(g => far.Contains(g.Index)), Is.False);
                world.Sight = Open();
                world.Step(30);
                var has = world.Crowd.Ghosts.Select(g => g.Index).ToList();
                Assert.That((has.Count, has.Count(far.Contains), has.Count(near.Contains)), Is.EqualTo((60, 20, 40)));
                Assert.That(near.Take(30).All(has.Contains), Is.True, "whoever stands close never makes room");
            }
            finally
            {
                world.Dispose();
            }
        }

        /// <summary>A sight that is closed, or that sees nobody, changes nothing on the wire.</summary>
        [Test]
        public void WithoutAnybodyInIt_NotOneByteChanges()
        {
            var plain = new ZombieTestWorld(64, 11);
            var looks = new ZombieTestWorld(64, 11) { Sight = Open(180f) };
            try
            {
                foreach (var world in new[] { plain, looks })
                    for (var i = 0; i < 40; i++) world.Spawn(At(10f + i * 3.5f, i * 9 % 100 - 50f));
                for (var i = 0; i < 300; i++)
                {
                    plain.Step();
                    looks.Step();
                    Assert.That(looks.LastBytes, Is.EqualTo(plain.LastBytes), $"tick {i}");
                }
            }
            finally
            {
                plain.Dispose();
                looks.Dispose();
            }
        }

        /// <summary>Hit rules stay: a far zombie is hit when the client has it, and only then.</summary>
        [Test]
        public void OnlyWhatTheScopeBrought_CanBeHit()
        {
            var world = new ZombieTestWorld();
            try
            {
                var index = world.Spawn(At(150f, 0f));
                world.Step(20);
                Assert.That(world.Server.CanHit(ZombieTestWorld.Client, CrowdIds.ToEntity(index), new ViewTime(world.Tick - 2, 0f)), Is.False);
                world.Sight = Open();
                world.Step(20);
                Assert.That(world.Server.CanHit(ZombieTestWorld.Client, CrowdIds.ToEntity(index), new ViewTime(world.Tick - 2, 0f)), Is.True);
            }
            finally
            {
                world.Dispose();
            }
        }

        // ------------------------------------------------------------------ content

        [Test]
        public void OnlyTheLongScope_ReachesFar()
        {
            var parts = AttachmentCatalog.Load();
            foreach (var part in parts.Attachments)
                Assert.That(part.Zooms != null && part.Zooms.Any(z => z >= ScopeSight.MinZoom), Is.EqualTo(part.Id == "attachment.scope_long"), part.Id);
        }

        [Test]
        public void ThePlayers_AreSentByTheNewRule_WithTheOldDistance()
        {
            const string path = "Assets/Game/Prefabs/Net/Observers/PlayerDistance.asset";
            var rule = AssetDatabase.LoadAssetAtPath<ScriptableObject>(path);
            Assert.That(rule != null ? rule.GetType().Name : null, Is.EqualTo("PlayerSightCondition"));
            using var values = new SerializedObject(rule);
            Assert.That(values.FindProperty("_maximumDistance").floatValue, Is.EqualTo(NetInterest.PlayerViewDistance));
            Assert.That(AssetDatabase.GetDependencies("Assets/Game/Prefabs/Net/NetPlayer.prefab"), Does.Contain(path));
        }
    }
}
