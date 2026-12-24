using System.Collections.Generic;
using System.Globalization;
using Game.Net;
using Game.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Admin.UI
{
    /// <summary>
    /// The page "World" (ADR 044 W8): one block for each setting that a feature handed in at <see cref="WorldSettings"/>. It
    /// knows none of them.
    /// </summary>
    public sealed partial class AdminPanel
    {
        private const float WorldBlock = 330f; // the height of one; two fit

        private static readonly string[] PageNames = { "Players", "World" };

        private readonly List<GameObject> _pages = new List<GameObject>();
        private readonly List<GameObject> _pageMarks = new List<GameObject>();
        private readonly List<(IWorldSetting Setting, Text Now, Text Decides)> _worldLines = new List<(IWorldSetting, Text, Text)>();
        private int _shownPage;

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
        }

        private void BuildWorld(Transform on)
        {
            const float left = LeftX - 220f;
            if (WorldSettings.All.Count == 0)
            {
                Title(on, "This version of the game has nothing to change here.", left, 300f, 22, UiKit.Quiet);
            }

            for (var i = 0; i < WorldSettings.All.Count; i++)
            {
                var setting = WorldSettings.All[i];
                var top = 310f - i * WorldBlock;
                Title(on, setting.Name, left, top, 26, Color.white);
                var now = Title(on, string.Empty, left, top - 44f, 22, UiKit.Amber);
                var decides = Title(on, string.Empty, left, top - 76f, 19, UiKit.Quiet);
                _worldLines.Add((setting, now, decides));

                var y = top - 140f;
                var kind = ChoiceButton(on, left + 150f, y, 300f, setting.Choices.Count, at => setting.Choices[at]);
                var strength = ChoiceButton(on, left + 400f, y, 180f, AdminWords.Strengths.Length,
                    at => AdminWords.Strengths[at].ToString(CultureInfo.InvariantCulture) + " %");
                var span = ChoiceButton(on, left + 630f, y, 260f, AdminWords.Spans.Length, at => AdminWords.Spans[at].Name);
                var change = Button(on, "Change", left + 890f, y, 220f, () => Ask(setting.Name, new AdminRequest
                {
                    Action = AdminAction.World,
                    World = new WorldSettingRequest
                    {
                        Setting = setting.Id, Value = (ushort)kind.Index, Strength = AdminWords.Strengths[strength.Index],
                        Seconds = AdminWords.Spans[span.Index].Seconds,
                    },
                }));
                Enable(change, setting.Choices.Count > 0);
                Button(on, "Let the server decide", left + 1160f, y, 280f, () => Ask(setting.Name, new AdminRequest
                {
                    Action = AdminAction.World,
                    World = new WorldSettingRequest { Setting = setting.Id, Automatic = true, Seconds = AdminWords.Spans[span.Index].Seconds },
                }));
                Title(on, setting.Note, left, y - 52f, 19, UiKit.Quiet);
            }
        }

        private void RefreshWorld()
        {
            if (PageNames[_shownPage] != "World")
            {
                return;
            }

            foreach (var (setting, now, decides) in _worldLines)
            {
                Set(now, setting.Now);
                Set(decides, setting.Decides);
            }
        }
    }
}
