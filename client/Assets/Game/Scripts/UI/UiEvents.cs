using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;

namespace Game.UI
{
    /// <summary>
    /// The only <see cref="EventSystem"/> of the game: buttons and text fields need it, and there must never be two. It is on
    /// while anybody needs it and off during play, where it would only cost time.
    /// </summary>
    public static class UiEvents
    {
        private static readonly HashSet<object> Users = new HashSet<object>();
        private static GameObject _events;

        internal static bool IsOn => _events != null && _events.activeSelf;

        /// <summary>
        /// True when buttons or fields are shown, false when they are gone (in <see cref="IGameScreen.OnClosed"/>, and when
        /// the owner is destroyed). Each owner speaks for itself only.
        /// </summary>
        public static void Need(object owner, bool needed)
        {
            if (!(needed ? Users.Add(owner) : Users.Remove(owner)))
            {
                return;
            }

            if (_events == null && needed)
            {
                Build();
            }

            if (_events != null)
            {
                _events.SetActive(Users.Count > 0);
            }
        }

        private static void Build()
        {
            _events = new GameObject("UiEvents");
            _events.SetActive(false);
            if (Application.isPlaying)
            {
                Object.DontDestroyOnLoad(_events);
            }

            _events.AddComponent<EventSystem>().sendNavigationEvents = false; // Space and Enter belong to the text fields
            _events.AddComponent<InputSystemUIInputModule>();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void Clear()
        {
            Users.Clear();
            _events = null;
        }
    }
}
