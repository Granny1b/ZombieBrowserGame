using System.Linq;
using Game.Net;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.SafeZone.Editor
{
    /// <summary>A map that was made before its safe zones were changed stops a build, as broken loot and missions do.</summary>
    public sealed class SafeZoneSceneProcessor : IProcessSceneWithReport
    {
        public int callbackOrder => 2;

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            var map = scene.GetRootGameObjects().Select(r => r.GetComponent<MapInfo>()).FirstOrDefault(m => m != null);
            if (map == null)
            {
                return;
            }

            var differences = SafeZoneLayout.Differences(SafeZoneLayout.Load(map.MapId), map);
            if (differences.Count == 0)
            {
                return;
            }

            var text = $"The safe zones of {map.MapId} were changed after the map was made. Make the map again (Tools > Setup).\n" +
                       string.Join("\n", differences);
            if (report != null)
            {
                throw new BuildFailedException(text);
            }

            Debug.LogWarning("[SafeZone] " + text);
        }
    }
}
