using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Game.Net;
using UnityEngine;

namespace Game.Zombies
{
    /// <summary>
    /// Server: keeps the zones of a <see cref="ZombieZoneLayout"/> filled (ADR 032). Which zone gets the next zombie, where and of
    /// which kind; whether one may appear at a place is for the caller to say. Pure.
    /// </summary>
    public sealed class ZombieZones
    {
        /// <summary>After a try that found no place the zone lets the others go first.</summary>
        public const uint RetryTicks = NetworkTimings.ServerTickRate;

        /// <summary>As many places as one try looks at.</summary>
        public const int Attempts = 12;

        /// <summary>Zones that are tried when it is time for one more zombie. Few, because each looks along the eyes of all players.</summary>
        public const int TriesPerTurn = 2;

        /// <summary>Puts a zombie in a zone. False when it found no place, because of players or for another reason.</summary>
        public delegate bool Spawner(int zone, uint tick, out bool playersInTheWay);

        private const float TicksPerMinute = 60f * NetworkTimings.ServerTickRate;

        private sealed class Zone
        {
            public string Id;
            public int Target;
            public float PerTick;
            public float ApartM;
            public bool Lurks;
            public Vector3[] Places;
            public int Next; // in Places, which are shuffled: all are used once before one is used again
            public int[] Kinds; // indexes in the catalog
            public int[] Weights;
            public int TotalWeight;
            public float Credit;
            public uint RetryAt;
            public uint LastTurn;
            public bool Failed; // its last try
            public bool Waiting; // ... because of players
        }

        private readonly Zone[] _zones;
        private readonly int[] _alive;
        private uint _random;

        private ZombieZones(Zone[] zones, uint random)
        {
            _zones = zones;
            _alive = new int[zones.Length];
            _random = random == 0u ? 1u : random;
        }

        public int Count => _zones.Length;

        /// <summary>Living zombies per zone, for the caller to fill before <see cref="Pass"/>.</summary>
        public int[] Alive => _alive;

        public string IdOf(int zone) => _zones[zone].Id;
        public int Target(int zone) => _zones[zone].Target;

        /// <summary><see cref="ZombieZoneLayout.Zone.ApartM"/> and <see cref="ZombieZoneLayout.Zone.Lurks"/>.</summary>
        public float ApartM(int zone) => _zones[zone].ApartM;
        public bool Lurks(int zone) => _zones[zone].Lurks;

        /// <summary>It is short of zombies and none can appear, because players are there or look at it.</summary>
        public bool IsWaiting(int zone) => _zones[zone].Waiting;

        /// <summary>Null when nothing of the layout can be used: then the map is filled as without one.</summary>
        /// <param name="usable">Whether a zombie can stand at a place: the map may have changed since it was checked.</param>
        /// <param name="total">How many zombies the server keeps; the zones share them as they share the layout's.</param>
        /// <param name="dropped">Places of the zones that are not usable.</param>
        public static ZombieZones Create(ZombieZoneLayout layout, ZombieDefinition[] definitions, int total, uint seed,
            Func<Vector3, bool> usable, out int dropped)
        {
            dropped = 0;
            var places = new List<Vector3>[layout.Zones.Length];
            for (var i = 0; i < places.Length; i++) places[i] = new List<Vector3>();
            foreach (var place in layout.Places)
            {
                var zone = layout.ZoneAt(place);
                if (zone < 0) continue;
                if (usable(place)) places[zone].Add(place);
                else dropped++;
            }

            var numbers = new int[places.Length];
            for (var i = 0; i < numbers.Length; i++) numbers[i] = places[i].Count > 0 ? Mathf.Max(0, layout.Zones[i].Alive) : 0;
            var targets = Share(numbers, total);
            if (targets == null)
            {
                return null;
            }

            var made = new ZombieZones(new Zone[places.Length], seed);
            for (var i = 0; i < places.Length; i++)
            {
                var from = layout.Zones[i];
                var zone = new Zone
                {
                    Id = from.Id, Target = targets[i], Places = places[i].ToArray(), ApartM = from.ApartM, Lurks = from.Lurks,
                    // With more zombies on the server more come back too: a cleared zone is full again after the same time.
                    PerTick = numbers[i] > 0 ? Mathf.Max(0f, from.RefillPerMinute) * targets[i] / numbers[i] / TicksPerMinute : 0f,
                };
                made.Shuffle(zone.Places);
                var kinds = new List<int>();
                var weights = new List<int>();
                foreach (var kind in from.Kinds ?? Array.Empty<ZombieZoneLayout.Kind>())
                {
                    var index = Array.FindIndex(definitions, d => d != null && d.Id == kind.ZombieId);
                    if (index < 0 || kind.Weight <= 0) continue;
                    kinds.Add(index);
                    weights.Add(kind.Weight);
                    zone.TotalWeight += kind.Weight;
                }

                (zone.Kinds, zone.Weights) = (kinds.ToArray(), weights.ToArray());
                made._zones[i] = zone;
            }

            return made;
        }

        /// <summary>
        /// Spreads a total over zones in the proportion of their numbers, to whole zombies: every zone gets its share rounded down,
        /// and the ones that lost most by it get one more until the total is used up. Null when all numbers are 0.
        /// </summary>
        public static int[] Share(IReadOnlyList<int> numbers, int total)
        {
            var sum = 0L;
            for (var i = 0; i < numbers.Count; i++) sum += numbers[i];
            if (sum <= 0L || total <= 0)
            {
                return null;
            }

            var shares = new int[numbers.Count];
            var rests = new long[numbers.Count];
            var left = total;
            for (var i = 0; i < shares.Length; i++)
            {
                var exact = (long)numbers[i] * total;
                shares[i] = (int)(exact / sum);
                rests[i] = exact % sum;
                left -= shares[i];
            }

            for (; left > 0; left--)
            {
                var most = 0;
                for (var i = 1; i < rests.Length; i++)
                {
                    if (rests[i] > rests[most]) most = i;
                }

                shares[most]++;
                rests[most] = -1L;
            }

            return shares;
        }

        /// <summary>One tick passes for the zones that miss some. Call it once per tick, with <see cref="Alive"/> filled.</summary>
        public void Pass()
        {
            for (var i = 0; i < _zones.Length; i++)
            {
                var zone = _zones[i];
                if (_alive[i] >= zone.Target)
                {
                    zone.Credit = 0f; // no store of missed turns
                    zone.Failed = zone.Waiting = false;
                }
                else
                {
                    zone.Credit = Mathf.Min(1f + zone.PerTick, zone.Credit + zone.PerTick); // one turn, and what is left of a tick
                }
            }
        }

        /// <summary>
        /// One turn of the server's refill: a zombie for one zone. The server has few turns (6 per second), so a zone where players
        /// stand must not use them up: one whose last try failed is looked at first, and when it fails again the same turn goes to
        /// one that can have a zombie. So the blocked cost the others nothing, and are not forgotten when the players leave.
        /// </summary>
        /// <returns>The zone that got one, -1 = none.</returns>
        public int Turn(uint tick, Spawner spawn, out int failures)
        {
            failures = 0;
            for (var i = 0; i < TriesPerTurn; i++)
            {
                var zone = Next(tick, i == 0);
                if (zone < 0) break;
                var spawned = spawn(zone, tick, out var playersInTheWay);
                Tried(zone, spawned, playersInTheWay, tick);
                if (spawned)
                {
                    _alive[zone]++;
                    return zone;
                }

                if (!playersInTheWay) failures++;
            }

            return -1;
        }

        /// <summary>
        /// The zone that is tried next: of those whose turn it is by their own rate the one that misses most. Those whose last try
        /// failed come before or after all others, the one that was tried longest ago first. -1 = none.
        /// </summary>
        public int Next(uint tick, bool failedFirst = false)
        {
            var next = -1;
            for (var i = 0; i < _zones.Length; i++)
            {
                var zone = _zones[i];
                if (zone.Credit < 1f || tick < zone.RetryAt || _alive[i] >= zone.Target)
                {
                    continue;
                }

                if (next < 0 || IsBefore(i, next, failedFirst)) next = i;
            }

            return next;
        }

        private bool IsBefore(int a, int b, bool failedFirst)
        {
            Zone one = _zones[a], other = _zones[b];
            if (one.Failed != other.Failed) return one.Failed == failedFirst;
            int gap = one.Target - _alive[a], best = other.Target - _alive[b];
            return !one.Failed && gap != best ? gap > best : one.LastTurn < other.LastTurn;
        }

        /// <summary>What became of the try in a zone.</summary>
        /// <param name="playersInTheWay">It failed because players are too near or could see it.</param>
        public void Tried(int zone, bool spawned, bool playersInTheWay, uint tick)
        {
            var z = _zones[zone];
            z.LastTurn = tick;
            z.Failed = !spawned;
            z.Waiting = !spawned && playersInTheWay;
            if (spawned) z.Credit -= 1f;
            else z.RetryAt = tick + RetryTicks;
        }

        /// <summary>How many places one try in the zone looks at.</summary>
        public int AttemptsIn(int zone) => Mathf.Min(Attempts, _zones[zone].Places.Length);

        public Vector3 NextPlace(int zone)
        {
            var z = _zones[zone];
            var place = z.Places[z.Next];
            z.Next = (z.Next + 1) % z.Places.Length;
            return place;
        }

        /// <summary>One of the zone's kinds by weight: an index in the catalog, or -1 when it names none.</summary>
        public int PickKind(int zone)
        {
            var z = _zones[zone];
            if (z.TotalWeight <= 0)
            {
                return -1;
            }

            var left = (int)(Random() % (uint)z.TotalWeight);
            for (var i = 0; i < z.Weights.Length - 1; i++)
            {
                if (left < z.Weights[i]) return z.Kinds[i];
                left -= z.Weights[i];
            }

            return z.Kinds[z.Kinds.Length - 1];
        }

        /// <summary>
        /// For the statistics: <c>{"id":[alive,target],...}</c>, with <c>,"waiting"</c> as a third value while players keep it from
        /// filling up.
        /// </summary>
        public void AppendJson(StringBuilder json)
        {
            json.Append('{');
            for (var i = 0; i < _zones.Length; i++)
            {
                json.Append(i > 0 ? ",\"" : "\"").Append(_zones[i].Id).Append("\":[")
                    .Append(_alive[i].ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(_zones[i].Target.ToString(CultureInfo.InvariantCulture)).Append(_zones[i].Waiting ? ",\"waiting\"]" : "]");
            }

            json.Append('}');
        }

        private void Shuffle(Vector3[] places)
        {
            for (var i = places.Length - 1; i > 0; i--)
            {
                var j = (int)(Random() % (uint)(i + 1));
                (places[i], places[j]) = (places[j], places[i]);
            }
        }

        private uint Random()
        {
            _random ^= _random << 13;
            _random ^= _random >> 17;
            _random ^= _random << 5;
            return _random >> 8;
        }
    }
}
