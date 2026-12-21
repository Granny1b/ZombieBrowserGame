using System;
using System.Collections.Generic;
using Game.Net;
using UnityEngine;

namespace Game.Windows
{
    /// <summary>
    /// One breakable window in a map (ADR 024 W7), made by the map generator under the scene root "Windows": its transform is
    /// the wall's pivot, a child "Frame" holds four level boxes and a child "Pane" the glass box on <see cref="GameLayers.Glass"/>.
    /// While a server runs only its window service switches <see cref="Pane"/>; a pure client follows the server's word.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class BreakableWindow : MonoBehaviour
    {
        /// <summary>Wire index: the place in the list, sorted by <see cref="Id"/>.</summary>
        public int Index;

        /// <summary>Stable id from the map's layout (<c>mall.w01</c>).</summary>
        public string Id;

        /// <summary>The <see cref="WindowVariant.Id"/>.</summary>
        public string Variant;

        /// <summary>Shards may lie on the floor on both sides after a break.</summary>
        public bool Scatter;

        public BoxCollider Pane;

        /// <summary>Where a break is heard and the shatter sounds: the foot of the glass.</summary>
        public Vector3 Foot(WindowVariant variant) => transform.TransformPoint(new Vector3(variant.Pane.Center.x, 0f, 0f));

        public Vector3 PaneCentre(WindowVariant variant) => transform.TransformPoint(variant.Pane.Center);
    }

    /// <summary>The windows of the loaded map, in wire order, and their part of the join hash.</summary>
    public static class WindowSet
    {
        /// <summary>The broken and fresh bits are one 64-bit word each.</summary>
        public const int MaxWindows = 64;

        /// <summary>Every window of the loaded scenes, sorted by index. Throws when the indices are not 0..n-1.</summary>
        public static BreakableWindow[] Collect()
        {
            var found = UnityEngine.Object.FindObjectsByType<BreakableWindow>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            Array.Sort(found, (a, b) => a.Index.CompareTo(b.Index));
            for (var i = 0; i < found.Length; i++)
            {
                if (found[i].Index != i || found[i].Pane == null)
                {
                    throw new InvalidOperationException($"Window {found[i].Id} has index {found[i].Index} or no pane; make the map again.");
                }
            }

            if (found.Length > MaxWindows)
            {
                throw new InvalidOperationException($"{found.Length} windows; at most {MaxWindows}.");
            }

            return found;
        }

        /// <summary>
        /// The join hash part <c>windows</c> (ADR 024 W10): the codec, the glass layer, and every window's id, kind, place, turn
        /// and boxes in millimetres. A server and a page that disagree send the player to reload.
        /// </summary>
        public static uint Hash(IReadOnlyList<BreakableWindow> windows, WindowCatalog catalog)
        {
            var h = 2166136261u;
            Mix(ref h, WindowCodec.Version);
            Mix(ref h, GameLayers.GlassMask);
            Mix(ref h, windows.Count);
            foreach (var w in windows)
            {
                Mix(ref h, w.Id);
                Mix(ref h, w.Variant);
                Mix(ref h, w.Scatter ? 1 : 0);
                Mix(ref h, w.transform.position);
                Mix(ref h, Mathf.RoundToInt(w.transform.eulerAngles.y * 100f));
                var variant = catalog != null ? catalog.Find(w.Variant) : null;
                if (variant == null)
                {
                    Mix(ref h, -1);
                    continue;
                }

                Mix(ref h, variant.Pane);
                foreach (var box in variant.Frame)
                {
                    Mix(ref h, box);
                }
            }

            return h;
        }

        private static void Mix(ref uint h, int value)
        {
            for (var i = 0; i < 4; i++)
            {
                h = (h ^ (byte)(value >> (8 * i))) * 16777619u;
            }
        }

        private static void Mix(ref uint h, string text)
        {
            Mix(ref h, text?.Length ?? -1);
            foreach (var c in text ?? string.Empty)
            {
                Mix(ref h, c);
            }
        }

        private static void Mix(ref uint h, Vector3 metres)
        {
            Mix(ref h, Mathf.RoundToInt(metres.x * 1000f));
            Mix(ref h, Mathf.RoundToInt(metres.y * 1000f));
            Mix(ref h, Mathf.RoundToInt(metres.z * 1000f));
        }

        private static void Mix(ref uint h, WindowBox box)
        {
            Mix(ref h, box.Center);
            Mix(ref h, box.Size);
        }
    }
}
