using System.Collections.Generic;

namespace Game.Net
{
    /// <summary>
    /// Server: what every client has been told about the others, so that it only hears what is new. Who is an admin is told
    /// to nobody but that admin.
    /// </summary>
    public sealed class Roster
    {
        private readonly Dictionary<int, Dictionary<int, RosterEntry>> _told = new Dictionary<int, Dictionary<int, RosterEntry>>();
        private readonly Dictionary<int, PlayerRecord> _byId = new Dictionary<int, PlayerRecord>();
        private readonly List<int> _gone = new List<int>();

        /// <summary>What <paramref name="reader"/> does not know yet, into <paramref name="news"/>. False when there is nothing.</summary>
        public bool Compose(PlayerDirectory players, PlayerRecord reader, List<RosterEntry> news)
        {
            news.Clear();
            if (!_told.TryGetValue(reader.ClientId, out var told))
            {
                _told.Add(reader.ClientId, told = new Dictionary<int, RosterEntry>());
            }

            _byId.Clear();
            var all = players.All;
            for (var i = 0; i < all.Count; i++)
            {
                // A body whose client has gone keeps its name until somebody else has the number.
                if (all[i].ClientId >= 0 || !_byId.ContainsKey(all[i].LastClientId))
                {
                    _byId[all[i].LastClientId] = all[i];
                }
            }

            foreach (var pair in _byId)
            {
                var entry = new RosterEntry
                {
                    ClientId = (ushort)pair.Key,
                    Name = pair.Value.Name,
                    Flags = (players.AreTogether(reader, pair.Value) ? RosterFlags.Together : RosterFlags.None) |
                            (pair.Value == reader && reader.Standing.Role == PlayerRole.Admin ? RosterFlags.Admin : RosterFlags.None),
                };
                if (!told.TryGetValue(pair.Key, out var before) || !before.Equals(entry))
                {
                    told[pair.Key] = entry;
                    news.Add(entry);
                }
            }

            foreach (var id in told.Keys)
            {
                if (!_byId.ContainsKey(id))
                {
                    _gone.Add(id);
                }
            }

            foreach (var id in _gone)
            {
                told.Remove(id);
                news.Add(new RosterEntry { ClientId = (ushort)id, Name = string.Empty, Flags = RosterFlags.Gone });
            }

            _gone.Clear();
            _byId.Clear();
            return news.Count > 0;
        }

        /// <summary>The connection has ended. Its number comes back for somebody who knows nothing.</summary>
        public void Forget(int clientId) => _told.Remove(clientId);

        public void Clear() => _told.Clear();
    }
}
