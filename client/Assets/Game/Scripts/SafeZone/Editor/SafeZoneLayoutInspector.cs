using System.Linq;
using Game.Inventory;
using Game.Net;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Game.SafeZone.Editor
{
    /// <summary>
    /// The inspector of a map's safe zones: says in words what is wrong, draws the zones in the Scene view, and can take over where
    /// somebody moved the chest and the quest giver to in the open scene.
    /// </summary>
    [CustomEditor(typeof(SafeZoneLayout))]
    public sealed class SafeZoneLayoutInspector : UnityEditor.Editor
    {
        private void OnEnable() => SceneView.duringSceneGui += Draw;

        private void OnDisable() => SceneView.duringSceneGui -= Draw;

        public override void OnInspectorGUI()
        {
            var layout = (SafeZoneLayout)target;
            EditorGUILayout.HelpBox("Players cannot be hurt inside a safe zone, and cannot attack from there. After a change: make the map " +
                                    "again (Tools > Setup), then publish server and website together.", MessageType.Info);
            DrawDefaultInspector();
            foreach (var problem in layout.Problems())
            {
                EditorGUILayout.HelpBox(problem, MessageType.Error);
            }

            var map = FindFirstObjectByType<MapInfo>();
            var isOpen = map != null && map.MapId == layout.name;
            using (new EditorGUI.DisabledScope(!isOpen))
            {
                if (GUILayout.Button(isOpen ? "Take over where chest and quest giver stand in the scene" : "Open this map's scene to take places over from it"))
                {
                    Undo.RecordObject(layout, "Take places from the scene");
                    TakeOver(layout);
                    EditorUtility.SetDirty(layout);
                }
            }
        }

        /// <summary>Of each zone: the chest and the quest giver that stand in it.</summary>
        public static void TakeOver(SafeZoneLayout layout)
        {
            var chests = FindObjectsByType<StashChest>(FindObjectsSortMode.None);
            var givers = FindObjectsByType<QuestGiver>(FindObjectsSortMode.None);
            foreach (var zone in layout.Zones)
            {
                var area = SafeZoneBuilder.ZoneOf(zone);
                zone.Stash = Where(chests.Select(c => c.transform), area, zone.Stash);
                zone.QuestGiver = Where(givers.Select(g => g.transform), area, zone.QuestGiver);
            }
        }

        private static SafeZoneLayout.Spot Where(System.Collections.Generic.IEnumerable<Transform> things, MapZone zone, SafeZoneLayout.Spot old)
        {
            var found = things.FirstOrDefault(t => zone.Contains(t.position));
            return found == null ? old : new SafeZoneLayout.Spot { Position = found.position, Yaw = found.eulerAngles.y };
        }

        private void Draw(SceneView view)
        {
            foreach (var zone in ((SafeZoneLayout)target).Zones)
            {
                Handles.color = new Color(0.4f, 0.9f, 0.5f);
                Handles.DrawWireDisc(zone.Centre, Vector3.up, zone.Radius, 3f);
                Handles.Label(zone.Centre, zone.Name);
                Handles.Label(zone.Stash.Position + Vector3.up, "Stash");
                Handles.Label(zone.QuestGiver.Position + Vector3.up * 2f, zone.QuestGiverName);
            }
        }
    }
}
