using System;
using System.Linq;
using Game.DevTools.Editor;
using Game.DevTools.ModelManager;
using Game.Inventory;
using Game.Inventory.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>What the windows for ammo and for the other items share.</summary>
    internal static class ItemParts
    {
        /// <summary>The controls of the small windows, so that there is room for what they mean.</summary>
        public const float Wide = 190f;

        public static VisualElement Tile(ItemDefinition item, string name, string text, bool isOpen, Action click)
        {
            var icon = Picture(item, 32f);
            icon.style.marginRight = 6;
            var small = new Label(text);
            small.style.color = ToolUi.Muted;
            small.style.fontSize = 10;
            small.style.whiteSpace = WhiteSpace.Normal;
            var names = new VisualElement();
            names.style.flexShrink = 1;
            names.Add(new Label(name));
            names.Add(small);
            var tile = ToolUi.Row(icon, names);
            tile.style.paddingLeft = tile.style.paddingRight = 6;
            tile.style.paddingTop = tile.style.paddingBottom = 4;
            ToolUi.Round(tile, 3);
            ToolUi.Border(tile, isOpen ? ToolUi.Accent : Color.clear);
            tile.RegisterCallback<ClickEvent>(_ => click());
            return tile;
        }

        private static Image Picture(ItemDefinition item, float size)
        {
            var icon = new Image { sprite = item != null ? WeaponCreatorWindow.Icon(item.IconId) : null, scaleMode = ScaleMode.ScaleToFit };
            icon.style.width = icon.style.height = size;
            icon.style.flexShrink = 0;
            return icon;
        }

        public static VisualElement Number(string name, string unit, float min, float max, float now, Action<float> set, string hint = null)
        {
            var field = new FloatField { isDelayed = true, formatString = "0.###", value = now };
            field.style.width = 80;
            field.RegisterValueChangedCallback(e => set(float.IsNaN(e.newValue) ? now : Mathf.Clamp(e.newValue, min, max)));
            var after = new Label(unit);
            after.style.color = ToolUi.Muted;
            after.style.marginLeft = 4;
            return ToolUi.Field(name, ToolUi.Row(field, after), hint, width: Wide);
        }

        /// <summary>The picture with the button for another one, and the button that deletes, or why it cannot.</summary>
        public static VisualElement Footer(ItemDefinition item, Action changed, string whyNotDelete, Action delete)
        {
            var picture = Picture(item, 40f);
            picture.style.marginRight = 8;
            var ownIcon = "icon." + item.Id;
            var row = ToolUi.Row(picture, LocalHudSetup.IsFixedIcon(ownIcon)
                ? ToolUi.Button("Change the picture...", () => ModelManagerWindow.Open(ownIcon), "Opens the Model Manager.")
                : ToolUi.Button("Choose a picture...", () => ModelPickerWindow.OpenPictures("Choose a picture for " + ItemCreation.Name(item), Set),
                    "Shows the pictures of your packs."));
            var remove = ToolUi.Button("Delete...", delete);
            remove.SetEnabled(whyNotDelete == null);
            row.Add(remove);
            if (whyNotDelete != null)
            {
                var note = ToolUi.Note("Cannot be deleted: " + whyNotDelete);
                note.style.flexShrink = 1;
                note.style.marginLeft = 8;
                row.Add(note);
            }

            row.style.marginTop = 6;
            return row;

            void Set(Sprite sprite)
            {
                var problem = LocalHudSetup.SetIcon(ownIcon, sprite);
                if (problem != null)
                {
                    EditorUtility.DisplayDialog("This picture does not work", problem, "OK");
                    return;
                }

                Undo.RecordObject(item, "Change Picture");
                item.IconId = ownIcon;
                EditorUtility.SetDirty(item);
                changed();
            }
        }

        public static VisualElement Loot(ItemDefinition item, int level, Action<int> setLevel, Action changed)
        {
            var box = ToolUi.Section("Where players find it");
            var tables = ItemContentGenerator.FindTables();
            var listed = tables.Where(t => t.Rows.Any(r => r.Id == item.Id)).ToList();
            var where = new Label(listed.Count == 0 ? "It is in no loot list, so nobody can find it yet." : string.Join(", ", listed.Select(t => LootWords.Table(t.Id))));
            if (listed.Count == 0)
            {
                where.style.color = ToolUi.Bad;
            }

            box.Add(where);
            var others = tables.Except(listed).ToList();
            if (others.Count == 0)
            {
                return box;
            }

            var chosen = level;
            var levels = WeaponTab.Dropdown(Enumerable.Range(1, LootWords.Levels.Length).ToArray(), LootWords.Level, l =>
            {
                chosen = l;
                setLevel(l);
            });
            levels.SetValueWithoutNotify(levels.choices[level - 1]);
            box.Add(ToolUi.Field("Add it for", levels, "It starts with 5 % there. Change that in the Loot Editor.", width: Wide));
            var buttons = ToolUi.Row();
            buttons.style.flexWrap = Wrap.Wrap;
            foreach (var table in others)
            {
                buttons.Add(ToolUi.Button("Add to " + LootWords.Table(table.Id), () =>
                {
                    WeaponCreatorWindow.Try(() => ItemCreation.AddToLoot(table, item, chosen));
                    changed();
                }));
            }

            box.Add(buttons);
            return box;
        }
    }
}
