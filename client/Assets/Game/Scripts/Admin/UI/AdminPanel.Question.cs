using System;
using Game.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Admin.UI
{
    /// <summary>One more question before what touches everybody. It says what happens and lies over the whole panel.</summary>
    public sealed partial class AdminPanel
    {
        private GameObject _question;
        private Text _questionText, _yesText;
        private Action _yes;
        private float _yesFrom;

        private bool IsAsking => _question != null && _question.activeSelf;

        private void BuildQuestion(Transform on)
        {
            var shade = HudBuilder.Img("Question", on, new Color(0f, 0f, 0f, 0.8f));
            shade.raycastTarget = true; // nothing behind it can be clicked
            UiKit.Place(shade.rectTransform, 0f, 0f, Wide, High);
            _question = shade.gameObject;
            var card = HudBuilder.Img("Card", shade.transform, UiKit.Plain).rectTransform;
            UiKit.Place(card, 0f, 0f, 1000f, 520f);
            _questionText = Words(card, -460f, 40f, 920f, 390f, 23, Color.white);
            var yes = UiKit.Button("Yes", card, UiKit.Main, _context.Font, () =>
            {
                if (_now < _yesFrom)
                {
                    return; // a double click is no second thought
                }

                var act = _yes;
                HideQuestion();
                act?.Invoke();
            });
            UiKit.Place((RectTransform)yes.transform, -240f, -210f, 440f, 54f);
            _yesText = TextOf(yes);
            UiKit.Place((RectTransform)UiKit.Button("No, leave it", card, UiKit.Raised, _context.Font, HideQuestion).transform, 240f, -210f, 440f, 54f);
            _question.SetActive(false);
        }

        private void AskFirst(string question, string yes, Action act)
        {
            NotSure();
            (_questionText.text, _yesText.text, _yes, _yesFrom) = (question, yes, act, _now + ThinkSeconds);
            _question.SetActive(true);
        }

        private void HideQuestion()
        {
            _yes = null;
            if (_question != null)
            {
                _question.SetActive(false);
            }
        }
    }
}
