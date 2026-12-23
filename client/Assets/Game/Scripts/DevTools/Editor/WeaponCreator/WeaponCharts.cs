using System;
using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>What the drawings of the Weapon Creator share: colours that are told apart also by the colour-blind, scales, the key.</summary>
    internal static class ChartLook
    {
        public static Color Weapon => EditorGUIUtility.isProSkin ? new Color32(0x33, 0x8c, 0xed, 255) : new Color32(0x1c, 0x69, 0xc4, 255);
        public static Color Other => EditorGUIUtility.isProSkin ? new Color32(0xe7, 0x66, 0x24, 255) : new Color32(0xc2, 0x50, 0x0f, 255);
        public static Color Third => EditorGUIUtility.isProSkin ? new Color32(0x1b, 0xaf, 0x7a, 255) : new Color32(0x0b, 0x7f, 0x63, 255);

        /// <summary>The colour of a weapon by its place: the open one, the one it is compared with, the other one.</summary>
        public static Color Of(int place) => place == 0 ? Weapon : place == 1 ? Other : Third;

        /// <summary>1, 2 or 5 times a power of ten, so that about <paramref name="count"/> steps fill the scale.</summary>
        public static float Step(float most, int count)
        {
            if (!(most > 0f))
            {
                return 1f;
            }

            var rough = most / count;
            var ten = Mathf.Pow(10f, Mathf.Floor(Mathf.Log10(rough)));
            return (rough <= ten ? 1f : rough <= 2f * ten ? 2f : rough <= 5f * ten ? 5f : 10f) * ten;
        }

        /// <summary>A short line in the colour of a weapon and its name.</summary>
        public static VisualElement Key(Color colour, string name)
        {
            var line = new VisualElement();
            line.style.width = 14;
            line.style.height = 2;
            line.style.marginRight = 5;
            line.style.backgroundColor = colour;
            var label = new Label(name);
            label.style.marginRight = 14;
            return ToolUi.Row(line, label);
        }

        public static void Line(Painter2D painter, Color colour, float width, Vector2 from, Vector2 to)
        {
            painter.strokeColor = colour;
            painter.lineWidth = width;
            painter.BeginPath();
            painter.MoveTo(from);
            painter.LineTo(to);
            painter.Stroke();
        }

        public static void Dot(Painter2D painter, Color colour, Vector2 at, float radius)
        {
            painter.fillColor = colour;
            painter.BeginPath();
            painter.Arc(at, radius, 0f, 360f);
            painter.Fill();
        }

        /// <summary>A small grey number beside a scale. It is placed by the caller.</summary>
        public static Label Tick(string text)
        {
            var label = new Label(text) { pickingMode = PickingMode.Ignore };
            label.style.position = Position.Absolute;
            label.style.fontSize = 10;
            label.style.color = ToolUi.Muted;
            return label;
        }
    }

    /// <summary>One value over the distance, for one weapon or up to three to compare. The mouse reads exact values.</summary>
    internal sealed class DistanceChart : VisualElement
    {
        private const int Samples = 160;
        private const float Left = 40f, Right = 10f, Top = 6f, Bottom = 18f;

        private readonly VisualElement _plot = new VisualElement();
        private readonly VisualElement _ticks = new VisualElement { pickingMode = PickingMode.Ignore };
        private readonly VisualElement _keys = ToolUi.Row();
        private readonly Label _read = new Label();
        private readonly Func<float, string> _format;
        private readonly string _nothing;
        private readonly float _leastTop;

        private (string Name, Func<int, float> Value)[] _series = Array.Empty<(string, Func<int, float>)>();
        private int _maxCm = 1000, _markCm;
        private float _top = 1f, _yStep = 1f, _xStep = 1f;
        private float _hover = -1f;

        /// <param name="format">How a value is written, with its unit.</param>
        /// <param name="nothing">What to say where there is no value.</param>
        /// <param name="leastTop">The scale goes at least up to here, so small differences do not look large.</param>
        public DistanceChart(string title, Func<float, string> format, string nothing, float leastTop)
        {
            _format = format;
            _nothing = nothing;
            _leastTop = leastTop;
            var heading = new Label(title);
            heading.style.unityFontStyleAndWeight = FontStyle.Bold;
            Add(heading);
            _read.style.color = ToolUi.Muted;
            _read.style.height = 16;
            Add(_keys);
            Add(_read);
            _plot.style.height = 150;
            _plot.generateVisualContent += Draw;
            _plot.RegisterCallback<PointerMoveEvent>(e => Hover(e.localPosition.x));
            _plot.RegisterCallback<PointerLeaveEvent>(_ => Hover(-1f));
            _plot.RegisterCallback<GeometryChangedEvent>(_ => PlaceTicks());
            _ticks.style.position = Position.Absolute;
            _ticks.style.left = _ticks.style.right = _ticks.style.top = _ticks.style.bottom = 0;
            _plot.Add(_ticks);
            Add(_plot);
            style.marginBottom = 10;
            style.flexGrow = 1;
            style.flexBasis = 300;
            style.minWidth = 280;
            style.marginRight = 12;
        }

        /// <param name="series">Each weapon's name and its value at a distance in centimetres, NaN where there is none. The open weapon is the first.</param>
        /// <param name="markCm">A distance to mark with a thin line (the good range), 0 = none.</param>
        public void Show(int maxCm, int markCm, params (string Name, Func<int, float> Value)[] series)
        {
            (_maxCm, _markCm, _series) = (maxCm, markCm, series);
            var most = Enumerable.Range(0, Samples + 1).Select(At).SelectMany(cm => series.Select(s => s.Value(cm)))
                .Where(v => !float.IsNaN(v)).DefaultIfEmpty(0f).Max();
            most = Mathf.Max(most, _leastTop);
            _yStep = ChartLook.Step(most, 4);
            _top = Mathf.Ceil(most / _yStep - 0.001f) * _yStep;
            _xStep = ChartLook.Step(_maxCm / 100f, 6);

            _keys.Clear();
            for (var i = 0; i < series.Length && series.Length > 1; i++)
            {
                _keys.Add(ChartLook.Key(ChartLook.Of(i), series[i].Name));
            }

            PlaceTicks();
            Hover(_hover);
        }

        private int At(int sample) => (int)((long)_maxCm * sample / Samples);

        private Rect Area()
        {
            var size = _plot.contentRect;
            return new Rect(Left, Top, Mathf.Max(1f, size.width - Left - Right), Mathf.Max(1f, size.height - Top - Bottom));
        }

        private Vector2 Point(Rect area, float cm, float value) =>
            new Vector2(area.x + area.width * cm / _maxCm, area.yMax - area.height * Mathf.Clamp01(value / _top));

        private void PlaceTicks()
        {
            _ticks.Clear();
            var area = Area();
            for (var v = 0f; v <= _top + _yStep * 0.01f; v += _yStep)
            {
                var label = ChartLook.Tick(v.ToString("0.##"));
                label.style.left = 0;
                label.style.width = Left - 6f;
                label.style.top = Point(area, 0f, v).y - 8f;
                label.style.unityTextAlign = TextAnchor.UpperRight;
                _ticks.Add(label);
            }

            for (var metres = 0f; metres <= _maxCm / 100f + 0.001f; metres += _xStep)
            {
                var label = ChartLook.Tick($"{metres:0.##} m");
                label.style.left = Point(area, metres * 100f, 0f).x - 20f;
                label.style.width = 40;
                label.style.top = area.yMax + 2f;
                label.style.unityTextAlign = TextAnchor.UpperCenter;
                _ticks.Add(label);
            }

            _plot.MarkDirtyRepaint();
        }

        private void Hover(float x)
        {
            _hover = x;
            var area = Area();
            if (_series.Length == 0 || x < area.x || x > area.xMax)
            {
                _read.text = "Point at the chart to read it.";
            }
            else
            {
                var cm = Mathf.RoundToInt((x - area.x) / area.width * _maxCm);
                _read.text = $"At {cm / 100f:0.#} m: " + (_series.Length == 1 ? Say(_series[0].Value(cm))
                    : string.Join("   ", _series.Select(s => $"{s.Name}: {Say(s.Value(cm))}")));
            }

            _plot.MarkDirtyRepaint();
        }

        private string Say(float value) => float.IsNaN(value) ? _nothing : _format(value);

        private void Draw(MeshGenerationContext context)
        {
            if (_series.Length == 0)
            {
                return;
            }

            var painter = context.painter2D;
            var area = Area();
            for (var v = 0f; v <= _top + _yStep * 0.01f; v += _yStep)
            {
                var y = Point(area, 0f, v).y;
                ChartLook.Line(painter, ToolUi.Line, 1f, new Vector2(area.x, y), new Vector2(area.xMax, y));
            }

            if (_markCm > 0 && _markCm < _maxCm)
            {
                var x = Point(area, _markCm, 0f).x;
                for (var y = area.y; y < area.yMax; y += 7f)
                {
                    ChartLook.Line(painter, ToolUi.Muted, 1f, new Vector2(x, y), new Vector2(x, Mathf.Min(y + 4f, area.yMax)));
                }
            }

            for (var i = _series.Length - 1; i >= 0; i--)
            {
                Curve(painter, area, _series[i].Value, ChartLook.Of(i)); // the open weapon on top
            }

            if (_hover < area.x || _hover > area.xMax)
            {
                return;
            }

            ChartLook.Line(painter, ToolUi.Muted, 1f, new Vector2(_hover, area.y), new Vector2(_hover, area.yMax));
            var cm = Mathf.RoundToInt((_hover - area.x) / area.width * _maxCm);
            for (var i = _series.Length - 1; i >= 0; i--)
            {
                var value = _series[i].Value(cm);
                if (!float.IsNaN(value))
                {
                    ChartLook.Dot(painter, ToolUi.Panel, Point(area, cm, value), 6f);
                    ChartLook.Dot(painter, ChartLook.Of(i), Point(area, cm, value), 4f);
                }
            }
        }

        private void Curve(Painter2D painter, Rect area, Func<int, float> values, Color colour)
        {
            painter.strokeColor = colour;
            painter.lineWidth = 2f;
            painter.lineJoin = LineJoin.Round;
            painter.lineCap = LineCap.Round;
            var drawing = false;
            for (var i = 0; i <= Samples; i++)
            {
                var cm = At(i);
                var value = values(cm);
                if (float.IsNaN(value))
                {
                    End();
                    continue;
                }

                if (!drawing)
                {
                    painter.BeginPath();
                    painter.MoveTo(Point(area, cm, value));
                    drawing = true;
                }
                else
                {
                    painter.LineTo(Point(area, cm, value));
                }
            }

            End();

            void End()
            {
                if (drawing)
                {
                    painter.Stroke();
                    drawing = false;
                }
            }
        }
    }

    /// <summary>Where the shots of one long burst go when nobody pulls against the recoil: the first in the cross, then up.</summary>
    internal sealed class RecoilDrawing : VisualElement
    {
        private const float Edge = 14f;

        private readonly VisualElement _plot = new VisualElement();
        private readonly Label _size = ToolUi.Note(string.Empty);
        private readonly Label _first = ChartLook.Tick("1");
        private readonly Label _last = ChartLook.Tick(string.Empty);
        private IReadOnlyList<Vector2> _points = new[] { Vector2.zero };
        private float _degrees = 1f;
        private readonly Color _colour;

        public RecoilDrawing()
            : this(ChartLook.Weapon)
        {
        }

        public RecoilDrawing(Color colour)
        {
            _colour = colour;
            _plot.style.width = 220;
            _plot.style.height = 240;
            _plot.style.backgroundColor = EditorGUIUtility.isProSkin ? new Color(0.15f, 0.15f, 0.15f) : new Color(0.9f, 0.9f, 0.9f);
            ToolUi.Round(_plot, 4);
            _plot.generateVisualContent += Draw;
            _plot.Add(_first);
            _plot.Add(_last);
            _plot.RegisterCallback<GeometryChangedEvent>(_ => PlaceNumbers());
            Add(_plot);
            Add(_size);
        }

        /// <param name="points">Degrees from where one aims: x right, y up.</param>
        /// <param name="degrees">What the picture spans, so that several can be compared; 0 = as large as the points need.</param>
        public void Show(IReadOnlyList<Vector2> points, float degrees = 0f)
        {
            _points = points;
            var up = points.Max(p => p.y);
            _degrees = Mathf.Max(degrees, Span(points));
            _last.text = points.Count > 1 ? points.Count.ToString() : string.Empty;
            _size.text = $"{points.Count} shots climb {up:0.#} degrees. At 20 m that is {Mathf.Tan(Mathf.Min(up, 80f) * Mathf.Deg2Rad) * 20f:0.#} m.";
            PlaceNumbers();
            _plot.MarkDirtyRepaint();
        }

        /// <summary>The degrees a picture of these points needs.</summary>
        public static float Span(IReadOnlyList<Vector2> points) => Mathf.Max(1f, points.Max(p => p.y), points.Max(p => Mathf.Abs(p.x)) * 2f);

        private Vector2 Place(Vector2 degrees)
        {
            var size = _plot.contentRect;
            var scale = (Mathf.Min(size.width, size.height) - 2f * Edge) / _degrees;
            return new Vector2(size.width * 0.5f + degrees.x * scale, size.height - Edge - degrees.y * scale);
        }

        private void PlaceNumbers()
        {
            foreach (var (label, point) in new[] { (_first, _points[0]), (_last, _points[_points.Count - 1]) })
            {
                var at = Place(point);
                label.style.left = at.x + 8f;
                label.style.top = at.y - 8f;
            }
        }

        private void Draw(MeshGenerationContext context)
        {
            var painter = context.painter2D;
            var aim = Place(Vector2.zero);
            ChartLook.Line(painter, ToolUi.Muted, 1f, aim + Vector2.left * 9f, aim + Vector2.right * 9f);
            ChartLook.Line(painter, ToolUi.Muted, 1f, aim + Vector2.down * 9f, aim + Vector2.up * 9f);
            var faint = _colour;
            faint.a = 0.35f;
            for (var i = 1; i < _points.Count; i++)
            {
                ChartLook.Line(painter, faint, 1f, Place(_points[i - 1]), Place(_points[i]));
            }

            foreach (var point in _points)
            {
                ChartLook.Dot(painter, _colour, Place(point), 4f);
            }
        }
    }
}
