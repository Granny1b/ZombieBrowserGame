using System;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.Utilities;

namespace Game.Trade.UI
{
    /// <summary>
    /// The Input System names keys by their place on a US keyboard: its Y key is labelled Z on a German one. A key that a text
    /// names by its letter is looked up by its label instead. A browser build does not know the labels (Unity does not ask the
    /// browser for them) and gets the place, so such a text also names a key that is the same everywhere.
    /// </summary>
    public static class LetterKeys
    {
        /// <summary>The key with that label, else <paramref name="place"/>.</summary>
        public static KeyControl Find(ReadOnlyArray<KeyControl> keys, string letter, KeyControl place)
        {
            for (var i = 0; i < keys.Count; i++)
            {
                if (keys[i] != null && string.Equals(keys[i].displayName, letter, StringComparison.OrdinalIgnoreCase))
                {
                    return keys[i];
                }
            }

            return place;
        }
    }
}
