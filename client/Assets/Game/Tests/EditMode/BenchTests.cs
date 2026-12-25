using System.Linq;
using Game.Core;
using Game.DevTools;
using Game.DevTools.Editor;
using Game.Zombies;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>The benchmark (ADR 027): what it is asked for, that its crowd is always the same, and its sums.</summary>
    public sealed class BenchTests
    {
        [Test]
        public void TheAddress_SaysWhatToMeasure()
        {
            var plan = BenchPlan.Parse("http://localhost:7920/0/?bench=town:40,mall:80:4&seconds=12&settle=2&shadow=40&lod=1.5#x", out var problem);
            Assert.That(problem, Is.Null);
            Assert.That(plan.Cases.Select(c => (c.Name, c.Zombies, c.Players)), Is.EqualTo(new[] { ("town:40", 40, 0), ("mall:80:4", 80, 4) }));
            Assert.That(plan.Cases[0].Z, Is.Not.EqualTo(plan.Cases[1].Z));
            Assert.That((plan.Seconds, plan.SettleSeconds, plan.ShadowDistance, plan.DetailBias), Is.EqualTo((12f, 2f, (float?)40f, (float?)1.5f)));
            Assert.That(BenchPlan.Parse("http://localhost/?bench=all", out problem).Cases.Count, Is.EqualTo(5));
            Assert.That(problem, Is.Null);
        }

        [TestCase("https://example.com/")]
        [TestCase("https://example.com/?smooth=3")]
        [TestCase("https://example.com/?workbench=town")]
        [TestCase("")]
        [TestCase(null)]
        public void AnOrdinaryAddress_IsNoBenchmark(string url) => Assert.That(BenchPlan.Parse(url, out _), Is.Null);

        [TestCase("nowhere:3")]
        [TestCase("town:many")]
        [TestCase("town:-1")]
        [TestCase("town:301")]
        [TestCase("town:1:2:3")]
        public void AWrongCase_IsNamed_AndLeftOut(string asked)
        {
            var plan = BenchPlan.Parse("http://localhost/?bench=field," + asked, out var problem);
            Assert.That(problem, Does.Contain(asked));
            Assert.That(plan.Cases.Single().Name, Is.EqualTo("field"));
        }

        [TestCase("seconds=400")]
        [TestCase("settle=90")]
        [TestCase("shadow=far")]
        [TestCase("lod=0")]
        [TestCase("picture=pretty")]
        public void AWrongNumber_IsNamed_AndNotReplacedInSilence(string asked)
        {
            BenchPlan.Parse("http://localhost/?bench=town&" + asked, out var problem);
            Assert.That(problem, Does.StartWith(asked + " "));
        }

        [TestCase("", PictureLevel.Medium)]
        [TestCase("&picture=low", PictureLevel.Low)]
        [TestCase("&picture=High", PictureLevel.High)]
        public void ThePicture_IsWhatTheAddressSays(string asked, PictureLevel expected)
        {
            Assert.That(BenchPlan.Parse("http://localhost/?bench=town" + asked, out var problem).Picture, Is.EqualTo(expected));
            Assert.That(problem, Is.Null);
        }

        [Test]
        public void TheWeather_IsClear_UnlessTheAddressSaysOtherwise()
        {
            Assert.That(BenchPlan.Parse("http://localhost/?bench=all", out _).Weather, Is.Null);
            Assert.That(BenchPlan.Parse("http://localhost/?bench=all&weather=overcast", out _).Weather, Is.EqualTo("overcast"));
            Assert.That(BenchPlan.Parse("http://localhost/?bench=all", out _).Time, Is.Null);
            Assert.That(BenchPlan.Parse("http://localhost/?bench=all&time=0.5", out _).Time, Is.EqualTo(0.5f));
        }

        [Test]
        public void ThePlaces_AreOnTheGeneratedMap() => Assert.That(BenchPlan.Map, Is.EqualTo(LocalMapGenerator.AlderVale));

        [Test]
        public void TheCrowd_IsAlwaysTheSame_AndASmallerOneIsPartOfABiggerOne()
        {
            Vector3? Flat(Vector3 at) => at.x > 30f ? (Vector3?)null : new Vector3(at.x, 0f, at.z); // no ground in the east
            var forty = BenchCrowd.Places(Vector3.zero, 20f, 40, Flat);
            var eighty = BenchCrowd.Places(Vector3.zero, 20f, 80, Flat);
            Assert.That(forty.Count, Is.EqualTo(40));
            Assert.That(eighty.Count, Is.EqualTo(80));
            Assert.That(eighty.Take(40), Is.EqualTo(forty));
            Assert.That(eighty.All(p => p.magnitude > 3.9f && p.magnitude < 55.1f && p.x <= 30f));
            Assert.That(BenchCrowd.Places(Vector3.zero, 0f, 40, _ => null), Is.Empty, "no ground at all: it gives up");
        }

        [Test]
        public void TheCrowd_HasNoGuardsOfMissions_SoThatBuildsCanBeCompared()
        {
            var types = BenchCrowd.OrdinaryTypes(ZombieCatalog.Active);
            Assert.That(types, Is.EqualTo(new[] { 0, 1, 2, 3 }), "another crowd: numbers from before cannot be compared with new ones");
            Assert.That(ZombieCatalog.Active.Definitions.Length, Is.GreaterThan(types.Length));
        }

        [Test]
        public void AWindow_SumsUpItsFrames_AndStartsAgain()
        {
            var window = new FrameWindow();
            for (var i = 1; i <= 100; i++)
            {
                window.Add(new FrameSample { BusyMs = 101 - i, IntervalMs = i == 1 ? 40f : 10f, DrawCalls = 200, Triangles = 1000 });
            }

            var sum = window.Take("a");
            Assert.That((sum.name, sum.frames, sum.slowFrames), Is.EqualTo(("a", 100, 1)));
            Assert.That(sum.busyMean, Is.EqualTo(50.5f).Within(0.01f));
            Assert.That((sum.busyP50, sum.busyP95, sum.busyP99, sum.busyMax), Is.EqualTo((50f, 95f, 99f, 100f)));
            Assert.That(sum.fps, Is.EqualTo(100f / 1.03f).Within(0.01f));
            Assert.That(sum.draws, Is.EqualTo(200f));
            Assert.That(window.Take("b").frames, Is.EqualTo(0));
            Assert.That(window.Take("b").busyMax, Is.EqualTo(0f), "an empty one is all zero");
        }

        [Test]
        public void TheCompilerSetting_IsCheckedAndOnlyThePlainFolderIsForTheServer()
        {
            Assert.That(BuildTools.CodeFor(null), Is.EqualTo("BuildTimes"));
            Assert.That(BuildTools.CodeFor("RuntimeSpeedLTO"), Is.EqualTo("RuntimeSpeedLTO"));
            Assert.That(() => BuildTools.CodeFor("fast"), Throws.ArgumentException);
            Assert.That(new[] { BuildTools.WebGLOutput(true, false), BuildTools.WebGLOutput(false, true), BuildTools.WebGLOutput(true, true) },
                Is.Unique.And.None.EqualTo(BuildTools.WebGLFolder));
            Assert.That(BuildTools.WebGLOutput(false, false), Is.EqualTo(BuildTools.WebGLFolder));
        }
    }
}
