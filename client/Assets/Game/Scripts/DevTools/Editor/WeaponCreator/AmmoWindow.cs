using System.Linq;
using Game.DevTools.Editor;
using Game.Inventory;
using Game.Inventory.Editor;
using Game.Weapons;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>All kinds of ammo: what they do to a shot, what they weigh, where they are found, and a new one.</summary>
    public sealed class AmmoWindow : EditorWindow
    {
        private const string Title = "Kinds of ammo";
        private const float MostStack = 250f;

        [SerializeField] private string _ammoId = string.Empty;
        [SerializeField] private string _newName = string.Empty;
        [SerializeField] private int _level = 1;

        public static AmmoWindow Open(string ammoId = null)
        {
            var window = GetWindow<AmmoWindow>(true, Title);
            window.minSize = new Vector2(760f, 560f);
            if (!string.IsNullOrEmpty(ammoId))
            {
                window._ammoId = ammoId;
                window.Build();
            }

            return window;
        }

        private void OnEnable() => Undo.undoRedoPerformed += OnUndo;

        private void OnDisable() => Undo.undoRedoPerformed -= OnUndo;

        private void OnDestroy() => AssetDatabase.SaveAssets();

        private void OnUndo()
        {
            foreach (var table in ItemContentGenerator.FindTables())
            {
                AssetDatabase.SaveAssetIfDirty(table);
            }

            Build();
        }

        private void CreateGUI() => Build();

        private void Build()
        {
            var root = rootVisualElement;
            root.Clear();
            root.style.paddingLeft = root.style.paddingRight = root.style.paddingTop = 8;
            var (items, weapons) = ItemContentGenerator.LoadItems();
            if (items == null || weapons == null)
            {
                root.Add(ToolUi.Note("There is no ammo yet. Use the menu Tools > Setup > Create Item Content."));
                return;
            }

            var all = weapons.Ammo.Where(a => a != null).ToList();
            var open = all.Find(a => a.Id == _ammoId) ?? all.FirstOrDefault();
            _ammoId = open != null ? open.Id : string.Empty;

            var list = new ScrollView();
            list.style.width = 220;
            list.style.flexShrink = 0;
            list.style.marginRight = 8;
            foreach (var ammo in all)
            {
                var users = AmmoCreation.UsersOf(weapons, ammo).Select(WeaponWords.Name).ToList();
                list.Add(ItemParts.Tile(AmmoCreation.Item(items, ammo.Id), AmmoCreation.Name(ammo), users.Count == 0 ? "no weapon uses it" : string.Join(", ", users),
                    ammo == open, () =>
                    {
                        _ammoId = ammo.Id;
                        Build();
                    }));
            }

            var page = new ScrollView();
            page.style.flexGrow = 1;
            page.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
            if (open != null)
            {
                var item = AmmoCreation.Item(items, open.Id);
                if (item != null)
                {
                    page.Add(Values(weapons, open, item));
                    page.Add(ItemParts.Loot(item, _level, l => _level = l, Changed));
                }

                page.Add(New(items, weapons, open));
            }

            var body = ToolUi.Row(list, page);
            body.style.flexGrow = 1;
            body.style.alignItems = Align.Stretch;
            root.Add(body);
        }

        // ------------------------------------------------------------------ the numbers

        private VisualElement Values(WeaponCatalog weapons, AmmoDefinition ammo, ItemDefinition item)
        {
            var box = ToolUi.Section(AmmoCreation.Name(ammo), "It changes what a weapon does with every shot. 100 % = as the weapon says.");
            var name = new TextField { isDelayed = true, value = ammo.DisplayName };
            name.RegisterValueChangedCallback(e =>
            {
                if (e.newValue.Trim().Length > 0)
                {
                    AmmoCreation.Rename(ammo, item, e.newValue);
                }

                Changed();
            });
            box.Add(ToolUi.Field("Name", name, "What players read.", width: ItemParts.Wide));
            box.Add(ItemParts.Number("Damage", "%", 0.1f, 500f, ammo.DamagePermille / 10f, v => Edit(ammo, () => ammo.DamagePermille = Mathf.RoundToInt(v * 10f)),
                "Of the damage of the weapon."));
            box.Add(ItemParts.Number("Through a vest", "%", 0f, 500f, ammo.PenetrationPermille / 10f, v => Edit(ammo, () => ammo.PenetrationPermille = Mathf.RoundToInt(v * 10f)),
                "Of what the weapon gets through. 200 % = twice as good."));
            box.Add(ItemParts.Number("Pellets", string.Empty, 0f, WeaponDefinition.MaxPellets, ammo.PelletCountOverride,
                v => Edit(ammo, () => ammo.PelletCountOverride = Mathf.RoundToInt(v)), "0 = as many as the weapon has. Only for shotguns."));
            box.Add(ItemParts.Number("Speed of the bullet", "%", 0.1f, 500f, ammo.VelocityPermille / 10f, v => Edit(ammo, () => ammo.VelocityPermille = Mathf.RoundToInt(v * 10f)),
                "Only for weapons whose bullet flies."));
            box.Add(ItemParts.Number("In one place", "rounds", 1f, MostStack, item.MaxStack, v => Edit(item, () => item.MaxStack = Mathf.RoundToInt(v)),
                "How many fit in one field of the backpack."));
            box.Add(ItemParts.Number("Weight of 100 rounds", "kg", 0f, 100f, item.WeightGrams / 10f, v => Edit(item, () => item.WeightGrams = Mathf.RoundToInt(v * 10f))));

            var problems = new VisualElement();
            var wrong = AmmoCreation.UsersOf(weapons, ammo).SelectMany(w => w.Validate(weapons.BakeRules(), ammo).Select(p => $"{WeaponWords.Name(w)}: {WeaponWords.Plain(p)}")).ToList();
            ToolUi.ShowProblems(problems, wrong, "All weapons with this ammo work.");
            box.Add(problems);

            var why = AmmoCreation.WhyNotDelete(weapons, ammo);
            box.Add(ItemParts.Footer(item, Changed, why, () => AskDelete(ammo)));
            return box;
        }

        private void Edit(Object asset, System.Action edit)
        {
            Undo.RecordObject(asset, "Change Ammo");
            edit();
            EditorUtility.SetDirty(asset);
            Changed();
        }

        private void Changed()
        {
            Build();
            WeaponCreatorWindow.ReloadAll();
        }

        private void AskDelete(AmmoDefinition ammo)
        {
            if (EditorUtility.DisplayDialog($"Delete {AmmoCreation.Name(ammo)}?", "The ammo, its item and its lines in the loot lists go away. You cannot undo this.",
                    "Delete", "Cancel") && WeaponCreatorWindow.Try(() => AmmoCreation.Delete(ammo)))
            {
                Changed();
            }
        }

        // ------------------------------------------------------------------ a new one

        private VisualElement New(ItemCatalogDefinition items, WeaponCatalog weapons, AmmoDefinition source)
        {
            var box = ToolUi.Section("New kind of ammo", $"It starts as a copy of {AmmoCreation.Name(source)}. Then give it to a weapon: Weapon Creator, page Handling.");
            var taken = AmmoCreation.TakenIds(weapons, items);
            var problem = new Label();
            problem.style.color = ToolUi.Bad;
            var make = ToolUi.Button("Make it", () => WeaponCreatorWindow.Try(() =>
            {
                _ammoId = AmmoCreation.Create(_newName, source).Id;
                _newName = string.Empty;
                Changed();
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
                var why = AmmoCreation.NameProblem(_newName, taken);
                problem.text = _newName.Trim().Length == 0 ? string.Empty : why;
                make.SetEnabled(why == null);
            }
        }
    }
}
