using Game.Net;
using UnityEngine;
using UnityEngine.AI;

namespace Game.Zombies
{
    /// <summary>
    /// Whether a zombie can stand at a place of the painted zones (ADR 032). The spawn editor asks it when the places are made, the
    /// server when it starts: the map may have changed in between.
    /// </summary>
    public static class ZombiePlaceCheck
    {
        /// <summary>Ground at the feet, and nothing solid where the body will be.</summary>
        public static bool HasRoom(Vector3 feet) =>
            Physics.Raycast(feet + Vector3.up * 0.3f, Vector3.down, 0.6f, GameLayers.LevelMask, QueryTriggerInteraction.Ignore) &&
            !Physics.CheckCapsule(feet + Vector3.up * 0.7f, feet + Vector3.up * 1.6f, 0.5f, GameLayers.LevelMask, QueryTriggerInteraction.Ignore);

        /// <summary>It is part of the level's paths (<see cref="MapInfo.ZombiePaths"/>), which must be loaded.</summary>
        public static bool OnPaths(Vector3 feet) =>
            NavMesh.SamplePosition(feet, out var hit, 1f, NavMesh.AllAreas) && Mathf.Abs(hit.position.y - feet.y) < 0.6f;

        /// <summary>False on a level without paths: there nothing can be said about them.</summary>
        public static bool AnyOnPaths(Vector3[] places)
        {
            foreach (var place in places)
            {
                if (OnPaths(place)) return true;
            }

            return false;
        }
    }
}
