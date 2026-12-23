using System;

namespace Game.Contracts.Servers
{
    /// <summary>Answer of <c>GET</c> <see cref="Api.ApiRoutes.Servers"/>: the servers that run now, in a fixed order.</summary>
    [Serializable]
    public class ServerListResponse
    {
        /// <summary>Empty when none runs.</summary>
        public ServerDto[] servers;
    }

    /// <summary>One game server as a player may see it. Never an address and never a player's name.</summary>
    [Serializable]
    public class ServerDto
    {
        /// <summary>What <see cref="Characters.JoinTicketRequest"/> and the path <c>/play/{id}</c> need.</summary>
        public string id;

        /// <summary>For people.</summary>
        public string name;

        /// <summary>The map it runs.</summary>
        public string mapId;

        /// <summary>Players in it now.</summary>
        public int players;

        /// <summary>Most players; 0 = not known.</summary>
        public int places;
    }
}
