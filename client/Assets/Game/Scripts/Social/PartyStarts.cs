using System;
using System.Collections.Generic;
using Game.Net;
using UnityEngine;

namespace Game.Social
{
    /// <summary>
    /// Server: which member of a party begins beside whom (ADR 019 G11). Only a character that begins a new life right after
    /// its player came in; a respawn and a saved place go by the normal rule. Pure bookkeeping: the adapter looks for the spot.
    /// </summary>
    public sealed class PartyStarts
    {
        /// <summary>So long after the first one the others still come beside it. Later ones do not prolong it.</summary>
        public const int WindowTicks = 60 * NetworkTimings.ServerTickRate;

        private struct Start
        {
            public Vector3 Feet;
            public uint Tick;
        }

        /// <summary>Came in and has no body yet. True = it begins a new life, by the normal rule.</summary>
        private readonly Dictionary<Guid, bool> _arriving = new Dictionary<Guid, bool>();

        private readonly Dictionary<Guid, Start> _starts = new Dictionary<Guid, Start>(); // by party
        private readonly List<Guid> _landed = new List<Guid>();
        private readonly List<Guid> _over = new List<Guid>();

        public void Joined(PlayerRecord player)
        {
            if (player.EntityId < 0)
            {
                _arriving[player.Character] = false;
            }
        }

        public void Gone(PlayerRecord player) => _arriving.Remove(player.Character);

        /// <summary>Its player needs a place to begin. True = beside <paramref name="feet"/>.</summary>
        public bool Ask(PlayerRecord player, uint tick, out Vector3 feet)
        {
            feet = default;
            if (!_arriving.ContainsKey(player.Character) || player.Standing.Party == Guid.Empty)
            {
                return false;
            }

            if (_starts.TryGetValue(player.Standing.Party, out var start) && tick - start.Tick < WindowTicks)
            {
                _arriving.Remove(player.Character);
                feet = start.Feet;
                return true;
            }

            _arriving[player.Character] = true;
            return false;
        }

        /// <summary>Call it before <see cref="Ask"/> and every tick: who was sent into the world meanwhile, and where it stands.</summary>
        public void Look(PlayerDirectory players, uint tick, Func<int, Vector3?> feetOf)
        {
            if (_arriving.Count > 0)
            {
                foreach (var arriving in _arriving)
                {
                    if (!players.TryGetCharacter(arriving.Key, out var player))
                    {
                        _landed.Add(arriving.Key);
                    }
                    else if (player.EntityId >= 0)
                    {
                        _landed.Add(arriving.Key);
                        if (arriving.Value && player.Standing.Party != Guid.Empty && feetOf(player.EntityId) is { } feet)
                        {
                            _starts[player.Standing.Party] = new Start { Feet = feet, Tick = tick };
                        }
                    }
                }

                foreach (var character in _landed)
                {
                    _arriving.Remove(character);
                }

                _landed.Clear();
            }

            if (_starts.Count > 0)
            {
                foreach (var start in _starts)
                {
                    if (tick - start.Value.Tick >= WindowTicks)
                    {
                        _over.Add(start.Key);
                    }
                }

                foreach (var party in _over)
                {
                    _starts.Remove(party);
                }

                _over.Clear();
            }
        }
    }
}
