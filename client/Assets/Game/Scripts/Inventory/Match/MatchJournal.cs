using System.Collections.Generic;
using Game.Inventory.Server;
using UnityEngine;

namespace Game.Inventory.Match
{
    /// <summary>
    /// The ordered record of everything that happened to items in this match (ADR 007 I10). Until Phase 5 sends it to the API
    /// it stays in memory, newest <see cref="Capacity"/> changes; older ones are let go and counted.
    /// </summary>
    internal sealed class MatchJournal : IItemJournal
    {
        public const int Capacity = 100000;

        private readonly Queue<ItemChange> _changes = new Queue<ItemChange>();

        public long Total { get; private set; }

        public long LetGo { get; private set; }

        public IReadOnlyCollection<ItemChange> Changes => _changes;

        public void Append(IReadOnlyList<ItemChange> changes)
        {
            for (var i = 0; i < changes.Count; i++)
            {
                _changes.Enqueue(changes[i]);
            }

            Total += changes.Count;
            while (_changes.Count > Capacity)
            {
                if (LetGo++ == 0)
                {
                    Debug.LogWarning($"[Inventory] the item journal is longer than {Capacity} changes; the oldest are let go " +
                                     "(storage comes with Phase 5).");
                }

                _changes.Dequeue();
            }
        }
    }
}
