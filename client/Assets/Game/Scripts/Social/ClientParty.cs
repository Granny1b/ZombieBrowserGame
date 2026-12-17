using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Social
{
    /// <summary>
    /// Client: the other members of the party in this world, and who has just left it, as the game server says. Main thread
    /// only. Empty without a party.
    /// </summary>
    public sealed class ClientParty
    {
        /// <summary>How long a marker takes to a new place: the time between two messages.</summary>
        public const float GlideSeconds = 0.5f;

        /// <summary>Further than this it did not walk: it jumps there.</summary>
        private const float JumpMetres = 12f;

        public static readonly ClientParty Local = new ClientParty();

        private readonly List<PartyEntry> _entries = new List<PartyEntry>();
        private readonly List<Vector3> _from = new List<Vector3>();
        private readonly List<PartyEntry> _before = new List<PartyEntry>();
        private readonly List<Vector3> _beforeFrom = new List<Vector3>();
        private float _since;

        /// <summary>Members first, then who is not one any more.</summary>
        public IReadOnlyList<PartyEntry> Entries => _entries;

        /// <summary>Counts the messages, so that a display knows when to look again.</summary>
        public int Version { get; private set; }

        /// <summary>The server's newest word replaces everything.</summary>
        public void Apply(List<PartyEntry> news, float now)
        {
            _before.Clear();
            _before.AddRange(_entries);
            _beforeFrom.Clear();
            for (var i = 0; i < _entries.Count; i++)
            {
                _beforeFrom.Add(PlaceOf(i, now));
            }

            _entries.Clear();
            _from.Clear();
            foreach (var entry in news)
            {
                var from = entry.Place;
                for (var i = 0; i < _before.Count; i++)
                {
                    if (!_before[i].Is(PartyFlags.Split) && string.Equals(_before[i].Name, entry.Name, StringComparison.Ordinal) &&
                        (_beforeFrom[i] - entry.Place).sqrMagnitude < JumpMetres * JumpMetres)
                    {
                        from = _beforeFrom[i];
                    }
                }

                _entries.Add(entry);
                _from.Add(from);
            }

            _since = now;
            Version++;
        }

        /// <summary>Where to draw the entry now: it glides from one known place to the next.</summary>
        public Vector3 PlaceOf(int index, float now) =>
            Vector3.Lerp(_from[index], _entries[index].Place, (now - _since) / GlideSeconds);

        /// <summary>Another connection: nothing is known there yet.</summary>
        public void Clear()
        {
            if (_entries.Count > 0)
            {
                _entries.Clear();
                _from.Clear();
                Version++;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Local.Clear();
    }
}
