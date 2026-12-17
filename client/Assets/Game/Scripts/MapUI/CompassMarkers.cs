using System.Collections.Generic;
using Game.Core;
using Game.UI;
using UnityEngine;
using UnityEngine.UI;
using static Game.UI.HudBuilder;

namespace Game.MapUI
{
    /// <summary>
    /// The markers under the compass (ADR 018): a sign and how far it is. The direction is the camera's, like the needle's; the
    /// distance is measured from the feet. Without the Field Kit's compass it draws a small plain one.
    /// </summary>
    public sealed class CompassMarkers : IHudPart
    {
        public const int Most = 8;

        private const float TextRoom = 54f, SignY = -14f, TextY = -33f;
        private const float PlainUnitsPerDegree = 4f, PlainHalfWidth = 260f;

        private sealed class Sign
        {
            public RectTransform Root;
            public Image Image, Edge;
            public Text Text;
        }

        private readonly List<HudMarker> _markers = new List<HudMarker>();
        private readonly int[] _order = new int[Most];
        private readonly float[] _metres = new float[Most];
        private readonly float[] _texts = new float[Most];
        private readonly Sign[] _signs = new Sign[Most];
        private readonly Text[] _letters = new Text[8];
        private readonly MapSkin _skin;
        private HudContext _context;
        private CompassStrip _strip;
        private GameObject _plain;

        public CompassMarkers() : this(new MapSkin(AssetRegistry.LocalOverride))
        {
        }

        internal CompassMarkers(MapSkin skin) => _skin = skin;

        internal int Shown { get; private set; }

        /// <summary>The nearest marker is number 0.</summary>
        internal (Vector2 At, string Text, int Edge) Read(int nearest)
        {
            var sign = _signs[Most - 1 - nearest];
            var edge = sign.Edge.gameObject.activeSelf ? (int)Mathf.Sign(sign.Edge.rectTransform.anchoredPosition.x) : 0;
            return (sign.Root.anchoredPosition, sign.Text.gameObject.activeSelf ? sign.Text.text : string.Empty, edge);
        }

        public void Build(HudContext context) => _context = context;

        public void Dispose()
        {
            if (_strip != null && _strip.Area != null)
            {
                _strip.Area.gameObject.SetActive(false); // it belongs to the compass, not to this part
            }
        }

        public void Update(in HudFrame frame)
        {
            var visible = frame.Motor != null && frame.Camera != null && frame.IsAlive;
            if (_strip == null || _strip.Area == null)
            {
                if (!visible)
                {
                    return;
                }

                _strip = CompassStrip.Current ?? BuildPlain();
                BuildSigns();
            }

            Show(_strip.Area.gameObject, visible);
            if (_plain != null)
            {
                Show(_plain, visible);
            }

            if (!visible)
            {
                return;
            }

            var view = frame.Camera.transform;
            var yaw = view.eulerAngles.y;
            if (_plain != null)
            {
                TurnLetters(yaw);
            }

            HudMarkers.Collect(_markers);
            Draw(view.position, yaw, frame.Motor.State.Position);
        }

        private void Draw(Vector3 eye, float yaw, Vector3 feet)
        {
            var count = Nearest(feet);
            Shown = count;
            var texts = 0;
            for (var n = 0; n < Most; n++)
            {
                var sign = _signs[Most - 1 - n]; // the nearest one is drawn last, on top
                Show(sign.Root.gameObject, n < count);
                if (n >= count)
                {
                    continue;
                }

                var marker = _markers[_order[n]];
                var x = CompassPlace.X(CompassPlace.Angle(eye, yaw, marker.Place), _strip.UnitsPerDegree, _strip.HalfWidth, out var edge);
                sign.Root.anchoredPosition = new Vector2(x, 0f);
                var picture = _skin.Find(MapSkin.SignOf(marker.Shape));
                if (!ReferenceEquals(sign.Image.sprite, picture))
                {
                    sign.Image.sprite = picture;
                }

                sign.Image.color = sign.Text.color = sign.Edge.color = marker.Colour;
                Show(sign.Edge.gameObject, edge != 0);
                if (edge != 0)
                {
                    sign.Edge.rectTransform.anchoredPosition = new Vector2(edge * 19f, SignY);
                    sign.Edge.rectTransform.localRotation = Quaternion.Euler(0f, 0f, edge * -90f);
                }

                var fits = true;
                for (var i = 0; i < texts; i++)
                {
                    fits &= Mathf.Abs(_texts[i] - x) >= TextRoom;
                }

                Show(sign.Text.gameObject, fits);
                if (fits)
                {
                    _texts[texts++] = x;
                    var text = MapWords.Distance(_metres[n]);
                    if (!ReferenceEquals(sign.Text.text, text))
                    {
                        sign.Text.text = text;
                    }
                }
            }
        }

        /// <summary>Fills <see cref="_order"/> with the nearest markers for the compass.</summary>
        private int Nearest(Vector3 feet)
        {
            var count = 0;
            for (var i = 0; i < _markers.Count; i++)
            {
                if (!_markers[i].OnCompass)
                {
                    continue;
                }

                var metres = (_markers[i].Place - feet).magnitude;
                var at = count < Most ? count++ : Most;
                for (; at > 0 && _metres[at - 1] > metres; at--)
                {
                    if (at < Most)
                    {
                        (_metres[at], _order[at]) = (_metres[at - 1], _order[at - 1]);
                    }
                }

                if (at < Most)
                {
                    (_metres[at], _order[at]) = (metres, i);
                }
            }

            return count;
        }

        private void BuildSigns()
        {
            for (var i = 0; i < Most; i++)
            {
                var root = Rect("Marker", _strip.Area, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
                var sign = new Sign { Root = root, Image = Img("Sign", root, Color.white), Edge = Img("Edge", root, Color.white) };
                UiKit.Place(sign.Image.rectTransform, 0f, SignY, 22f, 22f);
                UiKit.Place(sign.Edge.rectTransform, 0f, SignY, 14f, 14f);
                sign.Edge.sprite = _skin.Find(MapShapes.Arrow);
                var outline = sign.Image.gameObject.AddComponent<Outline>();
                outline.effectColor = new Color(0f, 0f, 0f, 0.7f);
                sign.Text = Label("Distance", root, 18, TextAnchor.MiddleCenter, Color.white, _skin.Font(MapSkin.SemiBold, _context.Font));
                UiKit.Place(sign.Text.rectTransform, 0f, TextY, 100f, 24f);
                _signs[i] = sign;
            }
        }

        private CompassStrip BuildPlain()
        {
            var back = Rect("Compass", _context.Under, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -18f), new Vector2(PlainHalfWidth * 2f, 30f));
            _plain = back.gameObject;
            Stretch(Img("Background", back, new Color(0f, 0f, 0f, 0.5f)).rectTransform, 0f);
            UiKit.Place(Img("Needle", back, MapWords.Gold).rectTransform, 0f, -12f, 2f, 8f);
            for (var i = 0; i < _letters.Length; i++)
            {
                _letters[i] = Label("Letter", back, 18, TextAnchor.MiddleCenter, i % 2 == 0 ? Color.white : (Color)MapWords.Pale, _context.Font);
                _letters[i].text = CompassMath.Label(i * 3);
            }

            var area = Rect("Markers", back, new Vector2(0.5f, 0f), new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            return new CompassStrip { Area = area, UnitsPerDegree = PlainUnitsPerDegree, HalfWidth = PlainHalfWidth };
        }

        private void TurnLetters(float yaw)
        {
            for (var i = 0; i < _letters.Length; i++)
            {
                var x = CompassPlace.X(Mathf.DeltaAngle(yaw, i * 45f), PlainUnitsPerDegree, PlainHalfWidth - 16f, out var edge);
                Show(_letters[i].gameObject, edge == 0);
                _letters[i].rectTransform.anchoredPosition = new Vector2(x, 1f);
            }
        }

        private static void Show(GameObject go, bool active)
        {
            if (go.activeSelf != active)
            {
                go.SetActive(active);
            }
        }
    }
}
