using System.Collections.Generic;
using System.Diagnostics;
using Game.Net;
using Game.Net.Server;
using Game.Zombies;
using NUnit.Framework;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Game.Tests.Zombies
{
    /// <summary>
    /// The rewind blends only what a shot comes near (ADR 025). It must answer exactly like the plain way: blend everybody, test
    /// everybody. The plain way is written out here.
    /// </summary>
    public sealed class ZombieRewindTests
    {
        private const int Bodies = 200;
        private readonly Dictionary<uint, List<HitboxPose>> _ticks = new Dictionary<uint, List<HitboxPose>>();
        private ZombieDefinition _definition;
        private HitboxHistory _history;
        private uint _random = 77u;

        private sealed class OddOnes : IHitTargetFilter
        {
            public int Asked;
            public bool CanHit(int entityId, ViewTime view)
            {
                Asked++;
                return entityId % 5 != 0;
            }
        }

        private float Next()
        {
            _random ^= _random << 13;
            _random ^= _random >> 17;
            _random ^= _random << 5;
            return (_random >> 8) / 16777216f;
        }

        /// <summary>40 ticks of a crowd in 30 x 30 m in which bodies come and go, turn, lose parts, crouch and teleport.</summary>
        [SetUp]
        public void SetUp()
        {
            _random = 77u;
            _definition = ScriptableObject.CreateInstance<ZombieDefinition>();
            ZombieCatalog.RegisterHitShapes(new[] { _definition });
            _history = new HitboxHistory();
            _ticks.Clear();
            var there = new bool[Bodies];
            var poses = new HitboxPose[Bodies];
            for (var i = 0; i < Bodies; i++)
            {
                there[i] = Next() < 0.8f;
                poses[i] = new HitboxPose
                {
                    EntityId = i < 5 ? i + 1 : CrowdIds.ToEntity(i), Feet = new Vector3(Next() * 30f, Next(), Next() * 30f), Yaw = Next() * 360f,
                };
            }

            for (var tick = 100u; tick < 140u; tick++)
            {
                if (tick == 120u) continue; // one the server skipped
                var frame = _ticks[tick] = new List<HitboxPose>();
                for (var n = 0; n < Bodies; n++)
                {
                    // The last ticks in another order each time: slower to find, but the same answers.
                    var i = tick < 130u ? n : (int)((n + tick * 7u) % Bodies);
                    if (Next() < 0.02f) there[i] = !there[i];
                    ref var pose = ref poses[i];
                    pose.Feet += new Vector3(Next() - 0.5f, 0f, Next() - 0.5f) * 0.4f;
                    if (Next() < 0.005f) pose.Feet = new Vector3(Next() * 30f, 0f, Next() * 30f);
                    pose.Yaw = Mathf.Repeat(pose.Yaw + (Next() - 0.5f) * 40f, 360f);
                    pose.Pitch = Next() * 60f - 30f;
                    if (i < 5) pose.Posture = Next() < 0.3f ? Posture.Crouch : Posture.Stand;
                    else pose.Body = ZombieHitShapes.Body(0, Next() < 0.5f ? ZombieStance.Stand : ZombieStance.Crawl);
                    if (i >= 5 && Next() < 0.05f) pose.Missing ^= (ushort)(1 << (int)(Next() * ZombieAnatomy.Count));
                    if (!there[i]) continue;
                    frame.Add(pose);
                    _history.Record(new NetTick(tick), pose);
                }
            }
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_definition);

        private List<HitboxPose> Plain(ViewTime view)
        {
            var bridged = view.Tick == 119u && view.Alpha > 0f || view.Tick == 120u;
            var from = _ticks[bridged ? 119u : view.Tick];
            if (view.Alpha <= 0f && !bridged) return from;
            var to = _ticks[bridged ? 121u : view.Tick + 1u];
            var alpha = bridged ? (float)((view.Value - 119u) / 2d) : view.Alpha;
            var all = new List<HitboxPose>();
            foreach (var pose in from)
            {
                var p = pose;
                var at = to.FindIndex(n => n.EntityId == pose.EntityId);
                if (at >= 0)
                {
                    p.Feet = PoseInterpolation.Feet(p.Feet, to[at].Feet, alpha);
                    p.Yaw = PoseInterpolation.Yaw(p.Yaw, to[at].Yaw, alpha);
                    p.Pitch = PoseInterpolation.Pitch(p.Pitch, to[at].Pitch, alpha);
                    p.Posture = PoseInterpolation.Discrete(p.Posture, to[at].Posture, alpha);
                    p.Body = PoseInterpolation.Discrete(p.Body, to[at].Body, alpha);
                    p.Missing = PoseInterpolation.Discrete(p.Missing, to[at].Missing, alpha);
                }

                all.Add(p);
            }

            return all;
        }

        [Test]
        public void ShotsAndSwings_FindExactlyWhatThePlainWayFinds()
        {
            var filter = new OddOnes();
            var hits = 0;
            for (var n = 0; n < 5000; n++)
            {
                // Tick 120 is only reached between its neighbours; a whole view there is clamped to 119, which the next test has.
                var view = new ViewTime(100u + (uint)(Next() * 38f), n % 4 == 0 ? 0f : 0.01f + Next() * 0.98f);
                if (view.Tick == 120u && view.Alpha <= 0f) continue;
                var origin = new Vector3(Next() * 40f - 5f, 0.4f + Next() * 1.5f, Next() * 40f - 5f);
                var direction = new Vector3(Next() - 0.5f, (Next() - 0.5f) * 0.2f, Next() - 0.5f).normalized;
                var swing = n % 3 == 0;
                var length = swing ? 2f : 60f;
                var width = swing || n % 5 == 0 ? 0.25f : 0f;
                var ignore = n % 7;
                var expected = HitboxHit.Miss;
                foreach (var pose in Plain(view))
                {
                    if (pose.EntityId == ignore || !filter.CanHit(pose.EntityId, view)) continue;
                    var any = swing
                        ? HitboxLayout.Sweep(pose, origin, direction, length, width, out HitboxHit candidate, out _)
                        : HitboxLayout.Raycast(pose, origin, direction, length, out candidate, width);
                    if (any && candidate.Beats(expected)) expected = candidate;
                }

                using (_history.Rewind(view))
                {
                    HitboxHit hit;
                    if (swing) _history.Sweep(origin, direction, length, width, ignore, out hit, filter);
                    else _history.Raycast(origin, direction, length, ignore, out hit, filter, width);
                    Assert.That((hit.EntityId, hit.Part, hit.Region, hit.Distance, hit.InsideGap),
                        Is.EqualTo((expected.EntityId, expected.Part, expected.Region, expected.Distance, expected.InsideGap)), $"shot {n} at {view}");
                    if (!hit.IsHit) continue;
                    hits++;
                    Assert.That(_history.TryGetActivePose(hit.EntityId, out var drawn), Is.True);
                    var same = Plain(view).Find(p => p.EntityId == hit.EntityId);
                    Assert.That((drawn.Feet, drawn.Yaw, drawn.Pitch, drawn.Body, drawn.Missing, drawn.Posture),
                        Is.EqualTo((same.Feet, same.Yaw, same.Pitch, same.Body, same.Missing, same.Posture)));
                }
            }

            Assert.That(hits, Is.GreaterThan(500), "the test must hit something");
        }

        [Test]
        public void EveryActivePose_IsThePlainOne_AlsoAcrossASkippedTick([Values(0f, 0.3f, 0.5f, 0.99f)] float alpha)
        {
            for (var tick = 100u; tick < 139u; tick++)
            {
                if (tick == 120u && alpha <= 0f) continue;
                var view = new ViewTime(tick, alpha);
                using (_history.Rewind(view))
                {
                    foreach (var pose in Plain(view))
                    {
                        Assert.That(_history.TryGetActivePose(pose.EntityId, out var drawn), Is.True);
                        Assert.That(drawn.Equals(pose), Is.True, $"body {pose.EntityId} at {view}");
                    }
                }
            }
        }

        [Test]
        public void TheFilter_IsAskedOnlyForWhatTheShotComesNear()
        {
            var filter = new OddOnes();
            using (_history.Rewind(new ViewTime(110u, 0.5f)))
            {
                _history.Raycast(new Vector3(-5f, 1.2f, 15f), Vector3.right, 60f, -1, out _, filter);
            }

            Assert.That(filter.Asked, Is.LessThan(40), "of about 160; the five players are always asked for");
        }

        /// <summary>One that died early in the list used to make every body after it a search of its own: the square of the crowd.</summary>
        [Test]
        public void ADeathOrASpawn_DoesNotMakeEveryBodyASearch()
        {
            var history = new HitboxHistory();
            void Record(uint tick, int without)
            {
                for (var i = 0; i < 1000; i++)
                {
                    if (i != without) history.Record(new NetTick(tick), new HitboxPose { EntityId = CrowdIds.ToEntity(i), Feet = new Vector3(i, 0f, 0f), Body = ZombieHitShapes.Body(0, ZombieStance.Stand) });
                }
            }

            Record(1, 3);
            Record(2, 5); // 3 came, 5 went
            Record(3, 990);
            var before = history.Searches;
            for (var i = 0; i < 20; i++)
            {
                using (history.Rewind(new ViewTime(1u, 0.5f))) { }
                using (history.Rewind(new ViewTime(2u, 0.5f))) { }
            }

            Assert.That(history.Searches - before, Is.EqualTo(0), "the one that is gone is found missing at once");

            var gun = new double[400];
            for (var i = 0; i < gun.Length; i++)
            {
                var start = Stopwatch.GetTimestamp();
                using (history.Rewind(new ViewTime(1u, 0.5f)))
                {
                    history.Raycast(new Vector3(500f, 1.2f, -20f), Vector3.forward, 100f, -1, out _);
                }

                gun[i] = (Stopwatch.GetTimestamp() - start) * 1e6 / Stopwatch.Frequency;
            }

            System.Array.Sort(gun);
            Debug.Log($"[Zombies] rewind and ray, 1000 bodies, one died in between: p50 {gun[200]:0.0} us, p99 {gun[396]:0.0} us");
        }
    }
}
