using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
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
    /// <para>Broken loot stops a server build (ADR 012 E4): one bad table would leave the whole map without loot.
    /// So does a map without spots, or with other spots than its layout.</para>
    /// </summary>
    public sealed class LootSceneProcessor : IProcessSceneWithReport
    {
        public int callbackOrder => 0;

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            var spots = LootLayout.SpotsIn(scene);
            var server = report == null || // play mode: an editor host is a server
                         BuildPipeline.GetBuildTargetGroup(report.summary.platform) == BuildTargetGroup.Standalone &&
                         EditorUserBuildSettings.standaloneBuildSubtarget == StandaloneBuildSubtarget.Server;
            if (server && report != null)
            {
                var mapId = LootLayout.MapIdOf(scene.path);
                var problem = mapId != null ? LootSpotCheck.MapProblem(LootLayout.Read(spots), LootLayout.Load(mapId)) : null;
                if (problem != null)
                {
                    throw new BuildFailedException($"{scene.path}: {problem}");
                }
            }

            if (spots.Length == 0)
            {
                return;
            }

            if (server)
            {
                var tables = ItemContentGenerator.FindTables();
                Check(spots, tables, report != null);
                var holder = new GameObject("LootContent");
                SceneManager.MoveGameObjectToScene(holder, scene);
                holder.AddComponent<LootContent>().Tables = tables;
                return;
            }

            foreach (var spot in spots.Where(s => s != null)) // gone already when it was below another spot
            {
                Object.DestroyImmediate(spot.gameObject);
            }
        }

        private static void Check(IEnumerable<LootSpot> spots, LootTableDefinition[] tables, bool isBuild)
        {
            var problems = ItemContentGenerator.LootProblems();
            problems.AddRange(LootSpotCheck.BuildProblems(spots, tables.Select(t => t.Id).ToList()));
            if (isBuild && problems.Count > 0)
            {
                throw new BuildFailedException("The loot has problems. Open Tools > Loot Editor to fix them.\n" + string.Join("\n", problems));
            }

            foreach (var problem in problems)
            {
                Debug.LogError("[Inventory] " + problem);
            }
        }
    }
}
