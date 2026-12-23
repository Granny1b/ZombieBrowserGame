using System;
using System.Collections.Generic;
using Game.DevTools.AnimationReview;
using Game.DevTools.Editor;
using Game.Weapons;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>The live picture of a weapon beside the numbers that change it: in the hands, aiming, or alone.</summary>
    internal sealed class WeaponPicture : IDisposable
    {
        private const float PreviewWidth = 400f;

        private readonly Func<WeaponDefinition> _weapon;
        private WeaponHoldPreview _preview;
        private Image _picture;
        private Label _message;
        private bool _isDrawingAsked;
        private float _yaw = 60f, _pitch = 10f, _zoom = 1f;
        private WeaponHoldPreview.Pose _pose;

        public WeaponPicture(Func<WeaponDefinition> weapon, WeaponHoldPreview.Pose pose = WeaponHoldPreview.Pose.Ready) => (_weapon, _pose) = (weapon, pose);

        /// <summary>Dots where the hands and the end of the barrel are.</summary>
        public bool ShowMarks { get; set; } = true;

        /// <summary>The parts to show; null = those the weapon comes with.</summary>
        public IReadOnlyList<AttachmentDefinition> Parts { get; set; }

        public void Dispose()
        {
            _preview?.Dispose();
            _preview = null;
        }

        /// <summary>The picture with its buttons. The way one looks at it stays from the last time.</summary>
        public VisualElement Build()
        {
            var column = new VisualElement();
            column.style.width = PreviewWidth;
            column.style.flexShrink = 0;
            column.style.marginLeft = 8;

            _isDrawingAsked = false; // what was asked of the old picture never happens
            _preview = new WeaponHoldPreview(_weapon().ModelId) { Weapon = _weapon() };
            _picture = new Image { scaleMode = ScaleMode.StretchToFill };
            _picture.style.flexGrow = 1;
            _picture.style.flexBasis = 0; // the size of the drawing must not change the size of the picture
            _picture.style.minHeight = 200;
            _picture.RegisterCallback<AttachToPanelEvent>(_ =>
            {
                _isDrawingAsked = false;
                Draw();
            });
            _picture.RegisterCallback<GeometryChangedEvent>(_ => Draw());
            _picture.RegisterCallback<PointerDownEvent>(e => _picture.CapturePointer(e.pointerId));
            _picture.RegisterCallback<PointerUpEvent>(e => _picture.ReleasePointer(e.pointerId));
            _picture.RegisterCallback<PointerMoveEvent>(e =>
            {
                if (_picture.HasPointerCapture(e.pointerId))
                {
                    _yaw = Mathf.Repeat(_yaw + e.deltaPosition.x * 0.5f, 360f);
                    _pitch = Mathf.Clamp(_pitch + e.deltaPosition.y * 0.5f, -80f, 80f);
                    Draw();
                }
            });
            _picture.RegisterCallback<WheelEvent>(e =>
            {
                _zoom = Mathf.Clamp(_zoom * Mathf.Pow(1.1f, -Mathf.Sign(e.delta.y)), 0.5f, 8f);
                e.StopPropagation();
                Draw();
            });

            _message = new Label("The picture is being made...");
            _message.style.color = ToolUi.Muted;
            _message.style.whiteSpace = WhiteSpace.Normal;
            column.Add(Views());
            column.Add(_picture);
            column.Add(_message);
            column.Add(Marks());
            column.Add(ToolUi.Note("Drag to turn, use the wheel to come closer. Without the packs on this computer you see a simple stand-in."));
            return column;
        }

        private VisualElement Views()
        {
            var views = new[] { (Name: "Ready", Pose: WeaponHoldPreview.Pose.Ready), (Name: "Aiming", Pose: WeaponHoldPreview.Pose.Aim),
                (Name: "Model only", Pose: WeaponHoldPreview.Pose.ModelOnly) };
            var row = ToolUi.Row();
            row.style.marginBottom = 4;
            var buttons = new List<Button>();
            foreach (var view in views)
            {
                var button = ToolUi.Button(view.Name, () =>
                {
                    _pose = view.Pose;
                    MarkPose();
                    Draw();
                });
                buttons.Add(button);
                row.Add(button);
            }

            MarkPose();

            row.Add(ToolUi.Button("Look from the left", () =>
            {
                (_yaw, _pitch, _zoom) = (90f, 5f, 1f);
                Draw();
            }));
            return row;

            void MarkPose()
            {
                for (var i = 0; i < buttons.Count; i++)
                {
                    WeaponCreatorWindow.MarkChosen(buttons[i], views[i].Pose == _pose);
                }
            }
        }

        private VisualElement Marks()
        {
            var show = new Toggle { text = "Show dots", value = ShowMarks };
            show.RegisterValueChangedCallback(e =>
            {
                ShowMarks = e.newValue;
                Draw();
            });
            var row = ToolUi.Row(show, Mark(WeaponHoldPreview.GripColour, "right hand"), Mark(WeaponHoldPreview.LeftHandColour, "left hand"),
                Mark(WeaponHoldPreview.MuzzleColour, "end of the barrel"));
            row.style.flexWrap = Wrap.Wrap;
            row.style.flexShrink = 0;
            return row;
        }

        private static VisualElement Mark(Color colour, string name)
        {
            var dot = new VisualElement();
            dot.style.width = dot.style.height = 10;
            dot.style.flexShrink = 0;
            dot.style.marginLeft = 8;
            dot.style.marginRight = 3;
            dot.style.backgroundColor = colour;
            ToolUi.Round(dot, 5);
            ToolUi.Border(dot, Color.white);
            var mark = ToolUi.Row(dot, new Label(name));
            mark.style.flexShrink = 0;
            return mark;
        }

        /// <summary>One picture per frame, however many values changed.</summary>
        public void Draw()
        {
            if (_preview != null && !_isDrawingAsked)
            {
                _isDrawingAsked = true;
                _picture.schedule.Execute(DrawNow);
            }
        }

        private void DrawNow()
        {
            _isDrawingAsked = false;
            if (_preview == null)
            {
                return; // the page is closed
            }

            _message.style.color = ToolUi.Bad;

            var size = _picture.contentRect.size;
            if (!(size.x > 1f) || !(size.y > 1f))
            {
                _message.text = "There is no room for the picture. Make the window larger."; // drawn when the size changes
                return;
            }

            try
            {
                (_preview.ModelId, _preview.Weapon, _preview.Parts) = (_weapon().ModelId, _weapon(), Parts);
                _preview.ShowMarkers = ShowMarks;
                var scale = EditorGUIUtility.pixelsPerPoint;
                _picture.image = _preview.Render(Mathf.RoundToInt(size.x * scale), Mathf.RoundToInt(size.y * scale), _yaw, _pitch, _zoom, _pose);
                _message.text = _picture.image == null ? "Unity has no graphics now, so there is no picture." : _preview.Message ?? string.Empty;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                _picture.image = null;
                _message.text = "The picture could not be made: " + e.Message;
            }

            _picture.MarkDirtyRepaint();
        }
    }
}
