using Game.DevTools.Editor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.Missions.Editor
{
    /// <summary>Broken missions, or a map without the places they need, stop a build (as broken loot does, ADR 012 E4).</summary>
    public sealed class MissionSceneProcessor : IProcessSceneWithReport
    {
        public int callbackOrder => 1;

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            var problems = MissionEdits.AllProblems();
            problems.AddRange(MissionEdits.MapProblems(MissionEdits.LoadCatalog(), MissionEdits.StationsIn(scene).Keys));
            if (scene.path == LocalMapGenerator.ScenePath(LocalMapGenerator.AlderVale) && MissionEdits.StationsIn(scene).Count == 0)
            {
                problems.Add("This map was made before there were missions. Run Tools > Setup > Create Alder Vale Map again.");
            }

            if (report != null && problems.Count > 0)
            {
                throw new BuildFailedException("The missions have problems. Open Tools > Mission Editor to fix them.\n" + string.Join("\n", problems));
            }

            foreach (var problem in problems)
            {
                Debug.LogError("[Missions] " + problem);
            }
        }
    }
}
