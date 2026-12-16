using System.Linq;
using Game.Inventory.Match;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.Inventory.Editor
{
    /// <summary>
    /// Keeps loot on the server (ADR 007 I7): a server build (and play mode) gets the loot tables added to the scene, a
    /// client build loses the loot markers. The saved scene has the markers and never names a table asset.
    /// </summary>
    public sealed class LootSceneProcessor : IProcessSceneWithReport
    {
        public int callbackOrder => 0;

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            var spots = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<LootSpot>(true)).ToArray();
            if (spots.Length == 0)
            {
                return;
            }

            var server = report == null || // play mode: an editor host is a server
                         BuildPipeline.GetBuildTargetGroup(report.summary.platform) == BuildTargetGroup.Standalone &&
                         EditorUserBuildSettings.standaloneBuildSubtarget == StandaloneBuildSubtarget.Server;
            if (server)
            {
                var holder = new GameObject("LootContent");
                SceneManager.MoveGameObjectToScene(holder, scene);
                holder.AddComponent<LootContent>().Tables = ItemContentGenerator.FindTables();
                return;
            }

            foreach (var spot in spots)
            {
                Object.DestroyImmediate(spot.gameObject);
            }
        }
    }
}
