using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Net
{
    /// <summary>A part of a map: where zombies live and how dangerous it is there, or where nobody fights.</summary>
    [Serializable]
    public struct MapZone
    {
        [Tooltip("Stable id within the map, e.g. west-harbour")]
        public string Id;

        [Tooltip("What players read")]
        public string Name;

        public Vector3 Centre;

        [Tooltip("Metres. The zone is a circle seen from above: it has no height.")]
        public float Radius;

        [Tooltip("How dangerous it is, 1 to 5. 0 = says nothing about it.")]
        public int Tier;

        [Tooltip("Nobody attacks here and zombies stay out.")]
        public bool IsSafe;

        [Tooltip("Its places in the map's ground points: they lie one after another. Server only, like the points.")]
        public int FirstPoint;
        public int PointCount;

        /// <summary>
        /// Seen from above; the edge belongs to it. In whole centimetres, so that the owner, its replays and the server never
        /// differ: they predict with it.
        /// </summary>
        public bool Contains(Vector3 place)
        {
            var x = MapInfo.Centimetres(place.x) - MapInfo.Centimetres(Centre.x);
            var z = MapInfo.Centimetres(place.z) - MapInfo.Centimetres(Centre.z);
            var radius = MapInfo.Centimetres(Radius);
            return radius > 0 && x * x + z * z <= radius * radius;
        }
    }

    /// <summary>
    /// What the game needs to know about a built map (ADR 008). A scene without it plays by the old rules. Both sides log the map and its collider count at start: they must be equal, or every client is corrected.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MapInfo : MonoBehaviour
    {
        [Tooltip("For the logs, e.g. aldervale")]
        public string MapId = string.Empty;

        [Tooltip("Feet below this height are under water (or out of the world), metres.")]
        public float DrownHeight = -1000f;

        [Tooltip("A killed player comes back at a random spawn point instead of the one farthest from its killer.")]
        public bool RandomRespawn = true;

        [Tooltip("Places with room to stand, checked when the map was generated. Server only: client builds do not have them.")]
        public Vector3[] GroundPoints = Array.Empty<Vector3>();

        [Tooltip("Where zombies can walk (a NavMeshData, baked when the map was generated). Server only, like the ground points.")]
        public UnityEngine.Object ZombiePaths;

        [Tooltip("The parts of the map, the same on server and clients.")]
        public MapZone[] Zones = Array.Empty<MapZone>();

        /// <summary>The loaded map's, or null. Sets itself; tests set it by hand.</summary>
        public static MapInfo Active { get; set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Active = null;

        private void OnEnable() => Active = this;

        private void OnDisable()
        {
            if (Active == this)
            {
                Active = null;
            }
        }

        private void Start() // before any player exists
        {
            var colliders = 0;
            foreach (var found in FindObjectsByType<Collider>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                colliders += found.enabled ? 1 : 0;
            }

            Debug.Log($"[Map] {MapId}: {colliders} colliders, {GroundPoints.Length} ground points, {Zones.Length} zones, hash {StableHash.Format(ComputeHash())}");
        }

        /// <summary>Whether a place is in a safe zone of the loaded map. False without a map.</summary>
        public static bool IsSafe(Vector3 feet)
        {
            var map = Active;
            return map != null && map.IsSafeAt(feet);
        }

        /// <summary><see cref="IsSafe"/> for this map, loaded or not (the editor).</summary>
        public bool IsSafeAt(Vector3 feet)
        {
            for (var i = 0; i < Zones.Length; i++)
            {
                if (Zones[i].IsSafe && Zones[i].Contains(feet))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>The highest tier of the zones at a place, 0 = none.</summary>
        public int TierAt(Vector3 position)
        {
            var tier = 0;
            for (var i = 0; i < Zones.Length; i++)
            {
                if (Zones[i].Tier > tier && Zones[i].Contains(position))
                {
                    tier = Zones[i].Tier;
                }
            }

            return tier;
        }

        /// <summary>The zone a ground point was made for. False for a map without zones.</summary>
        /// <param name="groundPoint">Index in <see cref="GroundPoints"/>.</param>
        public bool TryZoneOfPoint(int groundPoint, out MapZone zone)
        {
            for (var i = 0; i < Zones.Length; i++)
            {
                if (groundPoint >= Zones[i].FirstPoint && groundPoint < Zones[i].FirstPoint + Zones[i].PointCount)
                {
                    zone = Zones[i];
                    return true;
                }
            }

            zone = default;
            return false;
        }

        /// <summary>Equal on server and clients that have the same rules: the map and its zones, without their names and points.</summary>
        public uint ComputeHash()
        {
            var hash = StableHash.Add(StableHash.Add(StableHash.Begin(), MapId), Zones.Length);
            for (var i = 0; i < Zones.Length; i++)
            {
                hash = StableHash.Add(hash, Zones[i].Id);
                hash = StableHash.Add(hash, (int)Centimetres(Zones[i].Centre.x));
                hash = StableHash.Add(hash, (int)Centimetres(Zones[i].Centre.y));
                hash = StableHash.Add(hash, (int)Centimetres(Zones[i].Centre.z));
                hash = StableHash.Add(hash, (int)Centimetres(Zones[i].Radius));
                hash = StableHash.Add(hash, Zones[i].Tier);
                hash = StableHash.Add(hash, Zones[i].IsSafe);
            }

            return hash;
        }

        internal static long Centimetres(float metres) => (long)Math.Round(metres * 100d);

        /// <summary>The <see cref="GroundPoints"/> within <paramref name="radius"/> metres of a place, seen from above.</summary>
        public List<Vector3> PointsNear(float x, float z, float radius)
        {
            var near = new List<Vector3>();
            foreach (var point in GroundPoints)
            {
                if ((point.x - x) * (point.x - x) + (point.z - z) * (point.z - z) <= radius * radius)
                {
                    near.Add(point);
                }
            }

            return near;
        }
    }

    /// <summary>Server: who has been under water for too long. Also ends a fall out of the world. Pure.</summary>
    public sealed class Drowning
    {
        /// <summary>How long a player can be under water.</summary>
        public const int Ticks = 3 * NetworkTimings.ServerTickRate;

        private readonly Dictionary<int, int> _under = new Dictionary<int, int>();

        /// <summary>One tick of a living player. True when it drowns in this tick.</summary>
        public bool Step(int entityId, float feetY, float drownHeight)
        {
            if (feetY >= drownHeight)
            {
                _under.Remove(entityId);
                return false;
            }

            _under.TryGetValue(entityId, out var ticks);
            if (++ticks < Ticks)
            {
                _under[entityId] = ticks;
                return false;
            }

            _under.Remove(entityId);
            return true;
        }

        public void Forget(int entityId) => _under.Remove(entityId);
    }
}
