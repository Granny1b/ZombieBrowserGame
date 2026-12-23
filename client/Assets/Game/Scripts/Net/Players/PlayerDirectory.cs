using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Net
{
    /// <summary>What an account may do. The API keeps it; nobody can change it from the game.</summary>
    public enum PlayerRole : byte
    {
        Player = 0,
        Admin = 1,
    }

    /// <summary>What the API says about a player while it plays. It can change at any moment.</summary>
    public struct PlayerStanding : IEquatable<PlayerStanding>
    {
        public PlayerRole Role;

        /// <summary>Empty = in no party.</summary>
        public Guid Party;

        /// <summary>In the past = not muted.</summary>
        public DateTime MutedUntilUtc;

        /// <summary>In the past = not banned.</summary>
        public DateTime BannedUntilUtc;

        /// <summary>Characters here that it blocked or that blocked it (ADR 042); null = none. Never written to.</summary>
        public Guid[] ApartFrom;

        /// <summary>The list by what is in it: every answer of the API brings a new one.</summary>
        public bool Equals(PlayerStanding other) =>
            Role == other.Role && Party == other.Party && MutedUntilUtc == other.MutedUntilUtc && BannedUntilUtc == other.BannedUntilUtc &&
            HasAll(ApartFrom, other.ApartFrom) && HasAll(other.ApartFrom, ApartFrom);

        internal bool IsApartFrom(Guid character) => ApartFrom != null && Array.IndexOf(ApartFrom, character) >= 0;

        private static bool HasAll(Guid[] these, Guid[] of)
        {
            if (these == null || these == of)
            {
                return true;
            }

            foreach (var one in these)
            {
                if (of == null || Array.IndexOf(of, one) < 0)
                {
                    return false;
                }
            }

            return true;
        }

        public override bool Equals(object obj) => obj is PlayerStanding other && Equals(other);

        /// <summary>Without the list: equal ones may have it in another order.</summary>
        public override int GetHashCode() => HashCode.Combine(Role, Party, MutedUntilUtc, BannedUntilUtc);
    }

    /// <summary>Who a client turned out to be when the server let it in.</summary>
    public readonly struct PlayerIdentity
    {
        public readonly Guid Account;
        public readonly Guid Character;
        public readonly string Name;
        public readonly PlayerStanding Standing;

        public PlayerIdentity(Guid account, Guid character, string name, in PlayerStanding standing)
        {
            Account = account;
            Character = character;
            Name = name ?? string.Empty;
            Standing = standing;
        }
    }

    /// <summary>
    /// One character that somebody plays, or whose body still stands in the world. Keep your own state by
    /// <see cref="Character"/> or <see cref="Account"/>: the client id and the entity id change, and are used again by others.
    /// </summary>
    public sealed class PlayerRecord
    {
        internal PlayerRecord()
        {
        }

        /// <summary>Who plays it now; -1 = its client has gone, the body is still there.</summary>
        public int ClientId { get; internal set; } = -1;

        /// <summary>The client id the others know it by: stays when its client has gone.</summary>
        public int LastClientId { get; internal set; } = -1;

        /// <summary>Its player object, alive or dead; -1 = none right now. Every life has another one.</summary>
        public int EntityId { get; internal set; } = -1;

        public Guid Account { get; internal set; }

        public Guid Character { get; internal set; }

        public string Name { get; internal set; } = string.Empty;

        public PlayerStanding Standing { get; internal set; }

        /// <summary><see cref="PlayerDirectory.Joins"/> when its player last came in.</summary>
        internal int JoinNo { get; set; }
    }

    /// <summary>
    /// Server: who is in the world. A record lives until both its client and its body are gone, so a player that comes back
    /// in time, or takes its character over from another window, keeps the same one. Main thread only.
    /// </summary>
    public sealed class PlayerDirectory
    {
        private readonly List<PlayerRecord> _all = new List<PlayerRecord>();
        private readonly Dictionary<int, PlayerRecord> _byClient = new Dictionary<int, PlayerRecord>();
        private readonly Dictionary<int, PlayerRecord> _byEntity = new Dictionary<int, PlayerRecord>();
        private readonly Dictionary<Guid, PlayerRecord> _byCharacter = new Dictionary<Guid, PlayerRecord>();

        public IReadOnlyList<PlayerRecord> All => _all;

        /// <summary>How often somebody came in so far.</summary>
        public int Joins { get; private set; }

        /// <summary>A client plays this character from now on: a new record, or one whose player came back.</summary>
        public event Action<PlayerRecord> Joined;

        /// <summary>Its standing is another one, or its client has gone while the body stays. Not raised for bodies.</summary>
        public event Action<PlayerRecord> Changed;

        /// <summary>Client and body are gone: the record is not in the directory any more.</summary>
        public event Action<PlayerRecord> Gone;

        public bool TryGetClient(int clientId, out PlayerRecord player) => _byClient.TryGetValue(clientId, out player);

        public bool TryGetEntity(int entityId, out PlayerRecord player) => _byEntity.TryGetValue(entityId, out player);

        public bool TryGetCharacter(Guid character, out PlayerRecord player) => _byCharacter.TryGetValue(character, out player);

        /// <summary>Two different players in the same party.</summary>
        public bool AreTogether(PlayerRecord a, PlayerRecord b) =>
            a != null && b != null && a != b && a.Standing.Party != Guid.Empty && a.Standing.Party == b.Standing.Party;

        /// <summary>
        /// One of these two has blocked the other (ADR 042): they do not read each other in the open chat and are not asked to
        /// trade. One list is enough: that of somebody who is already here learns of a new player only a moment later.
        /// </summary>
        public bool AreApart(PlayerRecord a, PlayerRecord b) =>
            a != null && b != null && a != b && (a.Standing.IsApartFrom(b.Character) || b.Standing.IsApartFrom(a.Character));

        /// <summary>The server lets this client in.</summary>
        public void Join(int clientId, in PlayerIdentity who)
        {
            ClientLeft(clientId); // whoever had this number before: nothing of it may be inherited
            if (!_byCharacter.TryGetValue(who.Character, out var player))
            {
                player = new PlayerRecord { Character = who.Character };
                _byCharacter.Add(who.Character, player);
                _all.Add(player);
            }
            else if (player.ClientId >= 0)
            {
                _byClient.Remove(player.ClientId); // taken over: the old client's end comes later and means nothing then
            }

            player.ClientId = player.LastClientId = clientId;
            player.Account = who.Account;
            player.Name = who.Name ?? string.Empty;
            player.Standing = who.Standing;
            player.JoinNo = ++Joins;
            _byClient.Add(clientId, player);
            Raise(Joined, player);
        }

        /// <summary>The connection has ended. A client that never got in, or lost its character to another one, is unknown here.</summary>
        public void ClientLeft(int clientId)
        {
            if (!_byClient.Remove(clientId, out var player))
            {
                return;
            }

            player.ClientId = -1;
            if (player.EntityId < 0)
            {
                End(player);
            }
            else
            {
                Raise(Changed, player);
            }
        }

        /// <summary>This client's character has a new player object.</summary>
        public void SetBody(int entityId, int clientId)
        {
            if (!_byClient.TryGetValue(clientId, out var player))
            {
                return;
            }

            if (_byEntity.TryGetValue(entityId, out var other) && other != player)
            {
                BodyGone(entityId); // ids are used again
            }

            if (player.EntityId >= 0)
            {
                _byEntity.Remove(player.EntityId);
            }

            player.EntityId = entityId;
            _byEntity[entityId] = player;
        }

        /// <summary>The player object was despawned.</summary>
        public void BodyGone(int entityId)
        {
            if (!_byEntity.Remove(entityId, out var player))
            {
                return;
            }

            player.EntityId = -1;
            if (player.ClientId < 0)
            {
                End(player);
            }
        }

        /// <summary>The API's newest word. Nothing happens when it is the same, or when this character is not here.</summary>
        /// <param name="asOfJoin">
        /// <see cref="Joins"/> when the API was asked: who came in after that brought a newer word along.
        /// </param>
        public void SetStanding(Guid character, in PlayerStanding standing, int asOfJoin = int.MaxValue)
        {
            if (_byCharacter.TryGetValue(character, out var player) && player.JoinNo <= asOfJoin && !player.Standing.Equals(standing))
            {
                player.Standing = standing;
                Raise(Changed, player);
            }
        }

        /// <summary>The server has stopped: everybody is gone.</summary>
        public void Clear()
        {
            _byClient.Clear();
            _byEntity.Clear();
            while (_all.Count > 0)
            {
                var player = _all[_all.Count - 1];
                player.ClientId = player.EntityId = -1;
                End(player);
            }
        }

        private void End(PlayerRecord player)
        {
            _all.Remove(player);
            _byCharacter.Remove(player.Character);
            Raise(Gone, player);
        }

        /// <summary>
        /// These come in the middle of a join or a lost connection: a mistake in one feature must reach neither those nor the
        /// other features.
        /// </summary>
        private static void Raise(Action<PlayerRecord> handlers, PlayerRecord player)
        {
            if (handlers == null)
            {
                return;
            }

            foreach (var handler in handlers.GetInvocationList())
            {
                try
                {
                    ((Action<PlayerRecord>)handler)(player);
                }
                catch (Exception wrong)
                {
                    Debug.LogException(wrong);
                }
            }
        }
    }
}
