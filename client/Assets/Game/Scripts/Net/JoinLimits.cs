using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;

namespace Game.Net
{
    /// <summary>Server: is there a place for this player (ADR 036)?</summary>
    public static class PlayerCap
    {
        /// <summary>
        /// Asked right before a player stands in the directory, so whoever is still joining is not counted. A body whose player
        /// has left keeps its place until it is gone, and that player, or its other window, always gets it back. Admins get in.
        /// </summary>
        public static JoinRefusal Ask(PlayerDirectory players, in PlayerIdentity who, int maxPlayers) =>
            maxPlayers <= 0 || players.All.Count < maxPlayers || who.Standing.Role == PlayerRole.Admin ||
            players.TryGetCharacter(who.Character, out _)
                ? JoinRefusal.None
                : JoinRefusal.ServerFull;
    }

    /// <summary>
    /// Server: how many connections every public address has, also those that have not joined yet (ADR 036). A private address
    /// has no limit: it is our own proxy, a container or this machine, behind which there can be anybody.
    /// </summary>
    public sealed class AddressLimit
    {
        private readonly Dictionary<int, string> _keyOf = new Dictionary<int, string>();
        private readonly Dictionary<string, int> _connections = new Dictionary<string, int>();
        private readonly int _max;

        public AddressLimit(int max) => _max = max;

        /// <summary>A client connected. False = one too many from there; it is counted until <see cref="Remove"/> all the same.</summary>
        public bool Add(int clientId, string address)
        {
            Remove(clientId);
            var key = KeyOf(address);
            if (_max <= 0 || key == null)
            {
                return true;
            }

            _connections.TryGetValue(key, out var count);
            _connections[key] = count + 1;
            _keyOf[clientId] = key;
            return count < _max;
        }

        public void Remove(int clientId)
        {
            if (!_keyOf.TryGetValue(clientId, out var key))
            {
                return;
            }

            _keyOf.Remove(clientId);
            if (--_connections[key] <= 0)
            {
                _connections.Remove(key);
            }
        }

        public void Clear()
        {
            _keyOf.Clear();
            _connections.Clear();
        }

        /// <summary>Null = no limit for it. An IPv6 client can use every address of its /64, so that is one key.</summary>
        public static string KeyOf(string address)
        {
            if (!IPAddress.TryParse(address ?? string.Empty, out var ip))
            {
                return null;
            }

            if (ip.IsIPv4MappedToIPv6)
            {
                ip = ip.MapToIPv4();
            }

            var b = ip.GetAddressBytes();
            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                var isPrivate = IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || (b[0] & 0xFE) == 0xFC;
                return isPrivate ? null : BitConverter.ToString(b, 0, 8);
            }

            return IPAddress.IsLoopback(ip) || b[0] == 10 || b[0] == 172 && b[1] >= 16 && b[1] <= 31 || b[0] == 192 && b[1] == 168
                ? null
                : ip.ToString();
        }
    }
}
