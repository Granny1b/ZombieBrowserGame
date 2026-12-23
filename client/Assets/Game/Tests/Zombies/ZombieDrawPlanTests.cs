using System.Collections.Generic;
using System.Linq;
using Game.Zombies;
using NUnit.Framework;
using UnityEngine;
using Body = Game.Zombies.ZombieDrawPlan.Body;

namespace Game.Tests.Zombies
{
    /// <summary>Who moves in full, casts a shadow, gets a new pose, and how fine its mesh is (ADR 026).</summary>
    public sealed class ZombieDrawPlanTests
    {
        private const float FrameSeconds = 1f / 60f;
        private readonly ZombieDrawPlan _plan = new ZombieDrawPlan();
        private readonly List<Body> _bodies = new List<Body>();
        private ZombieLookSettings _settings;
        private float _now;

        [SetUp]
        public void SetUp()
        {
            _settings = ScriptableObject.CreateInstance<ZombieLookSettings>();
            _bodies.Clear();
            _now = 100f;
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_settings);

        private Body Add(float metres, bool inView = true)
        {
            var body = new Body();
            body.Reset();
            body.Beat = Mathf.Repeat(_bodies.Count * 0.618034f, 1f);
            At(body, metres);
            body.InView = inView;
            _bodies.Add(body);
            return body;
        }

        private static void At(Body body, float metres) => body.Distance = body.Rank = body.Depth = metres;

        private void Frame()
        {
            _now += FrameSeconds;
            _plan.Step(_bodies, _now, _settings);
        }

        private int Full => _bodies.Count(b => b.Draw.FullMotion);
        private int Poses => _bodies.Count(b => b.Draw.Pose);

        [Test]
        public void TheNearestMoveInFull_FromTheFirstFrame_AndNeverMoreThanTheLimit([Values(5, 40, 80)] int count)
        {
            for (var i = 0; i < count; i++) Add(3f + i * 0.4f);
            Frame();
            Assert.That(Full, Is.EqualTo(Mathf.Min(count, _settings.FullMotionCount)));
            Assert.That(_bodies.Take(Full).All(b => b.Draw.FullMotion), "the first ones are the nearest");
        }

        [Test]
        public void TwoAtTheEdge_DoNotTakeTurns()
        {
            for (var i = 0; i < 9; i++) Add(3f);
            var a = Add(10f);
            var b = Add(10.1f);
            Frame();
            Assert.That(a.Draw.FullMotion && !b.Draw.FullMotion);
            for (var i = 0; i < 200; i++)
            {
                At(a, i % 2 == 0 ? 10.4f : 10f);
                At(b, i % 2 == 0 ? 10f : 10.4f);
                Frame();
                Assert.That(a.Draw.FullMotion && !b.Draw.FullMotion, $"frame {i}");
            }

            At(b, 8f);
            Frame();
            Assert.That(b.Draw.FullMotion && !a.Draw.FullMotion, "clearly nearer: it takes the place");
        }

        [Test]
        public void TurningRound_ChangesAFewPerFrame_AndIsDoneSoon()
        {
            for (var i = 0; i < 80; i++) Add(i % 2 == 0 ? 5f + i * 0.1f : 20f + i * 0.05f);
            for (var i = 0; i < 30; i++) Frame();
            foreach (var body in _bodies) body.Rank = body.Distance < 15f ? body.Distance * 3f : body.Distance / 3f;
            var frames = 0;
            for (; frames < 60; frames++)
            {
                var before = _bodies.Where(b => b.Draw.FullMotion).ToArray();
                Frame();
                var started = _bodies.Count(b => b.Draw.FullMotion && !before.Contains(b));
                Assert.That(started, Is.LessThanOrEqualTo(_settings.SwapsPerFrame));
                Assert.That(before.Count(b => !b.Draw.FullMotion), Is.LessThanOrEqualTo(_settings.SwapsPerFrame));
                Assert.That(Full, Is.LessThanOrEqualTo(_settings.FullMotionCount));
                if (started == 0 && before.All(b => b.Draw.FullMotion)) break;
            }

            Assert.That(frames, Is.LessThanOrEqualTo(6));
            Assert.That(_bodies.Where(b => b.Draw.FullMotion).All(b => b.Distance >= 20f));
        }

        [Test]
        public void BakesStayWithinTheirLimit_AndNobodyStarves([Values(40, 80)] int count, [Values(20, 60)] int fps)
        {
            for (var i = 0; i < count; i++) Add(3f + i * 0.6f);
            _plan.Step(_bodies, _now, _settings);
            var last = _bodies.ToDictionary(b => b, _ => _now);
            var longest = 0f;
            for (var i = 0; i < fps * 5; i++)
            {
                _now += 1f / fps;
                _plan.Step(_bodies, _now, _settings);
                Assert.That(Poses, Is.LessThanOrEqualTo(_settings.BakesPerFrame));
                foreach (var body in _bodies.Where(b => b.Draw.Pose || b.Draw.FullMotion))
                {
                    if (!body.Draw.FullMotion) longest = Mathf.Max(longest, _now - last[body]);
                    last[body] = _now;
                }
            }

            Assert.That(_bodies.All(b => _now - last[b] < 0.8f), "everybody still gets poses");
            TestContext.WriteLine($"{count} bodies at {fps} fps: longest wait {longest * 1000f:0} ms");
            if (fps == 60) Assert.That(longest, Is.LessThan(0.3f));
        }

        [Test]
        public void OutOfView_NothingIsBaked_AndTheFirstPoseComesAtOnceWhenSeen()
        {
            for (var i = 0; i < 10; i++) Add(3f);
            var hidden = Add(15f, inView: false);
            Frame();
            for (var i = 0; i < 120; i++)
            {
                Frame();
                Assert.That(hidden.Draw.Pose, Is.False);
            }

            hidden.InView = true;
            Frame();
            Assert.That(hidden.Draw.Pose, Is.True);
        }

        [Test]
        public void AimingBringsTheDetailBackAtOnce_AndLettingGoWaits()
        {
            var body = Add(30f);
            Frame();
            Assert.That(body.Draw.Detail, Is.EqualTo(2));
            body.Depth = 11f;
            Frame();
            Assert.That((body.Draw.Detail, body.Draw.Pose), Is.EqualTo((0, true)), "the fine mesh is on screen in the same frame");
            body.Depth = 30f;
            Frame();
            Assert.That(body.Draw.Detail, Is.EqualTo(0));
            for (var t = 0f; t < _settings.DetailDelay + 0.05f; t += FrameSeconds) Frame();
            Assert.That(body.Draw.Detail, Is.EqualTo(2));
        }

        [Test]
        public void ZoomingInOnACrowd_IsSpreadOverAFewFrames_TheNearestFirst()
        {
            for (var i = 0; i < 80; i++) Add(26f + i * 0.2f);
            for (var i = 0; i < 60; i++) Frame();
            foreach (var body in _bodies) body.Depth = body.Distance * 0.4f;
            var waiting = new HashSet<Body>(_bodies.Where(b => !b.Draw.FullMotion));
            var frames = 0;
            for (; waiting.Count > 0 && frames < 60; frames++)
            {
                Frame();
                Assert.That(Poses, Is.LessThanOrEqualTo(_settings.BakesPerFrame));
                waiting.RemoveWhere(b => b.Draw.Pose);
            }

            Assert.That(frames, Is.LessThanOrEqualTo(80 / _settings.BakesPerFrame + 4));
        }

        [Test]
        public void AtTheEdgeOfALevel_TheMeshDoesNotFlicker_AndBehindTheCameraItStays()
        {
            var body = Add(11.9f);
            Frame();
            for (var i = 0; i < 300; i++)
            {
                body.Depth = i % 2 == 0 ? 11.9f : 13f; // within the slack
                Frame();
                Assert.That(body.Draw.Detail, Is.EqualTo(0));
            }

            body.Depth = -20f;
            for (var i = 0; i < 100; i++) Frame();
            Assert.That(body.Draw.Detail, Is.EqualTo(0));
        }

        [Test]
        public void ACorpse_FallsInFull_IsLaidOutOnce_AndThenOnlyChangesItsMesh([Values] bool inView, [Values(8f, 40f)] float metres)
        {
            for (var i = 0; i < 12; i++) Add(3f);
            var body = Add(metres, inView);
            Frame();
            body.Dead = true;
            Frame();
            Assert.That(body.Draw.FullMotion, Is.EqualTo(metres < _settings.FullMotionDistance));
            for (var i = 0; i < 90; i++) Frame();
            body.Settled = true;
            var laid = 0;
            for (var i = 0; i < 120; i++)
            {
                var was = body.Draw.FullMotion;
                Frame();
                if (body.Draw.Pose || was && !body.Draw.FullMotion) laid++;
            }

            Assert.That(laid, Is.EqualTo(1), "its last pose, also when nobody looks");
            Assert.That(body.Draw.FullMotion, Is.False);
            if (!inView || metres < 20f) return;
            body.Depth = 5f; // somebody walks up to it
            Frame();
            Assert.That((body.Draw.Detail, body.Draw.Pose), Is.EqualTo((0, true)));
            Frame();
            Assert.That(body.Draw.Pose, Is.False);
        }

        [Test]
        public void ACorpseGetsItsTurn_WhenTheLivingWantMorePosesThanThereAre([Values(60, 80)] int count, [Values(20, 30)] int fps, [Values] bool inView)
        {
            for (var i = 0; i < count; i++) Add(3f + i * 0.3f);
            var corpse = Add(40f, inView);
            void Run(float seconds, System.Func<bool> until = null)
            {
                for (var t = 0f; t < seconds && (until == null || !until()); t += 1f / fps)
                {
                    _now += 1f / fps;
                    _plan.Step(_bodies, _now, _settings);
                }
            }

            corpse.Dead = true;
            Run(3f);
            corpse.Settled = corpse.Low = true;
            var from = _now;
            corpse.Draw.Pose = false;
            Run(5f, () => corpse.Draw.Pose);
            Assert.That(corpse.Draw.Pose, Is.True, "laid out");
            Assert.That(_now - from, Is.LessThan(1.5f));
            corpse.InView = true;
            Run(1f);
            corpse.Depth = 5f; // somebody aims at it
            from = _now;
            corpse.Draw.Pose = false;
            Run(5f, () => corpse.Draw.Pose);
            Assert.That((corpse.Draw.Pose, corpse.Draw.Detail), Is.EqualTo((true, 0)));
            Assert.That(_now - from, Is.LessThan(1.5f));
        }

        [Test]
        public void OneThatFellToACrawlOutOfView_IsBakedLowOnce()
        {
            for (var i = 0; i < 10; i++) Add(3f);
            var body = Add(15f, inView: false);
            for (var i = 0; i < 30; i++) Frame();
            body.Low = true;
            var poses = 0;
            for (var i = 0; i < 120; i++)
            {
                Frame();
                if (body.Draw.Pose) poses++;
            }

            Assert.That(poses, Is.EqualTo(1));
        }

        [Test]
        public void TheOneThePlayerShoots_MovesInFullWithTheFinestMesh_AlsoFarAway()
        {
            for (var i = 0; i < 40; i++) Add(3f + i * 0.5f);
            var target = Add(60f);
            for (var i = 0; i < 30; i++) Frame();
            Assert.That((target.Draw.FullMotion, target.Draw.Detail), Is.EqualTo((false, 3)));
            target.Shot = true;
            target.Rank = 0f;
            Frame();
            Assert.That((target.Draw.FullMotion, target.Draw.Detail), Is.EqualTo((true, 0)));
            Assert.That(Full, Is.EqualTo(_settings.FullMotionCount));
            target.Dead = true;
            Frame();
            Assert.That(target.Draw.FullMotion, Is.True, "its fall too");
            target.Dead = target.Shot = false;
            target.Rank = 60f;
            for (var i = 0; i < 60; i++) Frame();
            Assert.That((target.Draw.FullMotion, target.Draw.Detail), Is.EqualTo((false, 3)));
        }

        [Test]
        public void ShadowsAreForTheNearest_AndDoNotFlicker()
        {
            for (var i = 0; i < 40; i++) Add(2f + i);
            Frame();
            Assert.That(_bodies.Count(b => b.Draw.Shadow), Is.EqualTo(_settings.ShadowCount));
            Assert.That(_bodies.Take(_settings.ShadowCount).All(b => b.Draw.Shadow));
            _bodies.RemoveRange(1, 39);
            At(_bodies[0], _settings.ShadowDistance + 1f);
            Frame();
            Assert.That(_bodies[0].Draw.Shadow, Is.True, "slack");
            At(_bodies[0], _settings.ShadowDistance + 3f);
            Frame();
            Assert.That(_bodies[0].Draw.Shadow, Is.False);
        }

        [Test]
        public void TheSettings_AreInTheContent_AndUsable()
        {
            var asset = Resources.Load<ZombieLookSettings>(ZombieLookSettings.ResourcePath);
            Assert.That(asset, Is.Not.Null);
            Assert.That(asset.Levels, Is.EqualTo(4));
            Assert.That(asset.PosesPerSecond.Length, Is.EqualTo(asset.Levels));
            Assert.That(asset.DetailDistances, Is.Ordered);
            Assert.That(asset.LevelAt(0f), Is.EqualTo(0));
            Assert.That(asset.LevelAt(1000f), Is.EqualTo(3));
        }
    }
}
