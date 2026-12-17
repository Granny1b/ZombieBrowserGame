using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Net
{
    /// <summary>
    /// What the game needs to know about a built map (ADR 008). A scene without it, like the grey box, plays by the old
    /// rules. Both sides log the map and its collider count at start: they must be equal, or every client is corrected.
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

        /// <summary>The loaded map's, or null.</summary>
        public static MapInfo Active { get; private set; }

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

            Debug.Log($"[Map] {MapId}: {colliders} colliders, {GroundPoints.Length} ground points");
        }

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
