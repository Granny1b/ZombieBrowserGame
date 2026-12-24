using System;
using System.Collections.Generic;
using Game.Inventory;
using Game.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Admin.UI
{
    /// <summary>What the chosen player carries (ADR 045 D8), over the right half of the page "Players". Only to look at.</summary>
    public sealed partial class AdminPanel
    {
        private const float BagPitch = 46f;

        private sealed class BagLine
        {
            public GameObject Root;
            public Image Icon;
            public Text Name, Place, About;
        }

        private readonly List<BagLine> _bagLines = new List<BagLine>();
        private GameObject _bagRoot;
        private RectTransform _bagList;
        private Text _bagTitle, _bagEmpty;

        private void BuildBag(Transform on)
        {
            var card = HudBuilder.Img("Bag", on, UiKit.Panel);
            card.color = new Color(UiKit.Panel.r, UiKit.Panel.g, UiKit.Panel.b, 1f); // the buttons behind it must not shine through
            card.raycastTarget = true;
            const float width = 970f, left = -width * 0.5f;
            UiKit.Place(card.rectTransform, RightX, -5f, width, 744f);
            _bagRoot = card.gameObject;
            _bagTitle = Words(card.transform, left + 15f, 340f, 500f, 40f, 24, Color.white, TextAnchor.MiddleLeft);
            Button(card.transform, "Look again", 155f, 340f, 180f, AskBag);
            Button(card.transform, "Close the list", 360f, 340f, 210f, HideBag);
            _bagList = ScrollAt("Bag list", card.transform, left + 15f, 300f, width - 30f, 660f, BagPitch);
            _bagEmpty = Words(_bagList.parent, left + 35f, 290f, 700f, 40f, 20, UiKit.Quiet, TextAnchor.MiddleLeft);
            _bagEmpty.text = "Nothing at all.";
            _bagRoot.SetActive(false);
        }

        private void AskBag() => AskAbout(AdminAction.Bag, "Look at what is carried by");

        private void HideBag()
        {
            if (_bagRoot != null)
            {
                _bagRoot.SetActive(false);
            }
        }

        /// <summary>As it was when the server answered. It does not follow the player: look again.</summary>
        private void ShowBag()
        {
            var (bag, content) = (_admin.Bag, ItemContent.Active);
            if (_bagRoot == null || bag == null || content == null || bag.Of != _chosen || !TryGetChosen(out var who))
            {
                return; // somebody else was chosen meanwhile
            }

            _bagTitle.text = $"What {who.Name} carries";
            _bagEmpty.gameObject.SetActive(bag.Items.Count == 0);
            for (var i = _bagLines.Count; i < bag.Items.Count; i++)
            {
                _bagLines.Add(NewBagLine(i));
            }

            for (var i = 0; i < _bagLines.Count; i++)
            {
                var line = _bagLines[i];
                line.Root.SetActive(i < bag.Items.Count);
                if (i >= bag.Items.Count)
                {
                    continue;
                }

                var item = bag.Items[i];
                var icon = content.Definition(item.Item) is { } definition ? _context.Icon?.Invoke(definition.IconId) : null;
                (line.Icon.sprite, line.Icon.enabled) = (icon, icon != null);
                line.Place.text = AdminWords.PlaceOf(item);
                line.Name.text = content.NameOf(item.Item) + (item.Amount > 1 ? $" x {item.Amount}" : string.Empty);
                line.About.text = AdminWords.About(item, content);
            }

            UiKit.SetListHeight(_bagList, bag.Items.Count * BagPitch);
            _bagRoot.SetActive(true);
        }

        private BagLine NewBagLine(int index)
        {
            var back = Line(_bagList, index, BagPitch, BagPitch - 4f);
            var left = -back.rectTransform.sizeDelta.x * 0.5f;
            var icon = HudBuilder.Img("Icon", back.transform, Color.white);
            icon.preserveAspect = true;
            UiKit.Place(icon.rectTransform, left + 165f, 0f, 70f, 38f);
            return new BagLine
            {
                Root = back.gameObject, Icon = icon,
                Place = Words(back.transform, left + 12f, 0f, 112f, 36f, 18, UiKit.Quiet, TextAnchor.MiddleLeft),
                Name = Words(back.transform, left + 210f, 0f, 290f, 36f, 20, Color.white, TextAnchor.MiddleLeft),
                About = Words(back.transform, left + 510f, 0f, 405f, 38f, 17, UiKit.Quiet, TextAnchor.MiddleLeft),
            };
        }
    }
}
