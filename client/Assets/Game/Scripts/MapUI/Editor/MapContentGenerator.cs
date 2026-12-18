using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.DevTools.Editor;
using Game.Net;
using UnityEditor;
using UnityEngine;

namespace Game.MapUI.Editor
{
    /// <summary>
    /// Creates <c>MapPictures.asset</c> when it is missing (ADR 018); one that exists is never changed.
    /// Batch: <c>-executeMethod Game.MapUI.Editor.MapContentGenerator.CreateFromCommandLine</c>.
    /// </summary>
    public static class MapContentGenerator
    {
        public const string Folder = "Assets/Game/Content/Map/Resources";
        public const string AssetPath = Folder + "/" + MapPictures.ResourcePath + ".asset";

        [MenuItem("Tools/Setup/Create Map Content", priority = 8)]
        private static void CreateFromMenu() => Selection.activeObject = Ensure();

        public static MapPictures Ensure()
        {
            var pictures = AssetDatabase.LoadAssetAtPath<MapPictures>(AssetPath);
            if (pictures == null)
            {
                Directory.CreateDirectory(Folder);
                AssetDatabase.Refresh();
                pictures = ScriptableObject.CreateInstance<MapPictures>();
                pictures.Maps = new[] { AlderVale() };
                AssetDatabase.CreateAsset(pictures, AssetPath);
                AssetDatabase.SaveAssets();
            }

            return pictures;
        }

        public static void CreateFromCommandLine() => EditorTaskRunner.Run("Create Map Content", () =>
        {
            var problems = Ensure().Validate();
            if (problems.Count > 0)
            {
                throw new System.InvalidOperationException(string.Join("\n", problems));
            }
        });

        private static MapPicture AlderVale() => new MapPicture
        {
            MapId = "aldervale",
            Title = "Alder Vale",
            PictureId = "ui.map.aldervale",
            WidthM = 1650f,
            Places = new[]
            {
                Place("alder-crossing", "Alder Crossing", "Target"), Place("mill-end", "Mill End", "Lightning"),
                Place("st-brigid", "St Brigid", "Home"), Place("signal", "Signal Peak", "Lightning"),
                Place("cabin", "North shore cabin", "Home"), Place("orchard", "Moss Orchard", "Home"),
                Place("landing", "Reedwater landing", "Flag"), Place("camp", "Camp Juniper", "Fire"),
                Place("freight", "Western freight", "Ammo"), Place("evacuation", "East evacuation", "Biohazard"),
                Place("flax", "Flax farm", "Home"), Place("last-chance", "Last Chance", "Petrol"),
                Place("timber", "Timber cut", "Flag"), Place("crash", "Jackknife bend", "Vehicle"),
                Place("water-works", "County water", "Healing"), Place("cafe", "Relay café", "Message"),
                Place("breakwater", "Broken Narrows", "Vehicle"), Place("west-light", "West Light", "Star"),
                Place("alder-air-service", "Fort Kestrel", "GunShop"), Place("cargo-wreck", "Cargo 07", "Ammo"),
                Place("field-hospital", "Birch triage", "Healing"), Place("coastal-depot", "Tide Yard", "Vehicle"),
                Place("weather-ridge", "Weather Ridge", "Lightning"), Place("safe.coach_camp", "Coach camp", "Flag") /* the safe zone took the place of the population zone */,
                Place("south-terminal", "South terminal", "Vehicle"), Place("power-exchange", "Power exchange", "Lightning"),
                Place("pacific-mall", "Pacific Mall", "Star"), Place("west-harbour", "West Harbour", "Ammo"),
                Place("north-wood", "North wood", "Flag"), Place("western-pasture", "Western pasture", "Flag"),
                Place("east-wood", "East wood", "Flag"),
            },
        };

        private static MapPlace Place(string zone, string name, string icon) => new MapPlace { ZoneId = zone, Name = name, Icon = icon };
    }

    /// <summary>The list, what is wrong with it, and the picture with the zones of the open map on it.</summary>
    [CustomEditor(typeof(MapPictures))]
    public sealed class MapPicturesEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            var pictures = (MapPictures)target;
            var open = FindFirstObjectByType<MapInfo>();
            var problems = pictures.Validate();
            foreach (var map in pictures.Maps)
            {
                var picture = MapSkin.PictureOf(map.PictureId, Core.AssetRegistry.LocalOverride);
                if (picture != null && picture.width != picture.height)
                {
                    problems.Add($"{map.Title}: the picture is not square.");
                }

                var zones = open != null && open.MapId == map.MapId ? open.Zones : null;
                if (zones != null)
                {
                    map.Validate(zones, problems);
                }

                EditorGUILayout.Space();
                EditorGUILayout.LabelField(map.Title, EditorStyles.boldLabel);
                EditorGUILayout.HelpBox(picture == null ? "The picture is not on this computer." :
                    zones == null ? "Open the map's scene to see its zones here." : "The zones of the open map.", MessageType.Info);
                DrawMap(map, picture, zones);
            }

            foreach (var problem in problems.Distinct())
            {
                EditorGUILayout.HelpBox(problem, MessageType.Warning);
            }
        }

        private static void DrawMap(MapPicture map, Texture picture, IReadOnlyList<MapZone> zones)
        {
            var side = Mathf.Clamp(EditorGUIUtility.currentViewWidth - 40f, 100f, 700f);
            var rect = GUILayoutUtility.GetRect(side, side, GUILayout.ExpandWidth(false));
            EditorGUI.DrawRect(rect, new Color(0.1f, 0.15f, 0.17f));
            if (picture != null)
            {
                GUI.DrawTexture(rect, picture, ScaleMode.StretchToFill);
            }

            for (var i = 0; zones != null && i < zones.Count; i++)
            {
                var uv = map.Area.ToUv(zones[i].Centre);
                var at = new Vector2(rect.x + uv.x * rect.width, rect.yMax - uv.y * rect.height);
                EditorGUI.DrawRect(new Rect(at.x - 4f, at.y - 4f, 8f, 8f), MapWords.ColourOf(zones[i].Tier, zones[i].IsSafe));
                GUI.Label(new Rect(at.x + 6f, at.y - 9f, 200f, 18f), map.TryFind(zones[i].Id, out var place) ? place.Name : zones[i].Id, EditorStyles.whiteMiniLabel);
            }
        }
    }
}
