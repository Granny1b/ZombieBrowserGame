using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Game.Windows.Editor
{
    /// <summary>
    /// Where a map's breakable windows are (ADR 024 W7): <c>Content/Windows/Maps/&lt;map&gt;.asset</c>, committed. One entry
    /// per window: a stable id, the kind, the island wall's pivot in whole centimetres and its turn. The map generator builds
    /// the windows from it (<see cref="WindowBuilder"/>), and a build stops when the map was made from another one
    /// (<see cref="WindowSceneProcessor"/>). "Capture from island" proposes the entries; the ids stay once git has them.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Windows/Window Layout", fileName = "WindowLayout")]
    public sealed class WindowLayout : ScriptableObject
    {
        public const string Folder = "Assets/Game/Content/Windows/Maps";

        [Serializable]
        public sealed class Entry
        {
            [Tooltip("Never changes once in git (mall.w01).")]
            public string Id;

            public string Variant = "glass.shop_double_01";

            [Tooltip("The wall's pivot, centimetres.")]
            public Vector3Int PivotCm;

            [Tooltip("Degrees about up; whole degrees.")]
            public int Yaw;

            [Tooltip("Floor on both sides: the shards may lie there after a break.")]
            public bool Scatter;

            public Vector3 Pivot => (Vector3)PivotCm / 100f;

            public Quaternion Rotation => Quaternion.Euler(0f, Yaw, 0f);
        }

        public List<Entry> Windows = new List<Entry>();

        public static string PathOf(string mapId) => $"{Folder}/{mapId}.asset";

        public static WindowLayout Load(string mapId) => AssetDatabase.LoadAssetAtPath<WindowLayout>(PathOf(mapId));

        /// <summary>Entries in wire order: by id.</summary>
        public List<Entry> Sorted() => Windows.Where(e => e != null).OrderBy(e => e.Id, StringComparer.Ordinal).ToList();

        /// <summary>What is wrong, in plain words.</summary>
        public List<string> Validate(WindowCatalog catalog)
        {
            var problems = new List<string>();
            var ids = new HashSet<string>();
            foreach (var e in Windows)
            {
                if (e == null || string.IsNullOrWhiteSpace(e.Id))
                {
                    problems.Add("A window has no id.");
                    continue;
                }

                if (!ids.Add(e.Id))
                {
                    problems.Add($"{e.Id} is there twice.");
                }

                if (catalog == null || catalog.Find(e.Variant) == null)
                {
                    problems.Add($"{e.Id}: no window kind {e.Variant}.");
                }
            }

            if (Windows.Count > WindowSet.MaxWindows)
            {
                problems.Add($"{Windows.Count} windows; at most {WindowSet.MaxWindows}.");
            }

            return problems;
        }

        /// <summary>How the windows of a scene differ from the layout and the catalog; empty when the map is current.</summary>
        public static List<string> Differences(WindowLayout layout, IReadOnlyList<BreakableWindow> windows, WindowCatalog catalog)
        {
            var problems = new List<string>();
            var entries = layout != null ? layout.Sorted() : new List<Entry>();
            if (entries.Count != windows.Count)
            {
                problems.Add($"The layout has {entries.Count} windows, the map {windows.Count}.");
                return problems;
            }

            for (var i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                var w = windows[i];
                if (w.Id != e.Id || w.Variant != e.Variant || w.Scatter != e.Scatter || w.Index != i)
                {
                    problems.Add($"{e.Id}: id, kind or shards differ ({w.Id}, {w.Variant}).");
                    continue;
                }

                if ((w.transform.position - e.Pivot).sqrMagnitude > 1e-4f || Mathf.Abs(Mathf.DeltaAngle(w.transform.eulerAngles.y, e.Yaw)) > 0.01f)
                {
                    problems.Add($"{e.Id}: moved.");
                }

                var variant = catalog != null ? catalog.Find(w.Variant) : null;
                if (variant == null)
                {
                    problems.Add($"{e.Id}: no window kind {w.Variant}.");
                }
                else if (!WindowBuilder.MatchesBoxes(w, variant))
                {
                    problems.Add($"{e.Id}: its boxes are not the ones of {w.Variant} any more.");
                }
            }

            return problems;
        }

        public static void Save(string mapId, List<Entry> entries)
        {
            Directory.CreateDirectory(Folder);
            var path = PathOf(mapId);
            var layout = Load(mapId);
            if (layout == null)
            {
                layout = CreateInstance<WindowLayout>();
                AssetDatabase.CreateAsset(layout, path);
            }

            layout.Windows = entries.OrderBy(e => e.Id, StringComparer.Ordinal).ToList();
            EditorUtility.SetDirty(layout);
            AssetDatabase.SaveAssets();
        }
    }
}
