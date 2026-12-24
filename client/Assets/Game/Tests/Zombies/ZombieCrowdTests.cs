using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Game.Net;
using Game.Net.Combat;
using Game.Zombies;
using Game.Zombies.Server;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Debug = UnityEngine.Debug;
using Is = UnityEngine.TestTools.Constraints.Is;
using Object = UnityEngine.Object;

namespace Game.Tests.Zombies
{
    /// <summary>Movement, attacks, who sees what, the wire, and shots through the real hit validation (ADR 006 Z4-Z6, Z9).</summary>
    public sealed class ZombieCrowdTests
    {
        private const int PlayerId = 9;
        private ZombieTestWorld _world;

        private sealed class Story : IZombieCrowdListener
        {
            public readonly List<string> Lines = new List<string>();
            public void Entered(ZombieGhost ghost) => Lines.Add($"enter {ghost.Index} {ghost.Loss} {ghost.Dead}");
            public void Left(ZombieGhost ghost) => Lines.Add($"left {ghost.Index}");
            public void OwnShot(ZombieGhost ghost, Vector3 point, Vector3 direction) => Lines.Add($"puff {ghost.Index}");
            public void Happened(ZombieGhost ghost, in ZombieEvent what) => Lines.Add($"{what.Kind} {what.Part} {what.Tick}");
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

        // ------------------------------------------------------------------ taken away by an admin (ADR 045)

        [Test]
        public void RemovedZombies_AreGoneWithoutADeath_AndGuardsStay()
        {
            var near = _world.Spawn(new Vector3(5f, 0f, 0f));
            var alsoNear = _world.Spawn(new Vector3(0f, 0f, 8f));
            var guard = _world.Spawn(new Vector3(-5f, 0f, 0f));
            var far = _world.Spawn(new Vector3(30f, 0f, 0f));
            var corpse = _world.Spawn(new Vector3(0f, 0f, -5f));
            _world.Server.SetGuard(guard);
            _world.Hit(corpse, ZombiePart.Head, 1000);
            _world.Step(5);
            var before = _world.Server.Stats;
            Assert.That((before.Alive, before.Corpses, before.Deaths), Is.EqualTo((4, 1, 1)));
            _world.Hit(near, ZombiePart.Head, 1000); // a shot that was under way

            Assert.That(_world.Server.RemoveNear(Vector3.zero, 15f, _world.Tick), Is.EqualTo(2));
            Assert.That(new[] { near, alsoNear, guard, far }.Select(i => _world.Server.GenerationOf(i) != 0u), Is.EqualTo(new[] { false, false, true, true }));
            Assert.That(_world.Server.RemoveNear(Vector3.zero, 15f, _world.Tick), Is.Zero, "once");

            _world.Step();
            Assert.That(_world.In.Leaves, Is.EquivalentTo(new[] { near, alsoNear }), "whoever saw them hears it in the next tick");
            Assert.That(_world.In.Events, Is.Empty);
            Assert.That(_world.In.Confirms, Is.Empty, "no hit marker, no kill");
            var after = _world.Server.Stats;
            Assert.That((after.Alive, after.Corpses, after.Deaths), Is.EqualTo((2, 1, 1)), "the corpse lies on, and no new one");
        }

        [Test]
        public void ThePlaceOfARemovedZombie_IsUsedAgain_ButNotWhileShotsReachBack_AndNotAsAGuard()
        {
            _world.Dispose();
            _world = new ZombieTestWorld(1);
            var index = _world.Spawn(Vector3.zero);
            var first = _world.Server.GenerationOf(index);
            _world.Step(3);
            Assert.That(_world.Server.RemoveNear(Vector3.zero, 5f, _world.Tick), Is.EqualTo(1));
            Assert.That(_world.Server.TrySpawn(0, Vector3.zero, 0f, _world.Tick, out _), Is.False);
            _world.Step((int)ZombieServer.ReuseAfterTicks);
            Assert.That(_world.Spawn(Vector3.zero), Is.EqualTo(index));
            Assert.That(_world.Server.GenerationOf(index), Is.Not.Zero.And.Not.EqualTo(first));

            _world.Server.SetGuard(index);
            Assert.That(_world.Server.RemoveNear(Vector3.zero, 5f, _world.Tick), Is.Zero);
            _world.Hit(index, ZombiePart.Head, 1000);
            _world.Step(30 * 30);
            Assert.That(_world.Spawn(Vector3.zero), Is.EqualTo(index));
            Assert.That(_world.Server.RemoveNear(Vector3.zero, 5f, _world.Tick), Is.EqualTo(1), "a new one guards nothing");
        }

        [TestCase(0f)]
        [TestCase(-3f)]
        [TestCase(float.NaN)]
        public void NoDistance_RemovesNobody(float metres)
        {
            _world.Spawn(Vector3.zero);
            Assert.That(_world.Server.RemoveNear(Vector3.zero, metres, _world.Tick), Is.Zero);
            Assert.That(_world.Server.Alive, Is.EqualTo(1));
        }

        // ------------------------------------------------------------------ the gate: drawn == rewound

        [Test]
        public void WhatTheClientDraws_IsExactlyWhatTheServerRewindsTo()
        {
            LongestStepsFrom40();
            var random = new System.Random(5);
            for (var i = 0; i < 12; i++) _world.Spawn(new Vector3(random.Next(-12, 12), 0f, random.Next(-12, 12)), random.Next(360));
            _world.Level.Walls.Add(new Bounds(new Vector3(4f, 1f, 4f), new Vector3(6f, 3f, 1f)));
            Player(new Vector3(8f, 0f, 8f));
            int compared = 0, crawling = 0, running = 0, missing = 0;
            var intervals = new Dictionary<int, int>();
            for (var t = 0; t < 900; t++)
            {
                if (t % 40 == 20)
                {
                    var part = (ZombiePart)random.Next(2, ZombieAnatomy.Count);
                    _world.Hit(random.Next(12), part, 60, input: (uint)t + 1);
                }

                if (t % 150 == 149) Player(new Vector3(random.Next(-60, 60), 0f, random.Next(-60, 60)));
                _world.Step();
                if (t < 8) continue;

                // Views only go forward, by uneven steps, like a real client's.
                var view = new ViewTime(_world.Tick - 4, random.Next(0, 256) / 256f);
                _world.Crowd.Advance(view);
                using (_world.Validation.History.Rewind(view))
                {
                    foreach (var ghost in _world.Crowd.Ghosts)
                    {
                        if (!ghost.Drawn || !ghost.Hittable) continue;
                        Assert.That(_world.Validation.History.TryGetActivePose(CrowdIds.ToEntity(ghost.Index), out var server), Is.True);
                        Assert.That(ghost.Pose.Feet, Is.EqualTo(server.Feet), $"tick {view.Tick} zombie {ghost.Index}");
                        Assert.That(ghost.Pose.Yaw, Is.EqualTo(server.Yaw));
                        Assert.That(ghost.Pose.Body, Is.EqualTo(server.Body));
                        Assert.That(ghost.Pose.Missing, Is.EqualTo(server.Missing));
                        Assert.That(_world.Server.CanHit(ZombieTestWorld.Client, CrowdIds.ToEntity(ghost.Index), view), Is.True);
                        compared++;
                        if (server.Body == ZombieHitShapes.Body(0, ZombieStance.Crawl)) crawling++;
                        if (server.Body == ZombieHitShapes.Body(0, ZombieStance.Run)) running++;
                        if (server.Missing != 0) missing++;
                        if ((ghost.Flags & ZombieKeyFlags.Moving) != 0) intervals[ZombieKey.Interval(ghost.Flags)] = intervals.GetValueOrDefault(ZombieKey.Interval(ghost.Flags)) + 1;
                    }
                }
            }

            Assert.That(_world.Crowd.Unknown, Is.EqualTo(0));
            Assert.That(compared, Is.GreaterThan(3000));
            Assert.That(crawling, Is.GreaterThan(100));
            Assert.That(running, Is.GreaterThan(100));
            Assert.That(missing, Is.GreaterThan(100));
            foreach (var ticks in new[] { ZombieKey.NearTicks, ZombieKey.FarTicks, ZombieKey.RareTicks })
            {
                Assert.That(intervals.GetValueOrDefault(ticks), Is.GreaterThan(50), $"every rate must be seen: {ticks}");
            }
        }

        [Test]
        public void AShotAtADrawnLimb_OfARunningZombie_TakesThatLimb_ThroughTheRealValidation()
        {
            var index = _world.Spawn(new Vector3(2f, 0f, 20f), 180f);
            Player(Vector3.zero);
            _world.Step(40);
            var view = new ViewTime(_world.Tick - 4, 0.375f);
            _world.Crowd.Advance(view);
            Assert.That(_world.Crowd.TryGet(index, out var ghost), Is.True);
            Assert.That(ghost.Pose.Body, Is.EqualTo(ZombieHitShapes.Body(0, ZombieStance.Run)));
            HitBodies.Get(ghost.Pose.Body).TryGetCentre(ghost.Pose, (int)ZombiePart.ShinR, out var shin);

            var eye = new Vector3(0f, 1.6f, 0f);
            var direction = (shin - eye).normalized;
            Assert.That(_world.Crowd.Raycast(eye, direction, 100f, out var aimed, out _), Is.True);
            Assert.That(aimed.Part, Is.EqualTo((byte)ZombiePart.ShinR));
            Fire(eye, direction, view, ZombieTestWorld.Gun(45));
            _world.Step();
            Assert.That(_world.Zombie(index).Loss, Is.EqualTo(LimbLoss.ShinR | LimbLoss.FootR));
            Assert.That(_world.PlayerHits.Hits, Is.Empty);
            Assert.That(_world.In.Confirms.Single().Region, Is.EqualTo(HitboxRegion.Legs));
        }

        private sealed class ClientFilter : IHitTargetFilter
        {
            public ZombieServer Server;
            public bool CanHit(int entityId, ViewTime view) => CrowdIds.IsCrowd(entityId) && Server.CanHit(ZombieTestWorld.Client, entityId, view);
        }

        private void Fire(Vector3 eye, Vector3 direction, ViewTime view, in WeaponSettings gun)
        {
            AimMath.YawPitch(direction, out var yaw, out var pitch);
            var input = _world.Tick;
            _world.Validation.RecordShooterInput(ZombieTestWorld.Shooter, new ShooterSnapshot
            {
                InputTick = input, ServerTick = _world.Tick, Feet = eye - Vector3.up * HitboxLayout.Active.EyeHeight(Posture.Stand),
                Yaw = yaw, Pitch = pitch, Fire = true, Weapon = gun, Kind = gun.ShotKind, Pellets = 1,
            });
            var status = _world.Validation.SubmitFire(new FireSubmission
            {
                ShooterId = ZombieTestWorld.Shooter, ShooterClientId = ZombieTestWorld.Client, ArrivalTick = _world.Tick,
                SenderTick = input, RoundTripTicks = 8d, Targets = new ClientFilter { Server = _world.Server },
                Request = new FireRequest { Direction = direction, InputTick = input, Tick = view.Tick, Alpha = view.Alpha },
            }, out var result);
            Assert.That(status, Is.EqualTo(FireSubmitStatus.Validated));
            Assert.That(result.Verdict, Is.EqualTo(FireVerdict.Evaluated));
        }

        [Test]
        public void AZombieOutsideTheClientsSet_OrDead_OrNotYetShown_CannotBeHit()
        {
            var near = _world.Spawn(new Vector3(0f, 0f, 10f), 180f);
            _world.Step(20);
            var far = _world.Spawn(new Vector3(0f, 0f, 200f), 180f);
            _world.Step(20);
            bool Can(int index, uint back, float alpha = 0f) =>
                _world.Server.CanHit(ZombieTestWorld.Client, CrowdIds.ToEntity(index), new ViewTime(_world.Tick - back, alpha));
            Assert.That(Can(near, 3), Is.True);
            Assert.That(Can(near, 45), Is.False, "before it entered");
            Assert.That(Can(far, 3), Is.False, "200 m away");
            Assert.That(_world.Server.CanHit(77, CrowdIds.ToEntity(near), new ViewTime(_world.Tick - 3, 0f)), Is.False, "unknown client");

            _world.Hit(near, ZombiePart.Head, 100);
            _world.Step(3); // dead since 2 ticks ago
            Assert.That(Can(near, 4), Is.True, "still alive in that picture");
            Assert.That(Can(near, 3, 0.5f), Is.False);
            Assert.That(Can(near, 2), Is.False);

            _world.ClientAt = new Vector3(0f, 0f, 200f);
            _world.Step(20);
            Assert.That(Can(far, 3), Is.True);
            _world.ClientAt = Vector3.zero;
            _world.Step(10);
            Assert.That(Can(far, 1), Is.False, "left the set");
            Assert.That(Can(far, 10), Is.True, "but it was drawn back then");
        }

        // ------------------------------------------------------------------ replication

        [Test]
        public void ALateJoiner_SeesTheCutZombie_WithoutReplayedGore_AndEventsWaitForTheirTick()
        {
            var index = _world.Spawn(new Vector3(0f, 0f, 10f));
            _world.ClientListens = false;
            _world.Step(5);
            _world.Hit(index, ZombiePart.UpperArmR, 40);
            _world.Step(5);
            var story = new Story();
            _world.Crowd.Listener = story;
            _world.ClientListens = true;
            _world.Step(3);
            _world.Crowd.Advance(new ViewTime(_world.Tick - 3, 0.9f));
            Assert.That(story.Lines, Is.Empty, "its first tick is not reached yet");
            Assert.That(_world.Crowd.AnyDrawn, Is.False);
            _world.Crowd.Advance(new ViewTime(_world.Tick - 2, 0f));
            Assert.That(story.Lines.Single(), Is.EqualTo($"enter {index} UpperArmR, ForearmR, HandR False"));

            _world.Hit(index, ZombiePart.Head, 100, input: 9);
            _world.Step();
            var death = _world.Tick;
            _world.Step(3);
            _world.Crowd.Advance(new ViewTime(death - 1, 0.4f));
            _world.Crowd.TryGet(index, out var ghost);
            Assert.That(ghost.Dead, Is.False);
            Assert.That(ghost.Hittable, Is.False, "the blend already reaches into its death");
            Assert.That(story.Lines.Count, Is.EqualTo(1));
            _world.Crowd.Advance(new ViewTime(death - 1, 0.5f));
            Assert.That(ghost.Dead, Is.True);
            Assert.That(story.Lines.Skip(1), Is.EqualTo(new[] { $"Sever Head {death}", $"Death Head {death}" }));
        }

        [Test]
        public void ACorpse_GoesAway_AndItsIndexIsNotReusedWhileAShotCouldStillReachBack()
        {
            _world.Definition.Settings.CorpseMs = 2000;
            for (var i = 0; i < 64; i++) _world.Spawn(new Vector3(i % 8 * 2f, 0f, i / 8 * 2f));
            Assert.That(_world.Server.TrySpawn(0, Vector3.zero, 0f, _world.Tick, out _), Is.False, "full");
            _world.Step(30);
            Assert.That(_world.Crowd.Ghosts.Count, Is.EqualTo(ZombieCrowdRules.Default.MaxPerClient));
            _world.Hit(3, ZombiePart.Head, 100);
            _world.Step(61);
            Assert.That(_world.Crowd.TryGet(3, out _), Is.False, "the corpse left");
            Assert.That(_world.Server.Stats.Corpses, Is.EqualTo(0));
            Assert.That(_world.Server.TrySpawn(0, Vector3.zero, 0f, _world.Tick, out _), Is.False, "too early");
            _world.Step((int)ZombieServer.ReuseAfterTicks);
            Assert.That(_world.Server.TrySpawn(0, Vector3.zero, 0f, _world.Tick, out var reused), Is.True);
            Assert.That(reused, Is.EqualTo(3));
            _world.Step(6);
            Assert.That(_world.Server.CanHit(ZombieTestWorld.Client, CrowdIds.ToEntity(3), new ViewTime(_world.Tick - 20, 0f)), Is.False);
        }

        [Test]
        public void WalkingAlongACellLine_DoesNotMakeZombiesComeAndGo()
        {
            _world.Definition.Settings.WanderRadiusCm = 0;
            _world.Spawn(new Vector3(60f, 0f, 1f)); // only in reach from the cell of x >= 0
            _world.ClientAt = new Vector3(1f, 0f, 1f);
            _world.Step(6);
            Assert.That(_world.Crowd.Ghosts.Count, Is.EqualTo(1));
            for (var i = 0; i < 20; i++)
            {
                _world.ClientAt = new Vector3(i % 2 == 0 ? 1.5f : -1.5f, 0f, 1f);
                _world.Step(3);
            }

            Assert.That(_world.Server.Stats.Enters, Is.EqualTo(1));
            _world.ClientAt = new Vector3(-5f, 0f, 1f);
            _world.Step(6);
            Assert.That(_world.Crowd.Ghosts.Count, Is.EqualTo(0));
        }

        [Test]
        public void InACrowd_TheLivingComeBeforeTheCorpses_AndTheDeadLetAKeptShotThrough()
        {
            LimitTo40();
            _world.Definition.Settings.WanderRadiusCm = 0;
            for (var i = 0; i < 60; i++) _world.Spawn(new Vector3(0f, 0f, 10f + i * 0.3f));
            _world.Step(30);
            for (var i = 0; i < 20; i++) _world.Hit(i, ZombiePart.Head, 500, input: (uint)i + 1u);
            _world.Step(1);
            var died = _world.Tick;
            Assert.That(_world.Server.IsDeadAt(CrowdIds.ToEntity(0), new ViewTime(died - 1, 0f)), Is.False);
            Assert.That(_world.Server.IsDeadAt(CrowdIds.ToEntity(0), new ViewTime(died - 1, 0.5f)), Is.True);
            Assert.That(_world.Server.IsDeadAt(CrowdIds.ToEntity(59), new ViewTime(died, 0f)), Is.False);
            _world.Step(30);
            var living = 0;
            foreach (var ghost in _world.Crowd.Ghosts) living += _world.Zombie(ghost.Index).State == ZombieState.Dead ? 0 : 1;
            Assert.That(living, Is.EqualTo(36), "20 without the rule; the four corpses at the player's feet may stay");
        }

        /// <summary>These crowds of 60 must be more than a player is sent, whatever the shipped limit is.</summary>
        private void LimitTo40()
        {
            var rules = ZombieCrowdRules.Default;
            rules.MaxPerClient = 40;
            _world.Server.Begin(new[] { _world.Definition }, 64, 7, rules);
        }

        [Test]
        public void TheCap_KeepsTheNearest_AndDoesNotFlicker()
        {
            LimitTo40();
            for (var i = 0; i < 60; i++) _world.Spawn(new Vector3(0f, 0f, 1f + i * 0.6f));
            _world.Definition.Settings.WanderRadiusCm = 0;
            _world.Step(60);
            Assert.That(_world.Crowd.Ghosts.Count, Is.EqualTo(40));
            var before = _world.Server.Stats.Enters;
            for (var i = 0; i < 60; i++)
            {
                _world.ClientAt = new Vector3(0f, 0f, i % 2 == 0 ? 0.5f : -0.5f);
                _world.Step(3);
            }

            Assert.That(_world.Server.Stats.Enters, Is.EqualTo(before));
        }

        [Test]
        public void TheLimits_AreRules_AndTheStatsSayWhenTheyBind()
        {
            _world.Server.Begin(new[] { _world.Definition }, 64, 7, new ZombieCrowdRules { MaxPerClient = 10, MaxEntersPerUpdate = 3 });
            _world.Definition.Settings.WanderRadiusCm = 0;
            for (var i = 0; i < 8; i++) _world.Spawn(new Vector3(0f, 0f, 1f + i * 2f));
            _world.Step(1);
            Assert.That(_world.Crowd.Ghosts.Count, Is.EqualTo(3));
            _world.Step(30);
            Assert.That(_world.Crowd.Ghosts.Count, Is.EqualTo(8));
            Assert.That(_world.Server.Stats.SetsCapped, Is.EqualTo(0));
            Assert.That(_world.Server.Stats.EntersWaited, Is.EqualTo(2));
            for (var i = 0; i < 8; i++) _world.Spawn(new Vector3(1f, 0f, 1f + i * 2f));
            _world.Server.TakeClientStats(ZombieTestWorld.Client, out _);
            _world.Step(30);
            Assert.That(_world.Crowd.Ghosts.Count, Is.EqualTo(10));
            Assert.That(_world.Server.TakeClientStats(ZombieTestWorld.Client, out var client), Is.True);
            Assert.That((client.Set, client.InReach, client.Updates, client.Capped), Is.EqualTo((10, 16, 10, 10)));
            Assert.That(_world.Server.Stats.BeyondCap, Is.EqualTo(60));
            Assert.That(_world.Server.TakeClientStats(77, out _), Is.False);
        }

        /// <summary>As with -zombieFastRate 20 -zombieRareRate 40: longer steps from 25 m (their sight) and the longest from 40 m on.</summary>
        private void LongestStepsFrom40()
        {
            var rules = ZombieCrowdRules.Default;
            rules.FastRateM = 20f;
            rules.RareRateM = 40f;
            _world.Server.Begin(new[] { _world.Definition }, 64, 7, rules);
        }

        /// <summary>By default one that somebody can shoot at through a scope answers a hit as fast as ever.</summary>
        [Test]
        public void TheLongestSteps_StartWhereNobodyShoots([Values(60f, 78f, 90f)] float metres)
        {
            var z = _world.Zombie(_world.Spawn(Vector3.zero));
            var longest = 0u;
            for (var t = 0; t < 1500; t++)
            {
                _world.Players.Clear();
                _world.Players.Add(new ZombiePrey { EntityId = PlayerId, Feet = z.To.Position + new Vector3(0f, 0f, metres), Ignored = true });
                var before = z.To.Tick;
                _world.Step();
                if (z.Moved && z.To.Tick != before) longest = System.Math.Max(longest, z.To.Tick - _world.Tick);
            }

            Assert.That(longest, Is.EqualTo((uint)(metres > 80f ? ZombieKey.RareTicks : ZombieKey.FarTicks)));
        }

        /// <summary>The owner's rule: saving must not be felt. Only idle zombies too far off to see anybody take longer steps.</summary>
        [Test]
        public void OnlyIdleOnes_TakeLongerSteps_AndOnlyWhenAsked([Values(10f, 24f, 30f, 38f)] float metres, [Values] bool chasing, [Values] bool asked)
        {
            if (asked) LongestStepsFrom40();
            var z = _world.Zombie(_world.Spawn(Vector3.zero, chasing ? 0f : 180f));
            Assert.That(z.Settings.SightCm, Is.EqualTo(2500), "the distances here are made for this");
            var intervals = new HashSet<uint>();
            for (var t = 0; t < 1500; t++)
            {
                if (chasing) z.Target = -1;
                Player(z.To.Position + new Vector3(0f, 0f, metres)); // always as far away
                if (chasing)
                {
                    z.Target = PlayerId;
                    z.TargetSeen = _world.Tick;
                    z.TargetFeet = _world.Players[0].Feet;
                    z.GiveUpAt = _world.Tick + 100;
                }
                else
                {
                    var ignored = _world.Players[0];
                    ignored.Ignored = true; // it wanders on whatever it could see
                    _world.Players[0] = ignored;
                }

                var before = z.To.Tick;
                _world.Step();
                if (z.Moved && z.To.Tick != before) intervals.Add(z.To.Tick - _world.Tick);
            }

            Assert.That(intervals.Contains(ZombieKey.NearTicks), Is.True, "every turn, and everything that is not idle");
            Assert.That(intervals.Contains(ZombieKey.FarTicks), Is.EqualTo(asked && !chasing && metres > 25f));
            Assert.That(intervals.Count, Is.LessThanOrEqualTo(2));
        }

        /// <summary>
        /// A scope shows an idle zombie 60 m away as large as one 10 m away. Walking there in long steps it must look the same: no
        /// jump, no change of pace, no gliding sideways.
        /// </summary>
        [Test]
        public void AnIdleWalk_LooksTheSame_ThroughAScope([Values(10f, 30f, 60f)] float metres)
        {
            LongestStepsFrom40();
            var random = new System.Random(2);
            for (var i = 0; i < 12; i++) _world.Spawn(new Vector3(i * 6f - 23f, 0f, 39f - metres + random.Next(-2, 2)), random.Next(360));
            var eye = new Vector3(10f, 0f, 39f); // so that all stay in the cells it is sent
            var pace = _world.Zombie(0).Settings.SpeedCmPerS(LimbLoss.None, false) * 0.01f;
            var turn = _world.Zombie(0).Settings.TurnDegreesPerS;
            var feet = new Dictionary<int, HitboxPose>();
            var seen = new Dictionary<int, int>();
            var picture = 0;
            var keys = new Dictionary<int, int>();
            var sideways = new List<float>();
            float fastest = 0f, quickest = 0f;
            for (var t = 0; t < 3600; t++)
            {
                _world.Players.Clear();
                _world.Players.Add(new ZombiePrey { EntityId = PlayerId, Feet = eye, Ignored = true });
                _world.ClientAt = eye;
                _world.Step();
                if (t < 10) continue;
                foreach (var move in _world.In.Moves)
                {
                    var ticks = ZombieKey.Interval(move.Flags);
                    keys[ticks] = keys.GetValueOrDefault(ticks) + 1;
                }

                for (var frame = 0; frame < 4; frame++) // 120 pictures a second
                {
                    _world.Crowd.Advance(new ViewTime(_world.Tick - 4, frame * 0.25f));
                    picture++;
                    foreach (var ghost in _world.Crowd.Ghosts)
                    {
                        if (!ghost.Drawn) continue;
                        if (feet.TryGetValue(ghost.Index, out var last) && seen[ghost.Index] == picture - 1)
                        {
                            var way = ghost.Pose.Feet - last.Feet;
                            fastest = Mathf.Max(fastest, way.magnitude * 120f);
                            quickest = Mathf.Max(quickest, Mathf.Abs(Mathf.DeltaAngle(last.Yaw, ghost.Pose.Yaw)) * 120f);
                            if (way.magnitude * 120f > pace * 0.5f) sideways.Add(Vector3.Angle(way, Quaternion.Euler(0f, ghost.Pose.Yaw, 0f) * Vector3.forward));
                        }

                        feet[ghost.Index] = ghost.Pose;
                        seen[ghost.Index] = picture;
                    }
                }
            }

            Assert.That(_world.Server.Stats.Enters, Is.EqualTo(12), "all in view all the time");
            sideways.Sort();
            Debug.Log($"[Zombies] an idle walk at {metres:0} m: keyframes " + string.Join(", ", keys.OrderBy(k => k.Key).Select(k => $"{k.Value} of {k.Key} ticks")) +
                      $"; pace {pace:0.00}, fastest picture {fastest:0.00} m/s; turn {turn}, quickest {quickest:0} degrees/s; walks beside its facing: p50 " +
                      $"{sideways[sideways.Count / 2]:0.0}, p99 {sideways[sideways.Count * 99 / 100]:0.0}, most {sideways[sideways.Count - 1]:0.0} degrees");
            Assert.That(fastest, Is.LessThan(pace * 1.15f + 0.8f), "no jump: its pace, and at most a push from another one");
            Assert.That(quickest, Is.LessThan(turn * 1.3f), "no snap");
            Assert.That(sideways[sideways.Count * 99 / 100], Is.LessThan(turn * 0.1f + 6f), "as little as near a player");
        }

        [Test]
        public void Codec_RoundTripsEveryField_AndSurvivesGarbage()
        {
            var random = new System.Random(11);
            var m = new ZombieMessage();
            var back = new ZombieMessage();
            for (var round = 0; round < 300; round++)
            {
                m.Clear();
                m.Tick = (uint)random.Next(1000, int.MaxValue);
                for (var i = random.Next(3); i > 0; i--) m.Leaves.Add(random.Next(65536));
                for (var i = random.Next(3); i > 0; i--)
                {
                    var moving = random.Next(2) == 0;
                    var to = Key(random, moving ? m.Tick + (uint)random.Next(1, 7) : m.Tick);
                    m.Enters.Add(new ZombieEnter
                    {
                        Index = random.Next(65536), Definition = (byte)random.Next(84), Outfit = (uint)random.Next(1 << 28),
                        Loss = ZombieAnatomy.Normalize((LimbLoss)random.Next(1 << 14)), Dead = random.Next(2) == 0,
                        HelmetLost = random.Next(2) == 0,
                        To = to, From = moving ? Key(random, m.Tick - (uint)random.Next(6)) : to,
                    });
                }

                for (var i = random.Next(150); i > 0; i--)
                {
                    var size = random.Next(10) == 0 ? 5000 : random.Next(2) == 0 ? 31 : 127;
                    var height = size == 31 && random.Next(3) > 0 ? 8 : size;
                    var keeps = random.Next(2) == 0;
                    m.Moves.Add(new ZombieMove
                    {
                        Index = random.Next(65536), KeepsYaw = keeps, Yaw = keeps ? (byte)0 : (byte)random.Next(256), Flags = (ZombieKeyFlags)random.Next(32),
                        Step = random.Next(8) == 0 ? Vector3Int.zero : new Vector3Int(random.Next(-size - 1, size + 1), random.Next(-height, height), random.Next(-size - 1, size + 1)),
                    });
                }

                // Every index once, in order; the ends of the range too.
                var moves = m.Moves.GroupBy(x => x.Index).Select(x => x.First()).OrderBy(x => x.Index).ToList();
                m.Moves.Clear();
                m.Moves.AddRange(moves);
                if (round % 10 == 0)
                {
                    m.Moves.RemoveAll(x => x.Index == 0 || x.Index == 65535);
                    m.Moves.Insert(0, new ZombieMove { Index = 0, KeepsYaw = true });
                    m.Moves.Add(new ZombieMove { Index = 65535, Yaw = 1 });
                }

                for (var i = random.Next(6); i > 0; i--)
                {
                    m.Events.Add(new ZombieEvent
                    {
                        Index = random.Next(65536), Kind = (ZombieEventKind)random.Next(5), Part = (ZombiePart)random.Next(14),
                        Direction = (byte)random.Next(256), Data = (byte)random.Next(256), Own = random.Next(2) == 0, Tick = m.Tick,
                        ShooterClientId = -1,
                    });
                }

                for (var i = random.Next(3); i > 0; i--)
                {
                    m.Confirms.Add(new ZombieConfirm { Index = random.Next(65536), Region = (HitboxRegion)random.Next(1, 5), Killed = random.Next(2) == 0, Blocked = random.Next(2) == 0, DamageCentiHp = random.Next(65536) });
                }

                var bytes = new List<byte>();
                var sink = new ByteSink { Bytes = bytes };
                ZombieCodec.Write(ref sink, m);
                var source = new ByteSource { Cursor = new ByteCursor { Bytes = bytes.ToArray() } };
                Assert.That(ZombieCodec.Read(ref source, back), Is.True);
                Assert.That(source.Remaining, Is.EqualTo(0));
                Assert.That(back.Tick, Is.EqualTo(m.Tick));
                Assert.That(back.Leaves, Is.EqualTo(m.Leaves));
                Assert.That(back.Enters, Is.EqualTo(m.Enters));
                Assert.That(back.Moves, Is.EqualTo(m.Moves));
                Assert.That(back.Events, Is.EqualTo(m.Events));
                Assert.That(back.Confirms, Is.EqualTo(m.Confirms));

                // Cut short, and with flipped bytes: refused or read, but never past the end (ByteSource throws then).
                var cut = new ByteSource { Cursor = new ByteCursor { Bytes = bytes.Take(random.Next(bytes.Count)).ToArray() } };
                if (!ZombieCodec.Read(ref cut, back)) Assert.That(back.IsEmpty, Is.True);
                for (var i = 0; i < 4; i++) bytes[random.Next(bytes.Count)] = (byte)random.Next(256);
                var broken = new ByteSource { Cursor = new ByteCursor { Bytes = bytes.ToArray() } };
                ZombieCodec.Read(ref broken, back);
            }
        }

        private static ZombieKey Key(System.Random random, uint tick) => new ZombieKey
        {
            Tick = tick, Yaw = (byte)random.Next(256), Flags = (ZombieKeyFlags)random.Next(32),
            Feet = new Vector3Int(random.Next(-50000, 50000), random.Next(-500, 500), random.Next(-50000, 50000)),
        };

        // ------------------------------------------------------------------ movement and attacks

        [Test]
        public void ItChasesRoundACorner_StopsInFront_AndHurtsThePlayer_WhoCanStepAway()
        {
            var index = _world.Spawn(new Vector3(0f, 0f, 8f), 180f);
            Player(Vector3.zero);
            _world.Step(30 * 5);
            var z = _world.Zombie(index);
            Assert.That(z.To.Position.magnitude, Is.InRange(0.6f, 1.2f));
            Assert.That(_world.PlayerHits.Hits, Is.Not.Empty);
            Assert.That(_world.PlayerHits.Damage, Is.All.EqualTo(1500));
            var hit = _world.PlayerHits.Hits[0];
            Assert.That(hit.VictimId, Is.EqualTo(PlayerId));
            Assert.That(hit.AttackerClientId, Is.EqualTo(KillFeed.ZombieClientId));

            // Step away in every windup: nothing lands.
            var landed = _world.PlayerHits.Hits.Count;
            for (var t = 0; t < 300; t++)
            {
                Player(z.Attacking ? z.To.Position + new Vector3(0f, 0f, -2.2f) : z.To.Position + new Vector3(0f, 0f, -0.9f));
                _world.Step();
            }

            Assert.That(_world.Server.Stats.AttacksStarted, Is.GreaterThan(landed + 2));
            Assert.That(_world.PlayerHits.Hits.Count, Is.EqualTo(landed));
        }

        [TestCase(ZombiePart.HandR, 15)]
        [TestCase(ZombiePart.UpperArmL, 40)]
        public void CuttingAnArmInTheWindup_BreaksOffThatAttack(ZombiePart part, int hp)
        {
            var index = _world.Spawn(new Vector3(0f, 0f, 1f), 180f);
            Player(Vector3.zero);
            var z = _world.Zombie(index);
            for (var t = 0; t < 60 && !z.Attacking; t++) _world.Step();
            Assert.That(z.Attacking, Is.True);
            _world.Hit(index, part, hp);
            _world.Step(25);
            Assert.That(_world.PlayerHits.Hits, Is.Empty);
            _world.Step(60);
            Assert.That(_world.PlayerHits.Hits, Is.Not.Empty, "the next attack comes");
        }

        [Test]
        public void CuttingALegInTheWindup_StopsTheAttack_AndHandlessItOnlyBitesForLess()
        {
            var index = _world.Spawn(new Vector3(0f, 0f, 1f), 180f);
            Player(Vector3.zero);
            var z = _world.Zombie(index);
            for (var t = 0; t < 60 && !z.Attacking; t++) _world.Step();
            Assert.That(z.Attacking, Is.True);
            _world.Hit(index, ZombiePart.ShinL, 45);
            _world.Step(34);
            Assert.That(_world.PlayerHits.Hits, Is.Empty);
            _world.Hit(index, ZombiePart.HandL, 15, input: 2);
            _world.Hit(index, ZombiePart.HandR, 15, input: 3);
            _world.Step(120);
            Assert.That(_world.PlayerHits.Damage, Is.Not.Empty);
            Assert.That(_world.PlayerHits.Damage, Is.All.EqualTo(600));
        }

        [Test]
        public void AWallHidesThePlayer_AndStopsTheBody_AndTheLedgeIsNotWalkedOff()
        {
            _world.Level.Walls.Add(new Bounds(new Vector3(0f, 1.5f, 5f), new Vector3(40f, 3f, 0.5f)));
            var index = _world.Spawn(new Vector3(0f, 0f, 10f), 180f);
            Player(Vector3.zero);
            _world.Step(60);
            Assert.That(_world.Zombie(index).Target, Is.EqualTo(-1), "it cannot see through the wall");
            Player(new Vector3(0f, 0f, 12f));
            _world.Step(6);
            Assert.That(_world.Zombie(index).Target, Is.EqualTo(PlayerId));
            Player(Vector3.zero);
            for (var t = 0; t < 300; t++)
            {
                _world.Step();
                Assert.That(_world.Zombie(index).To.Position.z, Is.GreaterThan(5.25f + 0.3f));
            }

            _world.Level.EdgeX = 12f;
            var edge = _world.Spawn(new Vector3(10f, 0f, 20f), 90f);
            Player(new Vector3(25f, 0f, 20f));
            for (var t = 0; t < 200; t++)
            {
                _world.Step();
                Assert.That(_world.Zombie(edge).To.Position.x, Is.LessThanOrEqualTo(12.01f));
            }
        }

        [Test]
        public void ZombiesOnOneSpot_Part_AndAChasingPackKeepsItsDistance()
        {
            for (var i = 0; i < 8; i++) _world.Spawn(new Vector3(0f, 0f, 12f), 180f);
            Player(Vector3.zero);
            _world.Step(240);
            for (var i = 0; i < 8; i++)
            for (var j = 0; j < i; j++)
            {
                Assert.That(Vector3.Distance(_world.Zombie(i).To.Position, _world.Zombie(j).To.Position), Is.GreaterThan(0.25f), $"{i} and {j}");
            }
        }

        [Test]
        public void TheRealPhysicsMotor_SlidesAlongAWall_AndClimbsAStep()
        {
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var step = GameObject.CreatePrimitive(PrimitiveType.Cube);
            try
            {
                foreach (var (box, at, size) in new[]
                         {
                             (floor, new Vector3(500f, -0.5f, 500f), new Vector3(30f, 1f, 30f)),
                             (wall, new Vector3(502f, 1.5f, 500f), new Vector3(0.4f, 3f, 20f)),
                             (step, new Vector3(496f, 0.125f, 500f), new Vector3(3f, 0.25f, 20f)),
                         })
                {
                    box.layer = GameLayers.Level;
                    box.transform.position = at;
                    box.transform.localScale = size;
                }

                Physics.SyncTransforms();
                var level = new PhysicsZombieLevel();
                var at2 = new Vector3(500f, 0f, 500f);
                for (var i = 0; i < 40; i++) at2 = ZombieMotor.Move(level, at2, new Vector3(0.1f, 0f, 0.05f), 0.35f, 1.7f, 0.35f);
                Assert.That(at2.x, Is.InRange(501.3f, 501.46f));
                Assert.That(at2.z, Is.EqualTo(502f).Within(0.1f));
                at2 = new Vector3(499f, 0f, 500f);
                for (var i = 0; i < 25; i++) at2 = ZombieMotor.Move(level, at2, new Vector3(-0.1f, 0f, 0f), 0.35f, 1.7f, 0.35f);
                Assert.That(at2.y, Is.EqualTo(0.25f).Within(0.001f));
                Assert.That(level.Blocked(new Vector3(500f, 1f, 500f), new Vector3(504f, 1f, 500f)), Is.True);
            }
            finally
            {
                Object.DestroyImmediate(floor);
                Object.DestroyImmediate(wall);
                Object.DestroyImmediate(step);
            }
        }

        /// <summary>
        /// Walls that are not parallel to the pose grid (review finding): the rounded step ended inside them and the next
        /// cast no longer saw them. Zombies push and slide along one from both sides; none may ever touch it.
        /// </summary>
        [Test]
        public void NobodyWalksIntoATurnedWall([Values(5f, 15f, -20f, 30f, 37f, 45f)] float degrees)
        {
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            try
            {
                floor.layer = wall.layer = GameLayers.Level;
                floor.transform.position = new Vector3(500f, -0.5f, 500f);
                floor.transform.localScale = new Vector3(60f, 1f, 60f);
                wall.transform.SetPositionAndRotation(new Vector3(500f, 1.5f, 500f), Quaternion.Euler(0f, degrees, 0f));
                wall.transform.localScale = new Vector3(8f, 3f, 0.4f);
                Physics.SyncTransforms();
                var level = new PhysicsZombieLevel();
                var random = new System.Random(11);
                const float Radius = 0.35f;
                var touched = 0;
                var walked = 0f;
                for (var run = 0; run < 60; run++)
                {
                    var side = run % 2 == 0 ? 1f : -1f;
                    var at = PoseQuantization.Quantize(wall.transform.position + wall.transform.rotation *
                        new Vector3((float)random.NextDouble() * 4f - 2f, -1.5f, side * 0.9f));
                    for (var i = 0; i < 150; i++)
                    {
                        // Towards the wall, at any angle, also nearly along it.
                        var turn = ((float)random.NextDouble() * 2f - 1f) * 88f;
                        var step = wall.transform.rotation * Quaternion.Euler(0f, turn, 0f) * new Vector3(0f, 0f, -side * 0.11f);
                        var to = ZombieMotor.MoveOnGrid(level, at, step, Radius, 1.7f, 0.35f);
                        walked += (to - at).magnitude;
                        at = to;
                        Assert.That(PoseQuantization.Quantize(at), Is.EqualTo(at), "on the grid");
                        var local = Quaternion.Inverse(wall.transform.rotation) * (at - wall.transform.position);
                        if (Mathf.Abs(local.x) < 4f && Mathf.Abs(local.z) < 0.2f + Radius) touched++;
                    }
                }

                Assert.That(touched, Is.EqualTo(0));
                Assert.That(walked, Is.GreaterThan(200f), "they slide along it, they do not stick");
            }
            finally
            {
                Object.DestroyImmediate(floor);
                Object.DestroyImmediate(wall);
            }
        }

        [Test]
        public void AJumpOfTheView_TakesOverOldEvents_WithoutPlayingThem()
        {
            var story = new Story();
            _world.Crowd.Listener = story;
            var index = _world.Spawn(new Vector3(0f, 0f, 6f));
            _world.Step(3);
            _world.Crowd.Advance(new ViewTime(_world.Tick - 1, 0f));
            Assert.That(story.Lines, Is.EqualTo(new[] { $"enter {index} None False" }));
            story.Lines.Clear();

            _world.Hit(index, ZombiePart.ForearmL, 60); // the tab is hidden: events and messages pile up
            _world.Step((int)ZombieCrowd.MaxCatchUpTicks + 10);
            var late = _world.Tick;
            var old = _world.Zombie(index).Loss;
            Assert.That(old, Is.Not.EqualTo(LimbLoss.None));
            _world.Hit(index, ZombiePart.ForearmR, 60, input: 2);
            _world.Step(3);
            _world.Crowd.Advance(new ViewTime(_world.Tick - 1, 0f));
            _world.Crowd.TryGet(index, out var ghost);
            Assert.That(ghost.Loss, Is.EqualTo(_world.Zombie(index).Loss));
            Assert.That(story.Lines.Take(2), Is.EqualTo(new[] { $"left {index}", $"enter {index} {old} False" }), "shown again as it is now");
            Assert.That(story.Lines.Count, Is.GreaterThan(2), "recent events still play");
            Assert.That(story.Lines.Skip(2).All(line => uint.Parse(line.Split(' ')[2]) > late), Is.True, string.Join("; ", story.Lines));
        }

        // ------------------------------------------------------------------ cost

        [Test]
        public void AFullCrowd_FitsTheTrafficBudget_AllocatesNothing_AndRewindsFast()
        {
            _world.Dispose();
            _world = new ZombieTestWorld(150);
            var random = new System.Random(3);
            for (var i = 0; i < 150; i++) _world.Spawn(new Vector3(random.Next(-35, 35), 0f, random.Next(-35, 35)), random.Next(360));
            var angle = 0f;
            void Move()
            {
                // A player running in a circle keeps the whole crowd chasing.
                angle += 0.01f;
                _world.Players[0] = new ZombiePrey { EntityId = PlayerId, Feet = new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * 14f };
                _world.ClientAt = _world.Players[0].Feet;
            }

            _world.Players.Add(default);
            for (var t = 0; t < 120; t++)
            {
                Move();
                _world.Step();
            }

            long bytes = 0;
            var moves = _world.Server.Stats.Moves;
            for (var t = 0; t < 300; t++)
            {
                Move();
                _world.Step();
                bytes += _world.LastBytes + 9; // FishNet's broadcast header: packet id 2, key 2, length up to 5
            }

            var kbit = bytes * 8 / 10f / 1000f;
            moves = _world.Server.Stats.Moves - moves;

            _world.ClientListens = false;
            var out_ = new ZombieMessage();
            Assert.That(() =>
            {
                for (var t = 0; t < 60; t++)
                {
                    Move();
                    _world.Tick++;
                    _world.Server.Step(_world.Tick, _world.Players, _world.Validation, _world.PlayerHits);
                    _world.Server.Compose(ZombieTestWorld.Client, _world.ClientAt, _world.Tick, out_);
                }
            }, Is.Not.AllocatingGCMemory());

            var tick = new List<double>();
            var rewind = new List<double>();
            for (var t = 0; t < 300; t++)
            {
                Move();
                _world.Tick++;
                var start = Stopwatch.GetTimestamp();
                _world.Server.Step(_world.Tick, _world.Players, _world.Validation, _world.PlayerHits);
                _world.Server.Compose(ZombieTestWorld.Client, _world.ClientAt, _world.Tick, out_);
                tick.Add((Stopwatch.GetTimestamp() - start) * 1000d / Stopwatch.Frequency);
                start = Stopwatch.GetTimestamp();
                using (_world.Validation.History.Rewind(new ViewTime(_world.Tick - 5, 0.5f)))
                {
                    _world.Validation.History.Raycast(new Vector3(0f, 1.6f, 0f), Quaternion.Euler(0f, t * 7f, 0f) * Vector3.forward, 100f, -1, out _);
                }

                rewind.Add((Stopwatch.GetTimestamp() - start) * 1e6 / Stopwatch.Frequency);
            }

            tick.Sort();
            rewind.Sort();
            Debug.Log($"[Zombies] 150 bodies: {kbit:0.0} kbit/s to one client with {moves / 100f:0.0} of 40 moving; editor step p50 " +
                      $"{tick[150]:0.000} p99 {tick[297]:0.000} ms; rewind and ray p50 {rewind[150]:0.0} p99 {rewind[297]:0.0} us");
            Assert.That(kbit, Is.LessThan(32f));
        }
    }
}
