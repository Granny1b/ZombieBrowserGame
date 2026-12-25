using System.IO;
using Game.DevTools.Editor;
using UnityEditor;
using UnityEngine;

namespace Game.Weather.Editor
{
    /// <summary>
    /// Makes the kinds of weather, Alder Vale's plans and day, and the catalog when they are missing; never overwrites. Tools &gt; Setup
    /// &gt; Create Weather Content, batch <c>-executeMethod Game.Weather.Editor.WeatherContentGenerator.CreateFromCommandLine</c>.
    /// </summary>
    public static class WeatherContentGenerator
    {
        public const string Folder = "Assets/Game/Content/Weather";
        public const string CatalogPath = Folder + "/Resources/" + WeatherCatalog.ResourceName + ".asset";
        public const string PlansFolder = Folder + "/Maps";
        public const string DaysFolder = Folder + "/Days";
        public const string DropsPath = Folder + "/WeatherDrops.mat";

        [MenuItem("Tools/Setup/Create Weather Content", priority = 8)]
        public static void Create()
        {
            Directory.CreateDirectory(Folder + "/Resources");
            Directory.CreateDirectory(PlansFolder);
            Directory.CreateDirectory(DaysFolder);
            AssetDatabase.Refresh();
            var clear = Kind("weather.clear", "Clear", _ => { });
            var overcast = Kind("weather.overcast", "Overcast", w =>
            {
                (w.SunScale, w.ShadowScale, w.SunColour, w.SunColourShare) = (0.4f, 0.55f, Rgb(0.72f, 0.74f, 0.82f), 0.6f);
                (w.AmbientScale, w.AmbientColour, w.AmbientColourShare) = (1.28f, Rgb(0.62f, 0.66f, 0.74f), 0.5f);
                (w.OwnFog, w.FogStart, w.FogEnd, w.FogColour, w.FogColourShare) = (true, 25f, 300f, Rgb(0.38f, 0.39f, 0.46f), 0.7f);
                (w.SkyCover, w.SkyColour) = (0.92f, Rgb(0.23f, 0.24f, 0.31f));
            });
            var mist = Kind("weather.mist", "Mist", w =>
            {
                (w.SunScale, w.ShadowScale, w.SunColour, w.SunColourShare) = (0.6f, 0.7f, Rgb(0.8f, 0.76f, 0.78f), 0.4f);
                (w.AmbientScale, w.AmbientColour, w.AmbientColourShare) = (1.2f, Rgb(0.66f, 0.68f, 0.74f), 0.4f);
                (w.OwnFog, w.FogStart, w.FogEnd, w.FogColour, w.FogColourShare) = (true, 15f, 190f, Rgb(0.46f, 0.45f, 0.52f), 0.8f);
                (w.SkyCover, w.SkyColour) = (0.6f, Rgb(0.27f, 0.27f, 0.35f));
            });

            // From here on ADR 048. What falls is seen against the air, so each has its own.
            var rain = Kind("weather.rain", "Rain", w =>
            {
                (w.SunScale, w.ShadowScale, w.SunColour, w.SunColourShare) = (0.3f, 0.4f, Rgb(0.66f, 0.7f, 0.8f), 0.7f);
                (w.AmbientScale, w.AmbientColour, w.AmbientColourShare) = (1.18f, Rgb(0.57f, 0.63f, 0.73f), 0.55f);
                (w.OwnFog, w.FogStart, w.FogEnd, w.FogColour, w.FogColourShare) = (true, 16f, 235f, Rgb(0.34f, 0.36f, 0.43f), 0.8f);
                (w.SkyCover, w.SkyColour, w.Rain, w.Wind) = (0.97f, Rgb(0.2f, 0.21f, 0.28f), 0.65f, 4f);
            });
            var storm = Kind("weather.storm", "Thunderstorm", w =>
            {
                (w.SunScale, w.ShadowScale, w.SunColour, w.SunColourShare) = (0.2f, 0.3f, Rgb(0.6f, 0.65f, 0.78f), 0.8f);
                (w.AmbientScale, w.AmbientColour, w.AmbientColourShare) = (1.06f, Rgb(0.52f, 0.59f, 0.72f), 0.6f);
                (w.OwnFog, w.FogStart, w.FogEnd, w.FogColour, w.FogColourShare) = (true, 12f, 195f, Rgb(0.27f, 0.29f, 0.37f), 0.85f);
                (w.SkyCover, w.SkyColour, w.Rain, w.Wind, w.Flashes) = (1f, Rgb(0.13f, 0.14f, 0.2f), 1f, 11f, 4f);
            });
            var snow = Kind("weather.snow", "Snowfall", w =>
            {
                (w.SunScale, w.ShadowScale, w.SunColour, w.SunColourShare) = (0.4f, 0.45f, Rgb(0.8f, 0.85f, 0.95f), 0.7f);
                (w.AmbientScale, w.AmbientColour, w.AmbientColourShare) = (1.25f, Rgb(0.7f, 0.77f, 0.9f), 0.6f);
                (w.OwnFog, w.FogStart, w.FogEnd, w.FogColour, w.FogColourShare) = (true, 12f, 185f, Rgb(0.52f, 0.55f, 0.62f), 0.85f);
                (w.SkyCover, w.SkyColour, w.Snow, w.Wind) = (0.96f, Rgb(0.36f, 0.38f, 0.45f), 0.8f, 2.5f);
            });

            WeatherTurn Turn(WeatherDefinition weather, int weight, float shortest, float longest) =>
                new WeatherTurn { Weather = weather, Weight = weight, ShortestMinutes = shortest, LongestMinutes = longest, NotAfter = new[] { weather } };

            WeatherPlan Plan(string file, string id, string shown, params WeatherTurn[] turns) => Asset<WeatherPlan>($"{PlansFolder}/{file}.asset", p =>
            {
                (p.MapId, p.Id, p.DisplayName) = ("aldervale", id, shown);
                p.Turns.AddRange(turns);
            });

            // Half of the time clear: the rest should be something to talk about.
            var always = Turn(clear, 50, 15f, 35f);
            always.NotAfter = System.Array.Empty<WeatherDefinition>();
            var plans = new[]
            {
                Plan("aldervale", "usual", "Changing", always, Turn(overcast, 20, 10f, 25f), Turn(mist, 10, 10f, 20f), Turn(rain, 15, 8f, 20f), Turn(storm, 5, 6f, 12f)),
                Plan("aldervale.calm", "calm", "Calm", new WeatherTurn { Weather = clear, Weight = 75 }, Turn(overcast, 20, 10f, 25f), Turn(mist, 5, 10f, 20f)),
                Plan("aldervale.stormy", "stormy", "Stormy", Turn(rain, 40, 8f, 20f), Turn(storm, 35, 8f, 18f), Turn(overcast, 20, 6f, 15f), Turn(mist, 5, 6f, 12f)),
                Plan("aldervale.winter", "winter", "Winter", Turn(snow, 50, 12f, 30f), Turn(overcast, 25, 8f, 20f), Turn(clear, 25, 8f, 20f)),
            };
            var day = Asset<DayProfile>(DaysFolder + "/aldervale.asset", d =>
            {
                d.MapId = "aldervale";
                d.Moments.AddRange(Moments());
            });
            var drops = AssetDatabase.LoadAssetAtPath<Material>(DropsPath);
            if (drops == null)
            {
                drops = new Material(AssetDatabase.LoadAssetAtPath<Shader>(Folder + "/WeatherDrops.shader"));
                AssetDatabase.CreateAsset(drops, DropsPath);
                Debug.Log($"[Weather] made {DropsPath}");
            }

            // Append only: the places are on the wire.
            var catalog = Asset<WeatherCatalog>(CatalogPath, _ => { });
            foreach (var kind in new[] { clear, overcast, mist, rain, storm, snow })
            {
                if (!catalog.Kinds.Contains(kind)) catalog.Kinds.Add(kind);
            }

            foreach (var plan in plans)
            {
                if (!catalog.Plans.Contains(plan)) catalog.Plans.Add(plan);
            }

            if (!catalog.Days.Contains(day)) catalog.Days.Add(day);
            catalog.Drops = drops;
            EditorUtility.SetDirty(catalog);
            AssetDatabase.SaveAssets();
        }

        /// <summary>Alder Vale's day. Its own picture is the low sun of half past six in the evening.</summary>
        private static DayMoment[] Moments()
        {
            DayMoment Night(string name, float hour, float height) => new DayMoment
            {
                Name = name, Hour = hour, SunHeight = height, SunColour = Rgb(0.56f, 0.68f, 1f), SunStrength = 0.42f, Shadows = 0.75f,
                AmbientSky = Rgb(0.27f, 0.34f, 0.52f), AmbientSide = Rgb(0.21f, 0.27f, 0.43f), AmbientGround = Rgb(0.15f, 0.16f, 0.25f),
                FogStart = 27f, FogEnd = 344f, FogColour = Rgb(0.13f, 0.165f, 0.26f),
                SkyTop = Rgb(0.05f, 0.075f, 0.17f), SkyLow = Rgb(0.13f, 0.165f, 0.26f), Clouds = Rgb(0.12f, 0.145f, 0.22f), CloudShare = 0.6f, Stars = 1f,
                Night = 1f, SeaLight = Rgb(0.07f, 0.09f, 0.17f), Lamps = 1.5f,
            };

            return new[]
            {
                Night("Midnight", 0f, -45f),
                Night("Late night", 4.5f, -15f),
                new DayMoment
                {
                    Name = "First light", Hour = 5.4f, SunHeight = -5f, SunColour = Rgb(0.75f, 0.65f, 0.72f), SunStrength = 0.2f, Shadows = 0.4f,
                    AmbientSky = Rgb(0.38f, 0.44f, 0.6f), AmbientSide = Rgb(0.29f, 0.33f, 0.47f), AmbientGround = Rgb(0.2f, 0.19f, 0.27f),
                    FogStart = 20f, FogEnd = 300f, FogColour = Rgb(0.34f, 0.35f, 0.46f), OwnSky = 0.3f,
                    SkyTop = Rgb(0.13f, 0.18f, 0.33f), SkyLow = Rgb(0.42f, 0.38f, 0.46f), Clouds = Rgb(0.3f, 0.29f, 0.38f), Stars = 0.25f,
                    Night = 0.4f, SeaLight = Rgb(0.17f, 0.17f, 0.27f), Lamps = 1.3f,
                },
                new DayMoment
                {
                    Name = "Sunrise", Hour = 6.4f, SunHeight = 4f, SunColour = Rgb(1f, 0.68f, 0.46f), SunStrength = 0.8f, Shadows = 0.8f,
                    AmbientSky = Rgb(0.5f, 0.56f, 0.7f), AmbientSide = Rgb(0.39f, 0.43f, 0.53f), AmbientGround = Rgb(0.28f, 0.24f, 0.29f),
                    FogStart = 18f, FogEnd = 290f, FogColour = Rgb(0.62f, 0.55f, 0.57f), OwnSky = 0.45f,
                    SkyTop = Rgb(0.24f, 0.34f, 0.54f), SkyLow = Rgb(0.78f, 0.6f, 0.52f), Clouds = Rgb(0.82f, 0.62f, 0.56f),
                    SeaLight = Rgb(0.42f, 0.4f, 0.48f), Lamps = 1f,
                },
                new DayMoment
                {
                    Name = "Morning", Hour = 8.5f, SunHeight = 26f, SunColour = Rgb(1f, 0.89f, 0.72f), SunStrength = 1.15f, Shadows = 0.8f,
                    AmbientSky = Rgb(0.57f, 0.65f, 0.79f), AmbientSide = Rgb(0.47f, 0.5f, 0.56f), AmbientGround = Rgb(0.32f, 0.29f, 0.28f),
                    FogStart = 30f, FogEnd = 370f, FogColour = Rgb(0.7f, 0.74f, 0.79f),
                    SkyTop = Rgb(0.27f, 0.47f, 0.75f), SkyLow = Rgb(0.76f, 0.79f, 0.82f), Clouds = Rgb(0.95f, 0.92f, 0.88f), CloudShare = 0.7f,
                    SeaLight = Rgb(0.78f, 0.82f, 0.85f), Lamps = 0.4f,
                },
                new DayMoment
                {
                    Name = "Noon", Hour = 12.5f, SunHeight = 56f, SunColour = Rgb(1f, 0.96f, 0.88f), SunStrength = 1.35f, Shadows = 0.8f,
                    AmbientSky = Rgb(0.6f, 0.69f, 0.82f), AmbientSide = Rgb(0.5f, 0.54f, 0.59f), AmbientGround = Rgb(0.34f, 0.32f, 0.3f),
                    FogStart = 40f, FogEnd = 420f, FogColour = Rgb(0.69f, 0.77f, 0.85f),
                    SkyTop = Rgb(0.23f, 0.45f, 0.77f), SkyLow = Rgb(0.7f, 0.8f, 0.88f), Clouds = Rgb(0.96f, 0.97f, 0.98f), CloudShare = 0.75f,
                    SeaLight = Rgb(0.92f, 0.96f, 1f), Lamps = 0.35f,
                },
                new DayMoment
                {
                    Name = "Afternoon", Hour = 16f, SunHeight = 31f, SunColour = Rgb(1f, 0.87f, 0.66f), SunStrength = 1.2f, Shadows = 0.82f,
                    AmbientSky = Rgb(0.56f, 0.63f, 0.77f), AmbientSide = Rgb(0.46f, 0.48f, 0.55f), AmbientGround = Rgb(0.32f, 0.29f, 0.29f),
                    FogStart = 34f, FogEnd = 380f, FogColour = Rgb(0.72f, 0.71f, 0.74f),
                    SkyTop = Rgb(0.25f, 0.43f, 0.69f), SkyLow = Rgb(0.79f, 0.76f, 0.74f), Clouds = Rgb(0.97f, 0.9f, 0.82f), CloudShare = 0.72f,
                    SeaLight = Rgb(0.75f, 0.74f, 0.74f), Lamps = 0.4f,
                },
                new DayMoment
                {
                    // Its light, air and sea are the map's; the sky's colours only matter on the way to the next moment.
                    Name = "Evening", Hour = 18.5f, IsTheMapsOwn = true, SunHeight = 4f, OwnSky = 1f,
                    SkyTop = Rgb(0.2f, 0.26f, 0.43f), SkyLow = Rgb(0.6f, 0.47f, 0.5f), Clouds = Rgb(0.55f, 0.43f, 0.47f), Glitter = 1f,
                    SeaLight = Rgb(0.23f, 0.18f, 0.31f),
                },
                new DayMoment
                {
                    Name = "Dusk", Hour = 19.6f, SunHeight = -4f, SunColour = Rgb(0.8f, 0.52f, 0.5f), SunStrength = 0.25f, Shadows = 0.5f,
                    AmbientSky = Rgb(0.37f, 0.44f, 0.61f), AmbientSide = Rgb(0.28f, 0.33f, 0.48f), AmbientGround = Rgb(0.2f, 0.18f, 0.27f),
                    FogStart = 27f, FogEnd = 344f, FogColour = Rgb(0.29f, 0.28f, 0.4f), OwnSky = 0.75f,
                    SkyTop = Rgb(0.1f, 0.13f, 0.26f), SkyLow = Rgb(0.33f, 0.28f, 0.39f), Clouds = Rgb(0.24f, 0.21f, 0.31f), Stars = 0.5f,
                    Night = 0.4f, SeaLight = Rgb(0.13f, 0.12f, 0.22f), Glitter = 0.2f, Lamps = 1.3f,
                },
                Night("Night", 20.75f, -14f),
            };
        }

        public static void CreateFromCommandLine() => EditorTaskRunner.Run("Create Weather Content", Create);

        private static Color Rgb(float r, float g, float b) => new Color(r, g, b);

        private static WeatherDefinition Kind(string id, string shown, System.Action<WeatherDefinition> fill) =>
            Asset<WeatherDefinition>($"{Folder}/{id}.asset", w =>
            {
                (w.Id, w.DisplayName) = (id, shown);
                fill(w);
            });

        private static T Asset<T>(string path, System.Action<T> fill) where T : ScriptableObject
        {
            var asset = AssetDatabase.LoadAssetAtPath<T>(path);
            if (asset == null)
            {
                asset = ScriptableObject.CreateInstance<T>();
                fill(asset);
                AssetDatabase.CreateAsset(asset, path);
                Debug.Log($"[Weather] made {path}");
            }

            return asset;
        }
    }
}
