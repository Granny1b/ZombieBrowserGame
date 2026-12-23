using System.Linq;
using Game.Net;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.Zombies.Editor
{
    /// <summary>
    /// Brings the painted zombie zones to servers only (ADR 032): a server build and play mode get a
    /// <see cref="ZombieZoneContent"/>, a client build loses any that is in the scene. A broken layout stops a server build, like
    /// broken loot. One made for an older map only warns: the server leaves out the places that do not fit any more.
    /// </summary>
    public sealed class ZombieZoneSceneProcessor : IProcessSceneWithReport
    {
        public int callbackOrder => 3;

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            var server = report == null || // play mode: an editor host is a server
                         BuildPipeline.GetBuildTargetGroup(report.summary.platform) == BuildTargetGroup.Standalone &&
                         EditorUserBuildSettings.standaloneBuildSubtarget == StandaloneBuildSubtarget.Server;
            var problems = Apply(scene, server);
            if (problems == null)
            {
                return;
            }

            if (report != null)
            {
                throw new BuildFailedException(problems);
            }

            Debug.LogError("[Zombies] " + problems);
        }

        /// <summary>Null = done, else what is wrong with the layout.</summary>
        public static string Apply(Scene scene, bool server)
        {
            foreach (var old in scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<ZombieZoneContent>(true)).ToList())
            {
                Object.DestroyImmediate(old);
            }

            var map = scene.GetRootGameObjects().Select(r => r.GetComponent<MapInfo>()).FirstOrDefault(m => m != null);
            var layout = server && map != null ? ZombieZoneEdits.Load(map.MapId) : null;
            if (layout == null || layout.Zones.Length == 0)
            {
                return null;
            }

            var problems = ZombieZoneEdits.Problems(layout);
            if (layout.MapId != map.MapId) problems.Add($"They are for the map \"{layout.MapId}\".");
            if (problems.Count > 0)
            {
                return $"The zombie zones of {map.MapId} have problems. Open Tools > Zombie Spawn Editor to fix them.\n{string.Join("\n", problems)}";
            }

            var holder = new GameObject("ZombieZones");
            SceneManager.MoveGameObjectToScene(holder, scene);
            holder.AddComponent<ZombieZoneContent>().Layout = layout;
            return null;
        }
    }
}
