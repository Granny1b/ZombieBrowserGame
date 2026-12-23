using System.IO;
using Game.DevTools.Editor;
using UnityEditor;
using UnityEngine;

namespace Game.Weather.Editor
{
    /// <summary>
    /// Makes the kinds of weather, Alder Vale's plan and the catalog when they are missing; never overwrites. Tools &gt; Setup
    /// &gt; Create Weather Content, batch <c>-executeMethod Game.Weather.Editor.WeatherContentGenerator.CreateFromCommandLine</c>.
    /// </summary>
    public static class WeatherContentGenerator
    {
        public const string Folder = "Assets/Game/Content/Weather";
        public const string CatalogPath = Folder + "/Resources/" + WeatherCatalog.ResourceName + ".asset";
        public const string PlansFolder = Folder + "/Maps";

        [MenuItem("Tools/Setup/Create Weather Content", priority = 8)]
        public static void Create()
        {
            Directory.CreateDirectory(Folder + "/Resources");
            Directory.CreateDirectory(PlansFolder);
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

            // The owner's choice (ADR 044 Q1): mostly clear, 15 to 40 minutes each, changes over 2 minutes.
            var plan = Asset<WeatherPlan>(PlansFolder + "/aldervale.asset", p =>
            {
                p.MapId = "aldervale";
                p.Turns.Add(new WeatherTurn { Weather = clear, Weight = 60 });
                p.Turns.Add(new WeatherTurn { Weather = overcast, Weight = 28, NotAfter = new[] { overcast } });
                p.Turns.Add(new WeatherTurn { Weather = mist, Weight = 12, ShortestMinutes = 15f, LongestMinutes = 25f, NotAfter = new[] { mist } });
            });
            Asset<WeatherCatalog>(CatalogPath, c =>
            {
                c.Kinds.AddRange(new[] { clear, overcast, mist });
                c.Plans.Add(plan);
            });
            AssetDatabase.SaveAssets();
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
