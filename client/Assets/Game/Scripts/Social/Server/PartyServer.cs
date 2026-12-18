using System;
using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Social.Server
{
    /// <summary>
    /// Who cannot hurt whom because of a party, and what the members hear about each other (ADR 019 G5, G6, G8). Parties are of
    /// accounts, so everything is kept by account, for as long as the server runs: whoever leaves the party in the menu and
    /// comes back as an enemy is still known.
    /// </summary>
    public sealed class PartyServer : IPartyServer
    {
        /// <summary>So long two who are not in the same party any more still cannot hurt each other.</summary>
        public const int SplitTicks = 10 * NetworkTimings.ServerTickRate;

        /// <summary>So long after a fight two who joined the same party can still hurt each other.</summary>
        public const int FightTicks = 10 * NetworkTimings.ServerTickRate;

        /// <summary>Two who parted are forgotten after an hour without both of them in the game.</summary>
        private const int ForgetTicks = 3600 * NetworkTimings.ServerTickRate;

        private sealed class Pair
        {
            /// <summary>The tick of the split.</summary>
            public uint Parted;

            /// <summary>Ticks of protection left after a split. They only run while both play.</summary>
            public int SplitLeft;

            /// <summary>The last tick in which one of them hurt the other.</summary>
            public uint LastHit;

            public bool HasFought;

            /// <summary>Together, but not protected before this tick: they fought when they came together.</summary>
            public uint OpenUntil;

            public bool IsOpen;
        }

        private readonly Dictionary<Guid, Guid> _party = new Dictionary<Guid, Guid>(); // account -> what its party was last

        // Who was in a party together, as far as this server has seen: numbered, because it can all be in one tick.
        private readonly Dictionary<Guid, int> _since = new Dictionary<Guid, int>(); // account -> when it came into that party
        private readonly Dictionary<Guid, int> _gone = new Dictionary<Guid, int>(); // account -> when it left the game

        private readonly Dictionary<(Guid, Guid), Pair> _pairs = new Dictionary<(Guid, Guid), Pair>();
        private readonly List<(Guid, Guid)> _over = new List<(Guid, Guid)>();
        private readonly Dictionary<Guid, PlayerRecord> _playing = new Dictionary<Guid, PlayerRecord>();
        private readonly HashSet<int> _told = new HashSet<int>(); // clients whose list is not empty
        private PlayerDirectory _players;
        private uint _tick;
        private int _number;

        public void Begin(PlayerDirectory players)
        {
            End();
            _players = players;
            _players.Joined += OnJoined;
            _players.Changed += OnChanged;
            _players.Gone += OnGone;
            foreach (var player in _players.All)
            {
                Follow(player);
            }
        }

        public void End()
        {
            if (_players != null)
            {
                _players.Joined -= OnJoined;
                _players.Changed -= OnChanged;
                _players.Gone -= OnGone;
                _players = null;
            }

            _party.Clear();
            _since.Clear();
            _gone.Clear();
            _pairs.Clear();
            _playing.Clear();
            _told.Clear();
        }

        private static (Guid, Guid) Key(Guid a, Guid b) => a.CompareTo(b) < 0 ? (a, b) : (b, a);

        private Pair Of(Guid a, Guid b)
        {
            var key = Key(a, b);
            if (!_pairs.TryGetValue(key, out var pair))
            {
                _pairs.Add(key, pair = new Pair());
            }

            return pair;
        }

        // ------------------------------------------------------------------ who comes together, who parts

        private void OnJoined(PlayerRecord player)
        {
            _told.Remove(player.ClientId); // the number may have been somebody else's
            Follow(player);
        }

        private void OnChanged(PlayerRecord player) => Follow(player);

        private void OnGone(PlayerRecord player)
        {
            foreach (var other in _players.All)
            {
                if (other != player && other.Account == player.Account)
                {
                    return; // the same person plays on with another character
                }
            }

            _gone[player.Account] = ++_number;
        }

        private void Follow(PlayerRecord player)
        {
            var account = player.Account;
            _party.TryGetValue(account, out var before);
            _since.TryGetValue(account, out var since);
            var seen = LastSeen(account);
            _gone.Remove(account);
            var party = player.Standing.Party;
            if (before == party)
            {
                return;
            }

            _party[account] = party;
            _since[account] = ++_number;
            foreach (var other in _party)
            {
                if (other.Key == account || other.Value == Guid.Empty)
                {
                    continue;
                }

                if (other.Value == before)
                {
                    if (since < LastSeen(other.Key) && _since[other.Key] < seen) // else one came when the other had gone
                    {
                        Part(Of(account, other.Key));
                    }
                }
                else if (other.Value == party)
                {
                    Meet(Key(account, other.Key));
                }
            }
        }

        private int LastSeen(Guid account) => _gone.TryGetValue(account, out var number) ? number : int.MaxValue;

        private void Part(Pair pair)
        {
            pair.Parted = _tick;
            // Who came into the party in the middle of a fight gets nothing out of going again.
            pair.SplitLeft = pair.IsOpen && IsBefore(_tick, pair.OpenUntil) ? 0 : SplitTicks;
            pair.IsOpen = false;
        }

        private void Meet((Guid, Guid) key)
        {
            if (!_pairs.TryGetValue(key, out var pair))
            {
                return;
            }

            pair.SplitLeft = 0;
            pair.OpenUntil = pair.LastHit + FightTicks;
            pair.IsOpen = pair.HasFought && IsBefore(_tick, pair.OpenUntil);
        }

        private static bool IsBefore(uint tick, uint other) => (int)(tick - other) < 0;

        public void Tick(uint tick)
        {
            _tick = tick;
            if (_pairs.Count == 0)
            {
                return;
            }

            _playing.Clear();
            var all = _players.All;
            for (var i = 0; i < all.Count; i++)
            {
                if (all[i].ClientId >= 0 && all[i].EntityId >= 0)
                {
                    _playing[all[i].Account] = all[i];
                }
            }

            foreach (var entry in _pairs)
            {
                var pair = entry.Value;
                if (pair.SplitLeft > 0 && _playing.ContainsKey(entry.Key.Item1) && _playing.ContainsKey(entry.Key.Item2))
                {
                    pair.SplitLeft--;
                }
                else if (pair.SplitLeft > 0 && tick - pair.Parted > ForgetTicks)
                {
                    pair.SplitLeft = 0;
                }

                pair.HasFought &= IsBefore(tick, pair.LastHit + FightTicks);
                pair.IsOpen &= IsBefore(tick, pair.OpenUntil);
                if (pair.SplitLeft == 0 && !pair.HasFought && !pair.IsOpen)
                {
                    _over.Add(entry.Key);
                }
            }

            foreach (var key in _over)
            {
                _pairs.Remove(key);
            }

            _over.Clear();
        }

        // ------------------------------------------------------------------ hits

        public bool Allows(in ShotHit hit)
        {
            if (hit.Kind == ShotKind.Survival)
            {
                return true; // bleeding from someone who has joined the party since goes on (ADR 023 S5)
            }

            if (_players == null || !_players.TryGetEntity(hit.AttackerId, out var attacker) ||
                !_players.TryGetEntity(hit.VictimId, out var victim) || attacker == victim)
            {
                return true; // a zombie, the water, or the player itself
            }

            if (attacker.Account == victim.Account)
            {
                return false; // two characters of one person
            }

            _pairs.TryGetValue(Key(attacker.Account, victim.Account), out var pair);
            return _players.AreTogether(attacker, victim) ? pair != null && pair.IsOpen : pair == null || pair.SplitLeft <= 0;
        }

        /// <summary>Only a hit that happened is a fight: one that the safe zone or god mode refused never was.</summary>
        public void Landed(in ShotHit hit)
        {
            if (hit.Kind == ShotKind.Survival)
            {
                return; // bleeding is the old hit going on, not a new one (ADR 023 S5)
            }

            if (_players == null || !_players.TryGetEntity(hit.AttackerId, out var attacker) ||
                !_players.TryGetEntity(hit.VictimId, out var victim) || attacker.Account == victim.Account)
            {
                return;
            }

            var pair = Of(attacker.Account, victim.Account);
            pair.LastHit = _tick;
            pair.HasFought = true;
        }

        public bool IsPrey(int entityId, Vector3 feet) => true;

        // ------------------------------------------------------------------ what the members hear

        public bool Compose(PlayerRecord reader, IPartyBodies bodies, List<PartyEntry> into)
        {
            into.Clear();
            var all = _players.All;
            for (var i = 0; i < all.Count && into.Count < PartyCodec.MaxEntries; i++)
            {
                var other = all[i];
                if (!_players.AreTogether(reader, other) || other.EntityId < 0 ||
                    !bodies.TryGet(other.EntityId, out var feet, out var isDead, out var health))
                {
                    continue;
                }

                var isOpen = _pairs.TryGetValue(Key(reader.Account, other.Account), out var pair) && pair.IsOpen;
                into.Add(new PartyEntry
                {
                    Name = other.Name, Place = feet, Health = (byte)(isDead ? 0 : Mathf.Clamp(health, 1, 100)),
                    Flags = (isDead ? PartyFlags.Dead : 0) | (other.ClientId < 0 ? PartyFlags.Lost : 0) |
                            (isOpen ? PartyFlags.NotProtected : 0),
                });
            }

            for (var i = 0; _pairs.Count > 0 && i < all.Count && into.Count < PartyCodec.MaxEntries; i++)
            {
                var other = all[i];
                if (other.EntityId >= 0 && other.Account != reader.Account &&
                    _pairs.TryGetValue(Key(reader.Account, other.Account), out var pair) && pair.SplitLeft > 0)
                {
                    into.Add(new PartyEntry
                    {
                        Name = other.Name, Flags = PartyFlags.Split,
                        SecondsLeft = (byte)((pair.SplitLeft + NetworkTimings.ServerTickRate - 1) / NetworkTimings.ServerTickRate),
                    });
                }
            }

            return into.Count > 0 ? _told.Add(reader.ClientId) || true : _told.Remove(reader.ClientId);
        }
    }
}
