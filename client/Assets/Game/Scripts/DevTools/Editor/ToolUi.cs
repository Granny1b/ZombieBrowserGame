using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.DevTools.Editor
{
    /// <summary>The look of our tool windows (ADR 012): building blocks for UI Toolkit, readable in the dark and the light editor.</summary>
    public static class ToolUi
    {
        public static Color Accent => EditorGUIUtility.isProSkin ? new Color(0.91f, 0.64f, 0.24f) : new Color(0.70f, 0.42f, 0.05f);
        public static Color Good => EditorGUIUtility.isProSkin ? new Color(0.48f, 0.78f, 0.47f) : new Color(0.13f, 0.45f, 0.15f);
        public static Color Bad => EditorGUIUtility.isProSkin ? new Color(0.95f, 0.47f, 0.40f) : new Color(0.70f, 0.15f, 0.10f);
        public static Color Muted => EditorGUIUtility.isProSkin ? new Color(0.62f, 0.62f, 0.62f) : new Color(0.36f, 0.36f, 0.36f);
        public static Color Panel => EditorGUIUtility.isProSkin ? new Color(0.19f, 0.19f, 0.19f) : new Color(0.84f, 0.84f, 0.84f);
        public static Color Line => EditorGUIUtility.isProSkin ? new Color(0.13f, 0.13f, 0.13f) : new Color(0.68f, 0.68f, 0.68f);

        /// <summary>A box with a heading and an optional line of explanation.</summary>
        public static VisualElement Section(string title, string help = null)
        {
            var box = new VisualElement();
            box.style.backgroundColor = Panel;
            box.style.marginBottom = 8;
            box.style.paddingLeft = box.style.paddingRight = 10;
            box.style.paddingTop = box.style.paddingBottom = 8;
            Round(box, 4);
            var heading = new Label(title);
            heading.style.unityFontStyleAndWeight = FontStyle.Bold;
            heading.style.fontSize = 13;
            heading.style.marginBottom = 4;
            box.Add(heading);
            if (!string.IsNullOrEmpty(help))
            {
                box.Add(Note(help));
            }

            return box;
        }

        /// <summary>Small grey text that wraps.</summary>
        public static Label Note(string text)
        {
            var label = new Label(text);
            label.style.whiteSpace = WhiteSpace.Normal;
            label.style.color = Muted;
            label.style.marginBottom = 4;
            return label;
        }

        public static VisualElement Row(params VisualElement[] children)
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            foreach (var child in children)
            {
                row.Add(child);
            }

            return row;
        }

        /// <summary>A name on the left, a control, and what it means in grey on the right.</summary>
        public static VisualElement Field(string name, VisualElement control, string hint = null, string tooltip = null, float width = 320f)
        {
            var label = new Label(name) { tooltip = tooltip };
            label.style.width = 170;
            label.style.flexShrink = 0;
            control.tooltip = tooltip;
            control.style.flexGrow = 1;
            control.style.maxWidth = width;
            control.style.flexBasis = width;
            var row = Row(label, control);
            row.style.marginBottom = 2;
            if (!string.IsNullOrEmpty(hint))
            {
                var note = Note(hint);
                note.style.marginLeft = 8;
                note.style.marginBottom = 0;
                // From nothing up to what is left: so the hints below each other start at one line and never push the control.
                note.style.flexGrow = 1;
                note.style.flexBasis = 0;
                note.style.minWidth = 90;
                row.Add(note);
            }

            return row;
        }

        public static Button Button(string text, Action click, string tooltip = null, bool primary = false)
        {
            var button = new Button(click) { text = text, tooltip = tooltip };
            button.style.height = 24;
            button.style.paddingLeft = button.style.paddingRight = 10;
            if (primary)
            {
                button.style.backgroundColor = Accent;
                button.style.color = EditorGUIUtility.isProSkin ? new Color(0.1f, 0.08f, 0.04f) : Color.white;
                button.style.unityFontStyleAndWeight = FontStyle.Bold;
            }

            return button;
        }

        /// <summary>Puts a list of problems in <paramref name="host"/>, or one green line when there are none.</summary>
        public static void ShowProblems(VisualElement host, IReadOnlyList<string> problems, string allGood)
        {
            host.Clear();
            if (problems.Count == 0)
            {
                var good = new Label("✓ " + allGood);
                good.style.color = Good;
                host.Add(good);
                return;
            }

            foreach (var problem in problems)
            {
                var line = new Label("• " + problem);
                line.style.whiteSpace = WhiteSpace.Normal;
                line.style.color = Bad;
                host.Add(line);
            }
        }

        public static void Round(VisualElement e, float radius)
        {
            e.style.borderTopLeftRadius = e.style.borderTopRightRadius = radius;
            e.style.borderBottomLeftRadius = e.style.borderBottomRightRadius = radius;
        }

        public static void Border(VisualElement e, Color color, float width = 1)
        {
            e.style.borderTopWidth = e.style.borderBottomWidth = e.style.borderLeftWidth = e.style.borderRightWidth = width;
            e.style.borderTopColor = e.style.borderBottomColor = e.style.borderLeftColor = e.style.borderRightColor = color;
        }
    }
}
