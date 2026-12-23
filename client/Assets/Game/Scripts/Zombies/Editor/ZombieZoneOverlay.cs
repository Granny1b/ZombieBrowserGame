using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Game.DevTools.Editor;
using Game.Net;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

[assembly: InternalsVisibleTo("Game.Tests.Zombies")]

namespace Game.Zombies.Editor
{
    /// <summary>The painted zones or the heat map on the ground of the Scene view, and the brush (ADR 032).</summary>
    internal sealed class ZombieZoneOverlay : IDisposable
    {
        public enum Picture
        {
            Zones,
            Heat,
            Nothing,
        }

        private static readonly int BrushHint = "ZombieZoneBrush".GetHashCode();
        private readonly Mesh _mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
        private readonly Material _material = new Material(Shader.Find("Hidden/Internal-Colored")) { hideFlags = HideFlags.HideAndDontSave };
        private readonly List<Vector3> _corners = new List<Vector3>();
        private readonly List<Color32> _colours = new List<Color32>();
        private readonly List<int> _triangles = new List<int>();
        private float[] _heights = Array.Empty<float>();
        private (Vector2, int, int, float) _heightsOf;
        private bool _inStroke;

        /// <summary>The brush, metres. 0 = no brush in the hand.</summary>
        public float BrushM { get; set; }
        public Color BrushColour { get; set; }
        public bool ShowPlaces { get; set; }

        /// <summary>The chosen zone, -1 = none. Its places are seen from any height, the others from near.</summary>
        public int Selected { get; set; } = -1;

        /// <summary>The mouse went over the ground with the button down. True = the first point of a stroke, then whether Ctrl rubs out.</summary>
        public Action<Vector3, bool, bool> Stroke { get; set; }
        public Action StrokeEnded { get; set; }
        public Action Stop { get; set; }

        public ZombieZoneOverlay()
        {
            _material.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            _material.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            _material.SetInt("_Cull", (int)CullMode.Off);
            _material.SetInt("_ZWrite", 0);
            _material.SetInt("_ZTest", (int)CompareFunction.Always); // also under roofs
        }

        public void Dispose()
        {
            Object.DestroyImmediate(_mesh);
            Object.DestroyImmediate(_material);
        }

        /// <summary>Yellow over orange to red; nothing where nobody is.</summary>
        public static Color HeatColour(float share) => share <= 0.01f
            ? Color.clear
            : Color.Lerp(new Color(1f, 0.92f, 0.35f, 0.3f), new Color(0.85f, 0.05f, 0.05f, 0.72f), Mathf.Clamp01(share));

        /// <summary>Makes the picture anew.</summary>
        /// <param name="heat">Per cell, for <see cref="Picture.Heat"/>.</param>
        public void Rebuild(ZombieZoneLayout layout, ZombieZoneMap map, Picture picture, int selected, float[] heat, float hottest)
        {
            _corners.Clear();
            _colours.Clear();
            _triangles.Clear();
            _mesh.Clear();
            if (layout == null || map == null || picture == Picture.Nothing || layout.Cells.Length == 0)
            {
                return;
            }

            Measure(layout, map);
            var across = layout.Width + 1;
            for (var cell = 0; cell < layout.Cells.Length; cell++)
            {
                var zone = layout.Cells[cell] - 1;
                Color colour;
                if (picture == Picture.Heat)
                {
                    colour = HeatColour(hottest > 0f ? heat[cell] / hottest : 0f);
                }
                else
                {
                    if (zone < 0 || zone >= layout.Zones.Length) continue;
                    colour = layout.Zones[zone].Colour;
                    colour.a = selected < 0 || zone == selected ? 0.5f : 0.22f;
                }

                int column = cell % layout.Width, row = cell / layout.Width, at = row * across + column;
                if (colour.a <= 0f || float.IsNaN(_heights[at]) || float.IsNaN(_heights[at + 1]) || float.IsNaN(_heights[at + across]) ||
                    float.IsNaN(_heights[at + across + 1]))
                {
                    continue;
                }

                var first = _corners.Count;
                float x = layout.Origin.x + column * layout.CellM, z = layout.Origin.y + row * layout.CellM;
                _corners.Add(new Vector3(x, _heights[at], z));
                _corners.Add(new Vector3(x, _heights[at + across], z + layout.CellM));
                _corners.Add(new Vector3(x + layout.CellM, _heights[at + across + 1], z + layout.CellM));
                _corners.Add(new Vector3(x + layout.CellM, _heights[at + 1], z));
                for (var i = 0; i < 4; i++) _colours.Add(colour);
                foreach (var i in new[] { 0, 1, 2, 0, 2, 3 }) _triangles.Add(first + i);
            }

            _mesh.SetVertices(_corners);
            _mesh.SetColors(_colours);
            _mesh.SetTriangles(_triangles, 0);
        }

        /// <summary>The ground under every corner of the grid, once per grid.</summary>
        private void Measure(ZombieZoneLayout layout, ZombieZoneMap map)
        {
            var grid = (layout.Origin, layout.Width, layout.Height, layout.CellM);
            if (_heightsOf.Equals(grid) && _heights.Length > 0)
            {
                return;
            }

            _heightsOf = grid;
            _heights = new float[(layout.Width + 1) * (layout.Height + 1)];
            for (var i = 0; i < _heights.Length; i++)
            {
                float x = layout.Origin.x + i % (layout.Width + 1) * layout.CellM, z = layout.Origin.y + i / (layout.Width + 1) * layout.CellM;
                _heights[i] = map.Ground(x, z, out var height) ? Mathf.Max(height, map.Info.DrownHeight) + 0.35f : float.NaN;
            }
        }

        /// <summary>Another map was opened, or this one was made again.</summary>
        public void Forget() => _heights = Array.Empty<float>();

        public void OnSceneGui(SceneView view, ZombieZoneLayout layout)
        {
            if (layout == null || EditorApplication.isPlayingOrWillChangePlaymode || PrefabStageUtility.GetCurrentPrefabStage() != null)
            {
                return;
            }

            var e = Event.current;
            if (e.type == EventType.Repaint)
            {
                _material.SetPass(0);
                Graphics.DrawMeshNow(_mesh, Matrix4x4.identity);
                if (ShowPlaces) DrawPlaces(view, layout, Selected);
            }

            if (BrushM > 0f)
            {
                Brush(view, e);
            }
        }

        private static void DrawPlaces(SceneView view, ZombieZoneLayout layout, int selected)
        {
            var camera = view.camera.transform;
            foreach (var place in layout.Places)
            {
                var way = place - camera.position;
                if (Vector3.Dot(way, camera.forward) <= 0f) continue;
                var zone = layout.ZoneAt(place);
                if (zone < 0 || zone != selected && way.sqrMagnitude > 350f * 350f) continue;
                Handles.color = Color.white;
                Handles.DrawWireDisc(place + Vector3.up * 0.05f, Vector3.up, 0.6f, 2f);
            }
        }

        private void Brush(SceneView view, Event e)
        {
            var id = GUIUtility.GetControlID(BrushHint, FocusType.Passive);
            var ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
            switch (e.GetTypeForControl(id))
            {
                case EventType.Layout:
                    HandleUtility.AddDefaultControl(id); // or Unity would select what is under the mouse
                    break;

                case EventType.KeyDown when e.keyCode == KeyCode.Escape:
                    e.Use();
                    Stop();
                    break;

                case EventType.MouseMove:
                    view.Repaint();
                    break;

                case EventType.MouseDown when e.button == 0 && !e.alt && !Tools.viewToolActive && HandleUtility.nearestControl == id:
                    GUIUtility.hotControl = id;
                    _inStroke = false;
                    Drag(ray, e);
                    e.Use();
                    break;

                case EventType.MouseDrag when GUIUtility.hotControl == id:
                    Drag(ray, e);
                    e.Use();
                    break;

                case EventType.MouseUp when GUIUtility.hotControl == id:
                    GUIUtility.hotControl = 0;
                    StrokeEnded();
                    e.Use();
                    break;

                case EventType.Repaint:
                    if (Under(ray, out var middle))
                    {
                        Handles.color = e.control || e.command ? ToolUi.Bad : BrushColour;
                        Handles.DrawWireDisc(middle + Vector3.up * 0.4f, Vector3.up, BrushM, 4f);
                    }

                    break;
            }
        }

        /// <summary>The stroke begins at the first ground under the mouse, which need not be where the button went down.</summary>
        internal void Drag(Ray ray, Event e)
        {
            if (!Under(ray, out var place)) return;
            Stroke(place, !_inStroke, e.control || e.command);
            _inStroke = true;
        }

        private static bool Under(Ray ray, out Vector3 place)
        {
            var hit = Physics.Raycast(ray, out var found, 5000f, GameLayers.LevelMask, QueryTriggerInteraction.Ignore);
            place = found.point;
            return hit;
        }
    }
}
