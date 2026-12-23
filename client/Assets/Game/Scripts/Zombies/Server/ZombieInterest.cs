using System;
using System.Collections.Generic;
using Game.Net;
using UnityEngine;

namespace Game.Zombies.Server
{
    /// <summary>
    /// Which zombies each client has (ADR 006 Z6): the 3 x 3 grid cells around its player, at most
    /// <see cref="ZombieCrowdRules.MaxPerClient"/>, nearest first. It also remembers from and until which tick a client had each one, which is
    /// what decides whether its shot may hit it. Through a scope a client also gets the ones that stand there (ADR 038), in at most
    /// <see cref="MaxScoped"/> of its places.
    /// </summary>
    internal sealed class ZombieInterest
    {
        /// <summary>The set is worked out again this often; a client moves well under a metre in between.</summary>
        public const int UpdateTicks = 3;

        /// <summary>One that is already in the set counts as this much nearer, so the edge of the cap does not flicker.</summary>
        private const float MemberDistanceScale = 0.8f;

        /// <summary>A corpse counts as this much farther: in a crowd the living come first.</summary>
        private const float CorpseDistanceScale = 3f;

        /// <summary>Of a client's places, for what only its scope sees; never more than a third of them.</summary>
        public const int MaxScoped = 20;

        /// <summary>One the scope has turned away from counts as this much farther: who it looks at now comes first.</summary>
        private const float HeldDistanceScale = 3f;

        /// <summary>A client that is this much further since the last tick did not walk there, metres.</summary>
        private const float ArrivalMetres = 5f;

        /// <summary>How far past a cell line a client, or a zombie in its set, must be before it counts, metres.</summary>
        private const float MemberCellMargin = 4f;

        private sealed class Client
        {
            public uint[] Entered;
            public uint[] Left;
            public bool[] Member;

            /// <summary>Until which tick each one is kept because the scope saw it. Null until the client's first look through one.</summary>
            public uint[] ScopedUntil;

            /// <summary>In ascending order: the wire has only the gaps between them (ADR 025).</summary>
            public readonly List<int> Members = new List<int>(64);
            public ZombieClientStats Stats;
            public bool Started;
            public Vector3 Position;
            public int CellX;
            public int CellZ;
        }

        private readonly Dictionary<int, Client> _clients = new Dictionary<int, Client>();

        // A shot asks for the same client once per body it comes near.
        private int _askedId;
        private Client _asked;
        private float[] _distances = Array.Empty<float>();
        private int[] _order = Array.Empty<int>();
        private float[] _farDistances = Array.Empty<float>(); // the ones only the scope sees
        private int[] _farOrder = Array.Empty<int>();
        private bool[] _keep = Array.Empty<bool>(); // all false between two updates
        private int[] _held = Array.Empty<int>(); // how many clients have each one
        private int _capacity;
        private ZombieCrowdRules _rules;

        public void Begin(int capacity, in ZombieCrowdRules rules)
        {
            _rules = rules;
            _clients.Clear();
            _asked = null;
            _capacity = capacity;
            _distances = new float[capacity];
            _order = new int[capacity];
            _farDistances = new float[capacity];
            _farOrder = new int[capacity];
            _keep = new bool[capacity];
            _held = new int[capacity];
        }

        public void Forget(int clientId)
        {
            if (_clients.Remove(clientId, out var client))
            {
                foreach (var index in client.Members) _held[index]--;
            }

            _asked = null;
        }

        /// <summary>Whether any client has it now.</summary>
        public bool IsHeld(int index) => _held[index] > 0;

        /// <summary>Whether a client looks from within <paramref name="metres"/>, also one whose player is dead.</summary>
        public bool AnyViewerNear(Vector3 place, float metres)
        {
            foreach (var client in _clients.Values)
            {
                var way = client.Position - place;
                if (way.x * way.x + way.z * way.z <= metres * metres)
                {
                    return true;
                }
            }

            return false;
        }

        public bool TakeStats(int clientId, out ZombieClientStats stats)
        {
            stats = default;
            if (!_clients.TryGetValue(clientId, out var client))
            {
                return false;
            }

            stats = client.Stats;
            stats.Set = client.Members.Count;
            client.Stats = new ZombieClientStats { InReach = stats.InReach };
            return true;
        }

        /// <summary>
        /// Fills leaves and enters, then moves and events for the ones the client already had. Only one of
        /// <paramref name="awake"/> can enter: those are in the hitbox history of this tick.
        /// </summary>
        public bool Compose(int clientId, Vector3 position, in ScopeSight sight, uint tick, ZombieInstance[] zombies, int used, int[] awake, int awakeCount,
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

            // One that arrives from afar (a respawn, a teleport) finds them asleep: they enter at its next update.
            if (!client.Started || (position - client.Position).sqrMagnitude > ArrivalMetres * ArrivalMetres)
            {
                for (var i = 0; i < used; i++)
                {
                    if (zombies[i].Asleep && Flat(zombies[i].To.Position - position) < ZombieServer.WakeMetres * ZombieServer.WakeMetres)
                    {
                        ZombieServer.Wake(zombies[i], tick);
                    }
                }
            }

            client.Position = position;
            if (!client.Started)
            {
                client.CellX = Cell(position.x);
                client.CellZ = Cell(position.z);
            }

            if (!client.Started || (tick + (uint)clientId) % UpdateTicks == 0u)
            {
                client.Started = true;
                if (sight.IsOpen)
                {
                    client.ScopedUntil ??= new uint[_capacity];
                    for (var i = 0; i < used; i++)
                    {
                        if (zombies[i].Asleep && sight.Sees(zombies[i].To.Position))
                        {
                            ZombieServer.Wake(zombies[i], tick); // enters at the next update
                        }
                    }
                }

                UpdateSet(client, position, sight, tick, zombies, awake, awakeCount, m, ref stats);
            }

            foreach (var index in client.Members)
            {
                var z = zombies[index];
                if (client.Entered[index] == tick)
                {
                    m.Enters.Add(new ZombieEnter
                    {
                        Index = index, Definition = (byte)z.DefinitionIndex, Outfit = z.Outfit, Loss = z.Loss,
                        Dead = z.State == ZombieState.Dead, HelmetLost = z.HelmetLost, From = z.From, To = z.To,
                    });
                }
                else if (z.Moved)
                {
                    m.Moves.Add(new ZombieMove
                    {
                        Index = index, Step = z.Step, KeepsYaw = z.KeepsYaw, Yaw = z.KeepsYaw ? (byte)0 : z.To.Yaw, Flags = z.To.Flags,
                    });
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
            if (_asked == null || _askedId != clientId)
            {
                if (!_clients.TryGetValue(clientId, out _asked))
                {
                    return false;
                }

                _askedId = clientId;
            }

            var client = _asked;
            if ((uint)index >= (uint)_capacity || client.Entered[index] == 0u || view.Tick < client.Entered[index])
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
                if (client.ScopedUntil != null)
                {
                    client.ScopedUntil[index] = 0u;
                }
            }
        }

        private void UpdateSet(Client client, Vector3 position, in ScopeSight sight, uint tick, ZombieInstance[] zombies, int[] awake, int awakeCount,
            ZombieMessage m, ref ZombieServerStats stats)
        {
            var count = 0;
            var far = 0;
            // Walking along a cell line must not make 40 m of zombies come and go.
            var cellX = client.CellX = KeepCell(position.x, client.CellX);
            var cellZ = client.CellZ = KeepCell(position.z, client.CellZ);
            for (var n = 0; n < awakeCount; n++)
            {
                var i = awake[n];
                if (!zombies[i].Active)
                {
                    continue;
                }

                var at = zombies[i].To.Position;
                var margin = client.Member[i] ? MemberCellMargin : 0f;
                var outside = OutsideCells(at.x, cellX, margin) || OutsideCells(at.z, cellZ, margin);
                if (outside && (client.ScopedUntil == null || !sight.Keeps(at, tick, ref client.ScopedUntil[i])))
                {
                    continue;
                }

                var scale = (client.Member[i] ? MemberDistanceScale : 1f) * (zombies[i].State == ZombieState.Dead ? CorpseDistanceScale : 1f);
                if (outside)
                {
                    scale *= sight.Sees(at) ? 1f : HeldDistanceScale;
                    _farDistances[far] = (at - position).sqrMagnitude * scale * scale;
                    _farOrder[far++] = i;
                    continue;
                }

                _distances[count] = (at - position).sqrMagnitude * scale * scale;
                _order[count++] = i;
            }

            stats.SetUpdates++;
            client.Stats.Updates++;
            client.Stats.InReach = count;
            Array.Sort(_farDistances, _farOrder, 0, far);
            far = Math.Min(far, Math.Min(MaxScoped, _rules.MaxPerClient / 3));
            var room = _rules.MaxPerClient - far;
            if (count > room)
            {
                stats.SetsCapped++;
                stats.BeyondCap += count - room;
                client.Stats.Capped++;
            }

            Array.Sort(_distances, _order, 0, count);
            count = Math.Min(count, room);
            Array.Copy(_farOrder, 0, _order, count, far);
            count += far;
            stats.Scoped += far;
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
            for (var i = 0; i < count; i++)
            {
                var index = _order[i];
                if (client.Member[index])
                {
                    continue;
                }

                if (entered == _rules.MaxEntersPerUpdate)
                {
                    stats.EntersWaited++;
                    break;
                }

                _held[index]++;
                client.Member[index] = true;
                client.Entered[index] = tick;
                client.Members.Insert(~client.Members.BinarySearch(index), index);
                entered++;
            }

            for (var i = 0; i < count; i++)
            {
                _keep[_order[i]] = false;
            }
        }

        private static float Flat(Vector3 way) => way.x * way.x + way.z * way.z;

        private void Leave(Client client, int at, uint tick, ZombieMessage m)
        {
            var index = client.Members[at];
            client.Members.RemoveAt(at);
            client.Member[index] = false;
            _held[index]--;
            client.Left[index] = tick;
            m.Leaves.Add(index);
        }

        private static int KeepCell(float metres, int cell) =>
            metres < cell * NetInterest.CrowdGridCellSize - MemberCellMargin || metres >= (cell + 1) * NetInterest.CrowdGridCellSize + MemberCellMargin
                ? Cell(metres)
                : cell;

        /// <summary>Outside the 3 cells around <paramref name="cell"/>, by more than the margin.</summary>
        private static bool OutsideCells(float metres, int cell, float margin) =>
            metres < (cell - 1) * NetInterest.CrowdGridCellSize - margin || metres >= (cell + 2) * NetInterest.CrowdGridCellSize + margin;

        private static int Cell(float metres) => Mathf.FloorToInt(metres / NetInterest.CrowdGridCellSize);
    }
}
