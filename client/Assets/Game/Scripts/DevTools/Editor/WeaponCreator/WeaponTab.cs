using System;
using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
using Game.Weapons;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>
    /// One page of the Weapon Creator. It is built once for a weapon; after that only the values are put in the fields
    /// (<see cref="Show"/>), so typing and dragging do not lose the focus.
    /// </summary>
    internal abstract class WeaponTab
    {
        private readonly List<Action> _show = new List<Action>();

        protected WeaponTab(WeaponCreatorWindow window)
        {
            Window = window;
            Root.style.flexGrow = 1;
            Root.style.flexShrink = 1;
            Root.style.minHeight = 0;
        }

        public VisualElement Root { get; } = new VisualElement();

        protected WeaponCreatorWindow Window { get; }

        protected WeaponDefinition Weapon => Window.Weapon;

        public void Rebuild()
        {
            Leave();
            _show.Clear();
            Root.Clear();
            Build();
            Show();
        }

        public void Show()
        {
            foreach (var show in _show)
            {
                show();
            }
        }

        /// <summary>The page is no longer on the screen: let go of what is not a visual element.</summary>
        public virtual void Leave()
        {
        }

        protected abstract void Build();

        protected void OnShow(Action show) => _show.Add(show);

        /// <summary>A page that scrolls as a whole.</summary>
        protected ScrollView Scroll()
        {
            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.style.flexGrow = 1;
            Root.Add(scroll);
            return scroll;
        }

        protected void ShowIf(VisualElement element, Func<bool> visible) =>
            OnShow(() => element.style.display = visible() ? DisplayStyle.Flex : DisplayStyle.None);

        // ------------------------------------------------------------------ fields

        /// <summary>A number with its unit. What is typed is kept between <paramref name="min"/> and <paramref name="max"/>.</summary>
        protected VisualElement Number(string name, string unit, float min, float max, Func<float> get, Action<float> set, string hint = null,
            string tooltip = null)
        {
            var field = NumberField(min, max, get, value => Window.Change("Change " + name, () => set(value)));
            return ToolUi.Field(name, ToolUi.Row(field, Unit(unit)), hint, tooltip);
        }

        protected VisualElement Whole(string name, string unit, int min, int max, Func<int> get, Action<int> set, string hint = null,
            string tooltip = null) =>
            Number(name, unit, min, max, () => get(), value => set(Mathf.RoundToInt(value)), hint, tooltip);

        /// <summary>The same for a time that is kept in milliseconds. The game cannot count longer than 8.5 s.</summary>
        protected VisualElement Seconds(string name, Func<int> get, Action<int> set, string hint = null, string tooltip = null) =>
            Number(name, "s", 0f, 8.5f, () => get() / 1000f, value => set(Mathf.RoundToInt(value * 1000f)), hint, tooltip);

        protected FloatField NumberField(float min, float max, Func<float> get, Action<float> set)
        {
            var field = new FloatField { isDelayed = true, formatString = "0.###" };
            field.style.width = 80;
            field.RegisterValueChangedCallback(e =>
            {
                if (!float.IsNaN(e.newValue))
                {
                    set(Mathf.Clamp(e.newValue, min, max));
                }

                field.SetValueWithoutNotify(get());
            });
            OnShow(() => field.SetValueWithoutNotify(get()));
            return field;
        }

        /// <summary>A field with its hint on a line of its own: beside the picture there is no room for both in one row.</summary>
        protected static VisualElement Explained(string name, VisualElement control, string hint)
        {
            var note = ToolUi.Note(hint);
            note.style.marginLeft = 173; // under the control
            var field = new VisualElement();
            field.Add(ToolUi.Field(name, control));
            field.Add(note);
            return field;
        }

        protected static Label Unit(string unit)
        {
            var label = new Label(unit);
            label.style.color = ToolUi.Muted;
            label.style.marginLeft = 4;
            return label;
        }

        protected VisualElement Slide(string name, string unit, float min, float max, Func<float> get, Action<float> set, string hint = null,
            string tooltip = null)
        {
            var slider = SlideField(min, max, get, value => Window.Change("Change " + name, () => set(value)));
            return ToolUi.Field(name, ToolUi.Row(slider, Unit(unit)), hint, tooltip);
        }

        protected Slider SlideField(float min, float max, Func<float> get, Action<float> set)
        {
            var slider = new Slider(min, max) { showInputField = true };
            slider.style.flexGrow = 1;
            slider.RegisterValueChangedCallback(e =>
            {
                if (!float.IsNaN(e.newValue))
                {
                    set(Mathf.Clamp(e.newValue, min, max));
                }
            });
            OnShow(() => slider.SetValueWithoutNotify(get()));
            return slider;
        }

        protected VisualElement Check(string name, Func<bool> get, Action<bool> set, string hint = null, string tooltip = null)
        {
            var toggle = new Toggle();
            toggle.RegisterValueChangedCallback(e =>
            {
                Window.Change("Change " + name, () => set(e.newValue));
                toggle.SetValueWithoutNotify(get());
            });
            OnShow(() => toggle.SetValueWithoutNotify(get()));
            return ToolUi.Field(name, toggle, hint, tooltip);
        }

        protected VisualElement Choice<T>(string name, IReadOnlyList<T> options, Func<T, string> say, Func<T> get, Action<T> set, string hint = null,
            string tooltip = null)
        {
            var field = ChoiceField(options, say, get, value => Window.Change("Change " + name, () => set(value)));
            return ToolUi.Field(name, field, hint, tooltip);
        }

        protected DropdownField ChoiceField<T>(IReadOnlyList<T> options, Func<T, string> say, Func<T> get, Action<T> set)
        {
            var field = Dropdown(options, say, set);
            OnShow(() =>
            {
                var index = options.ToList().IndexOf(get());
                field.SetValueWithoutNotify(index >= 0 ? field.choices[index] : string.Empty);
            });
            return field;
        }

        /// <summary>A list to choose from; two options with the same name get a number, or the second could not be chosen.</summary>
        public static DropdownField Dropdown<T>(IReadOnlyList<T> options, Func<T, string> say, Action<T> chosen)
        {
            var names = new List<string>();
            foreach (var option in options)
            {
                var name = say(option).Replace('/', '-'); // a slash would open a menu in the menu
                var unique = name;
                for (var i = 2; names.Contains(unique); i++)
                {
                    unique = $"{name} ({i})";
                }

                names.Add(unique);
            }

            var field = new DropdownField { choices = names };
            field.RegisterValueChangedCallback(e =>
            {
                var index = names.IndexOf(e.newValue);
                if (index >= 0)
                {
                    chosen(options[index]);
                }
            });
            return field;
        }
    }
}
