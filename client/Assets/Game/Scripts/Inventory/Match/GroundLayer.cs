using System;
using System.Collections.Generic;
using Game.Net;
using UnityEngine;

namespace Game.Inventory.Match
{
    /// <summary>Something lying in the world: an item, a body or a crate, or a chest for the stash.</summary>
    internal sealed class GroundThing
    {
        public uint Handle;
        public GroundKind Kind;

        /// <summary>Items only.</summary>
        public Guid Item;

        /// <summary>Bodies and crates only.</summary>
        public int Container;

        public int ItemType = -1;
        public int Quantity = 1;
        public Vector3 Position;
        public int CellX;
        public int CellZ;

        /// <summary>The loot spot it came from, -1 = none.</summary>
        public int Spot = -1;

        /// <summary>The server tick it disappears on, 0 = never.</summary>
        public uint Expires;

        /// <summary>With what else its dropper has lying there; null for loot and containers.</summary>
        public DroppedThings By;

        public GroundView View => new GroundView
        {
            Handle = Handle, Kind = Kind, Item = ItemType, Quantity = Quantity, Position = Position,
        };
    }

    /// <summary>What one character dropped and still lies there (ADR 007 I6).</summary>
    internal sealed class DroppedThings
    {
        public Guid Character;

        /// <summary>The oldest in front. Some were taken since.</summary>
        public readonly Queue<GroundThing> Things = new Queue<GroundThing>();

        /// <summary>Without the ones that were taken.</summary>
        public int Alive;
    }

    /// <summary>
    /// Where things lie and which client knows which (ADR 007 I9): the 3 x 3 grid cells around its player. A client hears of
    /// a thing once when it comes near and once when it goes; nothing is sent while nothing changes.
    /// </summary>
    internal sealed class GroundLayer
    {
        /// <summary>New things per message, so a full town is spread over a few ticks.</summary>
        public const int MaxEntersPerMessage = 40;

        /// <summary>How far past a cell line a player must be before its cell changes, metres (as <c>ZombieInterest</c>).</summary>
        private const float CellMargin = 4f;

        private sealed class Client
        {
            public readonly HashSet<uint> Known = new HashSet<uint>();
            public bool Started;

            /// <summary>Something in its cells may not have been sent yet.</summary>
            public bool Behind;

            public int CellX, CellZ;
        }

        private readonly Dictionary<uint, GroundThing> _things = new Dictionary<uint, GroundThing>();
        private readonly Dictionary<(int, int), List<GroundThing>> _cells = new Dictionary<(int, int), List<GroundThing>>();
        private readonly Dictionary<int, Client> _clients = new Dictionary<int, Client>();
        private readonly List<GroundThing> _changed = new List<GroundThing>();
        private readonly List<uint> _removed = new List<uint>();
        private readonly List<uint> _scratch = new List<uint>();

        public IReadOnlyDictionary<uint, GroundThing> Things => _things;

        public bool TryGet(uint handle, out GroundThing thing) => _things.TryGetValue(handle, out thing);

        public void Add(GroundThing thing)
        {
            thing.Position = InventoryCodec.Quantize(thing.Position);
            thing.CellX = InventoryCodec.Cell(thing.Position.x);
            thing.CellZ = InventoryCodec.Cell(thing.Position.z);
            _things.Add(thing.Handle, thing);
            if (!_cells.TryGetValue((thing.CellX, thing.CellZ), out var cell))
            {
                _cells.Add((thing.CellX, thing.CellZ), cell = new List<GroundThing>());
            }

            cell.Add(thing);
            foreach (var client in _clients.Values)
            {
                client.Behind |= InRange(client, thing);
            }
        }

        public void Remove(uint handle)
        {
            if (_things.Remove(handle, out var thing))
            {
                _cells[(thing.CellX, thing.CellZ)].Remove(thing);
                _changed.Remove(thing);
                _removed.Add(handle);
            }
        }

        /// <summary>Its quantity changed: whoever knows it is told again.</summary>
        public void Changed(GroundThing thing)
        {
            if (!_changed.Contains(thing))
            {
                _changed.Add(thing);
            }
        }

        public void Forget(int clientId) => _clients.Remove(clientId);

        public void Compose(int clientId, Vector3 position, InventoryMessage m)
        {
            if (!_clients.TryGetValue(clientId, out var client))
            {
                _clients.Add(clientId, client = new Client());
            }

            foreach (var handle in _removed)
            {
                if (client.Known.Remove(handle))
                {
                    m.Leaves.Add(handle);
                }
            }

            foreach (var thing in _changed)
            {
                if (client.Known.Contains(thing.Handle))
                {
                    m.Enters.Add(thing.View);
                }
            }

            var moved = !client.Started || Left(position.x, client.CellX) || Left(position.z, client.CellZ);
            if (moved)
            {
                client.Started = true;
                client.Behind = true;
                client.CellX = InventoryCodec.Cell(position.x);
                client.CellZ = InventoryCodec.Cell(position.z);

                // The client forgets these by the same rule, from the cell in the message.
                _scratch.Clear();
                foreach (var handle in client.Known)
                {
                    if (!InRange(client, _things[handle]))
                    {
                        _scratch.Add(handle);
                    }
                }

                foreach (var handle in _scratch)
                {
                    client.Known.Remove(handle);
                }
            }

            if (client.Behind)
            {
                client.Behind = !SendUnknown(client, m);
            }

            m.CellX = client.CellX;
            m.CellZ = client.CellZ;
            m.HasWorld = _scratch.Count > 0 && moved || m.Enters.Count > 0 || m.Leaves.Count > 0;
        }

        /// <summary>After every client was composed.</summary>
        public void EndTick()
        {
            _changed.Clear();
            _removed.Clear();
        }

        // False when the message is full and more is left for the next tick.
        private bool SendUnknown(Client client, InventoryMessage m)
        {
            for (var x = client.CellX - 1; x <= client.CellX + 1; x++)
            {
                for (var z = client.CellZ - 1; z <= client.CellZ + 1; z++)
                {
                    if (!_cells.TryGetValue((x, z), out var cell))
                    {
                        continue;
                    }

                    foreach (var thing in cell)
                    {
                        if (client.Known.Contains(thing.Handle))
                        {
                            continue;
                        }

                        if (m.Enters.Count >= MaxEntersPerMessage)
                        {
                            return false;
                        }

                        client.Known.Add(thing.Handle);
                        m.Enters.Add(thing.View);
                    }
                }
            }

            return true;
        }

        private static bool InRange(Client client, GroundThing thing) =>
            client.Started && Math.Abs(thing.CellX - client.CellX) <= 1 && Math.Abs(thing.CellZ - client.CellZ) <= 1;

        private static bool Left(float metres, int cell)
        {
            var from = (float)cell * InventoryCodec.CellSize;
            return metres < from - CellMargin || metres > from + InventoryCodec.CellSize + CellMargin;
        }
    }
}
