using Game.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Admin.UI
{
    /// <summary>
    /// What the server tells everybody (ADR 045): an admin's line, and the countdown to a restart. A strip at the top, over
    /// every screen of the game, because it matters most to who is busy with one. Every player has it.
    /// </summary>
    public sealed class NewsHud : IHudPart
    {
        internal const float LineSeconds = 12f;

        // Between the compass and the highest panel: three lines fit there.
        private const float Top = 50f, Wide = 1240f, Highest = 66f, Pad = 3f;
        private const int Order = 30; // the screens have 20 and 25, the menu 50

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Register() => HudParts.Register(() => new NewsHud(ClientNews.Local));

        private readonly ClientNews _news;
        private GameObject _root;
        private RectTransform _back;
        private Text _text;
        private (bool IsShown, float At, bool IsRestarting, bool IsForWeapons, int Seconds) _shown;

        public NewsHud(ClientNews news) => _news = news;

        public void Build(HudContext context)
        {
            var canvas = UiKit.Canvas("News", Order, context.Over);
            canvas.GetComponent<GraphicRaycaster>().enabled = false; // it takes no clicks away
            var back = HudBuilder.Img("Strip", canvas.transform, new Color(0.05f, 0.05f, 0.05f, 0.85f));
            _back = back.rectTransform;
            _back.anchorMin = _back.anchorMax = _back.pivot = new Vector2(0.5f, 1f);
            _text = HudBuilder.Label("Text", _back, 20, TextAnchor.MiddleCenter, UiKit.Amber, context.Font); // without rich text: a person wrote it
            HudBuilder.Stretch(_text.rectTransform, Pad);
            _text.horizontalOverflow = HorizontalWrapMode.Wrap;
            _text.verticalOverflow = VerticalWrapMode.Truncate;
            (_text.resizeTextForBestFit, _text.resizeTextMinSize, _text.resizeTextMaxSize) = (true, 10, 20);
            _root = canvas.gameObject;
            _root.SetActive(false);
        }

        public void Update(in HudFrame frame)
        {
            var isRestarting = _news.TryGetRestart(frame.Now, out var seconds);
            var hasLine = _news.Line.Kind != ServerNewsKind.None && frame.Now - _news.LineAt < LineSeconds;
            var shown = (isRestarting || hasLine, hasLine ? _news.LineAt : -1f, isRestarting, _news.IsForWeapons, seconds);
            if (shown.Equals(_shown))
            {
                return;
            }

            _shown = shown;
            _root.SetActive(isRestarting || hasLine);
            if (!isRestarting && !hasLine)
            {
                return;
            }

            var line = hasLine ? AdminWords.Of(_news.Line) : string.Empty;
            _text.text = !isRestarting ? line : AdminWords.Restart(seconds, _news.IsForWeapons) + (hasLine ? "\n" + line : string.Empty);
            UiKit.Place(_back, 0f, -Top, Wide, Highest);
            UiKit.Place(_back, 0f, -Top, Wide, Mathf.Min(Highest, _text.preferredHeight + 4f * Pad));
        }

        public void Dispose()
        {
        }
    }
}
