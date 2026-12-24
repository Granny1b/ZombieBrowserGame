using System;
using Game.Net;
using UnityEngine;

namespace Game.Missions
{
    /// <summary>Which zone of the map a mission belongs to (ADR 029): that says how risky it is.</summary>
    public static class MissionZones
    {
        /// <summary>A place this close to the edge of a zone still belongs to it, metres.</summary>
        public const float BesideMetres = 60f;

        /// <summary>
        /// The most dangerous zone that one of the mission's places lies in; without one the nearest close by; else -1. A safe
        /// zone counts as no danger.
        /// </summary>
        public static int Of(MissionPlaces places, int mission, MapZone[] zones)
        {
            var best = -1;
            var steps = places.Catalog.Missions[mission].Steps.Length;
            for (var i = 0; i < zones.Length; i++)
            {
                for (var step = 0; step < steps; step++)
                {
                    if (zones[i].Contains(places.Of(mission, step)) && (best < 0 || RiskOf(zones, i) > RiskOf(zones, best)))
                    {
                        best = i;
                    }
                }
            }

            return best >= 0 ? best : Beside(places.Of(mission, 0), zones);
        }

        /// <summary>
        /// Where players look for it: the zone that most of its places lie in, of two the smaller one. Tide Yard lies inside the
        /// edge of West Harbour: its mission is as risky as the harbour, but it is found at Tide Yard.
        /// </summary>
        public static int Home(MissionPlaces places, int mission, MapZone[] zones)
        {
            var best = -1;
            var most = 0;
            var steps = places.Catalog.Missions[mission].Steps.Length;
            for (var i = 0; i < zones.Length; i++)
            {
                var inside = 0;
                for (var step = 0; step < steps; step++)
                {
                    inside += zones[i].Contains(places.Of(mission, step)) ? 1 : 0;
                }

                if (inside > most || inside == most && most > 0 && zones[i].Radius < zones[best].Radius)
                {
                    (best, most) = (i, inside);
                }
            }

            return best >= 0 ? best : Beside(places.Of(mission, 0), zones);
        }

        /// <summary>1 to 5, 0 = nobody knows.</summary>
        public static int RiskOf(MapZone[] zones, int zone) => zone < 0 || zones[zone].IsSafe ? 0 : zones[zone].Tier;

        private static int Beside(Vector3 place, MapZone[] zones)
        {
            var best = -1;
            var nearest = BesideMetres;
            for (var i = 0; i < zones.Length; i++)
            {
                var to = zones[i].Centre - place;
                var metres = Mathf.Sqrt(to.x * to.x + to.z * to.z) - zones[i].Radius;
                if (metres < nearest)
                {
                    (best, nearest) = (i, metres);
                }
            }

            return best;
        }
    }

    /// <summary>
    /// The missions of the loaded map in the order players read them (ADR 029), the same on the map and at the quest giver:
    /// what is started, then what is open with the low risk first, then what has to wait, the soonest first. Distances do not
    /// count: a list that changes while one walks cannot be clicked.
    /// </summary>
    public sealed class MissionList
    {
        private int[] _zones = Array.Empty<int>();
        private int[] _risks = Array.Empty<int>();
        private int[] _missions = Array.Empty<int>();
        private long[] _keys = Array.Empty<long>();

        public int Count { get; private set; }

        public int this[int row] => _missions[row];

        /// <summary>Its home: the place in <see cref="MapInfo.Zones"/>, -1 = none.</summary>
        public int ZoneOf(int mission) => _zones[mission];

        /// <summary>1 to 5, 0 = nobody knows.</summary>
        public int RiskOf(int mission) => _risks[mission];

        /// <summary>Looks at the map once: its places and zones do not move.</summary>
        public void Begin(MissionPlaces places, MapInfo map)
        {
            var count = places != null ? places.Count : 0;
            var zones = map != null && map.Zones != null ? map.Zones : Array.Empty<MapZone>();
            (_zones, _risks, _missions, _keys) = (new int[count], new int[count], new int[count], new long[count]);
            Count = 0;
            for (var i = 0; i < count; i++)
            {
                _zones[i] = places.Has(i) ? MissionZones.Home(places, i, zones) : -1;
                _risks[i] = places.Has(i) ? MissionZones.RiskOf(zones, MissionZones.Of(places, i, zones)) : 0;
            }
        }

        /// <summary>Puts them in order. Every frame if need be: no allocation.</summary>
        /// <param name="zone">Only the missions of this zone, -1 = all.</param>
        public void Sort(ClientMissions missions, float now, int zone = -1)
        {
            Count = 0;
            for (var i = 0; i < _zones.Length; i++)
            {
                if (missions.Places == null || !missions.Places.Has(i) || zone >= 0 && _zones[i] != zone)
                {
                    continue;
                }

                var wait = missions.WaitSeconds(i, now);
                var key = wait > 0 ? 1000L + wait : missions.IsStarted(i) ? 0L : _risks[i] > 0 ? _risks[i] : 9L;
                var at = Count++;
                for (; at > 0 && _keys[at - 1] > key; at--) // the same key: the order of the catalog
                {
                    (_keys[at], _missions[at]) = (_keys[at - 1], _missions[at - 1]);
                }

                (_keys[at], _missions[at]) = (key, i);
            }
        }
    }
}
