using System;

namespace Game.Contracts.GameServer
{
    /// <summary>
    /// Body of <c>POST</c> <see cref="Api.ApiRoutes.GameServerStatus"/> (ADR 036): the server's own numbers since its last
    /// status. Numbers only: no name, no place in the world. Losing one does no harm, so it is never repeated.
    /// </summary>
    [Serializable]
    public class ServerStatusRequest
    {
        /// <summary>Players in the world.</summary>
        public int players;

        /// <summary>Most players; 0 = no limit.</summary>
        public int places;

        /// <summary>Zombies alive.</summary>
        public int zombies;

        /// <summary>Seconds these numbers cover.</summary>
        public float seconds;

        /// <summary>Ticks per second that were really run.</summary>
        public float ticksPerSecond;

        /// <summary>Work per tick in milliseconds: the middle one.</summary>
        public float tickP50Ms;

        /// <summary>The 99th of 100 ticks, in milliseconds.</summary>
        public float tickP99Ms;

        /// <summary>The longest tick, in milliseconds.</summary>
        public float tickMaxMs;

        /// <summary>Traffic from all clients.</summary>
        public float kilobytesInPerSecond;

        /// <summary>Traffic to all clients.</summary>
        public float kilobytesOutPerSecond;

        /// <summary>Memory of the process.</summary>
        public int memoryMb;

        /// <summary>Journal entries the API has not confirmed yet.</summary>
        public int journalWaiting;
    }
}
