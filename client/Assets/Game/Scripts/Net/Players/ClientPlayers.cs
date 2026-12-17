using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Net
{
    /// <summary>
    /// Client: the names of the other players and who plays together with this one, as the server tells them. The netcode
    /// adapter fills it. Main thread only.
    /// </summary>
    public static class ClientPlayers
    {
        private static readonly Dictionary<int, RosterEntry> Known = new Dictionary<int, RosterEntry>();

        /// <summary>Somebody came, went, or has another name, party or role.</summary>
        public static event Action Changed;

        /// <summary>For showing the admin panel only: the server checks the role itself on every request.</summary>
        public static PlayerRole LocalRole { get; private set; }

        /// <summary>The player's name; null = unknown.</summary>
        public static string NameOf(int clientId) => Known.TryGetValue(clientId, out var player) ? player.Name : null;

        /// <summary>It is in the same party as the local player. False for the local player itself.</summary>
        public static bool IsTogether(int clientId) =>
            Known.TryGetValue(clientId, out var player) && (player.Flags & RosterFlags.Together) != 0;

        /// <summary>The server's news.</summary>
        public static void Apply(List<RosterEntry> news)
        {
            foreach (var entry in news)
            {
                if (entry.IsGone)
                {
                    Known.Remove(entry.ClientId);
                }
                else
                {
                    Known[entry.ClientId] = entry;
                }
            }

            LocalRole = PlayerRole.Player;
            foreach (var player in Known.Values)
            {
                if ((player.Flags & RosterFlags.Admin) != 0)
                {
                    LocalRole = PlayerRole.Admin;
                }
            }

            Changed?.Invoke();
        }

        /// <summary>Another connection: the numbers mean other players there.</summary>
        public static void Clear()
        {
            if (Known.Count > 0)
            {
                Known.Clear();
                LocalRole = PlayerRole.Player;
                Changed?.Invoke();
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Known.Clear();
            LocalRole = PlayerRole.Player;
            Changed = null;
        }
    }
}
