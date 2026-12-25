using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Game.Inventory;
using Game.Net;
using Game.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Admin.UI
{
    /// <summary>
    /// The pages, and the page "World": one block for each setting that a feature handed in at <see cref="WorldSettings"/>
    /// (ADR 044 W8, ADR 048 D5; it knows none of them). The page "Things": a crate with any thing and the zombies near the
    /// admin (ADR 045 D8).
    /// </summary>
    public sealed partial class AdminPanel
    {
        private const float WorldBlock = 121f; // the height of one; six fit
        private const float ItemPitch = 42f;

        private const int WeaponsPage = 1, WorldPage = 2, ServerPage = 4;
        private static readonly string[] PageNames = { "Players", "Weapons", "World", "Things", "Server" };
        private static readonly int[] RemoveChoices = { 25, 50, AdminLimits.RemoveMetres };

        private readonly List<GameObject> _pages = new List<GameObject>();
        private readonly List<GameObject> _pageMarks = new List<GameObject>();
        private readonly List<(IWorldSetting Setting, Text Now, Text Decides, Choice Kind)> _worldLines = new List<(IWorldSetting, Text, Text, Choice)>();
        private readonly List<(GameObject Root, GameObject Mark, string Name, int Item)> _itemLines = new List<(GameObject, GameObject, string, int)>();
        private RectTransform _itemList;
        private Text _itemText, _itemNone;
        private UiNumber _amountControl;
        private Button _dropItem;
        private int _shownPage;
        private int _item = -1, _amount = 1;

        private Transform Page(string name, Transform on)
        {
            var page = new GameObject(name, typeof(RectTransform));
            page.transform.SetParent(on, false);
            _pages.Add(page);
            return page.transform;
        }

        private void BuildTabs(Transform on)
        {
            for (var i = 0; i < PageNames.Length; i++)
            {
                var page = i;
                var x = LeftX + 30f + i * 190f;
                Button(on, PageNames[i], x, 400f, 180f, () => ShowPage(page));
                var mark = HudBuilder.Img("Tab mark", on, UiKit.Amber);
                UiKit.Place(mark.rectTransform, x, 373f, 180f, 4f);
                _pageMarks.Add(mark.gameObject);
            }

            ShowPage(_shownPage);
        }

        private void ShowPage(int page)
        {
            _shownPage = page;
            NotSure();
            for (var i = 0; i < _pages.Count; i++)
            {
                _pages[i].SetActive(i == page);
                _pageMarks[i].SetActive(i == page);
            }

            if (IsOpen)
            {
                OnPageShown();
            }
        }

        /// <summary>What only the server knows is asked for when somebody looks at it.</summary>
        private void OnPageShown()
        {
            if (_shownPage == WeaponsPage)
            {
                AskVersions();
            }
            else if (_shownPage == WorldPage)
            {
                // Each choice begins at what there is now: an hour later is one click away.
                foreach (var (setting, _, _, kind) in _worldLines)
                {
                    kind.Index = Mathf.Clamp(setting.Current, 0, Mathf.Max(0, kind.Count - 1));
                    kind.Show();
                }
            }
            else if (_shownPage == ServerPage)
            {
                AskBans();
            }
        }

        // ------------------------------------------------------------------ settings

        private void BuildWorld(Transform on)
        {
            const float left = Left, words = left + 230f;
            if (WorldSettings.All.Count == 0)
            {
                Title(on, "This version of the game has nothing to change here.", left, 300f, 22, UiKit.Quiet);
            }

            for (var i = 0; i < WorldSettings.All.Count; i++)
            {
                var setting = WorldSettings.All[i];
                var top = 344f - i * WorldBlock;
                Title(on, setting.Name, left, top, 24, Color.white);
                var now = Title(on, string.Empty, words, top, 20, UiKit.Amber);
                var decides = Title(on, string.Empty, words, top - 26f, 17, UiKit.Quiet);

                var y = top - 68f;
                var kind = ChoiceButton(on, words + 210f, y, 300f, setting.Choices.Count, at => setting.Choices[at]);
                Button(on, "<", words + 27f, y, 54f, () => kind.Step(-1));
                Button(on, ">", words + 393f, y, 54f, () => kind.Step(1));
                _worldLines.Add((setting, now, decides, kind));
                var extra = setting.Extras.Count > 0 ? ChoiceButton(on, words + 535f, y, 200f, setting.Extras.Count, at => setting.Extras[at].Name) : null;
                var span = setting.TakesTime ? ChoiceButton(on, words + 755f, y, 220f, AdminWords.Spans.Length, at => AdminWords.Spans[at].Name) : null;
                ushort Seconds() => span != null ? AdminWords.Spans[span.Index].Seconds : (ushort)0;
                var change = Button(on, "Change", words + 945f, y, 140f, () => Ask(setting.Name, new AdminRequest
                {
                    Action = AdminAction.World,
                    World = new WorldSettingRequest
                    {
                        Setting = setting.Id, Value = (ushort)kind.Index, Strength = extra != null ? setting.Extras[extra.Index].Value : (byte)0, Seconds = Seconds(),
                    },
                }));
                Enable(change, setting.Choices.Count > 0);
                Button(on, "Automatic", words + 1135f, y, 220f, () => Ask(setting.Name, new AdminRequest
                {
                    Action = AdminAction.World,
                    World = new WorldSettingRequest { Setting = setting.Id, Automatic = true, Seconds = Seconds() },
                }));
            }
        }

        private void BuildThings(Transform on)
        {
            const float top = 330f;
            BuildItemCrate(on, top);
            BuildRemoval(on, top);
        }

        // ------------------------------------------------------------------ a crate with any thing

        private void BuildItemCrate(Transform on, float top)
        {
            Title(on, "A crate with one thing", Left, top - 18f, 26, Color.white);
            var search = UiKit.Field("Search", on, "Search by name", string.Empty, 40, _context.Font);
            UiKit.Place((RectTransform)search.transform, Left + 180f, top - 68f, 360f, 48f);
            search.onValueChanged.AddListener(Filter);
            _itemText = Words(on, Left, top - 126f, 360f, 52f, 19, UiKit.Quiet);
            _amountControl = new UiNumber("Amount", on, 220f, 48f, 5, _context.Font, PressAmount, TypeAmount);
            UiKit.Place(_amountControl.Root, Left + 110f, top - 182f, 220f, 48f);
            _dropItem = Button(on, "Drop this crate", Left + 180f, top - 240f, 360f, () => Ask("Crate", new AdminRequest
            {
                Action = AdminAction.ItemCrate, Item = (ushort)_item, Amount = (ushort)_amount,
            }));

            const float listLeft = Left + 380f, width = 520f;
            var height = top + 376f;
            _itemList = ScrollAt("Item list", on, listLeft, top - 4f, width, height, ItemPitch);
            _itemNone = Words(_itemList.parent, -width * 0.5f + 15f, height * 0.5f - 25f, width - 30f, 36f, 19, UiKit.Quiet, TextAnchor.MiddleLeft);
            _itemNone.text = "Nothing has such a name.";
            var content = ItemContent.Active;
            var items = Enumerable.Range(0, content?.Catalog.Count ?? 0).Select(i => (Item: i, Name: content.NameOf(i)))
                .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var (item, name) in items)
            {
                var back = Line(_itemList, _itemLines.Count, ItemPitch, ItemPitch - 4f);
                var left = -back.rectTransform.sizeDelta.x * 0.5f;
                UiKit.Clickable(back, () => ChooseItem(item));
                var mark = HudBuilder.Img("Mark", back.transform, UiKit.Amber);
                UiKit.Place(mark.rectTransform, left + 3f, 0f, 6f, ItemPitch - 4f);
                var icon = HudBuilder.Img("Icon", back.transform, Color.white);
                icon.preserveAspect = true;
                icon.sprite = _context.Icon?.Invoke(content.Definition(item).IconId);
                icon.enabled = icon.sprite != null;
                UiKit.Place(icon.rectTransform, left + 48f, 0f, 64f, 34f);
                Words(back.transform, left + 92f, 0f, 400f, 34f, 19, Color.white, TextAnchor.MiddleLeft).text = name;
                _itemLines.Add((back.gameObject, mark.gameObject, name, item));
            }

            Filter(string.Empty);
            ShowItem();
        }

        private void Filter(string text)
        {
            var (wanted, shown) = (text.Trim(), 0);
            foreach (var (root, _, name, _) in _itemLines)
            {
                var fits = name.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0;
                root.SetActive(fits);
                if (fits)
                {
                    ((RectTransform)root.transform).anchoredPosition = new Vector2(-5f, -(shown++ + 0.5f) * ItemPitch);
                }
            }

            _itemNone.gameObject.SetActive(shown == 0);
            UiKit.SetListHeight(_itemList, shown * ItemPitch);
            _itemList.anchoredPosition = Vector2.zero;
        }

        private int StackOf(int item) => ItemContent.Active is { } content && content.Catalog.IsItem(item) ? Mathf.Max(1, content.Catalog[item].MaxStack) : 1;

        private int MostOf(int item) => Mathf.Min(ushort.MaxValue, AdminLimits.CrateStacks * StackOf(item));

        private void ChooseItem(int item)
        {
            (_item, _amount) = (item, StackOf(item));
            ShowItem();
        }

        /// <summary>One stack more or less, always whole ones; but the least is one piece.</summary>
        private void PressAmount(int by)
        {
            var stack = StackOf(_item);
            SetAmount(by > 0 ? (_amount / stack + 1) * stack : (_amount - 1) / stack * stack);
        }

        private void TypeAmount(string text) =>
            SetAmount(int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var amount) ? amount : _amount);

        private void SetAmount(int amount)
        {
            _amount = Mathf.Clamp(amount, 1, MostOf(_item));
            ShowItem();
        }

        private void ShowItem()
        {
            foreach (var (_, mark, _, item) in _itemLines)
            {
                mark.SetActive(item == _item);
            }

            var isChosen = _item >= 0;
            var stack = StackOf(_item);
            _itemText.text = !isChosen ? "Choose a thing from the list."
                : $"{ItemContent.Active.NameOf(_item)}: at most {MostOf(_item)}." + (stack > 1 ? $" One slot holds {stack}." : string.Empty);
            _amountControl.Show(_amount.ToString(CultureInfo.InvariantCulture));
            _amountControl.Enable(isChosen);
            Enable(_dropItem, isChosen);
        }

        // ------------------------------------------------------------------ zombies

        private void BuildRemoval(Transform on, float top)
        {
            const float left = Left + 950f, middle = left + 265f;
            Title(on, "Zombies", left, top - 18f, 26, Color.white);
            var metres = ChoiceButton(on, middle, top - 68f, 530f, RemoveChoices.Length, i => $"within {RemoveChoices[i]} m");
            Button(on, "Remove the zombies near me", middle, top - 126f, 530f, () => Ask("Remove zombies", new AdminRequest
            {
                Action = AdminAction.RemoveZombies, Metres = (byte)RemoveChoices[metres.Index],
            }));
            Words(on, left, top - 190f, 530f, 60f, 18, UiKit.Quiet).text =
                "They leave no body and no loot. Guards of missions stay. New zombies come later, as always.";
        }

        private void RefreshWorld()
        {
            if (_shownPage != WorldPage)
            {
                return;
            }

            foreach (var (setting, now, decides, _) in _worldLines)
            {
                Set(now, setting.Now);
                Set(decides, setting.Decides.Length > 0 ? $"{setting.Decides} {setting.Note}" : setting.Note);
            }
        }
    }
}
