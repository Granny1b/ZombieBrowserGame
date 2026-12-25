#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Weather;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Game.Tests.Weather.Play
{
    /// <summary>
    /// ADR 044: clear is the picture the map has without weather, to the last pixel. The local map is drawn with the evening's
    /// own shaders and with the copies that know the weather, at one moment that stands still, then with weather, then clear
    /// again. Needs the local map and a graphics card (no -nographics). Pictures: ZGZ_WEATHER_PICTURES=folder.
    /// </summary>
    public sealed class WeatherPictureTests
    {
        private const string Map = "Assets/AssetRegistry/Local/Maps/aldervale.unity";
        private const int Width = 960, Height = 540;

        private static readonly (string Own, string Copy)[] Shaders =
        {
            ("AlderVale/Afterglow", "ZGZ Local/Weather Sky"),
            ("AlderVale/EveningPigment", "ZGZ Local/Weather Leaves"),
            ("AlderVale/EveningTide", "ZGZ Local/Weather Sea"),
            ("AlderVale/Letters", "ZGZ Local/Weather Letters"),
            ("AlderVale/Pigment", "ZGZ Local/Weather Grass"),
        };

        /// <summary>Where the camera stands (height above the ground there) and looks. The benchmark's places, and the shore.</summary>
        private static readonly (string Name, Vector3 At, Vector2 Look)[] Views =
        {
            ("town", new Vector3(0f, 2f, -120f), new Vector2(0f, 0f)),
            ("mall", new Vector3(-228f, 2f, 58f), new Vector2(0f, 39f)),
            ("field", new Vector3(-370f, 2f, -268f), new Vector2(-5f, 205f)),
            ("above", new Vector3(0f, 90f, -300f), new Vector2(12f, 0f)),
            ("sea", default, default), // the shore towards the sun, see Shore
        };

        private Scene _before;
        private float _timeScale;
        private static (Vector3 At, Quaternion Look) _shore;
        private WeatherCatalog _catalogBefore;

        [UnityTest]
        [Timeout(600000)]
        public IEnumerator Clear_IsTodaysPicture_AndWeatherIsNot()
        {
            if (!File.Exists(Map))
            {
                Assert.Ignore("No local map on this PC.");
            }

            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
            {
                Assert.Ignore("Needs a graphics card: run without -nographics.");
            }

            LogAssert.ignoreFailingMessages = true; // the map's own warnings are not the subject
            _timeScale = Time.timeScale;
            _catalogBefore = ClientWeather.Local.Catalog;
            ClientWeather.Local.Reset();
            EditorSceneManager.LoadSceneInPlayMode(Map, new LoadSceneParameters(LoadSceneMode.Single));
            yield return null;
            yield return null;
            Time.timeScale = 0f; // the leaves and the sea stand still
            yield return null;
            yield return null;

            var materials = new Dictionary<Material, (Shader Own, Shader Copy)>();
            foreach (var material in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                         .SelectMany(r => r.sharedMaterials).Append(RenderSettings.skybox)
                         .Concat(Object.FindObjectsByType<WeatherDetails>(FindObjectsSortMode.None).SelectMany(d => d.Own)).Where(m => m != null).Distinct())
            {
                foreach (var (own, copy) in Shaders)
                {
                    if (material.shader.name == copy)
                    {
                        materials[material] = (Shader.Find(own), material.shader);
                    }
                }
            }

            foreach (var (_, copy) in Shaders)
            {
                Assert.That(materials.Values.Any(pair => pair.Copy.name == copy), Is.True, $"nothing in the map uses {copy}");
            }

            _shore = Shore(Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None)
                .First(r => r.sharedMaterials.Any(m => m != null && m.shader.name == "ZGZ Local/Weather Sea")).bounds.max.y);

            void Use(bool copies)
            {
                foreach (var pair in materials)
                {
                    var queue = pair.Key.renderQueue;
                    pair.Key.shader = copies ? pair.Value.Copy : pair.Value.Own;
                    pair.Key.renderQueue = queue;
                }
            }

            var camera = new GameObject("Weather pictures", typeof(Camera)).GetComponent<Camera>();
            camera.farClipPlane = 2000f;
            camera.fieldOfView = 60f;
            camera.GetUniversalAdditionalCameraData().renderPostProcessing = true;
            var screen = new RenderTexture(Width, Height, 24);
            camera.targetTexture = screen;
            Assert.That(Object.FindAnyObjectByType<WeatherView>(), Is.Null, "today's picture is the one without any weather in the scene");
            yield return null;

            Use(false);
            yield return null;
            Draw(camera, screen); // the first one also compiles
            var today = Draw(camera, screen);
            var again = Draw(camera, screen);
            var view = new GameObject("Weather").AddComponent<WeatherView>(); // only now: what it does to the light by itself must show
            Use(true);
            yield return null;
            Draw(camera, screen);
            var clear = Draw(camera, screen);

            // "Clear is the same" says something about a shader only where one of the pictures shows it.
            var unseen = new List<string>();
            foreach (var (what, look) in new[]
                     {
                         ("the sky", new SceneLight { SkyCover = 1f }), ("the leaves", new SceneLight { Leaves = Vector3.one }),
                         ("the sea", new SceneLight { Sea = Vector3.one }), ("the glitter on the sea", new SceneLight { Glitter = -1f }),
                     })
            {
                WeatherView.Shaders(look);
                var seen = Draw(camera, screen).Select((picture, i) => Compare(clear[i], picture).Pixels).ToArray();
                Debug.Log($"[Weather pictures] {what}: pixels per view {string.Join(", ", seen)}");
                if (seen.Max() < 500) unseen.Add($"no picture shows {what}");
            }

            WeatherView.Shaders(default);
            var catalog = ClientWeather.Local.Catalog;
            var kinds = new List<Color32[][]>();
            for (var kind = 1; kind < catalog.Kinds.Count; kind++)
            {
                ClientWeather.Local.Apply(WeatherState.AllClear.Next(0, (byte)kind, WeatherState.Whole, 0, true, new float[catalog.Kinds.Count]));
                yield return null;
                yield return null;
                kinds.Add(Draw(camera, screen));
            }

            ClientWeather.Local.Apply(WeatherState.AllClear);
            yield return null;

            // The times of day (ADR 048), and some with weather.
            var day = catalog.DayOf("aldervale");
            var times = new Dictionary<string, Color32[][]>();
            foreach (var (hour, kind) in new[]
                     {
                         (0f, "clear"), (5.4f, "clear"), (6.4f, "clear"), (8.5f, "clear"), (12.5f, "clear"), (16f, "clear"), (day.Own.Hour, "clear"), (19.6f, "clear"), (22f, "clear"),
                         (12.5f, "overcast"), (12.5f, "rain"), (12.5f, "snow"), (0f, "rain"), (0f, "storm"), (0f, "mist"), (0f, "snow"),
                     })
            {
                ClientDay.Local.Apply(DayState.None.MoveTo(0, hour * 60d, 0, false, true));
                ClientWeather.Local.Apply(WeatherState.AllClear.Next(0, (byte)catalog.IndexOf(kind), WeatherState.Whole, 0, true, new float[catalog.Kinds.Count]));
                yield return null;
                yield return null;
                times.Add($"{hour:00.0} {kind}", Draw(camera, screen));
            }

            // Where the sun and the moon stand.
            var sky = new Dictionary<string, Color32[]>();
            foreach (var hour in new[] { 6.6f, 8.5f, 12.5f, 16f, 17.5f, 21f, 0f, 4f })
            {
                ClientDay.Local.Apply(DayState.None.MoveTo(0, hour * 60d, 0, false, true));
                ClientWeather.Local.Apply(WeatherState.AllClear);
                yield return null;
                yield return null;
                camera.transform.SetPositionAndRotation(new Vector3(-370f, 40f, -268f), Quaternion.LookRotation(Shader.GetGlobalVector("_ZgzDayDisc")));
                sky.Add($"{hour:00.0}", Take(camera, screen));
            }

            foreach (var pair in sky)
            {
                Save("disc-" + pair.Key, pair.Value);
            }

            var evening = times[$"{day.Own.Hour:00.0} clear"];

            // What falls is seen in the street, and not under the mall's roof.
            foreach (var kind in new[] { "rain", "snow" })
            {
                ClientWeather.Local.Apply(WeatherState.AllClear.Next(0, (byte)catalog.IndexOf(kind), WeatherState.Whole, 0, true, new float[catalog.Kinds.Count]));
                yield return null;
                yield return null;
                var falling = Draw(camera, screen);
                foreach (var part in view.GetComponentsInChildren<MeshRenderer>()) part.enabled = false;
                var none = Draw(camera, screen);
                var (street, inside) = (Compare(falling[0], none[0]).Pixels, Compare(falling[1], none[1]).Pixels);
                Debug.Log($"[Weather pictures] {kind}: {street} pixels in the street, {inside} in the mall");
                if (street < 1000) unseen.Add($"{kind}: nothing falls in the street");
                if (inside > street / 20) unseen.Add($"{kind}: it falls through the mall's roof");
            }

            ClientDay.Local.Reset();
            ClientWeather.Local.Apply(WeatherState.AllClear);
            yield return null;
            yield return null;
            var back = Draw(camera, screen);

            Save("today", today);
            Save("clear", clear);
            for (var i = 0; i < kinds.Count; i++)
            {
                Save(catalog.Kinds[i + 1].Id, kinds[i]);
            }

            foreach (var pair in times)
            {
                Save("at " + pair.Key, pair.Value);
            }

            var wrong = unseen;
            if (Object.FindAnyObjectByType<WeatherRoofs>() == null) wrong.Add("the map has no picture of its roofs");
            for (var i = 0; i < Views.Length; i++)
            {
                var name = Views[i].Name;
                Debug.Log($"[Weather pictures] {name}: twice the same scene {Compare(today[i], again[i])}; clear {Compare(today[i], clear[i])}; " +
                          $"clear after weather {Compare(today[i], back[i])}; " +
                          string.Join("; ", kinds.Select((k, n) => $"{catalog.Kinds[n + 1].Id} {Compare(today[i], k[i])}")));
                if (Compare(today[i], again[i]).Pixels > 0) wrong.Add($"{name}: the scene does not stand still, so this says nothing");
                if (Compare(today[i], clear[i]).Pixels > 0) wrong.Add($"{name}: clear is not today's picture: {Compare(today[i], clear[i])}");
                if (Compare(today[i], back[i]).Pixels > 0) wrong.Add($"{name}: after weather it does not come back: {Compare(today[i], back[i])}");
                Debug.Log($"[Weather pictures] {name}: the evening of the day {Compare(today[i], evening[i])}; " +
                          string.Join("; ", times.Select(t => $"{t.Key}: {Bright(t.Value[i]):0}")));
                if (Compare(today[i], evening[i], 12).Pixels > Width * Height / 100) // the edges of shadows move a little
                     wrong.Add($"{name}: at its own hour the map is another: {Compare(today[i], evening[i])}");
                if (Bright(times["12.5 clear"][i]) < Bright(times["00.0 clear"][i]) * 1.5f) wrong.Add($"{name}: noon is hardly brighter than midnight");
                if (times.Any(t => Bright(t.Value[i]) < 14f)) wrong.Add($"{name}: it is too dark at some time");
                if (kinds.Any(k => Compare(today[i], k[i]).Pixels < Width * Height / 10)) wrong.Add($"{name}: a kind changes next to nothing");
                if (today[i].Select(p => p.r + p.g + p.b).Distinct().Count() < 50) wrong.Add($"{name}: the picture is empty");
            }

            Object.Destroy(view.gameObject);
            Object.Destroy(camera.gameObject);
            Object.Destroy(screen);
            Assert.That(string.Join("\n", wrong), Is.Empty);
        }

        [UnityTearDown]
        public IEnumerator PutBack()
        {
            Time.timeScale = _timeScale > 0f ? _timeScale : 1f;
            ClientWeather.Local.Reset();
            ClientDay.Local.Reset();
            ClientWeather.Local.Catalog = _catalogBefore;
            var old = SceneManager.GetActiveScene();
            if (old.path == Map)
            {
                SceneManager.SetActiveScene(SceneManager.CreateScene("After " + nameof(WeatherPictureTests)));
                yield return SceneManager.UnloadSceneAsync(old);
            }
        }

        /// <summary>Over the first deep water from the middle of the island towards the sun, where it glitters.</summary>
        private static (Vector3 At, Quaternion Look) Shore(float level)
        {
            var sun = RenderSettings.sun != null ? RenderSettings.sun : Object.FindObjectsByType<Light>(FindObjectsSortMode.None).First(l => l.type == LightType.Directional);
            var towards = Vector3.ProjectOnPlane(-sun.transform.forward, Vector3.up).normalized;
            var terrain = Terrain.activeTerrain;
            var at = Vector3.zero;
            for (var far = 100f; far < 3000f; far += 5f)
            {
                at = towards * far;
                if (terrain == null || terrain.SampleHeight(at) + terrain.transform.position.y < level - 1f)
                {
                    break;
                }
            }

            return (new Vector3(at.x, level + 6f, at.z), Quaternion.LookRotation(towards) * Quaternion.Euler(6f, 0f, 0f));
        }

        private static Color32[] Take(Camera camera, RenderTexture screen)
        {
            var picture = new Texture2D(Width, Height, TextureFormat.RGBA32, false);
            camera.Render();
            RenderTexture.active = screen;
            picture.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
            RenderTexture.active = null;
            var pixels = picture.GetPixels32();
            Object.Destroy(picture);
            return pixels;
        }

        private static Color32[][] Draw(Camera camera, RenderTexture screen)
        {
            var pictures = new Color32[Views.Length][];
            for (var i = 0; i < Views.Length; i++)
            {
                var (_, at, look) = Views[i];
                if (Views[i].Name == "sea")
                {
                    camera.transform.SetPositionAndRotation(_shore.At, _shore.Look);
                }
                else
                {
                    var ground = Physics.Raycast(new Vector3(at.x, 400f, at.z), Vector3.down, out var hit, 800f) ? hit.point.y : 0f;
                    var terrain = Terrain.activeTerrain; // from the terrain up: the mall has a roof
                    camera.transform.SetPositionAndRotation(
                        new Vector3(at.x, at.y + (terrain != null ? terrain.SampleHeight(at) + terrain.transform.position.y : ground), at.z), Quaternion.Euler(look.x, look.y, 0f));
                }

                pictures[i] = Take(camera, screen);
            }

            return pictures;
        }

        /// <summary>How bright a picture is, of 255.</summary>
        private static float Bright(Color32[] picture) => picture.Average(p => 0.2126f * p.r + 0.7152f * p.g + 0.0722f * p.b);

        private readonly struct Difference
        {
            public readonly int Pixels, Most;

            public Difference(int pixels, int most) => (Pixels, Most) = (pixels, most);

            public override string ToString() => $"{Pixels} pixels differ, by at most {Most} of 255";
        }

        private static Difference Compare(Color32[] a, Color32[] b, int atLeast = 0)
        {
            int pixels = 0, most = 0;
            for (var i = 0; i < a.Length; i++)
            {
                var d = Math.Max(Math.Abs(a[i].r - b[i].r), Math.Max(Math.Abs(a[i].g - b[i].g), Math.Abs(a[i].b - b[i].b)));
                pixels += d > atLeast ? 1 : 0;
                most = Math.Max(most, d);
            }

            return new Difference(pixels, most);
        }

        private static void Save(string name, Color32[][] pictures)
        {
            for (var i = 0; i < Views.Length; i++)
            {
                Save($"{Views[i].Name}-{name}", pictures[i]);
            }
        }

        private static void Save(string name, Color32[] pixels)
        {
            var folder = Environment.GetEnvironmentVariable("ZGZ_WEATHER_PICTURES");
            if (string.IsNullOrEmpty(folder))
            {
                return;
            }

            Directory.CreateDirectory(folder);
            var picture = new Texture2D(Width, Height, TextureFormat.RGBA32, false);
            picture.SetPixels32(pixels);
            File.WriteAllBytes(Path.Combine(folder, name + ".png"), picture.EncodeToPNG());

            Object.Destroy(picture);
        }
    }
}
#endif
