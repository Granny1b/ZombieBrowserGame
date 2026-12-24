#if !UNITY_WEBGL || UNITY_EDITOR // no bots in a browser, and no walkable surfaces in its download
using Game.Missions;
using Game.Player;
using UnityEngine;
using UnityEngine.AI;

namespace Game.Net.FishNet.Missions
{
    /// <summary>
    /// A bot that does one mission (<c>-botMission T03</c>), over and over: walks from station to station, holds F like a player
    /// and empties the crate at the end. It knows only what a client knows, and the map's walkable surface where the build
    /// has it (server builds); without it the bot walks straight.
    /// </summary>
    public sealed class BotMissioner : IBotErrand
    {
        private const float PathSeconds = 1f;
        private const float LootSeconds = 12f;

        private readonly ClientMissions _missions;
        private readonly int _mission = -1;
        private readonly NavMeshPath _path = new NavMeshPath();
        private Vector3 _last;
        private float _stuckSince;
        private float _sideUntil;
        private float _nextPath;
        private float _lootUntil;
        private Vector3 _corner;

        public BotMissioner(ClientMissions missions, string station)
        {
            _missions = missions;
            for (var i = 0; missions.Places != null && i < missions.Places.Count; i++)
            {
                if (missions.Places.Has(i) &&
                    missions.Places.Catalog.Missions[i].Steps[0].StationId.StartsWith(station, System.StringComparison.OrdinalIgnoreCase))
                {
                    _mission = i;
                }
            }

            Debug.Log(_mission >= 0 ? $"[Bot] does the mission {missions.Places.Catalog.Missions[_mission].Id}" : $"[Bot] no mission at {station} on this map");
            if (NavMesh.CalculateTriangulation().vertices.Length == 0 && MapInfo.Active != null && MapInfo.Active.ZombiePaths is NavMeshData surface)
            {
                NavMesh.AddNavMeshData(surface);
            }

            missions.StepDone += (mission, last) =>
            {
                if (mission == _mission)
                {
                    Debug.Log($"[Bot] mission step done{(last ? ", it was the last one" : $", next is {missions.StepOf(mission) + 1}")}");
                    _lootUntil = last ? Time.time + LootSeconds : 0f;
                }
            };
        }

        public bool MayLoot => Time.time < _lootUntil;

        public PlayerInput Plan(PlayerInput input, Vector3 feet, Vector3 eye)
        {
            var now = Time.time;
            input.Move = Vector2.zero;
            input.Buttons = PlayerButtons.None;
            input.RequestedPosture = Posture.Stand;
            if (_mission < 0 || MayLoot || _missions.WaitSeconds(_mission, Time.unscaledTime) > 0)
            {
                return input;
            }

            var step = _missions.CurrentStep(_mission);
            var place = _missions.CurrentPlace(_mission);
            if (MissionReach.IsNear(feet, place, Mathf.Min(1f, step.RadiusM * 0.6f)))
            {
                if (step.Kind == MissionStepKind.Hold)
                {
                    _missions.Hold(_mission, Time.unscaledTime); // the missions' clock; the walk has the game's
                }

                return input;
            }

            if (now >= _nextPath || (Flat(_corner - feet)).sqrMagnitude < 0.25f)
            {
                _nextPath = now + PathSeconds;
                _corner = NextCorner(feet, place);
            }

            var to = Flat(_corner - feet);
            input.Yaw = Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg;
            input.Move = Vector2.up;
            if ((feet - _last).sqrMagnitude > 0.25f)
            {
                (_last, _stuckSince) = (feet, now);
            }
            else if (now - _stuckSince > 1.5f)
            {
                (_sideUntil, _stuckSince) = (now + 0.7f, now);
            }

            if (now < _sideUntil)
            {
                input.Yaw += 70f;
                input.Buttons = PlayerButtons.Jump;
            }

            return input;
        }

        private Vector3 NextCorner(Vector3 feet, Vector3 place)
        {
            if (!NavMesh.SamplePosition(feet, out var from, 2.5f, NavMesh.AllAreas) || !NavMesh.SamplePosition(place, out var to, 2.5f, NavMesh.AllAreas) ||
                !NavMesh.CalculatePath(from.position, to.position, NavMesh.AllAreas, _path))
            {
                return place;
            }

            foreach (var corner in _path.corners)
            {
                if (Flat(corner - feet).sqrMagnitude > 0.36f)
                {
                    return corner;
                }
            }

            return place;
        }

        private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);
    }
}
#endif
