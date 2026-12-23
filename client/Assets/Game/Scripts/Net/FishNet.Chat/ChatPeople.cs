using System;
using System.Collections.Generic;
using Game.Chat;

namespace Game.Net.FishNet.Chat
{
    /// <summary>Who can write and read, from the server's player directory.</summary>
    internal sealed class ChatPeople : IChatPeople
    {
        private readonly PlayerDirectory _players;

        public ChatPeople(PlayerDirectory players) => _players = players;

        public bool TryGetWriter(int clientId, out Guid account, out bool muted)
        {
            if (!_players.TryGetClient(clientId, out var player))
            {
                account = default;
                muted = false;
                return false;
            }

            account = player.Account;
            muted = player.Standing.MutedUntilUtc > DateTime.UtcNow;
            return true;
        }

        public bool HasParty(int clientId) =>
            _players.TryGetClient(clientId, out var player) && player.Standing.Party != Guid.Empty;

        public bool AreTogether(int clientId, int otherClientId) =>
            _players.TryGetClient(clientId, out var player) && _players.TryGetClient(otherClientId, out var other) &&
            _players.AreTogether(player, other);

        /// <summary>
        /// Never with an admin: a block must not hide insults from the one who looks after the chat, nor an admin's words from
        /// a player, and neither would know. Trade questions ask the directory, where a block counts for admins too.
        /// </summary>
        public bool AreApart(int clientId, int otherClientId) =>
            _players.TryGetClient(clientId, out var player) && _players.TryGetClient(otherClientId, out var other) &&
            player.Standing.Role != PlayerRole.Admin && other.Standing.Role != PlayerRole.Admin && _players.AreApart(player, other);

        public bool TryGetPlace(int clientId, out ChatPlace place)
        {
            if (!_players.TryGetClient(clientId, out var player) || player.EntityId < 0 ||
                !FishNetPredictedMotor.TryGetSpawned(player.EntityId, out var motor) || !motor.IsSpawned ||
                motor.Combat == null || motor.Combat.ServerDead)
            {
                place = default;
                return false;
            }

            var feet = motor.State.Position;
            place = new ChatPlace { X = feet.x, Y = feet.y, Z = feet.z };
            return true;
        }

        public void AddReaders(List<int> clientIds)
        {
            var all = _players.All;
            for (var i = 0; i < all.Count; i++)
            {
                if (all[i].ClientId >= 0)
                {
                    clientIds.Add(all[i].ClientId);
                }
            }
        }
    }
}
