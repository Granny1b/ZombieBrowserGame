using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Inventory;
using Game.Net;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// The loot spots of one map, kept outside its scene (ADR 012 E3): the playable map is generated and git-ignored, so spots
    /// placed in it would be lost with the next run. Written whenever the map's scene is saved, read by the map generators.
    /// Names and numbers only.
    /// </summary>
    public sealed class LootLayout : ScriptableObject
    {
        /// <summary>One <see cref="LootSpot"/>: what it is called, where it is and its settings.</summary>
        [Serializable]
        public sealed class Spot
        {
            public string Name = string.Empty;
            public Vector3 Position;
            public string TableId = "loot.house";
            public int Tier = 1;

            /// <summary>0 = on the ground.</summary>
            public int CrateSlots;

            public float SpreadM = 1.2f;

            /// <summary>Switched off in the Inspector: it gives nothing until somebody switches it on again.</summary>
            public bool Off;

            public static Spot Of(LootSpot spot) => new Spot
            {
                Name = spot.name, Position = spot.transform.position, TableId = spot.TableId, Tier = spot.Tier,
                CrateSlots = spot.CrateSlots, SpreadM = spot.SpreadM, Off = !spot.gameObject.activeInHierarchy,
            };

            /// <summary>What drops and how. Not the name, the place and whether it is switched off.</summary>
            public void CopySettingsTo(LootSpot spot)
            {
                (spot.TableId, spot.Tier, spot.CrateSlots, spot.SpreadM) = (TableId, Tier, CrateSlots, SpreadM);
            }
        }

        /// <summary>What to do with the layout when the map's scene was saved.</summary>
        public enum SaveStep
        {
            Write,

            /// <summary>Every spot is gone, which is more often an accident than a wish.</summary>
            AskToEmpty,

            /// <summary>The generator stopped half-way, so the spots of this scene mean nothing.</summary>
            Refuse,
        }

        public const string Folder = "Assets/Game/Content/LootTables/Maps";
        public const string GreyBox = "greybox";

        /// <summary>The object in a scene that holds the spots.</summary>
        public const string RootName = "Loot";

        public Spot[] Spots = Array.Empty<Spot>();

        private const string StartedKey = "LootLayout.Started";
        private const string KnownKey = "LootLayout.Known.";
        private const string NoList = "none";

        private static bool _generating;

        /// <summary>The scene that was compared with its layout last: nobody is asked twice.</summary>
        private static Scene _compared;

        public static string PathOf(string mapId) => $"{Folder}/{mapId}.asset";

        /// <summary>Null when the spots of this map were never saved.</summary>
        public static LootLayout Load(string mapId) => AssetDatabase.LoadAssetAtPath<LootLayout>(PathOf(mapId));

        /// <summary>The saved spots of every map.</summary>
        public static LootLayout[] All() => !AssetDatabase.IsValidFolder(Folder)
            ? Array.Empty<LootLayout>()
            : AssetDatabase.FindAssets("t:" + nameof(LootLayout), new[] { Folder })
                .Select(guid => AssetDatabase.LoadAssetAtPath<LootLayout>(AssetDatabase.GUIDToAssetPath(guid)))
                .Where(l => l != null)
                .ToArray();

        /// <summary>The map a scene file is, or null when it is not one of ours.</summary>
        public static string MapIdOf(string scenePath)
        {
            if (string.IsNullOrEmpty(scenePath))
            {
                return null;
            }

            if (scenePath == GreyBoxSceneGenerator.ScenePath)
            {
                return GreyBox;
            }

            var name = Path.GetFileNameWithoutExtension(scenePath);
            return scenePath == LocalMapGenerator.ScenePath(name) ? name : null;
        }

        public static LootSpot[] SpotsIn(Scene scene) =>
            scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<LootSpot>(true)).ToArray();

        /// <summary>True when nothing else is on the object or below it, so it can go together with its spot.</summary>
        public static bool IsAlone(LootSpot spot) => spot.transform.childCount == 0 && spot.GetComponents<Component>().Length == 2;

        /// <summary>The spots as they are kept: whole centimetres and a fixed order, so saving twice changes nothing in git.</summary>
        public static Spot[] Read(IEnumerable<LootSpot> spots) => spots.Select(Spot.Of)
            .Select(s =>
            {
                s.Position = new Vector3(Centimetres(s.Position.x), Centimetres(s.Position.y), Centimetres(s.Position.z));
                s.SpreadM = Centimetres(s.SpreadM);
                return s;
            })
            .OrderBy(s => s.Name, StringComparer.Ordinal)
            .ThenBy(s => s.Position.x).ThenBy(s => s.Position.z).ThenBy(s => s.Position.y)
            .ToArray();

        /// <summary>Makes the spots in the open scene, each its own empty object under <see cref="RootName"/>.</summary>
        /// <param name="place">Where a spot goes; null = exactly where it was.</param>
        public Transform Build(Func<Spot, Vector3> place = null)
        {
            var root = new GameObject(RootName).transform;
            foreach (var spot in Spots)
            {
                var made = new GameObject(spot.Name).AddComponent<LootSpot>();
                made.transform.SetParent(root, false);
                made.transform.position = place != null ? place(spot) : spot.Position;
                spot.CopySettingsTo(made);
                made.gameObject.SetActive(!spot.Off);
            }

            return root;
        }

        /// <summary>Gives a scene these spots instead of its own. Ctrl+Z takes it back.</summary>
        public void PutIn(Scene scene)
        {
            foreach (var spot in SpotsIn(scene).Reverse()) // one that is below another spot goes first
            {
                Undo.DestroyObjectImmediate(IsAlone(spot) ? (Object)spot.gameObject : spot);
            }

            foreach (var old in scene.GetRootGameObjects().Where(o => o.name == RootName && o.transform.childCount == 0))
            {
                Undo.DestroyObjectImmediate(old);
            }

            var root = Build().gameObject;
            SceneManager.MoveGameObjectToScene(root, scene);
            Undo.RegisterCreatedObjectUndo(root, "Take the saved loot spots");
            EditorSceneManager.MarkSceneDirty(scene);
        }

        /// <summary>Runs a generator. The scene it saves is not the owner's work, so it does not change the layout.</summary>
        internal static void WhileGenerating(Action generate)
        {
            _generating = true;
            try
            {
                generate();
            }
            finally
            {
                _generating = false;
            }

            // The new scene was made from the layout.
            var mapId = MapIdOf(SceneManager.GetActiveScene().path);
            Remember(mapId, mapId != null ? Load(mapId) : null);
        }

        /// <summary>False for a map whose generator stopped before its loot was in: it has no <see cref="MapInfo"/> yet.</summary>
        public static bool IsFinished(Scene scene, string mapId) =>
            mapId == GreyBox || scene.GetRootGameObjects().Any(o => o.GetComponent<MapInfo>() != null);

        /// <param name="saved">The layout as it is now, null when there is none.</param>
        public static SaveStep StepFor(bool isFinished, IReadOnlyCollection<Spot> spots, LootLayout saved) =>
            !isFinished ? SaveStep.Refuse
            : spots.Count == 0 && saved != null && saved.Spots.Length > 0 ? SaveStep.AskToEmpty
            : SaveStep.Write;

        /// <summary>
        /// True when a scene has other spots than its layout. The scene is git-ignored and the layout is not, so a pull or
        /// another branch can change one without the other.
        /// </summary>
        public static bool Differs(Scene scene, string mapId, LootLayout saved) =>
            saved != null && IsFinished(scene, mapId) && !Same(Read(SpotsIn(scene)), saved.Spots);

        private static bool IsOwnerAtWork => !_generating && !Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode;

        [InitializeOnLoadMethod]
        private static void Hook()
        {
            EditorSceneManager.sceneSaved += OnSceneSaved;
            EditorSceneManager.sceneOpened += (scene, _) =>
            {
                if (!_generating)
                {
                    EditorApplication.delayCall += () => Compare(scene); // when the scene is complete
                }
            };

            // The scene Unity starts with.
            if (!SessionState.GetBool(StartedKey, false))
            {
                SessionState.SetBool(StartedKey, true);
                EditorApplication.delayCall += () => Compare(SceneManager.GetActiveScene());
            }
        }

        private static void Compare(Scene scene)
        {
            if (!IsOwnerAtWork || !scene.isLoaded || scene == _compared)
            {
                return;
            }

            _compared = scene;
            var mapId = MapIdOf(scene.path);
            var saved = mapId != null ? Load(mapId) : null;
            Remember(mapId, saved);
            if (!Differs(scene, mapId, saved))
            {
                return;
            }

            if (EditorUtility.DisplayDialog("The loot spots of this map are not the saved ones",
                    $"This scene has {SpotsIn(scene).Length} loot spots, the saved list has {saved.Spots.Length}, and they are not the same. " +
                    "The saved list may be newer, for example after an update from git.\n\nWhich ones do you want? Save the map afterwards.",
                    "Take the saved spots", "Keep the spots of this scene"))
            {
                saved.PutIn(scene);
            }
            else
            {
                EditorSceneManager.MarkSceneDirty(scene); // the saved list has the other ones until the map is saved
            }
        }

        // At once, not a frame later: saving is often the last thing before the generator replaces the scene.
        private static void OnSceneSaved(Scene scene)
        {
            var mapId = MapIdOf(scene.path);
            if (mapId == null || !IsOwnerAtWork)
            {
                return;
            }

            var spots = Read(SpotsIn(scene));
            var saved = Load(mapId);
            switch (StepFor(IsFinished(scene, mapId), spots, saved))
            {
                case SaveStep.Refuse:
                    EditorUtility.DisplayDialog("This map is not finished",
                        "Its loot spots were not saved, and the ones saved before are still there. Run Tools > Setup > Create Alder Vale Map again.", "OK");
                    return;

                case SaveStep.Write when saved != null && !Same(saved.Spots, spots) && IsChangedOutside(mapId, saved) && !EditorUtility.DisplayDialog(
                    "The saved loot spots changed while this map was open",
                    "Something else changed the saved list, for example an update from git. Write the spots of this scene over it?\n\n" +
                    "If you keep the saved list, what you changed in this scene does not come into the game.",
                    "Write these spots", "Keep the saved list"):
                    return;

                case SaveStep.AskToEmpty when !EditorUtility.DisplayDialog("This map has no loot spots any more",
                    $"{saved.Spots.Length} spots were saved before. Remove them all?", "Remove them", "Keep the saved spots"):
                    return;
            }

            Save(mapId, spots);
            Remember(mapId, Load(mapId));
        }

        /// <summary>Keeps what the saved list was when the open map was last in step with it.</summary>
        public static void Remember(string mapId, LootLayout saved)
        {
            if (mapId != null)
            {
                SessionState.SetString(KnownKey + mapId, saved != null ? EditorJsonUtility.ToJson(saved) : NoList);
            }
        }

        /// <summary>False as well when nothing is known about the map.</summary>
        public static bool IsChangedOutside(string mapId, LootLayout saved)
        {
            var known = SessionState.GetString(KnownKey + mapId, string.Empty);
            return known.Length > 0 && known != (saved != null ? EditorJsonUtility.ToJson(saved) : NoList);
        }

        /// <summary>Writes the layout of a map. False when there was nothing to write: it has these spots already.</summary>
        public static bool Save(string mapId, Spot[] spots)
        {
            var layout = Load(mapId);
            if (layout == null)
            {
                if (spots.Length == 0)
                {
                    return false;
                }

                if (!AssetDatabase.IsValidFolder(Folder))
                {
                    AssetDatabase.CreateFolder(Path.GetDirectoryName(Folder).Replace('\\', '/'), Path.GetFileName(Folder));
                }

                layout = CreateInstance<LootLayout>();
                layout.Spots = spots;
                AssetDatabase.CreateAsset(layout, PathOf(mapId));
            }
            else if (Same(layout.Spots, spots))
            {
                return false;
            }
            else
            {
                layout.Spots = spots;
                EditorUtility.SetDirty(layout);
            }

            AssetDatabase.SaveAssetIfDirty(layout);
            Debug.Log($"[Loot] saved {spots.Length} loot spots of {mapId} in {PathOf(mapId)}", layout);
            return true;
        }

        public static bool Same(IReadOnlyList<Spot> a, IReadOnlyList<Spot> b) => a.Count == b.Count && a.Zip(b, (p, q) =>
            p.Name == q.Name && p.Position.Equals(q.Position) && p.TableId == q.TableId && p.Tier == q.Tier &&
            p.CrateSlots == q.CrateSlots && p.SpreadM == q.SpreadM && p.Off == q.Off).All(same => same);

        // + 0 turns -0 into 0, which would be another text in the file.
        private static float Centimetres(float metres) => Mathf.Round(metres * 100f) / 100f + 0f;
    }
}
