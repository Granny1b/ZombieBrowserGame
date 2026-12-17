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

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Directory = new PlayerDirectory();
            RunApi = null;
        }
    }
}
