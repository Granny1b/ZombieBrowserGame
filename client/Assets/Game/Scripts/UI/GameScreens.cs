using System;
using Game.Player;
using UnityEngine;

namespace Game.UI
{
    /// <summary>A screen over the running game that needs the mouse: the inventory, the map, the chat line.</summary>
    public interface IGameScreen
    {
        /// <summary>It is closed now: by itself, by another screen, or because the player died. Hide it; open nothing.</summary>
        void OnClosed();

        /// <summary>True: the HUD does not close it when the player is dead, only when it is out of the game.</summary>
        bool StaysWhenDead => false;
    }

    /// <summary>
    /// The one screen that is open over the game. The menu is not one of them: it has the player outside the game.
    /// Open and close only in <see cref="IHudPart.Update"/> (or <see cref="IInteraction.Press"/>): that is late in the frame,
    /// so the pause menu and the input have seen the screen still open and leave its Escape alone. A click on a button comes
    /// earlier: keep it until then. A screen closes itself on Escape, unless
    /// <see cref="PlayerInputSampler.TypedThisFrame"/> (that Escape was for the text), and the HUD closes it when the player
    /// is dead or gone.
    /// </summary>
    public static class GameScreens
    {
        private static readonly object Pointer = new object(); // what the input knows them all by

        public static IGameScreen Current { get; private set; }

        /// <summary>Closes the other one and frees the mouse.</summary>
        public static void Open(IGameScreen screen)
        {
            if (screen == null || ReferenceEquals(Current, screen))
            {
                return;
            }

            var before = Current;
            Current = screen;
            PlayerInputSampler.SetScreen(Pointer, true);
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            Tell(before);
        }

        /// <summary>Nothing happens when it is not the one that is open.</summary>
        /// <param name="capture">
        /// The mouse goes back to the game. Only when a key or button was pressed for it: a browser captures the mouse at the
        /// next key or button event, so the key coming up is that event. False leaves the mouse free until the player clicks,
        /// and the pause menu takes that for the player letting go. So better do not close by yourself: say what happened.
        /// </param>
        public static void Close(IGameScreen screen, bool capture)
        {
            if (screen == null || !ReferenceEquals(Current, screen))
            {
                return;
            }

            Current = null;
            PlayerInputSampler.SetScreen(Pointer, false);
            Tell(screen);
            if (capture && !PlayerInputSampler.ScreenOpen) // the menu may be open by now
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }
        }

        // What goes wrong in a screen that closes must not stop the one that opens.
        private static void Tell(IGameScreen closed)
        {
            try
            {
                closed?.OnClosed();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void Clear() => Current = null;
    }
}
