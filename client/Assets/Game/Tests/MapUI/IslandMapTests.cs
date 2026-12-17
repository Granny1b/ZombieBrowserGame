using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Core;
using Game.DevTools.Editor;
using Game.MapUI.Editor;
using Game.Net;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Game.MapUI.Tests
{
    /// <summary>The committed list of places, and the proof that the picture of the island fits the island.</summary>
    public sealed class IslandMapTests
    {
        private const float SeaLevel = 12f;

        [Test]
        public void TheCommittedList_IsThere_AndHasNoProblems()
        {
            var pictures = MapPictures.Load();
            Assert.That(pictures, Is.Not.Null);
            Assert.That(pictures.Validate(), Is.Empty);
            Assert.That(MapPictures.For(pictures, "aldervale").WidthM, Is.GreaterThan(1000f));
        }

        [Test]
        public void WhatIsWrong_IsSaid()
        {
            var map = new MapPicture
            {
                MapId = "m", Title = "M", WidthM = 100f,
                Places = new[] { new MapPlace { ZoneId = "a", Name = "A" }, new MapPlace { ZoneId = "a", Name = "" }, new MapPlace { ZoneId = "gone", Name = "G" } },
            };
            var problems = new List<string>();
            map.Validate(new[] { MapFixture.Zone("a", 0f, 0f, 1), MapFixture.Zone("b", 900f, 0f, 1) }, problems);
            foreach (var part in new[] { "a is there twice", "a has no name", "no zone gone", "b has no line", "no picture is named", "a has no sign", "b is outside" })
            {
                Assert.That(problems.Exists(p => p.Contains(part)), part + " in: " + string.Join("\n", problems));
            }
        }

        [Test]
        public void EveryZoneOfTheIsland_HasAName()
        {
            OpenIsland(out var map);
            var problems = new List<string>();
            MapPictures.For(MapContentGenerator.Ensure(), map.MapId).Validate(map.Zones, problems);
            Assert.That(problems, Is.Empty);
        }

        /// <summary>
        /// Where the ground is under the sea the picture must be blue, and nowhere else. That fits best when the picture is put
        /// exactly where the map puts it, and worse when it is moved, mirrored, turned or scaled.
        /// </summary>
        [Test]
        public void ThePicture_LiesExactlyOnTheIsland()
        {
            var source = AssetDatabase.FindAssets("Island t:Texture2D").Select(AssetDatabase.GUIDToAssetPath)
                .FirstOrDefault(p => LocalAssetBuildRules.IsPaidAsset(p) && p.EndsWith("/Atlas/Island.png", StringComparison.Ordinal));
            if (source == null)
            {
                Assert.Ignore("The picture is not on this PC.");
            }

            OpenIsland(out var map);
            var area = MapPictures.For(MapContentGenerator.Ensure(), map.MapId).Area;
            var picture = new Texture2D(2, 2);
            picture.LoadImage(File.ReadAllBytes(source));
            var pixels = picture.GetPixels32();
            var places = new List<(Vector3 Place, bool IsSea)>();
            var terrains = Terrain.activeTerrains;
            for (var x = -740f; x <= 740f; x += 8f)
            {
                for (var z = -740f; z <= 740f; z += 8f)
                {
                    var place = new Vector3(x, 0f, z);
                    foreach (var terrain in terrains)
                    {
                        var local = place - terrain.transform.position;
                        if (local.x >= 0f && local.z >= 0f && local.x < terrain.terrainData.size.x && local.z < terrain.terrainData.size.z)
                        {
                            var height = terrain.SampleHeight(place) + terrain.transform.position.y;
                            if (Mathf.Abs(height - SeaLevel) > 0.5f) // the beach itself may be either
                            {
                                places.Add((place, height < SeaLevel));
                            }

                            break;
                        }
                    }
                }
            }

            Assert.That(places.Count, Is.GreaterThan(5000));
            Assert.That(places.Count(p => p.IsSea), Is.GreaterThan(500));

            var right = Fits(p => p);
            var log = $"as it is {right:P2}";
            foreach (var metres in new[] { 5f, 10f, 20f, 50f })
            {
                foreach (var way in new[] { Vector3.left, Vector3.right, Vector3.forward, Vector3.back })
                {
                    var moved = Fits(p => p + way * metres);
                    log += $", {way * metres:F0} {moved:P2}";
                    Assert.That(right, Is.GreaterThan(moved), log);
                }
            }

            foreach (var (name, change) in new (string, Func<Vector3, Vector3>)[]
                     {
                         ("mirrored", p => new Vector3(-p.x, 0f, p.z)), ("upside down", p => new Vector3(p.x, 0f, -p.z)),
                         ("turned", p => new Vector3(p.z, 0f, -p.x)), ("turned 2 degrees", p => Quaternion.Euler(0f, 2f, 0f) * p),
                         ("1 % larger", p => p * 1.01f), ("1 % smaller", p => p * 0.99f), ("3 % larger", p => p * 1.03f), ("3 % smaller", p => p * 0.97f),
                     })
            {
                var other = Fits(change);
                log += $", {name} {other:P2}";
                Assert.That(right, Is.GreaterThan(other), log);
            }

            Debug.Log("[Map] land and sea in the picture: " + log);
            Assert.That(right, Is.GreaterThan(0.95f), log);

            float Fits(Func<Vector3, Vector3> change)
            {
                var good = 0;
                foreach (var (place, isSea) in places)
                {
                    var uv = area.ToUv(change(place));
                    var pixel = pixels[Mathf.Clamp((int)(uv.y * picture.height), 0, picture.height - 1) * picture.width +
                                       Mathf.Clamp((int)(uv.x * picture.width), 0, picture.width - 1)];
                    good += pixel.b > pixel.r + 12 == isSea ? 1 : 0;
                }

                return good / (float)places.Count;
            }
        }

        /// <summary>The proof above is about the owner's file; the game shows a smaller copy, made by a tool that may not have run since.</summary>
        [Test]
        public void TheGameShows_TheSamePicture()
        {
            var source = AssetDatabase.FindAssets("Island t:Texture2D").Select(AssetDatabase.GUIDToAssetPath)
                .FirstOrDefault(p => LocalAssetBuildRules.IsPaidAsset(p) && p.EndsWith("/Atlas/Island.png", StringComparison.Ordinal));
            var shown = MapSkin.PictureOf(MapPictures.For(MapPictures.Load(), "aldervale").PictureId, AssetRegistry.LocalOverride);
            if (source == null || shown == null || SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
            {
                Assert.Ignore("The picture is not on this PC, or there is no graphics card.");
            }

            var picture = new Texture2D(2, 2);
            picture.LoadImage(File.ReadAllBytes(source));
            Color32[] a = Read(picture), b = Read(shown);
            long difference = 0;
            for (var i = 0; i < a.Length; i++)
            {
                difference += Mathf.Abs(a[i].r - b[i].r) + Mathf.Abs(a[i].g - b[i].g) + Mathf.Abs(a[i].b - b[i].b);
            }

            Assert.That(difference / (3f * a.Length), Is.LessThan(10f), "run Tools > Setup > Add Map Art To Local Registry");

            static Color32[] Read(Texture from)
            {
                const int size = 768;
                var target = RenderTexture.GetTemporary(size, size, 0);
                var before = RenderTexture.active;
                Graphics.Blit(from, target);
                RenderTexture.active = target;
                var copy = new Texture2D(size, size, TextureFormat.RGBA32, false);
                copy.ReadPixels(new Rect(0f, 0f, size, size), 0, 0);
                RenderTexture.active = before;
                RenderTexture.ReleaseTemporary(target);
                return copy.GetPixels32();
            }
        }

        [Test]
        public void TheLocalArt_HasEveryIconOfTheList()
        {
            var skin = new MapSkin(AssetRegistry.LocalOverride);
            if (!skin.HasArt)
            {
                Assert.Ignore("No local art here.");
            }

            foreach (var place in MapPictures.Load().Maps.SelectMany(m => m.Places))
            {
                Assert.That(skin.Find(place.Icon), Is.Not.Null, $"{place.Name}: {place.Icon}");
            }

            foreach (var part in new[] { MapSkin.Rim, MapSkin.Screws, MapSkin.Stripes, MapShapes.Arrow, MapShapes.Person, MapShapes.Ring })
            {
                Assert.That(skin.Find(part), Is.Not.Null, part);
            }

            Assert.That(skin.Plain, Is.Not.Null);
            Assert.That(skin.Font(MapSkin.SemiBold, null), Is.Not.Null);
        }

        [Test]
        public void WithoutArt_EverySignIsStillThere()
        {
            var skin = new MapSkin(null);
            Assert.That(skin.HasArt, Is.False);
            foreach (var shape in new[] { MapShapes.Arrow, MapShapes.Cone, MapShapes.Diamond, MapShapes.Person, MapShapes.Ring })
            {
                Assert.That(skin.Find(shape), Is.Not.Null, shape);
            }

            Assert.That(skin.Find("Home"), Is.Null);
            Assert.That(skin.Plain, Is.Null);
        }

        private static void OpenIsland(out MapInfo map)
        {
            var path = LocalMapGenerator.ScenePath(LocalMapGenerator.AlderVale);
            if (!File.Exists(path))
            {
                Assert.Ignore("No local map here.");
            }

            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            map = scene.GetRootGameObjects().Select(o => o.GetComponent<MapInfo>()).Single(i => i != null);
        }

        [OneTimeTearDown]
        public void LeaveTheIsland() => EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
    }
}
