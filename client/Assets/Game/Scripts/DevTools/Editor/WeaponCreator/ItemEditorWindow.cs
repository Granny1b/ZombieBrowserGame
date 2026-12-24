using System;
using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
using Game.Inventory;
using Game.Inventory.Editor;
using Game.Weapons;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>Medicine, food, vests, helmets, backpacks and weapon parts: what they do, what they weigh, where they are found, and new ones.</summary>
    public sealed class ItemEditorWindow : EditorWindow
    {
        private const string Title = "Item Editor";

        [SerializeField] private string _itemId = string.Empty;
        [SerializeField] private string _newName = string.Empty;
        [SerializeField] private string _search = string.Empty;
        [SerializeField] private int _level = 1;

        private VisualElement _list, _page;

        [MenuItem("Tools/Item Editor", priority = 3)]
        private static void OpenFromMenu() => Open();

        public static ItemEditorWindow Open(string itemId = null)
        {
            var window = GetWindow<ItemEditorWindow>(Title);
            window.minSize = new Vector2(780f, 560f);
            if (!string.IsNullOrEmpty(itemId))
            {
                window.Select(itemId);
            }

            return window;
        }

        private void OnEnable()
        {
            Undo.undoRedoPerformed += OnUndo;
            EditorApplication.playModeStateChanged += OnPlayMode;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndo;
            EditorApplication.playModeStateChanged -= OnPlayMode;
        }

        private void OnDestroy() => AssetDatabase.SaveAssets();

        private void OnPlayMode(PlayModeStateChange change) => Build();

        private void OnUndo()
        {
            foreach (var table in ItemContentGenerator.FindTables())
            {
                AssetDatabase.SaveAssetIfDirty(table);
            }

            Build();
        }

        private void CreateGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            root.style.paddingLeft = root.style.paddingRight = root.style.paddingTop = 8;
            var search = new TextField { value = _search };
            search.style.flexGrow = 1;
            search.RegisterValueChangedCallback(e =>
            {
                _search = e.newValue;
                BuildList();
            });
            var left = new VisualElement();
            left.style.width = 250;
            left.style.flexShrink = 0;
            left.style.marginRight = 8;
            left.Add(ToolUi.Row(new Label("Search"), search));
            var scroll = new ScrollView();
            scroll.style.flexGrow = 1;
            _list = scroll;
            left.Add(scroll);
            _page = new ScrollView();
            _page.style.flexGrow = 1;
            var body = ToolUi.Row(left, _page);
            body.style.flexGrow = 1;
            body.style.alignItems = Align.Stretch;
            root.Add(body);
            Build();
        }

        public void Select(string itemId)
        {
            _itemId = itemId;
            Build();
        }

        private static List<ItemDefinition> Items(ItemCatalogDefinition catalog) => catalog == null
            ? new List<ItemDefinition>()
            : ItemFields.Kinds.SelectMany(kind => catalog.Items.Where(i => i != null && i.Category == kind)).ToList();

        private void Build()
        {
            if (_page == null)
            {
                return; // the window is not drawn yet
            }

            BuildList();
            _page.Clear();
            var (catalog, weapons) = ItemContentGenerator.LoadItems();
            var item = Items(catalog).Find(i => i.Id == _itemId) ?? Items(catalog).FirstOrDefault();
            if (item == null)
            {
                _page.Add(ToolUi.Note("There are no items yet. Use the menu Tools > Setup > Create Item Content."));
                return;
            }

            _page.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                _page.Add(ToolUi.Note("The game is running. Stop it to change items."));
            }

            _page.Add(Values(catalog, weapons, item));
            _page.Add(ItemParts.Loot(item, _level, l => _level = l, Build));
            _page.Add(New(catalog, item));
            _page.Add(ToolUi.Note("Players get a change with the next build of the server and the web page, put online together."));
        }

        private void BuildList()
        {
            _list.Clear();
            var items = Items(ItemContentGenerator.LoadItems().Items);
            var open = items.Find(i => i.Id == _itemId) ?? items.FirstOrDefault();
            var found = items.Where(i => $"{ItemCreation.Name(i)} {ItemFields.Kind(i.Category)}".IndexOf(_search.Trim(), StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
            foreach (var kind in found.GroupBy(i => i.Category))
            {
                var head = new Label(ItemFields.Kind(kind.Key));
                head.style.color = ToolUi.Muted;
                head.style.marginTop = 8;
                _list.Add(head);
                foreach (var item in kind)
                {
                    _list.Add(ItemParts.Tile(item, ItemCreation.Name(item), ItemFields.Summary(item), item == open, () => Select(item.Id)));
                }
            }

            if (found.Count == 0)
            {
                _list.Add(ToolUi.Note("Nothing has this name."));
            }
        }

        private VisualElement Values(ItemCatalogDefinition catalog, WeaponCatalog weapons, ItemDefinition item)
        {
            var box = ToolUi.Section(ItemCreation.Name(item), ItemFields.Kind(item.Category) + ". Ctrl+Z takes a change back.");
            var name = new TextField { isDelayed = true, value = item.DisplayName };
            name.RegisterValueChangedCallback(e => Rename(item, e.newValue.Trim()));
            box.Add(ToolUi.Field("Name", name, "What players read.", width: ItemParts.Wide));
            foreach (var field in ItemFields.For(item))
            {
                box.Add(ItemParts.Number(field.Name, field.Unit, field.Min, field.Max, field.Get(item), v => Edit(item, () => field.Set(item, v)), field.Help));
            }

            if (AttachmentCatalog.Load()?.Find(item.Id) is { } part && item.Category == ItemCategory.Attachment)
            {
                AddPart(box, part);
            }

            if (ItemFields.IsUsed(item))
            {
                var stops = new Toggle { value = item.StopsBleeding };
                stops.RegisterValueChangedCallback(e => Edit(item, () => item.StopsBleeding = e.newValue));
                box.Add(ToolUi.Field("Stops bleeding", stops));
            }

            if (item.Category == ItemCategory.Helmet && weapons != null && weapons.BakeRules().HeadshotsKill)
            {
                box.Add(ToolUi.Note("A shot at the head of a player kills now, with or without a helmet. So this helmet does not help against other players' shots."));
            }

            if (item.Category == ItemCategory.Armor || item.Category == ItemCategory.Helmet || item.Category == ItemCategory.Backpack)
            {
                box.Add(ToolUi.Note("A new one cannot be seen on the body yet: that needs a fitted model."));
            }

            var problems = new VisualElement();
            ToolUi.ShowProblems(problems, ItemCreation.Problems(catalog, weapons, item), "The game accepts all numbers.");
            box.Add(problems);
            box.Add(ItemParts.Footer(item, Build, ItemCreation.WhyNotDelete(item), () =>
            {
                if (EditorUtility.DisplayDialog($"Delete {ItemCreation.Name(item)}?", "The item and its lines in the loot lists go away. You cannot undo this.", "Delete", "Cancel"))
                {
                    WeaponCreatorWindow.Try(() => ItemCreation.Delete(item));
                    Build();
                }
            }));
            return box;
        }

        /// <summary>What a part changes is not in the item but in the attachment with the same id.</summary>
        private void AddPart(VisualElement box, AttachmentDefinition part)
        {
            box.Add(ToolUi.Note($"Place on the weapon: {WeaponPlaces.Name(part.Slot).ToLowerInvariant()}. Where that is on each weapon is in the Weapon Creator under Attachments."));
            box.Add(new Label("What it changes on the weapon"));
            foreach (var field in PartField.All)
            {
                box.Add(ItemParts.Number(field.Name, field.Unit, field.Min, field.Max, field.Get(part), v => Edit(part, () => field.Set(part, v)), field.Help));
            }

            var silenced = new Toggle { value = part.Effects.Silenced };
            silenced.RegisterValueChangedCallback(e => Edit(part, () => part.Effects.Silenced = e.newValue));
            box.Add(ToolUi.Field("Quiet shot, no flash", silenced));
            if (Array.Exists(AttachmentCatalog.Load().Standards, s => s.Part == part))
            {
                box.Add(ToolUi.Note("Some weapons come with this part. On those it changes nothing: it is in their own numbers."));
            }
        }

        private void Rename(ItemDefinition item, string name)
        {
            if (name.Length > 0)
            {
                var part = item.Category == ItemCategory.Attachment ? AttachmentCatalog.Load()?.Find(item.Id) : null;
                if (part != null)
                {
                    Edit(part, () => part.DisplayName = name);
                }

                Edit(item, () => item.DisplayName = name);
            }
            else
            {
                Build();
            }
        }

        private void Edit(Object item, Action edit)
        {
            Undo.RecordObject(item, "Change Item");
            edit();
            EditorUtility.SetDirty(item);
            Build();
        }

        private VisualElement New(ItemCatalogDefinition catalog, ItemDefinition source)
        {
            var box = ToolUi.Section("Make a new one", $"It starts as a copy of {ItemCreation.Name(source)}. For another kind, click one of that kind on the left first.");
            if (source.Category == ItemCategory.Attachment)
            {
                box.Clear();
                box.Add(ToolUi.Note(ItemCreation.NoNewParts));
                return box;
            }

            var taken = ItemCreation.TakenIds(catalog);
            var problem = new Label();
            problem.style.color = ToolUi.Bad;
            var make = ToolUi.Button("Make it", () => WeaponCreatorWindow.Try(() =>
            {
                _itemId = ItemCreation.Create(_newName, source).Id;
                _newName = string.Empty;
                Build();
            }), primary: true);
            var name = new TextField { value = _newName };
            name.RegisterValueChangedCallback(e =>
            {
                _newName = e.newValue;
                Check();
            });
            box.Add(ToolUi.Field("Name", name, "You can change the name later.", width: ItemParts.Wide));
            box.Add(problem);
            box.Add(ToolUi.Row(make));
            Check();
            return box;

            void Check()
            {
                var why = ItemCreation.NameProblem(_newName, source.Category, taken);
                problem.text = _newName.Trim().Length == 0 ? string.Empty : why;
                make.SetEnabled(why == null);
            }
        }
    }
}
