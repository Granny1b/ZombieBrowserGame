using System;
using Game.Player;
using UnityEngine.UI;

namespace Game.UI
{
    /// <summary>
    /// A line to type in (<see cref="UiKit.Field"/>). While it has the focus WASD are letters
    /// (<see cref="PlayerInputSampler.SetTyping"/>). Give it the focus with <c>ActivateInputField</c>; it has it one frame later.
    /// Use it on a screen only: without one the other keys still reach the game.
    /// </summary>
    public sealed class UiTextField : InputField
    {
        /// <summary>Enter. The field lets go after this; <c>ActivateInputField</c> goes on. Early in the frame, see <see cref="GameScreens"/>.</summary>
        public event Action<string> Submitted;

        /// <summary>Escape. The text is what it was before.</summary>
        public event Action Cancelled;

        private bool _typing;
        private float _pixelsPerUnit;

        protected override void Awake()
        {
            base.Awake();
            onSubmit.AddListener(value => Submitted?.Invoke(value));
            onEndEdit.AddListener(_ => OnEnded());
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            SetTyping(false);
        }

        protected override void OnDestroy()
        {
            SetTyping(false);
            base.OnDestroy();
        }

        protected override void LateUpdate()
        {
            var was = isFocused;
            base.LateUpdate();
            if (!was && isFocused)
            {
                MoveTextEnd(false); // Unity selects the whole text, and the next key would replace it
            }

            SetTyping(isFocused);
            KeepCaretInPlace();
        }

        /// <summary>
        /// When the window changes size, Unity goes on with the places of the letters it measured before: in an empty line the caret
        /// then stands beside the field until something is typed.
        /// </summary>
        private void KeepCaretInPlace()
        {
            if (textComponent == null || textComponent.pixelsPerUnit == _pixelsPerUnit)
            {
                return;
            }

            _pixelsPerUnit = textComponent.pixelsPerUnit;
            textComponent.cachedTextGenerator.Invalidate();
            textComponent.SetVerticesDirty();
        }

        private void OnEnded()
        {
            SetTyping(false);
            if (wasCanceled)
            {
                Cancelled?.Invoke();
            }
        }

        internal void SetTyping(bool typing)
        {
            if (typing != _typing)
            {
                _typing = typing;
                PlayerInputSampler.SetTyping(this, typing);
            }
        }
    }
}
