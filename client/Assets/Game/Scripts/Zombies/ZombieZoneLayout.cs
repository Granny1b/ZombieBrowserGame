using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Zombies
{
    /// <summary>
    /// Where zombies live on one map (ADR 032): zones painted on a grid, how many live in each, which kinds and how fast they come
    /// back, and the checked places where one can appear. Made with Tools > Zombie Spawn Editor, one file per map in
    /// <see cref="Folder"/>. Server only: it says where zombies are, so no client build may hold one
    /// (<see cref="ZombieZoneContent"/> brings it into a server's scene).
    /// </summary>
    public sealed class ZombieZoneLayout : ScriptableObject
    {
        public const string Folder = "Assets/Game/Content/Zombies/Maps";

        /// <summary>A cell holds a zone's number in one byte, 0 = none.</summary>
        public const int MaxZones = 255;
        public const int MaxAlive = ZombieLaunchOptions.MaxZombies;
        public const float MaxRefillPerMinute = 600f;
        public const float MaxApartM = 200f;
        public const float DefaultCellM = 8f;

        [Serializable]
        public struct Kind
        {
            [Tooltip("e.g. zombie.infected")]
            public string ZombieId;

            [Tooltip("How often it is chosen compared with the other kinds of the zone. 0 = never.")]
            public int Weight;
        }

        [Serializable]
        public sealed class Zone
        {
            [Tooltip("Stable within the map: the server's statistics use it.")]
            public string Id = string.Empty;
            public string Name = string.Empty;
            public Color32 Colour = new Color32(230, 120, 60, 255);

            [Tooltip("How many live here. A server with another total keeps the shares.")]
            public int Alive;

            [Tooltip("How many dead ones are replaced per minute while some are missing. 0 = never.")]
            public float RefillPerMinute;

            [Tooltip("A new one appears at least this far from every other zombie, metres, and the places are as sparse. For lone " +
                     "zombies in the country. 0 = no rule.")]
            public float ApartM;

            [Tooltip("They stand still, beside a tree where there is one, until they notice somebody.")]
            public bool Lurks;

            [Tooltip("Empty = the types that fit the tier of the map there, as without zones.")]
            public Kind[] Kinds = Array.Empty<Kind>();
        }

        public string MapId = string.Empty;

        [Tooltip("What the map was like when the places were checked last.")]
        public string MapFingerprint = string.Empty;

        public Zone[] Zones = Array.Empty<Zone>();

        // The grid, seen from above: x to the east, then z to the north, starting at Origin.
        public Vector2 Origin;
        public float CellM = DefaultCellM;
        public int Width;
        public int Height;

        /// <summary>For each cell the zone's index + 1; 0 = no zombies.</summary>
        public byte[] Cells = Array.Empty<byte>();

        /// <summary>Feet positions with room to stand and a way to the players. The cell under one says which zone it belongs to.</summary>
        public Vector3[] Places = Array.Empty<Vector3>();

        /// <summary>The cell at a place, -1 outside the grid.</summary>
        public int CellAt(float x, float z)
        {
            var column = Mathf.FloorToInt((x - Origin.x) / CellM);
            var row = Mathf.FloorToInt((z - Origin.y) / CellM);
            return column >= 0 && row >= 0 && column < Width && row < Height ? row * Width + column : -1;
        }

        /// <summary>The middle of a cell, at height 0.</summary>
        public Vector3 CentreOf(int cell) =>
            new Vector3(Origin.x + (cell % Width + 0.5f) * CellM, 0f, Origin.y + (cell / Width + 0.5f) * CellM);

        /// <summary>The index in <see cref="Zones"/>, -1 = none.</summary>
        public int ZoneAt(Vector3 place) => ZoneAtCell(CellAt(place.x, place.z));

        /// <summary>The index in <see cref="Zones"/> of a cell, -1 = none.</summary>
        public int ZoneAtCell(int cell) => cell < 0 || cell >= Cells.Length || Cells[cell] > Zones.Length ? -1 : Cells[cell] - 1;

        /// <summary>
        /// What makes it useless for a server, in words for the owner. These stop a server build; what is only odd is for the
        /// window to say. Empty = fine.
        /// </summary>
        /// <param name="knowsKind">Whether a type of that id exists.</param>
        public List<string> Problems(Func<string, bool> knowsKind)
        {
            var problems = new List<string>();
            if (Zones.Length > MaxZones) problems.Add($"There are {Zones.Length} zones, at most {MaxZones} are possible.");
            if (!(CellM >= 1f && CellM <= 100f) || Width < 0 || Height < 0 || Cells.Length != Width * Height)
            {
                problems.Add("The painted grid is damaged. Take the file back from git, or start again from the map's own zones.");
                return problems;
            }

            foreach (var cell in Cells)
            {
                if (cell <= Zones.Length) continue;
                problems.Add("Something is painted with a zone that does not exist. Take the file back from git, or paint it again.");
                break;
            }

            var places = new int[Zones.Length];
            foreach (var place in Places)
            {
                var zone = ZoneAt(place);
                if (zone >= 0) places[zone]++;
            }

            var ids = new HashSet<string>(StringComparer.Ordinal);
            var alive = 0;
            for (var i = 0; i < Zones.Length; i++)
            {
                var zone = Zones[i];
                var name = string.IsNullOrWhiteSpace(zone.Name) ? $"Zone {i + 1}" : $"\"{zone.Name}\"";
                if (string.IsNullOrWhiteSpace(zone.Name)) problems.Add($"{name} has no name.");
                if (!IsId(zone.Id)) problems.Add($"{name}: the id \"{zone.Id}\" may only have small letters, digits, dots and dashes.");
                else if (!ids.Add(zone.Id)) problems.Add($"{name}: the id \"{zone.Id}\" is used twice.");
                if (zone.Alive < 0 || zone.Alive > MaxAlive) problems.Add($"{name}: the number alive must be 0 to {MaxAlive}.");
                else alive += zone.Alive;
                if (!(zone.RefillPerMinute >= 0f && zone.RefillPerMinute <= MaxRefillPerMinute))
                {
                    problems.Add($"{name}: the number that comes back per minute must be 0 to {MaxRefillPerMinute:0}.");
                }

                if (!(zone.ApartM >= 0f && zone.ApartM <= MaxApartM)) problems.Add($"{name}: the distance between them must be 0 to {MaxApartM:0} m.");

                if (zone.Alive > 0 && places[i] == 0)
                {
                    problems.Add($"{name}: {zone.Alive} zombies should live here, but there is no place for one. Paint it somewhere they can walk.");
                }

                var weight = 0L;
                foreach (var kind in zone.Kinds ?? Array.Empty<Kind>())
                {
                    if (!knowsKind(kind.ZombieId)) problems.Add($"{name}: there is no kind of zombie called \"{kind.ZombieId}\".");
                    if (kind.Weight < 0 || kind.Weight > 10000) problems.Add($"{name}: the weight of \"{kind.ZombieId}\" must be 0 to 10000.");
                    else weight += kind.Weight;
                }

                if (zone.Kinds != null && zone.Kinds.Length > 0 && weight == 0L) problems.Add($"{name}: all its kinds have the weight 0.");
            }

            if (Zones.Length > 0 && alive == 0) problems.Add("No zone has any zombies.");
            return problems;
        }

        /// <summary>Goes into the statistics as it is, so nothing that would need quoting.</summary>
        private static bool IsId(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            foreach (var c in id)
            {
                if (!(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '-' || c == '.')) return false;
            }

            return true;
        }
    }
}
