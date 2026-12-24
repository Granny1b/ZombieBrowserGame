using Game.Net;
using UnityEngine;
using UnityEngine.AI;

namespace Game.Zombies.Server
{
    /// <summary>
    /// Whether a zombie can stand at a place of the painted zones (ADR 032). The spawn editor asks it when the places are made, the
    /// server when it starts: the map may have changed in between. The server also finds places for guards with it (ADR 038). It is here and not beside the zones, because a client build that
    /// asks Unity's navigation anything carries that whole module.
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

        /// <summary>The nearest walkable place, on the same floor if there is one; else the top of what is there, like a hill's.</summary>
        public static bool TryStandNear(Vector3 wanted, bool hasPaths, out Vector3 feet)
        {
            feet = wanted;
            if (hasPaths && NavMesh.SamplePosition(wanted, out var same, 3f, NavMesh.AllAreas))
            {
                feet = same.position;
            }
            else if (!Physics.Raycast(wanted + Vector3.up * 40f, Vector3.down, out var top, 80f, GameLayers.LevelMask, QueryTriggerInteraction.Ignore))
            {
                return false;
            }
            else
            {
                feet = top.point;
                if (hasPaths && NavMesh.SamplePosition(feet, out var near, 2f, NavMesh.AllAreas)) feet = near.position;
            }

            // The paths are a little above or below the ground itself.
            if (Physics.Raycast(feet + Vector3.up * 0.5f, Vector3.down, out var ground, 1f, GameLayers.LevelMask, QueryTriggerInteraction.Ignore))
            {
                feet = ground.point;
            }

            return true;
        }

        private static readonly Vector3[] Corners = new Vector3[64];
        private static NavMeshPath _path;

        /// <summary>Whether one can walk from a place to within 4 m of another, in at most so many metres.</summary>
        public static bool TryWay(Vector3 from, Vector3 to, float longest, out Vector3 end)
        {
            end = to;
            _path ??= new NavMeshPath();
            if (!NavMesh.SamplePosition(from, out var a, 1f, NavMesh.AllAreas) || !NavMesh.SamplePosition(to, out var b, 4f, NavMesh.AllAreas) ||
                !NavMesh.CalculatePath(a.position, b.position, NavMesh.AllAreas, _path) || _path.status != NavMeshPathStatus.PathComplete)
            {
                return false;
            }

            end = b.position;
            var count = _path.GetCornersNonAlloc(Corners);
            var metres = 0f;
            for (var i = 1; i < count; i++) metres += Vector3.Distance(Corners[i - 1], Corners[i]);
            return count < Corners.Length && metres <= longest;
        }
    }
}
