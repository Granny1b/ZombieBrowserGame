using System.Collections.Generic;
using System.Linq;
using Game.Net;
using Game.Weather;
using Game.Weather.Editor;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Game.Tests.Weather
{
    /// <summary>Alder Vale through a day (ADR 048 D2): its rules, and that nothing jumps. And the picture of the roofs.</summary>
    public sealed class DayLookTests
    {
        private static readonly Vector3 PaintedSun = new Vector3(-0.845f, 0.058f, 0.53f);

        /// <summary>Alder Vale's own light.</summary>
        private static readonly SceneLight Evening = new SceneLight
        {
            SunColour = new Color(1f, 0.584f, 0.361f), SunIntensity = 0.84f, SunShadow = 0.87f, SunRotation = new Quaternion(0.038037725f, 0.8719236f, -0.06862188f, 0.48331508f),
            AmbientSky = new Color(0.455f, 0.545f, 0.706f), AmbientSide = new Color(0.337f, 0.408f, 0.533f), AmbientGround = new Color(0.251f, 0.212f, 0.29f),
            FogStart = 27f, FogEnd = 344f, FogColour = new Color(0.459f, 0.4f, 0.506f),
        };

        private static DayProfile Day => WeatherCatalog.Load().DayOf("aldervale");

        private static float Bright(Color c) => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;

        private static SceneLight At(double minutes, float nightLight = 1f) => DayLook.Of(Evening, PaintedSun, Day, minutes, nightLight);

        [Test]
        public void AlderVale_HasADay_AndSixKinds_AndFourProfiles()
        {
            var catalog = WeatherCatalog.Load();
            Assert.That(string.Join("\n", catalog.Validate()), Is.Empty);
            Assert.That(catalog.Kinds.Select(kind => kind.Id), Is.EqualTo(new[] { "weather.clear", "weather.overcast", "weather.mist", "weather.rain", "weather.storm", "weather.snow" }), "the order is on the wire");
            Assert.That(catalog.PlansOf("aldervale").Select(plan => plan.Id), Is.EqualTo(new[] { "usual", "calm", "stormy", "winter" }));
            Assert.That(Day.Moments.Count, Is.GreaterThan(8));
        }

        [Test]
        public void AtItsHour_TheMapLooksAsItWasMade()
        {
            var look = At(Day.Own.Hour * 60d);
            Assert.That((look.SunColour, look.FogColour, look.AmbientSky, look.FogEnd), Is.EqualTo((Evening.SunColour, Evening.FogColour, Evening.AmbientSky, Evening.FogEnd)));
            Assert.That(look.SunIntensity, Is.EqualTo(Evening.SunIntensity).Within(1e-3f));
            Assert.That(Vector3.Angle(look.SunRotation * Vector3.forward, Evening.SunRotation * Vector3.forward), Is.LessThan(0.1f));
            Assert.That((look.DaySky, look.Glitter, look.Lamps), Is.EqualTo((0f, 0f, 0f)));
            Assert.That(look.PaintedSun.magnitude, Is.LessThan(0.002f));
            Assert.That(look.Leaves.magnitude + look.Sea.magnitude, Is.LessThan(1e-3f));
        }

        [Test]
        public void ThroughAWholeDay_NothingJumps_NothingIsTooDark_AndTheSunIsNeverOff([Values(DayState.LeastNightLight / 100f, 1f, DayState.MostNightLight / 100f)] float nightLight)
        {
            var before = At(1439.5, nightLight);
            for (var minute = 0d; minute < 1440d; minute += 0.5)
            {
                var now = At(minute, nightLight);
                var when = DayState.Words(minute);
                Assert.That(Mathf.Abs(now.SunIntensity - before.SunIntensity), Is.LessThan(0.02f), when);
                Assert.That(Mathf.Abs(now.FogEnd - before.FogEnd), Is.LessThan(2f), when);
                Assert.That(Mathf.Abs(Bright(now.AmbientSky) - Bright(before.AmbientSky)), Is.LessThan(0.01f), when);
                Assert.That(Mathf.Abs(Bright(now.FogColour) - Bright(before.FogColour)), Is.LessThan(0.01f), when);
                // The light may only turn when there is next to none.
                if (Quaternion.Angle(now.SunRotation, before.SunRotation) > 1f) Assert.That(now.SunIntensity, Is.LessThan(0.06f), when);
                Assert.That(now.SunIntensity, Is.GreaterThanOrEqualTo(0.02f), when);
                Assert.That((now.SunRotation * Vector3.forward).y, Is.LessThan(-0.15f), $"{when}: endless shadows");
                Assert.That(Bright(now.AmbientSky), Is.GreaterThanOrEqualTo(DayProfile.LeastLight * Bright(Evening.AmbientSky)), when);
                Assert.That(Bright(now.AmbientSide), Is.GreaterThanOrEqualTo(DayProfile.LeastLight * Bright(Evening.AmbientSide)), when);
                before = now;
            }
        }

        [Test]
        public void NoTimeAndNoWeather_HidesWhoIsStillSent()
        {
            var catalog = WeatherCatalog.Load();
            for (var minute = 0; minute < 1440; minute += 10)
            {
                var time = At(minute);
                for (var kind = 0; kind < catalog.Kinds.Count; kind++)
                {
                    var shares = new float[catalog.Kinds.Count];
                    shares[kind] = 1f;
                    var look = WeatherLook.Of(time, catalog.Kinds, shares, WeatherLook.Brightness(time.FogColour, Evening.FogColour));
                    var what = $"{DayState.Words(minute)} {catalog.Kinds[kind].Id}";
                    Assert.That(WeatherDefinition.FogAt(WeatherDefinition.SentMetres, look.FogStart, look.FogEnd), Is.LessThanOrEqualTo(WeatherDefinition.MostFogSent + 1e-3f), what);
                    Assert.That(WeatherDefinition.FogAt(WeatherDefinition.ScopeMetres, look.FogStart, look.FogEnd), Is.LessThanOrEqualTo(WeatherDefinition.MostFogScope + 1e-3f), what);
                    Assert.That(Bright(look.AmbientSky), Is.GreaterThanOrEqualTo(Bright(time.AmbientSky) - 1e-3f), $"{what}: darker than without");
                    foreach (var part in new[] { look.FogColour, look.SkyColour, look.SunColour })
                    {
                        Assert.That(new[] { part.r, part.g, part.b }, Is.All.InRange(0f, 1f), what);
                    }
                }
            }
        }

        [Test]
        public void TheSun_IsHighAtNoon_AndTheMoonIsThereAtNight()
        {
            Assert.That(At(12.5 * 60).Disc.y, Is.GreaterThan(0.7f));
            Assert.That((At(12.5 * 60).IsMoon, At(23 * 60).IsMoon, At(3 * 60).IsMoon), Is.EqualTo((false, true, true)));
            var (morning, evening) = (At(7 * 60).Disc, At(18 * 60).Disc);
            Assert.That(Vector3.Dot(new Vector3(morning.x, 0f, morning.z).normalized, new Vector3(evening.x, 0f, evening.z).normalized), Is.LessThan(0f), "it goes down on the other side");
            Assert.That(At(0, 2f).AmbientSky.linear.g, Is.EqualTo(2f * At(0).AmbientSky.linear.g).Within(1e-3f), "twice the light, not twice the number");
            Assert.That(At(12 * 60, 2f).AmbientSky, Is.EqualTo(At(12 * 60).AmbientSky), "the light at night is not the light at noon");
        }

        [Test]
        public void WhatHasNoLight_IsDarkerAtNight_AndAsAlwaysInTheEvening()
        {
            Assert.That(WeatherLook.Shade(Evening, Evening), Is.EqualTo(Vector3.zero));
            Assert.That(WeatherLook.Shade(At(0), Evening).x, Is.InRange(-0.9f, -0.3f));
            Assert.That(WeatherLook.Shade(At(12.5 * 60), Evening).x, Is.InRange(0.1f, 0.6f));
        }

        [Test]
        public void AFlash_MakesItBrighter_AndOnlyThat()
        {
            var (dark, flash) = (At(0), WeatherLook.Flash(At(0), 1f));
            Assert.That(Bright(flash.AmbientSky), Is.GreaterThan(1.5f * Bright(dark.AmbientSky)));
            Assert.That((flash.FogEnd, flash.SunIntensity, flash.SunRotation), Is.EqualTo((dark.FogEnd, dark.SunIntensity, dark.SunRotation)));
        }

        [Test]
        public void WhatIsWrongWithADay_IsSaid()
        {
            var day = Object.Instantiate(Day);
            try
            {
                Assert.That(day.Validate(), Is.Empty);
                (day.Moments[0].FogStart, day.Moments[0].FogEnd) = (5f, 90f);
                day.Moments[2].SunStrength = 0f;
                day.Moments[4].Hour = 1f;
                day.Own.IsTheMapsOwn = false;
                Assert.That(day.Validate().Count, Is.EqualTo(5), string.Join("\n", day.Validate()));
            }
            finally
            {
                Object.DestroyImmediate(day);
            }
        }

        [Test]
        public void TheRoofs_AreRoofs_AndTheGroundIsOpen()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var data = new TerrainData { heightmapResolution = 33, size = new Vector3(64f, 20f, 64f) };
            var terrain = Terrain.CreateTerrainGameObject(data);
            var level = Enumerable.Range(0, 32).First(layer => (GameLayers.LevelMask & 1 << layer) != 0);
            terrain.layer = level;
            var roof = GameObject.CreatePrimitive(PrimitiveType.Cube);
            roof.layer = level;
            roof.transform.position = new Vector3(20f, 4f, 40f);
            roof.transform.localScale = new Vector3(10f, 0.5f, 6f);
            Texture2D picture = null;
            try
            {
                var bounds = new Bounds(new Vector3(32f, 10f, 32f), new Vector3(64f, 20f, 64f));
                Vector4 area;
                float lowest, range;
                (picture, area, lowest, range) = WeatherRoofBaker.Bake(bounds, 64, terrain.scene.GetPhysicsScene(), out var covered);
                Assert.That(covered, Is.EqualTo(60f / 4096f).Within(0.006f));
                float At(float x, float z)
                {
                    var share = picture.GetPixel(Mathf.FloorToInt((x - area.x) * area.z * 64), Mathf.FloorToInt((z - area.y) * area.w * 64)).r;
                    return share > 0f ? lowest + share * range : float.NaN;
                }

                Assert.That(At(20f, 40f), Is.EqualTo(4.25f).Within(0.05f));
                Assert.That(At(15.2f, 40f), Is.Not.NaN, "to the edge");
                Assert.That(At(40f, 20f), Is.NaN);
                Assert.That(At(20f, 50f), Is.NaN);
            }
            finally
            {
                Object.DestroyImmediate(picture);
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                Object.DestroyImmediate(data);
            }
        }
    }
}
