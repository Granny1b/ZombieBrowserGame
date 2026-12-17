using System;
using System.Linq;
using Game.Inventory;
using Game.Net;
using UnityEditor;
using UnityEngine;

namespace Game.SafeZone.Editor
{
    /// <summary>
    /// Puts the safe zones of a <see cref="SafeZoneLayout"/> into a map that is being made. The chest and the quest giver stand at
    /// the root of the scene, with a collider each: the same for the server and the clients, also without the bought art.
    /// </summary>
    public static class SafeZoneBuilder
    {
        private const string MaterialPath = "Assets/Game/Placeholders/Materials/GreyBox_Block.mat";
        private static readonly Vector3 ChestSize = new Vector3(1.2f, 0.8f, 0.7f);

        // How far from the height in the layout the ground may be.
        private const float Near = 0.5f;
        private const float Above = 3f;
        private const float Below = 8f;

        /// <summary>Adds everything of the map's layout. Returns how many zones; 0 without a layout.</summary>
        public static int Add(MapInfo map)
        {
            var layout = SafeZoneLayout.Load(map.MapId);
            if (layout == null)
            {
                return 0;
            }

            var problems = layout.Problems();
            if (problems.Count > 0)
            {
                throw new InvalidOperationException($"{AssetDatabase.GetAssetPath(layout)}: {string.Join(" ", problems)}");
            }

            Physics.SyncTransforms();
            foreach (var zone in layout.Zones)
            {
                map.Zones = map.Zones.Append(ZoneOf(zone)).ToArray();
                AddStash(zone);
                AddQuestGiver(zone);
                Physics.SyncTransforms();
                foreach (var name in new[] { StashName(zone), QuestGiverName(zone) })
                {
                    var thing = map.gameObject.scene.GetRootGameObjects().First(r => r.name == name);
                    if (RoomProblem(thing) is { } problem)
                    {
                        throw new InvalidOperationException($"{name}: {problem}");
                    }
                }
            }

            return layout.Zones.Length;
        }

        public static MapZone ZoneOf(SafeZoneLayout.Zone zone) =>
            new MapZone { Id = zone.Id, Name = zone.Name, Centre = zone.Centre, Radius = zone.Radius, IsSafe = true };

        internal static string StashName(SafeZoneLayout.Zone zone) => $"Stash {zone.Id}";

        internal static string QuestGiverName(SafeZoneLayout.Zone zone) => $"Quest giver {zone.Id}";

        /// <summary>Why nobody could use it, or null: a player must find room in front of it, and see the lid from there.</summary>
        internal static string RoomProblem(GameObject thing)
        {
            var front = thing.transform.position + thing.transform.forward * 1.5f;
            if (!Physics.Raycast(front + Vector3.up, Vector3.down, out var ground, 2f, GameLayers.LevelMask, QueryTriggerInteraction.Ignore))
            {
                return "there is no ground in front of it.";
            }

            if (Physics.CheckCapsule(ground.point + Vector3.up * 0.45f, ground.point + Vector3.up * 1.45f, 0.35f, GameLayers.LevelMask,
                    QueryTriggerInteraction.Ignore))
            {
                return "there is no room in front of it.";
            }

            var chest = thing.GetComponent<StashChest>();
            return chest != null && Physics.Linecast(ground.point + Vector3.up * 1.6f, chest.Place, GameLayers.LevelMask, QueryTriggerInteraction.Ignore)
                ? "something hides its lid."
                : null;
        }

        private static void AddStash(SafeZoneLayout.Zone zone)
        {
            var root = Root(StashName(zone), zone.Stash);
            root.AddComponent<StashChest>().LidHeight = ChestSize.y;
            var box = root.AddComponent<BoxCollider>();
            box.size = ChestSize;
            box.center = Vector3.up * (ChestSize.y / 2f);
            var look = Shape(root, PrimitiveType.Cube, box.center, ChestSize);
            AddProp(root, SafeZoneProp.StashId, look);
        }

        private static void AddQuestGiver(SafeZoneLayout.Zone zone)
        {
            var root = Root(QuestGiverName(zone), zone.QuestGiver);
            root.AddComponent<QuestGiver>().Name = zone.QuestGiverName;
            var body = root.AddComponent<CapsuleCollider>();
            body.height = 1.8f;
            body.radius = 0.3f;
            body.center = Vector3.up * 0.9f;
            var look = Shape(root, PrimitiveType.Capsule, body.center, new Vector3(0.6f, 0.9f, 0.6f));
            AddProp(root, SafeZoneProp.QuestGiverId, look);
        }

        private static void AddProp(GameObject root, string id, GameObject look)
        {
            var prop = root.AddComponent<SafeZoneProp>();
            prop.AssetId = id;
            prop.Placeholder = look;
        }

        private static GameObject Root(string name, SafeZoneLayout.Spot spot)
        {
            // First close by, so that it does not land on the roof above the place that was meant.
            if (!Physics.Raycast(spot.Position + Vector3.up * Near, Vector3.down, out var ground, 2f * Near, GameLayers.LevelMask, QueryTriggerInteraction.Ignore) &&
                !Physics.Raycast(spot.Position + Vector3.up * Above, Vector3.down, out ground, Above + Below, GameLayers.LevelMask, QueryTriggerInteraction.Ignore))
            {
                throw new InvalidOperationException($"{name}: there is no ground at {spot.Position}.");
            }

            var root = new GameObject(name) { layer = GameLayers.Level };
            root.transform.SetPositionAndRotation(ground.point, Quaternion.Euler(0f, spot.Yaw, 0f));
            return root;
        }

        private static GameObject Shape(GameObject root, PrimitiveType type, Vector3 centre, Vector3 scale)
        {
            var look = GameObject.CreatePrimitive(type);
            UnityEngine.Object.DestroyImmediate(look.GetComponent<Collider>());
            look.name = "Placeholder";
            look.transform.SetParent(root.transform, false);
            look.transform.localPosition = centre;
            look.transform.localScale = scale;
            look.GetComponent<Renderer>().sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            return look;
        }
    }
}
