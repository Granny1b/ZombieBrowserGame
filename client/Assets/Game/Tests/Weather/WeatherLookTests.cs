using System.Linq;
using Game.Weather;
using Game.Weather.Editor;
using Game.Weather.Server;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.Weather
{
    /// <summary>What the kinds make of a scene's light (ADR 044 W4), and the kinds of the game themselves.</summary>
    public sealed class WeatherLookTests
    {
        private static readonly SceneLight Evening = new SceneLight
        {
            SunColour = new Color(0.98f, 0.61f, 0.42f), SunIntensity = 1.37f, SunShadow = 0.81f,
            AmbientSky = new Color(0.455f, 0.545f, 0.706f), AmbientSide = new Color(0.337f, 0.408f, 0.533f), AmbientGround = new Color(0.251f, 0.212f, 0.29f),
            FogStart = 27f, FogEnd = 344f, FogColour = new Color(0.459f, 0.4f, 0.506f),
        };

        private static WeatherCatalog Catalog
        {
            get
            {
                var catalog = WeatherCatalog.Load();
                Assert.That(catalog, Is.Not.Null, "Tools > Setup > Create Weather Content");
                return catalog;
            }
        }

        private static float[] Only(WeatherCatalog catalog, int kind, float share = 1f)
        {
            var shares = new float[catalog.Kinds.Count];
            shares[WeatherState.Clear] = 1f - share;
            shares[kind] += share;
            return shares;
        }

        [Test]
        public void TheKindsOfTheGame_HaveNoProblems() => Assert.That(string.Join("\n", Catalog.Validate()), Is.Empty);

        [Test]
        public void AlderVale_HasAPlan_ThatStartsClear()
        {
            var plan = Catalog.PlanOf("aldervale");
            Assert.That(plan, Is.Not.Null);
            Assert.That(plan.Turns[0].Weather, Is.EqualTo(Catalog.Kinds[WeatherState.Clear]));
        }

        [Test]
        public void Clear_IsTheSceneItself_ToTheLastBit()
        {
            var catalog = Catalog;
            Assert.That(WeatherLook.Of(Evening, catalog.Kinds, Only(catalog, 0)), Is.EqualTo(Evening));
            // Also after there has been something else.
            var state = WeatherState.AllClear.Next(0, 1, 255, 60, false, new float[catalog.Kinds.Count]).Next(30, 0, 255, 60, false, new float[catalog.Kinds.Count]);
            var shares = new float[catalog.Kinds.Count];
            state.Mix(90, shares);
            Assert.That(WeatherLook.Of(Evening, catalog.Kinds, shares), Is.EqualTo(Evening));
        }

        [Test]
        public void NoKind_IsDarkerThanTheEvening_OrPutsTheSunOut_AndABitOfItIsBetweenTheTwo()
        {
            var catalog = Catalog;
            static float Bright(Color c) => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;
            for (var kind = 1; kind < catalog.Kinds.Count; kind++)
            {
                var name = catalog.Kinds[kind].Id;
                var whole = WeatherLook.Of(Evening, catalog.Kinds, Only(catalog, kind));
                Assert.That(Bright(whole.AmbientSky), Is.GreaterThanOrEqualTo(Bright(Evening.AmbientSky) - 1e-4f), name);
                Assert.That(Bright(whole.AmbientSide), Is.GreaterThanOrEqualTo(Bright(Evening.AmbientSide) - 1e-4f), name);
                Assert.That(Bright(whole.AmbientGround), Is.GreaterThanOrEqualTo(Bright(Evening.AmbientGround) - 1e-4f), name);
                Assert.That(whole.SunIntensity, Is.GreaterThan(0.05f), name);
                var half = WeatherLook.Of(Evening, catalog.Kinds, Only(catalog, kind, 0.5f));
                Assert.That(half.FogEnd, Is.EqualTo((Evening.FogEnd + whole.FogEnd) * 0.5f).Within(0.01f), name);
                Assert.That(half.SunIntensity, Is.EqualTo((Evening.SunIntensity + whole.SunIntensity) * 0.5f).Within(0.001f), name);
                Assert.That(half.SkyCover, Is.EqualTo(whole.SkyCover * 0.5f).Within(0.001f), name);
                Assert.That(half.SkyColour.r, Is.EqualTo(whole.SkyColour.r).Within(0.001f), $"{name}: the clouds do not change colour while they come");
            }
        }

        /// <summary>ADR 044 Q1: about 60 % of the time clear. The owner may choose other numbers; the tool must tell the truth about them.</summary>
        [Test]
        public void TheToolsShares_AreWhatAServerDoes()
        {
            var catalog = Catalog;
            var plan = catalog.PlanOf("aldervale");
            var shares = WeatherEdits.Shares(plan);
            Assert.That(shares.Sum(), Is.EqualTo(100f).Within(0.1f));
            var seconds = new double[plan.Turns.Count];
            var service = new WeatherService(catalog, plan, new WeatherLaunchOptions { Mode = WeatherMode.Auto, Fast = 60f }, 3);
            const int ticks = 30 * 3600 * 10; // 25 days of weather
            for (var tick = 0; tick < ticks; tick += 30)
            {
                service.Tick((uint)tick);
                seconds[plan.Turns.FindIndex(turn => turn.Weather == catalog.Kinds[service.State.To])]++;
            }

            for (var i = 0; i < shares.Length; i++)
            {
                Assert.That(100d * seconds[i] / seconds.Sum(), Is.EqualTo(shares[i]).Within(4f), plan.Turns[i].Weather.Id);
            }
        }

        [Test]
        public void ThreeHours_AreToldInWords()
        {
            var lines = WeatherEdits.Sample(Catalog, Catalog.PlanOf("aldervale"), 1);
            Assert.That(lines[0], Is.EqualTo("0:00  Clear"));
            Assert.That(lines.Count, Is.InRange(2, 13));
        }

        [Test]
        public void EveryChange_OfAnyLength_MovesTheLightInSmallSteps()
        {
            var catalog = Catalog;
            var shares = new float[catalog.Kinds.Count];
            var state = WeatherState.AllClear.Next(0, 1, 255, 300, false, shares).Next(150, (byte)(catalog.Kinds.Count - 1), 255, 300, false, shares);
            state.Mix(150, shares);
            var before = WeatherLook.Of(Evening, catalog.Kinds, shares);
            for (var tick = 151; tick <= 450; tick++)
            {
                state.Mix(tick, shares);
                var now = WeatherLook.Of(Evening, catalog.Kinds, shares);
                Assert.That(Mathf.Abs(now.FogEnd - before.FogEnd), Is.LessThan(2f));
                Assert.That(Mathf.Abs(now.SunIntensity - before.SunIntensity), Is.LessThan(0.02f));
                before = now;
            }

            Assert.That(shares.Sum(), Is.EqualTo(1f).Within(1e-4f));
        }
    }
}
