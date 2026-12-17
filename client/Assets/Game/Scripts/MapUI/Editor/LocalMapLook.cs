using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Core;
using Game.DevTools.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Game.MapUI.Editor
{
    /// <summary>
    /// Makes the map's bought art ready for the game (ADR 018), in the git-ignored registry of this PC: the picture of the
    /// island (<c>ui.map.aldervale</c>) and all small parts in one picture (<see cref="MapSkin.Id"/>), so that the frame, the
    /// pins and the icons cost few draw calls. Batch: <c>-executeMethod Game.MapUI.Editor.LocalMapLook.CreateFromCommandLine</c>.
    /// </summary>
    public sealed class LocalMapLook : ILocalLook
    {
        /// <summary>1024 is half as much to load, but roads blur when zoomed in.</summary>
        private const int PictureSize = 1536;

        private const string Folder = LocalAssetRegistrySetup.LocalFolder + "/Map";
        private const string Tag = "[Map look]";

        // Name in the game, name of the bought picture, longest side, border of a frame that stretches.
        private static readonly (string Name, string Source, int Size, int Border)[] Parts =
        {
            (MapSkin.Rim, "SPR_Apocalypse_Box_Metal_01", 160, 44),
            (MapSkin.Screws, "SPR_Apocalypse_Greeble_Screws_01", 118, 0),
            (MapSkin.Stripes, "SPR_HUD_Apocalypse_Background_HazardStripes_01", 64, 0),
            (MapShapes.Arrow, "SPR_HUD_Apocalypse_Map_Player_01", 64, 0),
        };

        private static readonly string[] Icons =
        {
            "Ammo", "Biohazard", "Fire", "Flag", "GunShop", "Healing", "Home", "Lightning", "Message", "Petrol", "Quest", "Radiation", "Skull", "Star",
            "Target", "Unknown", "Vehicle",
        };

        [MenuItem("Tools/Setup/Add Map Art To Local Registry", priority = 6)]
        public static void Create() => LocalAssetRegistrySetup.Apply(new LocalMapLook());

        public static void CreateFromCommandLine() => EditorTaskRunner.Run("Add Map Art To Local Registry", Create);

        public void AddTo(AssetRegistry registry)
        {
            Directory.CreateDirectory(Folder);
            AssetDatabase.Refresh();
            AddLook(registry);
            AddPicture(registry);
        }

        private static void AddPicture(AssetRegistry registry)
        {
            var source = AssetDatabase.FindAssets("Island t:Texture2D").Select(AssetDatabase.GUIDToAssetPath)
                .FirstOrDefault(p => LocalAssetBuildRules.IsPaidAsset(p) && p.EndsWith("/Atlas/Island.png", StringComparison.Ordinal));
            if (source == null)
            {
                Debug.LogWarning($"{Tag} no picture Atlas/Island.png on this PC; the map of Alder Vale is a dark square.");
                return;
            }

            var picture = Resized(Read(source), PictureSize, PictureSize, TextureFormat.RGB24);
            picture.name = "Island";
            EditorUtility.CompressTexture(picture, TextureFormat.DXT1, TextureCompressionQuality.Best);
            Save(picture, $"{Folder}/Island.asset", null);

            var go = new GameObject("ui.map.aldervale", typeof(RectTransform));
            go.AddComponent<RawImage>().texture = picture;
            Set(registry, go);
        }

        private static void AddLook(AssetRegistry registry)
        {
            var names = new List<string>();
            var pictures = new List<Texture2D>();
            var borders = new Dictionary<string, float>();
            foreach (var part in Parts)
            {
                if (Add(part.Name, part.Source, part.Size))
                {
                    borders[part.Name] = part.Border;
                }
            }

            foreach (var icon in Icons)
            {
                Add(icon, $"ICON_Apocalpyse_Map_{icon}_01", 64); // the pack spells it like this
            }

            if (names.Count == 0)
            {
                Debug.LogWarning($"{Tag} the HUD pack is not on this PC; the map has a plain frame.");
                return;
            }

            foreach (var shape in new[] { MapShapes.Arrow, MapShapes.Cone, MapShapes.Diamond, MapShapes.Person, MapShapes.Ring })
            {
                if (!names.Contains(shape))
                {
                    var size = shape == MapShapes.Ring || shape == MapShapes.Cone ? 128 : 64;
                    AddPixels(shape, MapShapes.Draw(shape, size), size);
                }
            }

            AddPixels(MapSkin.Solid, Enumerable.Repeat(new Color32(255, 255, 255, 255), 144).ToArray(), 12);

            var atlas = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = "MapLook", wrapMode = TextureWrapMode.Clamp };
            var places = atlas.PackTextures(pictures.ToArray(), 4, 512);
            atlas.SetPixels32(Bleed(atlas.GetPixels32(), atlas.width));
            atlas.Apply(false);
            var root = new GameObject(MapSkin.Id, typeof(RectTransform));
            var sprites = new List<Object>();
            for (var i = 0; i < names.Count; i++)
            {
                var rect = new Rect(places[i].x * atlas.width, places[i].y * atlas.height, places[i].width * atlas.width, places[i].height * atlas.height);
                if (names[i] == MapSkin.Solid)
                {
                    rect = new Rect(rect.center - Vector2.one * 2f, Vector2.one * 4f); // away from its edge
                }

                var border = borders.TryGetValue(names[i], out var b) ? b * rect.width / pictures[i].width : 0f;
                var sprite = Sprite.Create(atlas, rect, new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, Vector4.one * border);
                sprite.name = names[i];
                sprites.Add(sprite);
            }

            EditorUtility.CompressTexture(atlas, TextureFormat.DXT5, TextureCompressionQuality.Best);
            Save(atlas, $"{Folder}/MapLook.asset", sprites);
            foreach (var sprite in sprites.Cast<Sprite>())
            {
                Child(sprite.name).AddComponent<Image>().sprite = sprite;
            }

            foreach (var weight in new[] { MapSkin.Regular, MapSkin.SemiBold, MapSkin.ExtraBold })
            {
                var font = Paid<Font>("SairaCondensed-" + weight);
                if (font != null)
                {
                    Child(weight).AddComponent<Text>().font = font;
                }
            }

            Set(registry, root);

            bool Add(string name, string source, int size)
            {
                var picture = Paid<Texture2D>(source);
                if (picture == null)
                {
                    Debug.LogWarning($"{Tag} {source} is not on this PC.");
                    return false;
                }

                var full = Read(AssetDatabase.GetAssetPath(picture));
                var scale = (float)size / Mathf.Max(full.width, full.height);
                names.Add(name);
                pictures.Add(Resized(full, Mathf.RoundToInt(full.width * scale), Mathf.RoundToInt(full.height * scale), TextureFormat.RGBA32));
                return true;
            }

            void AddPixels(string name, Color32[] pixels, int size)
            {
                var drawn = new Texture2D(size, size, TextureFormat.RGBA32, false);
                drawn.SetPixels32(pixels);
                drawn.Apply();
                names.Add(name);
                pictures.Add(drawn);
            }

            GameObject Child(string name)
            {
                var child = new GameObject(name, typeof(RectTransform));
                child.transform.SetParent(root.transform, false);
                return child;
            }
        }

        private static T Paid<T>(string name) where T : Object =>
            AssetDatabase.FindAssets($"{name} t:{typeof(T).Name}").Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => LocalAssetBuildRules.IsPaidAsset(p) && Path.GetFileNameWithoutExtension(p) == name)
                .Select(AssetDatabase.LoadAssetAtPath<T>).FirstOrDefault(a => a != null);

        /// <summary>From the file, so that the import settings of the pack do not matter.</summary>
        private static Texture2D Read(string path)
        {
            var picture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!picture.LoadImage(File.ReadAllBytes(path)))
            {
                throw new InvalidOperationException($"Unity cannot read {path}");
            }

            return picture;
        }

        /// <summary>The mean of all pixels that fall into one, weighted by how solid they are.</summary>
        private static Texture2D Resized(Texture2D source, int width, int height, TextureFormat format)
        {
            var from = source.GetPixels32();
            var to = new Color32[width * height];
            for (var y = 0; y < height; y++)
            {
                int y0 = y * source.height / height, y1 = Mathf.Max(y0 + 1, (y + 1) * source.height / height);
                for (var x = 0; x < width; x++)
                {
                    int x0 = x * source.width / width, x1 = Mathf.Max(x0 + 1, (x + 1) * source.width / width);
                    long r = 0, g = 0, b = 0, a = 0;
                    for (var sy = y0; sy < y1; sy++)
                    {
                        for (var sx = x0; sx < x1; sx++)
                        {
                            var pixel = from[sy * source.width + sx];
                            r += pixel.r * pixel.a;
                            g += pixel.g * pixel.a;
                            b += pixel.b * pixel.a;
                            a += pixel.a;
                        }
                    }

                    to[y * width + x] = a == 0
                        ? new Color32(255, 255, 255, 0)
                        : new Color32((byte)(r / a), (byte)(g / a), (byte)(b / a), (byte)(a / ((y1 - y0) * (x1 - x0))));
                }
            }

            var picture = new Texture2D(width, height, format, false) { wrapMode = TextureWrapMode.Clamp };
            picture.SetPixels32(to);
            picture.Apply(false);
            return picture;
        }

        /// <summary>Clear pixels take the colour of a neighbour, or the edges of the signs get dark when they are scaled.</summary>
        private static Color32[] Bleed(Color32[] pixels, int width)
        {
            for (var pass = 0; pass < 4; pass++)
            {
                var before = (Color32[])pixels.Clone();
                for (var i = 0; i < pixels.Length; i++)
                {
                    if (IsEmpty(before[i]))
                    {
                        pixels[i] = From(i - 1) ?? From(i + 1) ?? From(i - width) ?? From(i + width) ?? pixels[i];
                    }
                }

                Color32? From(int at) =>
                    at < 0 || at >= before.Length || IsEmpty(before[at]) ? (Color32?)null : new Color32(before[at].r, before[at].g, before[at].b, 0);
            }

            return pixels;

            static bool IsEmpty(Color32 pixel) => pixel.a == 0 && pixel.r + pixel.g + pixel.b == 0;
        }

        private static void Save(Texture2D picture, string path, List<Object> inside)
        {
            var asset = new SerializedObject(picture);
            asset.FindProperty("m_IsReadable").boolValue = false; // else the game keeps it twice
            asset.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(picture, path);
            foreach (var part in inside ?? new List<Object>())
            {
                AssetDatabase.AddObjectToAsset(part, path);
            }

            AssetDatabase.SaveAssets();
            Debug.Log($"{Tag} {path}: {picture.width} x {picture.height}, {picture.format}");
        }

        private static void Set(AssetRegistry registry, GameObject go)
        {
            var id = go.name;
            var prefab = PrefabUtility.SaveAsPrefabAsset(go, $"{Folder}/{id}.prefab");
            Object.DestroyImmediate(go);
            registry.Set(new AssetRegistry.Entry { Id = id, Prefab = prefab, Scale = 1f });
        }
    }
}
