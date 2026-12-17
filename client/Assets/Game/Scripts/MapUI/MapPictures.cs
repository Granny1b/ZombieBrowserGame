using System;
using System.Collections.Generic;
using Game.Net;
using UnityEngine;

namespace Game.MapUI
{
    /// <summary>What players read for a zone of the map.</summary>
    [Serializable]
    public struct MapPlace
    {
        [Tooltip("The zone's id in MapInfo, e.g. west-harbour")]
        public string ZoneId;

        [Tooltip("e.g. West Harbour")]
        public string Name;

        [Tooltip("The icon's name in the local art, e.g. Home. Without the art the pin shows the risk as a number.")]
        public string Icon;
    }

    /// <summary>A map seen from straight above, north up.</summary>
    [Serializable]
    public sealed class MapPicture
    {
        [Tooltip("MapInfo.MapId, e.g. aldervale")]
        public string MapId = string.Empty;

        [Tooltip("What players read, e.g. Alder Vale")]
        public string Title = string.Empty;

        [Tooltip("Asset id of the picture in the local registry, e.g. ui.map.aldervale. Without it a dark square with a grid is shown.")]
        public string PictureId = string.Empty;

        [Min(1f), Tooltip("How many metres the picture shows from edge to edge. It is square.")]
        public float WidthM = 400f;

        [Tooltip("The place in the world (x, z) that is in the middle of the picture.")]
        public Vector2 Centre;

        public MapPlace[] Places = Array.Empty<MapPlace>();

        public MapArea Area => new MapArea(Centre, WidthM);

        public bool TryFind(string zoneId, out MapPlace place)
        {
            foreach (var p in Places)
            {
                if (p.ZoneId == zoneId)
                {
                    place = p;
                    return true;
                }
            }

            place = default;
            return false;
        }

        /// <summary>What is wrong, in plain words.</summary>
        /// <param name="zones">The zones of that map, null = not known here.</param>
        public void Validate(MapZone[] zones, List<string> problems)
        {
            var name = string.IsNullOrWhiteSpace(Title) ? MapId : Title;
            if (string.IsNullOrWhiteSpace(MapId)) problems.Add("A map has no id.");
            if (string.IsNullOrWhiteSpace(Title)) problems.Add($"{MapId}: the map has no name.");
            if (string.IsNullOrWhiteSpace(PictureId)) problems.Add($"{name}: no picture is named.");
            if (!(WidthM >= 1f && WidthM <= 100000f)) problems.Add($"{name}: the width must be 1 to 100000 metres.");
            if (!IsNumber(Centre.x) || !IsNumber(Centre.y)) problems.Add($"{name}: the middle of the picture is not a place.");
            var seen = new HashSet<string>();
            foreach (var place in Places)
            {
                if (string.IsNullOrWhiteSpace(place.ZoneId)) problems.Add($"{name}: a place has no zone.");
                else if (!seen.Add(place.ZoneId)) problems.Add($"{name}: the zone {place.ZoneId} is there twice.");
                if (string.IsNullOrWhiteSpace(place.Name)) problems.Add($"{name}: the place for {place.ZoneId} has no name.");
                if (string.IsNullOrWhiteSpace(place.Icon)) problems.Add($"{name}: the place for {place.ZoneId} has no sign.");
                if (zones != null && !Array.Exists(zones, z => z.Id == place.ZoneId)) problems.Add($"{name}: the map has no zone {place.ZoneId}.");
            }

            foreach (var zone in zones ?? Array.Empty<MapZone>())
            {
                if (!seen.Contains(zone.Id)) problems.Add($"{name}: the zone {zone.Id} has no line here, so players read \"{zone.Name}\".");
                var uv = Area.ToUv(zone.Centre);
                if (uv.x < 0f || uv.x > 1f || uv.y < 0f || uv.y > 1f) problems.Add($"{name}: the zone {zone.Id} is outside the picture.");
            }
        }

        private static bool IsNumber(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }

    /// <summary>The pictures and place names of all maps. Only names and numbers: the picture itself is bought art, found by id.</summary>
    [CreateAssetMenu(menuName = "Game/Map/Map Pictures", fileName = "MapPictures")]
    public sealed class MapPictures : ScriptableObject
    {
        public const string ResourcePath = "MapPictures";

        public MapPicture[] Maps = Array.Empty<MapPicture>();

        public static MapPictures Load() => Resources.Load<MapPictures>(ResourcePath);

        /// <summary>The picture of a map, else a plain one: 400 m around zero.</summary>
        public static MapPicture For(MapPictures all, string mapId)
        {
            if (all != null && !string.IsNullOrEmpty(mapId))
            {
                foreach (var map in all.Maps)
                {
                    if (map.MapId == mapId && map.WidthM >= 1f)
                    {
                        return map;
                    }
                }
            }

            return new MapPicture { MapId = mapId ?? string.Empty, Title = "Map" };
        }

        public List<string> Validate()
        {
            var problems = new List<string>();
            var seen = new HashSet<string>();
            foreach (var map in Maps)
            {
                map.Validate(null, problems);
                if (!seen.Add(map.MapId)) problems.Add($"The map {map.MapId} is there twice.");
            }

            return problems;
        }
    }
}
