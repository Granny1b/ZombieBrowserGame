using System;
using UnityEngine;
using UnityEngine.UI;
using static Game.UI.HudBuilder;

namespace Game.UI
{
    /// <summary>
    /// The parts of screens with buttons and text fields, with the menu's look. They need a canvas of their own
    /// (<see cref="Canvas"/>), because the HUD's takes no clicks, and <see cref="UiEvents.Need"/> while they are shown.
    /// </summary>
    public static class UiKit
    {
        public static readonly Color Panel = new Color(0.07f, 0.08f, 0.08f, 0.96f);
        public static readonly Color Plain = new Color(0.17f, 0.18f, 0.18f, 1f);
        public static readonly Color Raised = new Color(0.25f, 0.27f, 0.27f, 1f);
        public static readonly Color Main = new Color(0.5f, 0.13f, 0.1f, 1f);
        public static readonly Color Quiet = new Color(0.72f, 0.75f, 0.73f, 1f);
        public static readonly Color Amber = new Color(1f, 0.75f, 0.35f, 1f);

        /// <summary>
        /// A canvas that takes clicks. On the HUD (<see cref="HudContext.Over"/> as parent) it covers it and has its scale;
        /// elsewhere it stands alone, 1920 x 1080 units or more, so that every page fits in any window.
        /// </summary>
        /// <param name="order">What is on top: the HUD has 10, the menu 50.</param>
        /// <param name="parent">Must be active, or Unity forgets the order. Hide the canvas after this, not before.</param>
        public static Canvas Canvas(string name, int order, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var canvas = go.AddComponent<Canvas>();
            if (parent != null && parent.GetComponentInParent<Canvas>(true) != null)
            {
                Stretch((RectTransform)go.transform, 0f);
                canvas.overrideSorting = true;
                canvas.sortingOrder = order;
            }
            else
            {
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = order;
                var scaler = go.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920f, 1080f);
                scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
            }

            go.AddComponent<GraphicRaycaster>();
            return canvas;
        }

        /// <summary>From the middle of the parent, for what <see cref="HudBuilder"/> and this class make.</summary>
        public static void Place(RectTransform rect, float x, float y, float width, float height)
        {
            rect.anchoredPosition = new Vector2(x, y);
            rect.sizeDelta = new Vector2(width, height);
        }

        /// <summary>A button with a text, 230 x 54 units in the middle of its parent: <see cref="Place"/> it.</summary>
        /// <param name="action">Comes early in the frame: do not open or close a screen in it, see <see cref="GameScreens"/>.</param>
        public static Button Button(string text, Transform parent, Color colour, Font font, Action action, bool enabled = true)
        {
            var image = Img(text, parent, colour);
            Place(image.rectTransform, 0f, 0f, 230f, 54f);
            var button = Clickable(image, action, enabled);
            var label = Label("Text", image.transform, 22, TextAnchor.MiddleCenter, enabled ? Color.white : new Color(1f, 1f, 1f, 0.35f), font);
            Stretch(label.rectTransform, 0f);
            label.text = text;
            return button;
        }

        /// <summary>Makes a button of an image.</summary>
        public static Button Clickable(Image image, Action action, bool enabled = true)
        {
            image.raycastTarget = true;
            var button = image.gameObject.AddComponent<Button>();
            var usual = image.color;
            image.color = Color.white; // the button's colours are multiplied with it, and never get brighter than 1
            var colours = button.colors;
            colours.normalColor = colours.selectedColor = usual;
            colours.highlightedColor = Color.Lerp(usual, Color.white, 0.2f);
            colours.pressedColor = Color.Lerp(usual, Color.black, 0.3f);
            colours.disabledColor = new Color(usual.r, usual.g, usual.b, 0.35f);
            colours.fadeDuration = 0.05f;
            button.colors = colours;
            button.interactable = enabled;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            image.canvasRenderer.SetColor(enabled ? usual : colours.disabledColor); // else it fades in from white
            button.onClick.AddListener(() => action());
            return button;
        }

        /// <summary>A bar with a knob for whole numbers, 320 x 40 units in the middle of its parent: <see cref="Place"/> it.</summary>
        /// <param name="changed">Every time it stands somewhere else, also while the player still pulls it.</param>
        public static Slider Slider(string name, Transform parent, int least, int most, int value, Action<int> changed)
        {
            var back = Img(name, parent, Color.clear); // takes the clicks beside the thin bar too
            back.raycastTarget = true;
            Place(back.rectTransform, 0f, 0f, 320f, 40f);
            const float knob = 22f;
            Bar("Bar", Raised, back.transform);
            var way = Rect("Way", back.transform, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            Stretch(way, 0f);
            way.offsetMin = new Vector2(knob * 0.5f, 0f);
            way.offsetMax = new Vector2(-knob * 0.5f, 0f);
            var slider = back.gameObject.AddComponent<Slider>();
            slider.transition = Selectable.Transition.None;
            slider.navigation = new Navigation { mode = Navigation.Mode.None };
            var full = Bar("Full", Color.clear, way); // the slider stretches the fill over its parent's whole height
            slider.fillRect = Img("Fill", full, Main).rectTransform;
            slider.fillRect.sizeDelta = Vector2.zero;
            var handle = Img("Knob", way, Color.white);
            handle.raycastTarget = true;
            handle.rectTransform.sizeDelta = new Vector2(knob, -4f);
            slider.handleRect = handle.rectTransform;
            slider.targetGraphic = handle;
            slider.wholeNumbers = true;
            slider.minValue = least;
            slider.maxValue = most;
            slider.SetValueWithoutNotify(value);
            slider.onValueChanged.AddListener(at => changed(Mathf.RoundToInt(at)));
            return slider;

            RectTransform Bar(string part, Color colour, Transform on)
            {
                var bar = Img(part, on, colour).rectTransform;
                bar.anchorMin = new Vector2(0f, 0.5f);
                bar.anchorMax = new Vector2(1f, 0.5f);
                bar.sizeDelta = new Vector2(0f, 10f);
                return bar;
            }
        }

        /// <summary>A line to type in, 480 x 58 units in the middle of its parent: <see cref="Place"/> it.</summary>
        /// <param name="hint">Shown while it is empty.</param>
        /// <param name="limit">The most characters it takes.</param>
        /// <param name="isTall">Several lines from the top on; Enter begins a new one.</param>
        public static UiTextField Field(string name, Transform parent, string hint, string text, int limit, Font font, bool secret = false,
            bool isTall = false)
        {
            var back = Img(name, parent, Raised);
            back.raycastTarget = true;
            Place(back.rectTransform, 0f, 0f, 480f, 58f);
            var field = back.gameObject.AddComponent<UiTextField>();
            field.transition = Selectable.Transition.None;
            field.navigation = new Navigation { mode = Navigation.Mode.None };
            field.textComponent = Inner("Text", Color.white);
            var empty = Inner("Hint", new Color(1f, 1f, 1f, 0.35f));
            empty.text = hint;
            field.placeholder = empty;
            field.contentType = secret ? InputField.ContentType.Password : InputField.ContentType.Standard;
            if (isTall)
            {
                field.lineType = InputField.LineType.MultiLineNewline;
            }

            field.characterLimit = limit;
            field.customCaretColor = true;
            field.caretColor = Color.white;
            field.caretWidth = 2;
            field.text = text;
            return field;

            Text Inner(string part, Color colour)
            {
                var label = Label(part, back.transform, 24, isTall ? TextAnchor.UpperLeft : TextAnchor.MiddleLeft, colour, font);
                Stretch(label.rectTransform, 8f);
                label.rectTransform.offsetMin = new Vector2(16f, 8f);
                label.horizontalOverflow = HorizontalWrapMode.Wrap;
                label.verticalOverflow = VerticalWrapMode.Truncate;
                return label;
            }
        }

        /// <summary>
        /// A list that may be longer than its place, for the wheel of the mouse: <see cref="Place"/> its parent. The lines hang
        /// from the top of what is returned; say how high they are with <see cref="SetListHeight"/>.
        /// </summary>
        /// <param name="step">How far one notch of the wheel goes: the height of a line.</param>
        /// <param name="hasBar">A thin bar at the right edge, only while the list is too long: leave 10 units free for it.</param>
        public static RectTransform Scroll(string name, Transform parent, float width, float height, float step, bool hasBar = false)
        {
            var back = Img(name, parent, new Color(0f, 0f, 0f, 0.2f));
            back.raycastTarget = true;
            Place(back.rectTransform, 0f, 0f, width, height);
            back.gameObject.AddComponent<RectMask2D>();
            var list = Rect("List", back.transform, new Vector2(0f, 1f), new Vector2(0f, 1f), Vector2.zero, new Vector2(width, height));
            var scroll = back.gameObject.AddComponent<ScrollRect>();
            scroll.content = list;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.inertia = false;
            scroll.scrollSensitivity = step;
            if (hasBar)
            {
                var way = Img("Bar", back.transform, Plain);
                way.raycastTarget = true;
                (way.rectTransform.anchorMin, way.rectTransform.anchorMax, way.rectTransform.pivot) = (new Vector2(1f, 0f), Vector2.one, new Vector2(1f, 0.5f));
                Place(way.rectTransform, 0f, 0f, 8f, 0f);
                var knob = Img("Knob", way.transform, Quiet);
                knob.raycastTarget = true;
                Stretch(knob.rectTransform, 0f);
                var bar = way.gameObject.AddComponent<Scrollbar>();
                bar.navigation = new Navigation { mode = Navigation.Mode.None };
                bar.transition = Selectable.Transition.None;
                bar.handleRect = knob.rectTransform;
                bar.direction = Scrollbar.Direction.BottomToTop;
                scroll.verticalScrollbar = bar;
                scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            }

            return list;
        }

        /// <summary>A list of <see cref="Scroll"/> is never lower than its place, so that nothing jumps when it becomes short.</summary>
        public static void SetListHeight(RectTransform list, float height) =>
            list.sizeDelta = new Vector2(list.sizeDelta.x, Mathf.Max(((RectTransform)list.parent).sizeDelta.y, height));
    }
}
