using System.Linq;
using Game.Net;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Is = NUnit.Framework.Is;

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

        // ------------------------------------------------------------------ the server's own direction

        private const int Question = 15; // FishNet asks about every half second

        private static void Look(ScopeView view, float yaw, int ticks = 1)
        {
            for (var i = 0; i < ticks; i++) view.Step(true, true, 8f, Vector3.zero, yaw);
        }

        [Test]
        public void TheSightOpens_AfterAMomentOfAiming()
        {
            var view = new ScopeView();
            view.Step(true, false, 8f, Vector3.zero, 0f);
            Look(view, 0f, ScopeView.OpenTicks - 1);
            Assert.That(view.Sight.IsOpen, Is.False);
            Look(view, 0f);
            Assert.That(view.Sight.IsOpen, Is.True);
            view.Step(true, false, 8f, Vector3.zero, 0f);
            Assert.That(view.Sight.IsOpen, Is.False, "lowered");
        }

        /// <summary>
        /// A changed client whose picture stands still and that only sends other directions: 60 players in a circle, 100 m away. Step by
        /// step it sees nobody. With larger jumps it now and then meets the slow direction, and never has more than that one cone; before,
        /// it had the full circle.
        /// </summary>
        [TestCase(24f, 0)]
        [TestCase(360f / 7f, 5)]
        [TestCase(-120f, 5)]
        public void JumpingFromOneDirectionToTheNext_IsNoRadar(float jump, int most)
        {
            var view = new ScopeView();
            Look(view, 0f, 30);
            uint tick = 1000;
            bool Has(int i) => view.KeepsPlayer(i, At(100f, i * 6f + 1f), tick);
            var first = Enumerable.Range(0, 60).Where(Has).ToList();
            Assert.That(first, Is.EquivalentTo(new[] { 58, 59, 0, 1 }), "the opening: 12 degrees to each side");
            var later = new System.Collections.Generic.HashSet<int>();
            for (var question = 1; question <= 60; question++)
            {
                Look(view, question * jump, Question);
                tick += Question;
                var has = Enumerable.Range(0, 60).Where(Has).ToList();
                later.UnionWith(has);
                if (question > 6) Assert.That(has.Count, Is.LessThanOrEqualTo(most), $"question {question}");
            }

            if (most == 0) Assert.That(later.Except(first), Is.Empty);
        }

        /// <summary>Lowering the scope between two directions does not get round it: never more than an honest turn shows.</summary>
        [Test]
        public void LoweringTheScopeToTurn_ShowsNoMoreThanTurningWithIt()
        {
            int Most(System.Action<ScopeView, int> play)
            {
                var view = new ScopeView();
                var until = new uint[360];
                var most = 0;
                for (var t = 0; t < 1200; t++)
                {
                    play(view, t);
                    var has = 0;
                    for (var d = 0; d < 360; d++) if (view.Sight.Keeps(At(100f, d), 1000 + (uint)t, ref until[d])) has++;
                    if (t > 200) most = Mathf.Max(most, has);
                }

                return most;
            }

            var turning = Most((view, t) => Look(view, t * 2f));
            for (var pause = 1; pause <= 12; pause++)
            {
                var cycle = pause + ScopeView.OpenTicks + 1;
                var lowering = Most((view, t) => view.Step(true, t % cycle >= pause, 8f, Vector3.zero, t / cycle * 24f));
                Assert.That(lowering, Is.LessThanOrEqualTo(turning), $"lowered for {pause} ticks");
            }
        }

        /// <summary>A sniper who follows a player that sprints across, 80 m away, or turns ten times as fast as that, never loses them.</summary>
        [TestCase(5f)]
        [TestCase(50f)]
        [TestCase(-59f)]
        public void WhoTurnsWithTheTarget_KeepsIt(float degreesPerSecond)
        {
            var view = new ScopeView();
            Look(view, 0f, 30);
            for (var t = 0; t < 600; t++)
            {
                var yaw = t * degreesPerSecond / 30f;
                Look(view, yaw);
                Assert.That(view.Sight.Sees(At(85f, yaw + 7f)) && view.Sight.Sees(At(85f, yaw - 7f)), Is.True, $"tick {t}: all of the picture");
            }
        }

        /// <summary>Looks 90 degrees away, scope up or down, and back before the 3 seconds are over: the target never blinks.</summary>
        [Test]
        public void LookingAwayAndBack_LosesNobody([Values(true, false)] bool aims, [Values(10, 60, 72)] int away)
        {
            var view = new ScopeView();
            Look(view, 0f, 30);
            uint tick = 1000;
            for (var t = 0; t <= away + 100; t++)
            {
                var back = t == 0 || t > away;
                view.Step(true, aims || back, 8f, Vector3.zero, back ? 0f : 90f);
                if (t % Question == 0) Assert.That(view.KeepsPlayer(1, At(150f, 5f), tick + (uint)t), Is.True, $"tick {t}");
            }

            view.Step(true, false, 8f, Vector3.zero, 90f);
            for (var t = 0; t < (int)ScopeSight.HoldTicks; t++) view.Step(true, false, 8f, Vector3.zero, 90f);
            Look(view, 0f);
            Assert.That(view.Sight.IsOpen, Is.False, "too long ago: it opens like any other direction");
        }

        /// <summary>Going back to where it was open gives a changed client no more than the allowed turning speed does.</summary>
        [Test]
        public void GoingBackToRememberedDirections_IsNoRadarEither()
        {
            var random = new System.Random(5);
            for (var game = 0; game < 40; game++)
            {
                var view = new ScopeView();
                var until = new uint[360];
                float yaw = 0f, speed = 0f, home = 0f;
                for (var t = 0; t < 1500; t++)
                {
                    if (random.Next(25) == 0)
                    {
                        speed = (float)(random.NextDouble() * 4.0 - 2.0);
                        var old = yaw;
                        yaw = random.Next(3) == 0 ? home : random.Next(3) == 0 ? random.Next(360) : yaw;
                        home = old;
                    }

                    yaw += speed;
                    Look(view, yaw);
                    var has = 0;
                    for (var d = 0; d < 360; d++) if (view.Sight.Keeps(At(100f, d), 1000 + (uint)t, ref until[d])) has++;
                    Assert.That(has, Is.LessThanOrEqualTo(3 * 25 + (int)(ScopeView.TurnPerSecond * 3f)), $"game {game}, tick {t}");
                }
            }
        }

        /// <summary>A quick turn of the wrist onto somebody in the picture: the sight closes for a moment, the target is held.</summary>
        [Test]
        public void AQuickMoveInsideThePicture_LosesNobody()
        {
            var view = new ScopeView();
            Look(view, 0f, 30);
            Assert.That(view.KeepsPlayer(1, At(150f, 11f), 1000), Is.True);
            for (var t = 1; t <= 200; t++)
            {
                Look(view, 11f);
                Assert.That(view.KeepsPlayer(1, At(150f, 11f), 1000 + (uint)t), Is.True, $"tick {t}");
            }

            Assert.That(view.Sight.Sees(At(150f, 11f)), Is.True);
        }

        [Test]
        public void OnlyAFewPlayers_AreHeld_AndSomebodyElseWithTheNumberIsNot()
        {
            var view = new ScopeView();
            Look(view, 0f, 30);
            Assert.That(Enumerable.Range(0, 10).Count(i => view.KeepsPlayer(i, At(100f, i), 1000)), Is.EqualTo(10), "seen: as many as there are");
            view.Step(true, false, 8f, Vector3.zero, 0f);
            for (uint tick = 1001; tick < 1090; tick += 8)
                Assert.That(Enumerable.Range(0, 10).Count(i => view.KeepsPlayer(i, At(100f, i), tick)), Is.EqualTo(ScopeView.MaxHeldPlayers));
            view.Forget(0);
            Assert.That(view.KeepsPlayer(0, At(100f, 0f), 1089), Is.False);
            Assert.That(Enumerable.Range(0, 10).Any(i => view.KeepsPlayer(i, At(100f, i), 1090)), Is.False);
        }

        [Test]
        public void ATick_AllocatesNothing()
        {
            var view = new ScopeView();
            void Work()
            {
                for (uint t = 0; t < 500; t++)
                {
                    Look(view, t * 1.5f);
                    for (var i = 0; i < 24; i++) view.KeepsPlayer(i, At(100f, i * 15f), 1000 + t);
                }
            }

            Work();
            Assert.That(Work, ConstraintExtensions.AllocatingGCMemory(Is.Not));
        }

        // ------------------------------------------------------------------ zombies

        /// <summary>A server with few zombies for each player: what bites comes before what a scope shows.</summary>
        [Test]
        public void WithFewPlaces_TheScopeGetsAThird()
        {
            var world = new ZombieTestWorld(64, 7, 21) { Sight = Open() };
            try
            {
                var near = Enumerable.Range(0, 30).Select(i => world.Spawn(At(2f + i, 90f + i * 5f))).ToList();
                var far = Enumerable.Range(0, 30).Select(i => world.Spawn(At(125f + i, i % 9 - 4f))).ToList();
                world.Step(30);
                var has = world.Crowd.Ghosts.Select(g => g.Index).ToList();
                Assert.That((has.Count(far.Contains), has.Count(near.Contains)), Is.EqualTo((7, 14)));
                Assert.That(has, Does.Contain(near[0]));
            }
            finally
            {
                world.Dispose();
            }
        }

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
