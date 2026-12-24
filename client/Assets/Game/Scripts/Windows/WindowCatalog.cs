using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Windows
{
    /// <summary>A box in a window's own space: the wall's pivot, X along the wall (the window spans -2.5..0), Z through it.</summary>
    [Serializable]
    public struct WindowBox
    {
        public Vector3 Center;
        public Vector3 Size;

        public WindowBox(Vector3 center, Vector3 size)
        {
            Center = center;
            Size = size;
        }

        public bool Contains(Vector3 local, Vector3 slack) =>
            Mathf.Abs(local.x - Center.x) <= Size.x * 0.5f + slack.x &&
            Mathf.Abs(local.y - Center.y) <= Size.y * 0.5f + slack.y &&
            Mathf.Abs(local.z - Center.z) <= Size.z * 0.5f + slack.z;
    }

    /// <summary>One kind of breakable window (ADR 024 W7). Shared content: its boxes are in the join hash.</summary>
    [Serializable]
    public sealed class WindowVariant
    {
        [Tooltip("Never changes once a map uses it.")]
        public string Id = "glass.shop_double_01";

        [Tooltip("The name of the island's wall that this window replaces (a name only, never a file).")]
        public string IslandWallName = "SM_Bld_Base_Wall_Window_Double_01";

        [Tooltip("Registry id of the panes: children Intact, Broken and Scatter, no frame, no colliders.")]
        public string LookId = "glass.shop_double_01";

        [Tooltip("Registry id of the shatter, played at the window's pivot.")]
        public string FxId = "fx.glass.shop_double_01";

        public string SoundId = "sfx.glass.break";

        [Tooltip("The glass. Whole glass blocks sight and reach; shots and bodies never notice it.")]
        public WindowBox Pane;

        [Tooltip("Left, right, sill, lintel: level boxes that keep everybody out of the opening, whole or broken.")]
        public WindowBox[] Frame = new WindowBox[4];

        [Tooltip("How far away a normal zombie hears the break, metres.")]
        [Range(0f, 60f)] public float NoiseRadiusM = 15f;

        [Tooltip("How long the shatter plays before the shards lie on the floor, seconds.")]
        [Range(0.1f, 5f)] public float FxSeconds = 1.2f;

        [Tooltip("The look has shards for the floor.")]
        public bool HasScatter = true;

        /// <summary>The bottom of the opening that the frame leaves, metres above the pivot.</summary>
        public float OpeningBottom => Frame.Length > 2 ? Frame[2].Center.y + Frame[2].Size.y * 0.5f : 0f;

        /// <summary>The top of the opening that the frame leaves.</summary>
        public float OpeningTop => Frame.Length > 3 ? Frame[3].Center.y - Frame[3].Size.y * 0.5f : 0f;

        /// <summary>
        /// The ADR 024 shop window, cut from the island's double window (numbers of ChatGPT's prefab). The movement frame keeps
        /// 5 cm more sill and 7 cm more lintel than the glass shows, so the opening (1.173 m) is lower than even a crouched
        /// body (1.2 m plus its skin): nobody passes, whatever stands next to the window (W2).
        /// </summary>
        public static WindowVariant ShopDouble01()
        {
            const float width = 2.21815f, paneY = 1.32629f, paneH = 1.29254f, depth = 0.225f, wall = 2.5f, height = 3.006f;
            const float sillExtra = 0.05f, lintelExtra = 0.07f;
            var side = (wall - width) * 0.5f;
            var sill = paneY - paneH * 0.5f + sillExtra;
            var lintel = paneY + paneH * 0.5f - lintelExtra;
            return new WindowVariant
            {
                Pane = new WindowBox(new Vector3(-1.25f, paneY, 0f), new Vector3(width, paneH, 0.022f)),
                Frame = new[]
                {
                    new WindowBox(new Vector3(-wall + side * 0.5f, height * 0.5f, 0f), new Vector3(side, height, depth)),
                    new WindowBox(new Vector3(-side * 0.5f, height * 0.5f, 0f), new Vector3(side, height, depth)),
                    new WindowBox(new Vector3(-1.25f, sill * 0.5f, 0f), new Vector3(width, sill, depth)),
                    new WindowBox(new Vector3(-1.25f, (lintel + height) * 0.5f, 0f), new Vector3(width, height - lintel, depth)),
                },
            };
        }
    }

    /// <summary>When broken windows come back (ADR 024 Q2, W11). Server only; not hashed.</summary>
    [Serializable]
    public sealed class WindowRules
    {
        [Tooltip("A broken window is whole again after so many seconds...")]
        [Range(10f, 7200f)] public float RepairSeconds = 900f;

        [Tooltip("...but only while no player is this close, metres.")]
        [Range(0f, 200f)] public float KeepAwayM = 60f;
    }

    /// <summary>
    /// The kinds of breakable window and their rules (ADR 024 W7), <c>Content/Windows/Resources/WindowCatalog.asset</c>,
    /// made when missing by <c>Tools &gt; Setup &gt; Create Window Content</c>. Server and client load it by name.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Windows/Window Catalog", fileName = "WindowCatalog")]
    public sealed class WindowCatalog : ScriptableObject
    {
        public const string ResourceName = "WindowCatalog";

        public WindowRules Rules = new WindowRules();

        public List<WindowVariant> Variants = new List<WindowVariant>();

        [Tooltip("A clean clone's glass: a pale quad on Game/FX Sprite.")]
        public Material FallbackPane;

        public static WindowCatalog Load() => Resources.Load<WindowCatalog>(ResourceName);

        public WindowVariant Find(string id)
        {
            foreach (var variant in Variants)
            {
                if (variant != null && variant.Id == id)
                {
                    return variant;
                }
            }

            return null;
        }

        /// <summary>What is wrong, in plain words; empty when all is well.</summary>
        public List<string> Validate()
        {
            var problems = new List<string>();
            var ids = new HashSet<string>();
            foreach (var v in Variants)
            {
                if (v == null || string.IsNullOrWhiteSpace(v.Id))
                {
                    problems.Add("A window kind has no id.");
                    continue;
                }

                if (!ids.Add(v.Id))
                {
                    problems.Add($"{v.Id} is there twice.");
                }

                if (v.Frame == null || v.Frame.Length != 4)
                {
                    problems.Add($"{v.Id}: the frame needs exactly four boxes (left, right, sill, lintel).");
                    continue;
                }

                if (v.Pane.Size.x <= 0f || v.Pane.Size.y <= 0f || v.Pane.Size.z <= 0f)
                {
                    problems.Add($"{v.Id}: the glass has no size.");
                }

                // A crouched body is 1.2 m plus 2 x 0.04 m skin: an opening that tall lets it through (W2).
                if (v.OpeningTop - v.OpeningBottom >= 1.2f)
                {
                    problems.Add($"{v.Id}: the opening is {v.OpeningTop - v.OpeningBottom:0.000} m high; under 1.2 m nobody can crawl through.");
                }
            }

            return problems;
        }
    }
}
