using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.MapUI
{
    /// <summary>
    /// The one formula between the world and the picture. A place in the picture (uv) goes from 0/0 in the south-west corner to
    /// 1/1 in the north-east one. Everything on the map uses it: pins, the player, the right click.
    /// </summary>
    public readonly struct MapArea
    {
        public const int Squares = 8;

        public readonly Vector2 Centre;
        public readonly float Width;

        public MapArea(Vector2 centre, float width)
        {
            Centre = centre;
            Width = width;
        }

        public Vector2 ToUv(Vector3 world) =>
            new Vector2(0.5f + (world.x - Centre.x) / Width, 0.5f + (world.z - Centre.y) / Width);

        /// <summary>World x and z.</summary>
        public Vector2 ToWorld(Vector2 uv) => Centre + (uv - new Vector2(0.5f, 0.5f)) * Width;

        /// <summary>The grid square, e.g. C6: A to H from west to east, 1 to 8 from north to south. Outside: the nearest one.</summary>
        public static string SquareOf(Vector2 uv)
        {
            var column = Mathf.Clamp(Mathf.FloorToInt(uv.x * Squares), 0, Squares - 1);
            var row = Mathf.Clamp(Mathf.FloorToInt((1f - uv.y) * Squares), 0, Squares - 1);
            return Names[row * Squares + column];
        }

        private static readonly string[] Names = BuildNames();

        private static string[] BuildNames()
        {
            var names = new string[Squares * Squares];
            for (var i = 0; i < names.Length; i++)
            {
                names[i] = (char)('A' + i % Squares) + (i / Squares + 1).ToString();
            }

            return names;
        }
    }

    /// <summary>Which part of the picture is in the square window, and where a place in it is drawn. Never shows beyond the picture.</summary>
    public sealed class MapCamera
    {
        public const float MinZoom = 1f, MaxZoom = 5f;

        /// <param name="size">The window's side, units.</param>
        public MapCamera(float size) => Size = size;

        public float Size { get; }

        public float Zoom { get; private set; } = MinZoom;

        /// <summary>What is in the middle of the window (uv).</summary>
        public Vector2 Centre { get; private set; } = new Vector2(0.5f, 0.5f);

        /// <summary>Changes whenever something has to be drawn elsewhere.</summary>
        public int Version { get; private set; }

        /// <summary>Units per width of the picture.</summary>
        public float Scale => Size * Zoom;

        /// <summary>Units from the window's middle.</summary>
        public Vector2 ToView(Vector2 uv) => (uv - Centre) * Scale;

        public Vector2 ToUv(Vector2 view) => Centre + view / Scale;

        public void LookAt(Vector2 uv) => Set(uv, Zoom);

        /// <summary>The picture follows the pointer.</summary>
        public void Drag(Vector2 view) => Set(Centre - view / Scale, Zoom);

        /// <summary>What is at <paramref name="view"/> stays there.</summary>
        public void ZoomAt(Vector2 view, float zoom)
        {
            zoom = Mathf.Clamp(zoom, MinZoom, MaxZoom);
            Set(ToUv(view) - view / (Size * zoom), zoom);
        }

        private void Set(Vector2 centre, float zoom)
        {
            var half = 0.5f / zoom;
            centre = new Vector2(Mathf.Clamp(centre.x, half, 1f - half), Mathf.Clamp(centre.y, half, 1f - half));
            if (centre != Centre || zoom != Zoom)
            {
                Centre = centre;
                Zoom = zoom;
                Version++;
            }
        }
    }

    /// <summary>Makes room on the map: pins that lie on each other, and names. Pure; allocates nothing after the first use.</summary>
    public sealed class MapLayout
    {
        /// <summary>A pin never stands farther from its place than this, units: the closer one looks, the less that is.</summary>
        public const float MaxShift = 16f;

        private readonly List<Rect> _taken = new List<Rect>();

        /// <summary>Pushes squares of <paramref name="size"/> apart until none covers another, as far as <see cref="MaxShift"/> allows.</summary>
        public static void Spread(Vector2[] exact, Vector2[] shown, int count, float size)
        {
            Array.Copy(exact, shown, count);
            for (var pass = 0; pass < 12; pass++)
            {
                var moved = false;
                for (var a = 0; a < count; a++)
                {
                    for (var b = a + 1; b < count; b++)
                    {
                        var d = shown[b] - shown[a];
                        var over = new Vector2(size - Mathf.Abs(d.x), size - Mathf.Abs(d.y));
                        if (over.x <= 0.01f || over.y <= 0.01f)
                        {
                            continue;
                        }

                        var push = over.x < over.y
                            ? new Vector2(d.x < 0f ? -over.x : over.x, 0f)
                            : new Vector2(0f, d.y < 0f ? -over.y : over.y);
                        shown[a] = Near(shown[a] - push * 0.5f, exact[a]);
                        shown[b] = Near(shown[b] + push * 0.5f, exact[b]);
                        moved = true;
                    }
                }

                if (!moved)
                {
                    return;
                }
            }
        }

        private static Vector2 Near(Vector2 at, Vector2 exact) => exact + Vector2.ClampMagnitude(at - exact, MaxShift);

        /// <summary>
        /// Decides where each name goes: below its pin, above it, or nowhere. <paramref name="order"/> lists the pins, the most
        /// important first. <paramref name="offset"/> gets the name's height from the pin's middle, 0 = not shown.
        /// </summary>
        public void Names(Vector2[] pins, Vector2[] sizes, int[] order, int count, float pinSize, float[] offset)
        {
            _taken.Clear();
            for (var i = 0; i < count; i++)
            {
                _taken.Add(Around(pins[i], new Vector2(pinSize, pinSize)));
            }

            for (var n = 0; n < count; n++)
            {
                var i = order[n];
                var away = (pinSize + sizes[i].y) * 0.5f + 2f;
                offset[i] = Fits(pins[i], sizes[i], -away, i) ? -away : Fits(pins[i], sizes[i], away, i) ? away : 0f;
                if (offset[i] != 0f)
                {
                    _taken.Add(Around(pins[i] + new Vector2(0f, offset[i]), sizes[i]));
                }
            }
        }

        private bool Fits(Vector2 pin, Vector2 size, float offset, int own)
        {
            var rect = Around(pin + new Vector2(0f, offset), size);
            for (var i = 0; i < _taken.Count; i++)
            {
                if (i != own && _taken[i].Overlaps(rect))
                {
                    return false;
                }
            }

            return true;
        }

        private static Rect Around(Vector2 middle, Vector2 size) => new Rect(middle - size * 0.5f, size);
    }

    /// <summary>Where a marker is on the compass.</summary>
    public static class CompassPlace
    {
        /// <summary>Degrees from the middle of the view to a place, -180 to 180, positive to the right.</summary>
        public static float Angle(Vector3 from, float yawDegrees, Vector3 to) =>
            Mathf.DeltaAngle(yawDegrees, Mathf.Atan2(to.x - from.x, to.z - from.z) * Mathf.Rad2Deg);

        /// <summary>Units from the needle. Outside the strip: at the nearer end, and <paramref name="edge"/> says which, -1 or 1.</summary>
        public static float X(float angle, float unitsPerDegree, float halfWidth, out int edge)
        {
            var x = angle * unitsPerDegree;
            edge = x > halfWidth ? 1 : x < -halfWidth ? -1 : 0;
            return edge == 0 ? x : edge * halfWidth;
        }
    }
}
