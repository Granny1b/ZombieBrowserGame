using System;
using UnityEngine;

namespace Game.Net
{
    /// <summary>Server: where features find who plays and the way to the API. Empty on a client.</summary>
    public static class PlayerServices
    {
        /// <summary>Who is in the world. Never null.</summary>
        public static PlayerDirectory Directory { get; private set; } = new PlayerDirectory();

        /// <summary>Calls to the API about this run; null on a server that saves nothing.</summary>
        public static IRunApi RunApi { get; set; }

        /// <summary>
        /// Asked last, when a client (its id, who it is) would be let in and before it stands in <see cref="Directory"/>:
        /// <see cref="JoinRefusal.None"/> lets it in (ADR 036). Empty: everybody gets in. One feature owns it.
        /// </summary>
        public static Func<int, PlayerIdentity, JoinRefusal> JoinGate { get; set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Directory = new PlayerDirectory();
            RunApi = null;
            JoinGate = null;
        }
    }
}
