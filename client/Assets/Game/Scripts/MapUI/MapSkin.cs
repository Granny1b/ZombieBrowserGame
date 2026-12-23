using System;
using System.Collections.Generic;
using Game.Core;
using Game.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Game.MapUI
{
    /// <summary>The small signs of the map and the compass, drawn in code: white, in a square, pointing up.</summary>
    public static class MapShapes
    {
        public const string Arrow = "Arrow", Cone = "Cone", Diamond = "Diamond", Person = "Person", Ring = "Ring";

        private const int Size = 64;
        private static readonly Dictionary<string, Sprite> Made = new Dictionary<string, Sprite>();

        /// <summary>Made once; null for a name there is no drawing for.</summary>
        public static Sprite Get(string name)
        {
            if (Made.TryGetValue(name, out var sprite) && sprite != null)
            {
                return sprite;
            }

            var pixels = Draw(name, Size);
            if (pixels == null)
            {
                return null;
            }

            var picture = new Texture2D(Size, Size, TextureFormat.RGBA32, false) { name = name, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            picture.SetPixels32(pixels);
            picture.Apply(false, true);
            sprite = Sprite.Create(picture, new Rect(0f, 0f, Size, Size), new Vector2(0.5f, 0.5f));
            sprite.name = name;
            sprite.hideFlags = HideFlags.HideAndDontSave;
            return Made[name] = sprite;
        }

        /// <summary>Its pixels, the lowest row first; null for an unknown name.</summary>
        public static Color32[] Draw(string name, int size)
        {
            Func<float, float, float> inside = name switch // x and y from -1 to 1; below 0 = outside, the edge is smoothed
            {
                Arrow => (x, y) => Mathf.Min(0.86f - y - 2.1f * Mathf.Abs(x), y + 0.8f - 0.55f * (1f - Mathf.Abs(x))),
                Diamond => (x, y) => 0.86f - Mathf.Abs(x) - Mathf.Abs(y),
                Person => (x, y) => Mathf.Max(0.36f - Length(x, y - 0.44f), Mathf.Min(0.72f - Length(x, (y + 0.86f) * 0.85f), y + 0.86f)),
                Ring => (x, y) => 0.97f - Length(x, y),
                Cone => (x, y) => Mathf.Min((y + 1f) * 0.5f - Mathf.Abs(x), 0.98f - y),
                _ => null,
            };
            if (inside == null)
            {
                return null;
            }

            var pixels = new Color32[size * size];
            for (var i = 0; i < pixels.Length; i++)
            {
                float x = (i % size + 0.5f) / size * 2f - 1f, y = (i / size + 0.5f) / size * 2f - 1f;
                var strength = name == Cone ? 0.75f * (1f - y) * 0.5f + 0.1f : name == Ring && Length(x, y) < 0.9f ? 0.2f : 1f;
                var alpha = Mathf.Clamp01(inside(x, y) * size * 0.5f + 0.5f) * strength;
                pixels[i] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
            }

            return pixels;
        }

        private static float Length(float x, float y) => Mathf.Sqrt(x * x + y * y);
    }

    /// <summary>
    /// What the map looks like: the small parts and fonts of the local art (<see cref="Id"/>), found by name, or plain squares
    /// and drawn signs without it. <c>LocalMapLook</c> makes the art.
    /// </summary>
    public sealed class MapSkin
    {
        public const string Id = "ui.map.look";
        public const string Solid = "Solid", Rim = "Rim", Screws = "Screws", Stripes = "Stripes";
        public const string Regular = "Regular", SemiBold = "SemiBold", ExtraBold = "ExtraBold";

        private readonly Dictionary<string, Sprite> _sprites = new Dictionary<string, Sprite>();
        private readonly Dictionary<string, Font> _fonts = new Dictionary<string, Font>();

        /// <param name="local">The local registry, null = no art.</param>
        public MapSkin(AssetRegistry local)
        {
            var entry = AssetRegistry.Resolve(Id, null, local);
            if (entry == null || entry.Prefab == null)
            {
                return;
            }

            foreach (var image in entry.Prefab.GetComponentsInChildren<Image>(true))
            {
                if (image.sprite != null)
                {
                    _sprites[image.name] = image.sprite;
                }
            }

            foreach (var text in entry.Prefab.GetComponentsInChildren<Text>(true))
            {
                if (text.font != null)
                {
                    _fonts[text.name] = text.font;
                }
            }
        }

        public bool HasArt => _sprites.Count > 0;

        /// <summary>Null: draw a plain rectangle.</summary>
        public Sprite Find(string name) =>
            string.IsNullOrEmpty(name) ? null : _sprites.TryGetValue(name, out var sprite) ? sprite : MapShapes.Get(name);

        /// <summary>One white pixel of the art, so that plain areas go into the same draw call; null without art.</summary>
        public Sprite Plain => _sprites.TryGetValue(Solid, out var sprite) ? sprite : null;

        public Font Font(string weight, Font otherwise) => _fonts.TryGetValue(weight, out var font) ? font : otherwise;

        public static string SignOf(HudMarkerShape shape) => shape == HudMarkerShape.Diamond ? MapShapes.Diamond : MapShapes.Person;

        /// <summary>The picture of a map, null without it.</summary>
        public static Texture PictureOf(string id, AssetRegistry local)
        {
            var entry = string.IsNullOrEmpty(id) ? null : AssetRegistry.Resolve(id, null, local);
            return entry != null && entry.Prefab != null && entry.Prefab.TryGetComponent<RawImage>(out var image) ? image.texture : null;
        }
    }

    /// <summary>Colours and words that the map and the compass share.</summary>
    public static class MapWords
    {
        public static readonly Color32 Bone = new Color32(0xF8, 0xF0, 0xD8, 0xFF), Gold = new Color32(0xFF, 0xBC, 0x53, 0xFF),
            Pale = new Color32(0xAF, 0xBE, 0xB8, 0xFF), Teal = new Color32(0x80, 0xDC, 0xC7, 0xFF), Dark = new Color32(0x14, 0x1D, 0x20, 0xF5),
            You = new Color32(0x6C, 0xFF, 0xEF, 0xFF), Group = new Color32(110, 220, 120, 255), Npc = new Color32(102, 204, 255, 255);

        private static readonly Color32[] Risks =
        {
            Pale, new Color32(0x9A, 0xCF, 0x76, 0xFF), new Color32(0x5B, 0xD4, 0xCB, 0xFF), new Color32(0xFF, 0xD3, 0x57, 0xFF),
            new Color32(0xFF, 0x93, 0x4E, 0xFF), new Color32(0xFF, 0x62, 0x59, 0xFF),
        };

        private static readonly string[] RiskNames = { "UNKNOWN", "LOW", "GUARDED", "CONTESTED", "HIGH", "EXTREME" };
        private static readonly string[] Metres = new string[3000];

        public static Color32 ColourOf(int tier, bool isSafe) => isSafe ? Teal : Risks[Clamp(tier)];

        public static string Risk(int tier, bool isSafe) =>
            isSafe ? "SAFE ZONE" : tier < 1 ? "RISK UNKNOWN" : "RISK " + Clamp(tier) + "   " + RiskNames[Clamp(tier)];

        /// <summary>When a finished mission is open again.</summary>
        public static string Again(int seconds) => seconds > 90 ? $"Again in {(seconds + 59) / 60} minutes" : $"Again in {seconds} seconds";

        /// <summary>Made once per number: distances change all the time.</summary>
        public static string Distance(float metres)
        {
            var whole = Mathf.Clamp(Mathf.RoundToInt(metres), 0, 99999);
            return whole < Metres.Length ? Metres[whole] ??= MissionWords.Distance(whole) : MissionWords.Distance(whole);
        }

        private static int Clamp(int tier) => Mathf.Clamp(tier, 0, Risks.Length - 1);
    }
}
