using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.SafeZone.Editor
{
    /// <summary>Makes the safe zones of our maps when there are none yet. Existing files are never changed.</summary>
    public static class SafeZoneContentGenerator
    {
        [MenuItem("Tools/Setup/Create Safe Zone Content", priority = 8)]
        public static void Ensure()
        {
            Directory.CreateDirectory(SafeZoneLayout.Folder);
            Create("greybox", new SafeZoneLayout.Zone
            {
                Id = "safe.test", Name = "Test camp", Centre = new Vector3(70f, 0f, 0f), Radius = 15f,
                Stash = new SafeZoneLayout.Spot { Position = new Vector3(72f, 0f, 4f), Yaw = 270f },
                QuestGiver = new SafeZoneLayout.Spot { Position = new Vector3(72f, 0f, -4f), Yaw = 270f },
                QuestGiverName = "The quartermaster",
            });
            Create("aldervale", new SafeZoneLayout.Zone
            {
                Id = "safe.coach_camp", Name = "Coach camp", Centre = new Vector3(277f, 30f, -568f), Radius = 40f,
                Stash = new SafeZoneLayout.Spot { Position = new Vector3(274f, 30f, -565f) },
                QuestGiver = new SafeZoneLayout.Spot { Position = new Vector3(281f, 30f, -565f) },
                QuestGiverName = "Marta, the coach driver",
            });
            AssetDatabase.SaveAssets();
        }

        private static void Create(string mapId, SafeZoneLayout.Zone zone)
        {
            if (SafeZoneLayout.Load(mapId) != null)
            {
                return;
            }

            var layout = ScriptableObject.CreateInstance<SafeZoneLayout>();
            layout.Zones = new[] { zone };
            AssetDatabase.CreateAsset(layout, $"{SafeZoneLayout.Folder}/{mapId}.asset");
        }
    }
}
