using Game.Player;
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

        // While playing it is under the compass and its signs. The panel of a screen begins at 100: then it lies on the
        // compass and covers all of it (it ends at 76), so that no two texts are on each other. Three lines fit in both. Not
        // wider: the party's list ends at 368, and a 16:10 screen is 1728 wide.
        internal const float UnderCompass = 124f, OnCompass = 8f, CoversCompass = 72f;
        private const float Wide = 900f, Highest = 84f, Pad = 3f;
        private static readonly Color Back = new Color(0.05f, 0.05f, 0.05f, 0.85f), Solid = new Color(0.05f, 0.05f, 0.05f, 1f);
        private const int Order = 30; // the screens have 20 and 25, the menu 50

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Register() => HudParts.Register(() => new NewsHud(ClientNews.Local));

        private readonly ClientNews _news;
        private GameObject _root;
        private RectTransform _back;
        private Image _color;
        private Text _text;
        private (bool IsShown, float At, bool IsRestarting, bool IsForWeapons, int Seconds, bool IsOnScreen) _shown;

        public NewsHud(ClientNews news) => _news = news;

        public void Build(HudContext context)
        {
            var canvas = UiKit.Canvas("News", Order, context.Over);
            canvas.GetComponent<GraphicRaycaster>().enabled = false; // it takes no clicks away
            _color = HudBuilder.Img("Strip", canvas.transform, Back);
            _back = _color.rectTransform;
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
            var onScreen = PlayerInputSampler.ScreenOpen;
            var shown = (isRestarting || hasLine, hasLine ? _news.LineAt : -1f, isRestarting, _news.IsForWeapons, seconds, onScreen);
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
            var top = onScreen ? OnCompass : UnderCompass;
            _color.color = onScreen ? Solid : Back;
            UiKit.Place(_back, 0f, -top, Wide, Highest);
            UiKit.Place(_back, 0f, -top, Wide, Mathf.Clamp(_text.preferredHeight + 4f * Pad, onScreen ? CoversCompass : 0f, Highest));
        }

        public void Dispose()
        {
        }
    }
}
