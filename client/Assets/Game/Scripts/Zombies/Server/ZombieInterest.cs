using System;
using System.Collections.Generic;
using Game.Net;
using UnityEngine;

namespace Game.Zombies.Server
{
    /// <summary>
    /// Which zombies each client has (ADR 006 Z6): the 3 x 3 grid cells around its player, at most
    /// <see cref="MaxPerClient"/>, nearest first. It also remembers from and until which tick a client had each one, which is
    /// what decides whether its shot may hit it.
    /// </summary>
    internal sealed class ZombieInterest
    {
        public const int MaxPerClient = 40;

        /// <summary>The set is worked out again this often; a client moves well under a metre in between.</summary>
        public const int UpdateTicks = 3;

        /// <summary>New ones per update, so walking into a horde is spread over a few messages.</summary>
        public const int MaxEntersPerUpdate = 8;

        /// <summary>One that is already in the set counts as this much nearer, so the edge of the cap does not flicker.</summary>
        private const float MemberDistanceScale = 0.8f;

        private sealed class Client
        {
            public uint[] Entered;
            public uint[] Left;
            public bool[] Member;
            public readonly List<int> Members = new List<int>(MaxPerClient);
            public bool Started;
        }

        private readonly Dictionary<int, Client> _clients = new Dictionary<int, Client>();
        private float[] _distances = Array.Empty<float>();
        private int[] _order = Array.Empty<int>();
        private bool[] _keep = Array.Empty<bool>();
        private int _capacity;

        public void Begin(int capacity)
        {
            _clients.Clear();
            _capacity = capacity;
            _distances = new float[capacity];
            _order = new int[capacity];
            _keep = new bool[capacity];
        }

        public void Forget(int clientId) => _clients.Remove(clientId);

        /// <summary>Fills leaves and enters, then moves and events for the ones the client already had.</summary>
        public bool Compose(int clientId, Vector3 position, uint tick, ZombieInstance[] zombies, int used,
            List<ZombieEvent> events, List<ZombieShotResult> results, ZombieMessage m, ref ZombieServerStats stats)
        {
            if (!_clients.TryGetValue(clientId, out var client))
            {
                client = new Client
                {
                    Entered = new uint[_capacity], Left = new uint[_capacity], Member = new bool[_capacity],
                };
                _clients[clientId] = client;
            }

            m.Clear();
            m.Tick = tick;

            // Bodies that are gone leave at once: their index will be somebody else.
            for (var i = client.Members.Count - 1; i >= 0; i--)
            {
                if (!zombies[client.Members[i]].Active)
                {
                    Leave(client, i, tick, m);
                }
            }

            if (!client.Started || (tick + (uint)clientId) % UpdateTicks == 0u)
            {
                client.Started = true;
                UpdateSet(client, position, tick, zombies, used, m);
            }

            foreach (var index in client.Members)
            {
                var z = zombies[index];
                if (client.Entered[index] == tick)
                {
                    m.Enters.Add(new ZombieEnter
                    {
                        Index = index, Definition = (byte)z.DefinitionIndex, Outfit = z.Outfit, Loss = z.Loss,
                        Dead = z.State == ZombieState.Dead, From = z.From, To = z.To,
                    });
                }
                else if (z.Moved)
                {
                    m.Moves.Add(new ZombieMove { Index = index, Step = z.Step, Yaw = z.To.Yaw, Flags = z.To.Flags });
                }
            }

            foreach (var e in events)
            {
                // One that enters now already comes with the result, without the gore.
                if (client.Member[e.Index] && client.Entered[e.Index] != tick)
                {
                    var copy = e;
                    copy.Own = e.ShooterClientId == clientId;
                    m.Events.Add(copy);
                }
            }

            foreach (var r in results)
            {
                if (r.ClientId == clientId)
                {
                    m.Confirms.Add(r.Confirm);
                }
            }

            stats.Enters += m.Enters.Count;
            stats.Moves += m.Moves.Count;
            stats.Events += m.Events.Count;
            return client.Members.Count > 0 || !m.IsEmpty;
        }

        /// <summary>The client had it at every tick its view blends.</summary>
        public bool Had(int clientId, int index, ViewTime view)
        {
            if (!_clients.TryGetValue(clientId, out var client) || (uint)index >= (uint)_capacity ||
                client.Entered[index] == 0u || view.Tick < client.Entered[index])
            {
                return false;
            }

            return client.Member[index] || view.Tick + (view.Alpha > 0f ? 1u : 0u) <= client.Left[index];
        }

        /// <summary>An index starts a new life: nobody has had this one.</summary>
        public void OnSpawned(int index)
        {
            foreach (var client in _clients.Values)
            {
                client.Entered[index] = 0u;
                client.Left[index] = 0u;
            }
        }

        private void UpdateSet(Client client, Vector3 position, uint tick, ZombieInstance[] zombies, int used, ZombieMessage m)
        {
            var count = 0;
            var cellX = Cell(position.x);
            var cellZ = Cell(position.z);
            for (var i = 0; i < used; i++)
            {
                _keep[i] = false;
                if (!zombies[i].Active)
                {
                    continue;
                }

                var at = zombies[i].To.Position;
                if (Math.Abs(Cell(at.x) - cellX) > 1 || Math.Abs(Cell(at.z) - cellZ) > 1)
                {
                    continue;
                }

                var distance = (at - position).sqrMagnitude;
                _distances[count] = client.Member[i] ? distance * MemberDistanceScale * MemberDistanceScale : distance;
                _order[count++] = i;
            }

            Array.Sort(_distances, _order, 0, count);
            count = Math.Min(count, MaxPerClient);
            for (var i = 0; i < count; i++)
            {
                _keep[_order[i]] = true;
            }

            for (var i = client.Members.Count - 1; i >= 0; i--)
            {
                if (!_keep[client.Members[i]])
                {
                    Leave(client, i, tick, m);
                }
            }

            var entered = 0;
            for (var i = 0; i < count && entered < MaxEntersPerUpdate; i++)
            {
                var index = _order[i];
                if (client.Member[index])
                {
                    continue;
                }

                client.Member[index] = true;
                client.Entered[index] = tick;
                client.Members.Add(index);
                entered++;
            }
        }

        private static void Leave(Client client, int at, uint tick, ZombieMessage m)
        {
            var index = client.Members[at];
            client.Members.RemoveAt(at);
            client.Member[index] = false;
            client.Left[index] = tick;
            m.Leaves.Add(index);
        }

        private static int Cell(float metres) => Mathf.FloorToInt(metres / NetInterest.CrowdGridCellSize);
    }
}
