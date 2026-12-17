using System;
using System.Linq;
using Game.Net;
using Game.Player;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Makes the server's and the clients' version of a generated map while it is built (ADR 008). The server gets the
    /// colliders and nothing to look at, so no art of the packs reaches it. Clients do not get the zombie places.
    /// Loot spots in a safe zone are left out here and not by the map generator: the scene and its <see cref="LootLayout"/> must
    /// have the same ones. Runs after the loot's own processor, which compares them.
    /// </summary>
    public sealed class MapSceneProcessor : IProcessSceneWithReport
    {
        public int callbackOrder => 10;

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            var roots = scene.GetRootGameObjects();
            var info = roots.Select(r => r.GetComponent<MapInfo>()).FirstOrDefault(m => m != null);
            if (info == null)
            {
                return;
            }

            var left = LeaveOutLoot(scene, info);
            if (left > 0)
            {
                Debug.Log($"[Build Map] {info.MapId}: {left} loot spots are in a safe zone and give nothing");
            }

            if (report == null) // play mode keeps everything else
            {
                return;
            }

            var server = BuildPipeline.GetBuildTargetGroup(report.summary.platform) == BuildTargetGroup.Standalone &&
                         EditorUserBuildSettings.standaloneBuildSubtarget == StandaloneBuildSubtarget.Server;
            var pipeline = info.GetComponent<ScenePipelineOverride>();
            if (pipeline != null && report.summary.platform != BuildTarget.WebGL)
            {
                Object.DestroyImmediate(pipeline);
            }

            if (!server)
            {
                info.GroundPoints = Array.Empty<Vector3>();
                info.ZombiePaths = null;
                return;
            }

            var root = roots.FirstOrDefault(r => r.name == "World");
            if (root == null)
            {
                return; // not made from a bought map, like the grey box: nothing to take away
            }

            var world = root.transform;
            var before = ActiveColliders(world);
            var terrain = AssetDatabase.LoadAssetAtPath<TerrainData>(LocalMapGenerator.ServerTerrainPath(info.MapId));
            if (terrain == null)
            {
                throw new BuildFailedException($"{LocalMapGenerator.ServerTerrainPath(info.MapId)} is missing. Create the map again.");
            }

            foreach (var collider in world.GetComponentsInChildren<TerrainCollider>())
            {
                collider.terrainData = terrain;
            }

            Strip(world);
            RenderSettings.skybox = null;
            var after = ActiveColliders(world);
            if (after != before)
            {
                throw new BuildFailedException($"The server's map has {after} colliders, the clients' {before}.");
            }

            Debug.Log($"[Build Map] {info.MapId} for the server: {after} colliders on " +
                      $"{world.GetComponentsInChildren<Transform>().Length} objects, no looks");
        }

        /// <summary>Removes the loot spots in the map's safe zones. Returns how many.</summary>
        public static int LeaveOutLoot(Scene scene, MapInfo info)
        {
            var count = 0;
            foreach (var spot in LootLayout.SpotsIn(scene).Where(s => info.IsSafeAt(s.transform.position)).Reverse()) // one below another goes first
            {
                Object.DestroyImmediate(LootLayout.IsAlone(spot) ? (Object)spot.gameObject : spot);
                count++;
            }

            return count;
        }

        private static int ActiveColliders(Transform world) => world.GetComponentsInChildren<Collider>().Count(c => c.enabled);

        /// <summary>Leaves the active colliders and the objects above them.</summary>
        public static void Strip(Transform parent)
        {
            for (var i = parent.childCount - 1; i >= 0; i--)
            {
                var child = parent.GetChild(i);
                if (!child.gameObject.activeSelf)
                {
                    Object.DestroyImmediate(child.gameObject);
                    continue;
                }

                Strip(child);
                if (child.childCount == 0 && child.GetComponent<Collider>() == null)
                {
                    Object.DestroyImmediate(child.gameObject);
                }
            }

            // Last added first: what needs another component was added after it.
            var components = parent.GetComponents<Component>();
            for (var i = components.Length - 1; i >= 0; i--)
            {
                var component = components[i];
                if (component != null && !(component is Transform) && !(component is Collider { enabled: true }))
                {
                    Object.DestroyImmediate(component);
                }
            }
        }
    }
}
