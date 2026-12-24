using System;
using UnityEngine;
using UnityEngine.UI;

namespace Game.UI
{
    /// <summary>
    /// A number with a button for less and one for more, and a field to type it in. It keeps no value: the owner hears what was
    /// pressed or typed, decides, and shows the result with <see cref="Show"/>.
    /// </summary>
    public sealed class UiNumber
    {
        private const float Gap = 4f;

        public readonly RectTransform Root;
        public readonly UiTextField Field;
        public readonly Button Less, More;

        /// <param name="pressed">-1 or 1. Comes early in the frame, as every button.</param>
        /// <param name="typed">When the field lets go, also with what was there before, or with nonsense.</param>
        public UiNumber(string name, Transform parent, float width, float height, int limit, Font font, Action<int> pressed, Action<string> typed)
        {
            Root = HudBuilder.Rect(name, parent, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(width, height));
            var side = (width - height) * 0.5f;
            Less = Side("-", -side, -1);
            More = Side("+", side, 1);
            Field = UiKit.Field("Value", Root, string.Empty, string.Empty, limit, font);
            UiKit.Place((RectTransform)Field.transform, 0f, 0f, width - 2f * (height + Gap), height);
            foreach (var text in new[] { Field.textComponent, (Text)Field.placeholder })
            {
                text.fontSize = Mathf.RoundToInt(height * 0.5f);
                text.alignment = TextAnchor.MiddleCenter;
                HudBuilder.Stretch(text.rectTransform, 2f);
            }

            Field.onEndEdit.AddListener(value => typed(value));

            Button Side(string text, float x, int by)
            {
                var button = UiKit.Button(text, Root, UiKit.Raised, font, () => pressed(by));
                UiKit.Place((RectTransform)button.transform, x, 0f, height, height);
                return button;
            }
        }

        /// <summary>Not while somebody types in it: what is half typed stays.</summary>
        public void Show(string value)
        {
            if (!Field.isFocused && Field.text != value)
            {
                Field.SetTextWithoutNotify(value);
            }
        }

        public void Enable(bool isEnabled) => Less.interactable = More.interactable = Field.interactable = isEnabled;
    }
}
