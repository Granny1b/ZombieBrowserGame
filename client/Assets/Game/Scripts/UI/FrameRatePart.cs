using Game.Core;
using UnityEngine;
using UnityEngine.UI;
using static Game.UI.HudBuilder;

namespace Game.UI
{
    /// <summary>The frame rate in a corner of the HUD, for who switched it on in the settings (ADR 035).</summary>
    public sealed class FrameRatePart : IHudPart
    {
        private const float Seconds = 0.5f;

        private Text _text;
        private int _frames;
        private float _since;
        private int _shown = -1;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Register() => HudParts.Register(() => new FrameRatePart());

        public void Build(HudContext context)
        {
            _text = Label("Frame rate", context.Under, 18, TextAnchor.UpperLeft, UiKit.Quiet, context.Font);
            var rect = _text.rectTransform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(12f, -8f);
            _text.gameObject.SetActive(false);
        }

        public void Update(in HudFrame frame)
        {
            var isOn = GameSettings.Active.showFrameRate;
            if (_text.gameObject.activeSelf != isOn)
            {
                _text.gameObject.SetActive(isOn);
                (_frames, _since, _shown) = (0, frame.Now, -1);
                _text.text = string.Empty;
            }

            if (!isOn || ++_frames < 2 || frame.Now - _since < Seconds)
            {
                return;
            }

            var rate = Mathf.RoundToInt(_frames / (frame.Now - _since));
            (_frames, _since) = (0, frame.Now);
            if (rate != _shown)
            {
                _shown = rate;
                _text.text = rate + " pictures a second";
            }
        }

        public void Dispose()
        {
        }
    }
}
