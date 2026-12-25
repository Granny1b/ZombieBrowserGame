using System.Linq;
using Game.Net;
using Unity.Collections;
using Unity.Jobs;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace Game.Weather.Editor
{
    /// <summary>
    /// Looks down on a map with rays against its colliders and keeps the height of the highest solid thing (ADR 044 W6). While a
    /// map is built or played: nobody has to remember a button, and the picture can never be older than the map.
    /// </summary>
    public static class WeatherRoofBaker
    {
        /// <summary>Squares of a side. On Alder Vale 0.8 m each in a build; coarser in play mode, which must start fast.</summary>
        public const int BuildSize = 2048, PlaySize = 512;

        private const float Above = 5f;
        private const int RowsAtOnce = 32;

        /// <summary>For a map with a terrain; another one gets none, and there nothing falls.</summary>
        public static void AddTo(MapInfo info, bool building)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var terrain = info.gameObject.scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<TerrainCollider>()).FirstOrDefault(t => t.enabled);
            if (terrain == null)
            {
                Debug.LogWarning($"[Weather roofs] {info.MapId} has no terrain: neither rain nor snow falls there");
                return;
            }

            var roofs = Bake(terrain.bounds, building ? BuildSize : PlaySize, info.gameObject.scene.GetPhysicsScene(), out var covered);
            if (building)
            {
                // The game needs it on the graphics chip only.
                using var data = new SerializedObject(roofs.Picture);
                data.FindProperty("m_IsReadable").boolValue = false;
                data.ApplyModifiedPropertiesWithoutUndo();
            }

            var made = info.gameObject.AddComponent<WeatherRoofs>();
            (made.Picture, made.Area, made.Lowest, made.Range) = roofs;
            Debug.Log($"[Weather roofs] {info.MapId}: {covered * 100f:0.0} % is under something, {made.Lowest:0} to {made.Lowest + made.Range:0} m, {clock.Elapsed.TotalSeconds:0.0} s");
            if (building && covered < 0.002f)
            {
                throw new BuildFailedException($"[Weather roofs] nothing on {info.MapId} seems to have a roof, so it would rain into the houses.");
            }
        }

        /// <param name="covered">The share of the squares that has something over the ground.</param>
        public static (Texture2D Picture, Vector4 Area, float Lowest, float Range) Bake(Bounds over, int size, PhysicsScene physics, out float covered)
        {
            Physics.SyncTransforms();
            var ground = Object.FindObjectsByType<TerrainCollider>(FindObjectsSortMode.None).Select(t => t.GetInstanceID()).ToHashSet();
            var heights = new float[size * size];
            var top = over.max.y + 150f;
            var length = top - over.min.y + Above;
            var query = new QueryParameters(GameLayers.LevelMask, false, QueryTriggerInteraction.Ignore);
            using (var rays = new NativeArray<RaycastCommand>(size * RowsAtOnce, Allocator.TempJob, NativeArrayOptions.UninitializedMemory))
            using (var hits = new NativeArray<RaycastHit>(size * RowsAtOnce, Allocator.TempJob))
            {
                var some = rays;
                for (var from = 0; from < size; from += RowsAtOnce)
                {
                    for (var i = 0; i < some.Length; i++)
                    {
                        var at = new Vector3(over.min.x + (i % size + 0.5f) * over.size.x / size, top, over.min.z + (from + i / size + 0.5f) * over.size.z / size);
                        some[i] = new RaycastCommand(physics, at, Vector3.down, query, length);
                    }

                    RaycastCommand.ScheduleBatch(some, hits, 256).Complete();
                    for (var i = 0; i < some.Length; i++)
                    {
                        var hit = hits[i];
                        heights[from * size + i] = hit.colliderInstanceID == 0 || ground.Contains(hit.colliderInstanceID) ? float.NaN : hit.point.y;
                    }
                }
            }

            var solid = heights.Where(h => !float.IsNaN(h)).ToArray();
            covered = solid.Length / (float)heights.Length;
            var lowest = solid.Length > 0 ? solid.Min() - 1f : 0f;
            var range = solid.Length > 0 ? solid.Max() + 1f - lowest : 1f;
            var bytes = new byte[heights.Length];
            for (var z = 0; z < size; z++)
            {
                for (var x = 0; x < size; x++)
                {
                    // The highest of the neighbours: rain ends a little outside a wall and never inside it.
                    var best = 0;
                    for (var dz = -1; dz <= 1; dz++)
                    {
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            var (nx, nz) = (x + dx, z + dz);
                            if (nx < 0 || nz < 0 || nx >= size || nz >= size) continue;
                            var h = heights[nz * size + nx];
                            if (!float.IsNaN(h)) best = Mathf.Max(best, Mathf.Clamp(Mathf.CeilToInt((h - lowest) / range * 255f), 1, 255));
                        }
                    }

                    bytes[z * size + x] = (byte)best;
                }
            }

            var picture = new Texture2D(size, size, TextureFormat.R8, false, true) { name = "Weather roofs", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            picture.SetPixelData(bytes, 0);
            picture.Apply(false, false); // a build writes it from these bytes
            return (picture, new Vector4(over.min.x, over.min.z, 1f / over.size.x, 1f / over.size.z), lowest, range);
        }
    }
}
