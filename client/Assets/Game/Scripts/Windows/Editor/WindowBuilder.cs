using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.DevTools.Editor;
using Game.Net;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Game.Windows.Editor
{
    /// <summary>
    /// Puts a map's breakable windows into the generated map (ADR 024 W7, W8): at the scene root "Windows", one object per
    /// layout entry with <see cref="BreakableWindow"/>, its frame boxes on <see cref="GameLayers.Level"/> and its pane box on
    /// <see cref="GameLayers.Glass"/>. It patches the generated copy, never the island: the wall's old full-width box goes,
    /// and the island's glass triangles inside each pane are cut out of their batch into a new mesh in the map's local folder
    /// (only renderers whose material is glass; the source meshes are never changed). Fails when anything else of the level
    /// still stands in a pane.
    /// </summary>
    public static class WindowBuilder
    {
        public const string RootName = "Windows";
        public const string CatalogPath = "Assets/Game/Content/Windows/Resources/WindowCatalog.asset";
        private const string Tag = "[Create Map]";
        private const string IslandScene = "Assets/ThirdParty/GrandZ/FieldArt/AlderVale/AlderValeIsland.unity";

        public static WindowCatalog LoadCatalog() => AssetDatabase.LoadAssetAtPath<WindowCatalog>(CatalogPath);

        /// <summary>The map step. Returns how many windows the map got.</summary>
        public static int Add(Transform world, MapInfo info)
        {
            var layout = WindowLayout.Load(info.MapId);
            if (layout == null || layout.Windows.Count == 0)
            {
                Debug.Log($"{Tag} {info.MapId} has no window layout ({WindowLayout.PathOf(info.MapId)}): no breakable windows");
                return 0;
            }

            var catalog = LoadCatalog();
            var problems = layout.Validate(catalog);
            if (catalog != null)
            {
                problems.AddRange(catalog.Validate());
            }

            if (catalog == null || problems.Count > 0)
            {
                throw new InvalidOperationException($"The windows of {info.MapId} cannot be built:\n" + string.Join("\n", problems) +
                                                    (catalog == null ? $"\nNo {CatalogPath} (Tools > Setup > Create Window Content)." : string.Empty));
            }

            var strayGlass = world.GetComponentsInChildren<Collider>(true).Where(c => c.gameObject.layer == GameLayers.Glass).ToList();
            if (strayGlass.Count > 0)
            {
                throw new InvalidOperationException($"The island has {strayGlass.Count} collider(s) on layer {GameLayers.Glass}, which is the " +
                                                    $"breakable glass now, e.g. {PathOf(strayGlass[0].transform)}.");
            }

            Physics.SyncTransforms();
            var root = new GameObject(RootName);
            SceneManager.MoveGameObjectToScene(root, world.gameObject.scene);
            var entries = layout.Sorted();
            var windows = new List<BreakableWindow>(entries.Count);
            var oldBoxes = 0;
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                var variant = catalog.Find(entry.Variant);
                if (!WallStands(world, entry, variant))
                {
                    throw new InvalidOperationException($"{entry.Id}: no {variant.IslandWallName} stands at {entry.PivotCm} cm, turned " +
                                                        $"{entry.Yaw}. The island changed: capture the window layout again.");
                }

                oldBoxes += RemoveOldWall(world, entry, variant);
                windows.Add(Build(root.transform, entry, variant, i));
            }

            Physics.SyncTransforms();
            foreach (var window in windows)
            {
                CheckClear(window, catalog.Find(window.Variant), root.transform);
            }

            var cut = CutGlass(world, windows, catalog, info.MapId);
            Debug.Log($"{Tag} {windows.Count} breakable windows: {oldBoxes} old wall boxes taken out, {cut} glass triangles cut from the island");
            return windows.Count;
        }

        /// <summary>The window's colliders are still those of its kind.</summary>
        public static bool MatchesBoxes(BreakableWindow window, WindowVariant variant)
        {
            var frame = window.transform.Find("Frame");
            var boxes = frame != null ? frame.GetComponents<BoxCollider>() : Array.Empty<BoxCollider>();
            if (window.Pane == null || boxes.Length != variant.Frame.Length || !Same(window.Pane, variant.Pane) ||
                window.Pane.gameObject.layer != GameLayers.Glass || frame.gameObject.layer != GameLayers.Level)
            {
                return false;
            }

            for (var i = 0; i < boxes.Length; i++)
            {
                if (!Same(boxes[i], variant.Frame[i]))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Proposes the layout from the island: every wall of a kind's <see cref="WindowVariant.IslandWallName"/> that still has
        /// its box, numbered by height, then x, then z. Shards are allowed where the floor lies at the pivot's height on both
        /// sides under the whole scatter (whatever stands on it). The ids stay as they were for walls already in the layout.
        /// </summary>
        public static List<WindowLayout.Entry> Capture(Transform world, WindowCatalog catalog, WindowLayout existing)
        {
            Physics.SyncTransforms();
            var found = new List<(Transform Wall, WindowVariant Variant)>();
            foreach (var variant in catalog.Variants)
            {
                foreach (var t in world.GetComponentsInChildren<Transform>(false))
                {
                    if ((t.name == variant.IslandWallName || t.name.StartsWith(variant.IslandWallName + " (", StringComparison.Ordinal)) &&
                        t.GetComponent<BoxCollider>() != null)
                    {
                        found.Add((t, variant));
                    }
                }
            }

            var entries = new List<WindowLayout.Entry>();
            var used = new HashSet<string>();
            var next = 1;
            foreach (var (wall, variant) in found.OrderBy(f => Mathf.RoundToInt(f.Wall.position.y)).ThenBy(f => f.Wall.position.x)
                         .ThenBy(f => f.Wall.position.z))
            {
                var pivot = Vector3Int.RoundToInt(wall.position * 100f);
                var yaw = Mathf.RoundToInt(wall.eulerAngles.y) % 360;
                var old = existing != null ? existing.Windows.FirstOrDefault(e => e.PivotCm == pivot && e.Yaw == yaw) : null;
                string id;
                if (old != null)
                {
                    id = old.Id;
                }
                else
                {
                    do
                    {
                        id = $"mall.w{next++:00}";
                    } while (used.Contains(id) || (existing != null && existing.Windows.Any(e => e.Id == id)));
                }

                used.Add(id);
                entries.Add(new WindowLayout.Entry
                {
                    Id = id, Variant = variant.Id, PivotCm = pivot, Yaw = yaw,
                    Scatter = old?.Scatter ?? (variant.HasScatter && FloorBothSides(wall.position, Quaternion.Euler(0f, yaw, 0f))),
                });
            }

            return entries;
        }

        /// <summary>Batch: opens the island (never saves it) and writes the Alder Vale window layout.</summary>
        public static void CaptureFromCommandLine() => EditorTaskRunner.Run("Capture Windows From Island", () => CaptureAlderVale());

        public static int CaptureAlderVale()
        {
            if (!File.Exists(IslandScene))
            {
                throw new FileNotFoundException($"{IslandScene} is not here: the island exists on the owner's PC only.");
            }

            var catalog = LoadCatalog() ?? throw new InvalidOperationException($"No {CatalogPath} (Tools > Setup > Create Window Content).");
            var scene = EditorSceneManager.OpenScene(IslandScene, OpenSceneMode.Single);
            var world = scene.GetRootGameObjects().Single(o => o.name == "World").transform;
            var entries = Capture(world, catalog, WindowLayout.Load(LocalMapGenerator.AlderVale));
            WindowLayout.Save(LocalMapGenerator.AlderVale, entries);
            foreach (var e in entries)
            {
                Debug.Log($"[Windows] {e.Id}: {e.Variant} at {e.PivotCm} cm, turned {e.Yaw}, shards {(e.Scatter ? "yes" : "no")}");
            }

            Debug.Log($"[Windows] wrote {entries.Count} windows to {WindowLayout.PathOf(LocalMapGenerator.AlderVale)}");
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single); // the island is closed unchanged
            return entries.Count;
        }

        private static bool FloorBothSides(Vector3 pivot, Quaternion rotation)
        {
            foreach (var x in new[] { -0.4f, -1.25f, -2.1f })
            {
                foreach (var z in new[] { -3.2f, -1.8f, -0.6f, 0.6f, 1.8f, 3.2f })
                {
                    var from = pivot + rotation * new Vector3(x, 1.2f, z);
                    var floor = Physics.RaycastAll(from, Vector3.down, 2.5f, GameLayers.LevelMask, QueryTriggerInteraction.Ignore)
                        .Any(h => Mathf.Abs(h.point.y - pivot.y) <= 0.06f);
                    if (!floor)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        /// <summary>An active island wall of the variant at the entry's pivot and yaw (a stale layout would build an invisible wall).</summary>
        private static bool WallStands(Transform world, WindowLayout.Entry entry, WindowVariant variant)
        {
            foreach (var t in world.GetComponentsInChildren<Transform>(false))
            {
                if (t.name.StartsWith(variant.IslandWallName, StringComparison.Ordinal) &&
                    (t.position - entry.Pivot).sqrMagnitude <= 0.02f * 0.02f &&
                    Mathf.Abs(Mathf.DeltaAngle(t.eulerAngles.y, entry.Yaw)) <= 1f)
                {
                    return true;
                }
            }

            return false;
        }

        private static int RemoveOldWall(Transform world, WindowLayout.Entry entry, WindowVariant variant)
        {
            var paneCentre = entry.Pivot + entry.Rotation * variant.Pane.Center;
            var removed = 0;
            foreach (var box in world.GetComponentsInChildren<BoxCollider>(true))
            {
                if ((box.transform.position - entry.Pivot).sqrMagnitude > 0.02f * 0.02f ||
                    Mathf.Abs(Mathf.DeltaAngle(box.transform.eulerAngles.y, entry.Yaw)) > 1f)
                {
                    continue;
                }

                var local = box.transform.InverseTransformPoint(paneCentre) - box.center;
                if (Mathf.Abs(local.x) <= box.size.x * 0.5f && Mathf.Abs(local.y) <= box.size.y * 0.5f && Mathf.Abs(local.z) <= box.size.z * 0.5f)
                {
                    Object.DestroyImmediate(box); // the wall's own invisible box across the opening
                    removed++;
                }
            }

            return removed;
        }

        private static BreakableWindow Build(Transform root, WindowLayout.Entry entry, WindowVariant variant, int index)
        {
            var go = new GameObject(entry.Id);
            go.transform.SetParent(root, false);
            go.transform.SetPositionAndRotation(entry.Pivot, entry.Rotation);
            var window = go.AddComponent<BreakableWindow>();
            (window.Index, window.Id, window.Variant, window.Scatter) = (index, entry.Id, entry.Variant, entry.Scatter);

            var frame = new GameObject("Frame") { layer = GameLayers.Level };
            frame.transform.SetParent(go.transform, false);
            foreach (var box in variant.Frame)
            {
                var collider = frame.AddComponent<BoxCollider>();
                (collider.center, collider.size) = (box.Center, box.Size);
            }

            var pane = new GameObject("Pane") { layer = GameLayers.Glass };
            pane.transform.SetParent(go.transform, false);
            window.Pane = pane.AddComponent<BoxCollider>();
            (window.Pane.center, window.Pane.size) = (variant.Pane.Center, variant.Pane.Size);
            return window;
        }

        /// <summary>Nothing of the level but the window's own frame may stand in its glass (a 2 cm smaller box).</summary>
        private static void CheckClear(BreakableWindow window, WindowVariant variant, Transform root)
        {
            var half = Vector3.Max(variant.Pane.Size * 0.5f - new Vector3(0.02f, 0.02f, 0.02f), new Vector3(0.001f, 0.001f, 0.001f));
            var inside = Physics.OverlapBox(window.PaneCentre(variant), half, window.transform.rotation, GameLayers.LevelMask,
                QueryTriggerInteraction.Ignore);
            var other = inside.FirstOrDefault(c => !c.transform.IsChildOf(root));
            if (other != null)
            {
                throw new InvalidOperationException($"{PathOf(other.transform)} stands in the glass of window {window.Id}: patch the island " +
                                                    "first, or move the window in its layout.");
            }
        }

        /// <summary>Cuts the island's glass inside every pane out of the enabled glass renderers; returns the triangles cut.</summary>
        private static int CutGlass(Transform world, List<BreakableWindow> windows, WindowCatalog catalog, string mapId)
        {
            foreach (var old in AssetDatabase.FindAssets($"{mapId}_windows_ t:Mesh", new[] { LocalMapGenerator.MapFolder }))
            {
                AssetDatabase.DeleteAsset(AssetDatabase.GUIDToAssetPath(old));
            }

            var panes = windows.Select(w => (Window: w, Variant: catalog.Find(w.Variant))).ToList();
            var perWindow = new int[windows.Count];
            var total = 0;
            var made = 0;
            foreach (var renderer in world.GetComponentsInChildren<MeshRenderer>(false))
            {
                var filter = renderer.GetComponent<MeshFilter>();
                var mesh = filter != null ? filter.sharedMesh : null;
                var materials = renderer.sharedMaterials;
                if (!renderer.enabled || mesh == null || !materials.Any(IsGlass) ||
                    !panes.Any(p => renderer.bounds.Intersects(PaneBounds(p.Window, p.Variant))))
                {
                    continue;
                }

                if (!mesh.isReadable)
                {
                    throw new InvalidOperationException($"{PathOf(renderer.transform)}: its mesh cannot be read, so its glass cannot be cut.");
                }

                var vertices = mesh.vertices;
                var toWorld = renderer.transform.localToWorldMatrix;
                var kept = new List<int>[mesh.subMeshCount];
                var cutHere = 0;
                for (var sub = 0; sub < mesh.subMeshCount; sub++)
                {
                    var triangles = mesh.GetTriangles(sub);
                    var keep = kept[sub] = new List<int>(triangles.Length);
                    var glass = sub < materials.Length && IsGlass(materials[sub]);
                    for (var t = 0; t < triangles.Length; t += 3)
                    {
                        if (glass)
                        {
                            var a = toWorld.MultiplyPoint3x4(vertices[triangles[t]]);
                            var b = toWorld.MultiplyPoint3x4(vertices[triangles[t + 1]]);
                            var c = toWorld.MultiplyPoint3x4(vertices[triangles[t + 2]]);
                            var inPane = PaneOf(panes, (a + b + c) / 3f, Vector3.Cross(b - a, c - a));
                            if (inPane >= 0)
                            {
                                perWindow[inPane]++;
                                cutHere++;
                                continue;
                            }
                        }

                        keep.Add(triangles[t]);
                        keep.Add(triangles[t + 1]);
                        keep.Add(triangles[t + 2]);
                    }
                }

                if (cutHere == 0)
                {
                    continue;
                }

                total += cutHere;
                var copy = Object.Instantiate(mesh);
                copy.name = mesh.name + " (windows cut)";
                for (var sub = 0; sub < mesh.subMeshCount; sub++)
                {
                    copy.SetTriangles(kept[sub], sub, false);
                }

                var path = $"{LocalMapGenerator.MapFolder}/{mapId}_windows_{made++}.asset";
                AssetDatabase.CreateAsset(copy, path);
                filter.sharedMesh = copy;
                Debug.Log($"{Tag} cut the glass of the windows out of {PathOf(renderer.transform)} into {path}");
            }

            for (var i = 0; i < windows.Count; i++)
            {
                if (perWindow[i] == 0)
                {
                    Debug.LogWarning($"{Tag} window {windows[i].Id}: none of the island's glass was in its pane (taken out already?)");
                }
            }

            return total;
        }

        private static bool IsGlass(Material material) =>
            material != null && material.name.IndexOf("glass", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>The window whose pane holds a triangle facing through the wall, or -1.</summary>
        private static int PaneOf(List<(BreakableWindow Window, WindowVariant Variant)> panes, Vector3 centre, Vector3 normal)
        {
            if (normal.sqrMagnitude < 1e-12f)
            {
                return -1;
            }

            normal.Normalize();
            for (var i = 0; i < panes.Count; i++)
            {
                var (window, variant) = panes[i];
                var local = window.transform.InverseTransformPoint(centre);
                if (variant.Pane.Contains(local, new Vector3(0.02f, 0.02f, 0.04f)) &&
                    Mathf.Abs(Vector3.Dot(normal, window.transform.forward)) > 0.9f)
                {
                    return i;
                }
            }

            return -1;
        }

        private static Bounds PaneBounds(BreakableWindow window, WindowVariant variant) =>
            new Bounds(window.PaneCentre(variant), new Vector3(3f, 2f, 3f));

        private static bool Same(BoxCollider collider, WindowBox box) =>
            (collider.center - box.Center).sqrMagnitude < 1e-8f && (collider.size - box.Size).sqrMagnitude < 1e-8f;

        private static string PathOf(Transform t)
        {
            var path = t.name;
            for (var p = t.parent; p != null; p = p.parent)
            {
                path = p.name + "/" + path;
            }

            return path;
        }
    }
}
