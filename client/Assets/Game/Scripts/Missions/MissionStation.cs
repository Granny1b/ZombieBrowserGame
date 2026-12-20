using System.Collections.Generic;
using Game.Net;
using UnityEngine;

namespace Game.Missions
{
    /// <summary>
    /// A place on the map where a step of a mission is done (ADR 013). Its position is where the player stands, on the ground.
    /// The map generator makes them from the map's own markers; server and clients both have them.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MissionStation : MonoBehaviour
    {
        [Tooltip("e.g. T03-1. The steps of a mission name it.")]
        public string StationId = string.Empty;

        private void OnDrawGizmos()
        {
            Gizmos.color = new Color(1f, 0.75f, 0.2f);
            Gizmos.DrawWireSphere(transform.position + Vector3.up, 0.5f);
            Gizmos.DrawLine(transform.position, transform.position + Vector3.up * 3f);
        }
    }

    /// <summary>Where the steps of every mission are on the loaded map. A mission whose places are not all there is off.</summary>
    public sealed class MissionPlaces
    {
        private readonly Vector3[][] _places;

        public MissionPlaces(MissionCatalog catalog, IReadOnlyDictionary<string, Vector3> stations)
        {
            Catalog = catalog;
            _places = new Vector3[catalog.Missions.Length][];
            for (var i = 0; i < _places.Length; i++)
            {
                _places[i] = Find(catalog.Missions[i], stations);
                Available += _places[i] != null ? 1 : 0;
            }
        }

        public MissionCatalog Catalog { get; }

        /// <summary>Missions that can be done on this map.</summary>
        public int Available { get; }

        public int Count => _places.Length;

        public bool Has(int mission) => mission >= 0 && mission < _places.Length && _places[mission] != null;

        public Vector3 Of(int mission, int step) => _places[mission][step];

        /// <summary>The stations of the loaded scene. Of two with the same id the first one counts.</summary>
        public static MissionPlaces OfScene(MissionCatalog catalog)
        {
            var stations = new Dictionary<string, Vector3>();
            foreach (var station in Object.FindObjectsByType<MissionStation>(FindObjectsInactive.Exclude, FindObjectsSortMode.InstanceID))
            {
                stations.TryAdd(station.StationId, station.transform.position);
            }

            return new MissionPlaces(catalog, stations);
        }

        private static Vector3[] Find(MissionDefinition mission, IReadOnlyDictionary<string, Vector3> stations)
        {
            if (mission == null || mission.Steps.Length == 0)
            {
                return null;
            }

            var places = new Vector3[mission.Steps.Length];
            for (var i = 0; i < places.Length; i++)
            {
                if (!stations.TryGetValue(mission.Steps[i].StationId, out places[i]))
                {
                    return null;
                }
            }

            return places;
        }
    }

    /// <summary>Who is close enough to a station: the same rule for the prompt and for the server.</summary>
    public static class MissionReach
    {
        /// <summary>Another floor is not the same place.</summary>
        private const float MaxHeight = 2f;

        private const float ChestHeight = 1.2f;

        /// <summary>A client offers a little less than the server allows: it may be a step ahead of the server.</summary>
        public const float ClientMargin = 0.3f;

        public static bool IsNear(Vector3 feet, Vector3 place, float metres)
        {
            var to = place - feet;
            return Mathf.Abs(to.y) <= MaxHeight && to.x * to.x + to.z * to.z <= metres * metres;
        }

        /// <summary>No wall between the eye and the place. What the player works on stands behind that place, so it does not count.</summary>
        public static bool IsInSight(Vector3 eye, Vector3 place)
        {
            var to = place + Vector3.up * ChestHeight - eye;
            var distance = to.magnitude;
            return distance < 0.1f ||
                   !Physics.Raycast(eye, to / distance, distance, GameLayers.SightMask, QueryTriggerInteraction.Ignore);
        }
    }
}
