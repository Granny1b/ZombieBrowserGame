using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Game.UI
{
    /// <summary>Something to use with F: a chest, somebody to talk to, another player.</summary>
    public interface IInteraction
    {
        /// <summary>Asked every frame while the player lives and no screen is open.</summary>
        /// <param name="prompt">The text on the screen, with the key: "[F]  Open the stash". The same string each time.</param>
        /// <param name="metres">How far away it is. The nearest one gets the key.</param>
        bool TryOffer(in HudFrame frame, out string prompt, out float metres);

        /// <summary>F was pressed while this one was offered. It may open a screen.</summary>
        void Press(in HudFrame frame);
    }

    /// <summary>
    /// Who gets the F key: what lies on the ground first (<see cref="LootPrompt.UsesKey"/>; where a mission's step is done only
    /// while the player looks at it, <see cref="LootPrompt.IsLookedAt"/>), then the nearest of these, then a
    /// mission. One that throws is logged once and not asked again.
    /// </summary>
    public static class Interactions
    {
        private static readonly List<IInteraction> All = new List<IInteraction>();

        public static void Register(IInteraction interaction) => All.Add(interaction);

        /// <summary>No longer asked: when its part is disposed or switched off.</summary>
        public static void Remove(IInteraction interaction) => All.Remove(interaction);

        /// <summary>Finds whose turn it is and gives it the key. Null: the key is free for what comes after.</summary>
        internal static IInteraction Update(bool keyIsTaken, in HudFrame frame, out string prompt)
        {
            var found = Find(keyIsTaken, frame, out prompt);
            var keyboard = Keyboard.current;
            if (found != null && frame.KeysAreFree && keyboard != null && keyboard.fKey.wasPressedThisFrame)
            {
                try
                {
                    found.Press(frame);
                }
                catch (Exception e)
                {
                    SwitchOff(found, e);
                }
            }

            return found;
        }

        internal static IInteraction Find(bool keyIsTaken, in HudFrame frame, out string prompt)
        {
            prompt = string.Empty;
            if (keyIsTaken || !frame.IsAlive)
            {
                return null;
            }

            IInteraction best = null;
            var nearest = float.MaxValue;
            for (var i = 0; i < All.Count; i++)
            {
                try
                {
                    if (All[i].TryOffer(frame, out var text, out var metres) && metres < nearest)
                    {
                        best = All[i];
                        nearest = metres;
                        prompt = text ?? string.Empty;
                    }
                }
                catch (Exception e)
                {
                    SwitchOff(All[i--], e);
                }
            }

            return best;
        }

        private static void SwitchOff(IInteraction interaction, Exception why)
        {
            All.Remove(interaction);
            Debug.LogError($"[HUD] {interaction.GetType().Name} is switched off: {why}");
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void Clear() => All.Clear();
    }
}
