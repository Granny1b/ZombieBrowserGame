using System.Linq;
using Game.Net;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.Windows.Editor
{
    /// <summary>A map made before its windows, their layout or their kinds changed stops a build, like the safe zones.</summary>
    public sealed class WindowSceneProcessor : IProcessSceneWithReport
    {
        public int callbackOrder => 3;

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            var map = scene.GetRootGameObjects().Select(r => r.GetComponent<MapInfo>()).FirstOrDefault(m => m != null);
            if (map == null)
            {
                return;
            }

            var windows = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<BreakableWindow>(true))
                .OrderBy(w => w.Index).ToList();
            var differences = WindowLayout.Differences(WindowLayout.Load(map.MapId), windows, WindowBuilder.LoadCatalog());
            if (differences.Count == 0)
            {
                return;
            }

            var text = $"The windows of {map.MapId} were changed after the map was made. Make the map again (Tools > Setup).\n" +
                       string.Join("\n", differences);
            if (report != null)
            {
                throw new BuildFailedException(text);
            }

            Debug.LogWarning("[Windows] " + text);
        }
    }
}
