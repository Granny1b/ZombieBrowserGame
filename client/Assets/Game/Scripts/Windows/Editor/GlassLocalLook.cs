using System.IO;
using Game.Core;
using Game.DevTools.Editor;
using UnityEditor;
using UnityEngine;

namespace Game.Windows.Editor
{
    /// <summary>
    /// The bought look of the breakable shop window (ADR 024 W9) in the git-ignored registry of this PC: the panes (ChatGPT's
    /// window without its frame or colliders, saved as a local prefab) and its shatter. Without them a clean clone shows a pale
    /// quad and no shatter. Batch: <c>-executeMethod Game.Windows.Editor.GlassLocalLook.CreateFromCommandLine</c>; also part
    /// of Tools &gt; Setup &gt; Apply All Local Looks.
    /// </summary>
    public sealed class GlassLocalLook : ILocalLook
    {
        public const string LookId = "glass.shop_double_01";
        public const string FxId = "fx.glass.shop_double_01";
        private const string Tag = "[Window look]";
        private const string WindowPrefab = "GZ_Window_ShopDouble_01";
        private const string FxPrefab = "FX_Glass_ShopDouble_01";
        private static readonly string PanesPath = LocalAssetRegistrySetup.LocalFolder + "/Windows/" + LookId + ".prefab";

        [MenuItem("Tools/Setup/Map Local Window Look", priority = 8)]
        public static void Create() => LocalAssetRegistrySetup.Apply(new GlassLocalLook());

        public static void CreateFromCommandLine() => EditorTaskRunner.Run("Map Local Window Look", Create);

        public void AddTo(AssetRegistry registry)
        {
            var window = Find(WindowPrefab);
            var fx = Find(FxPrefab);
            if (window == null || fx == null)
            {
                Debug.LogWarning($"{Tag} no local {(window == null ? WindowPrefab : FxPrefab)}; the windows keep their plain glass.");
                return;
            }

            var panes = MakePanes(window);
            registry.Set(new AssetRegistry.Entry { Id = LookId, Prefab = panes, Scale = 1f });
            registry.Set(new AssetRegistry.Entry { Id = FxId, Prefab = fx, Scale = 1f });
            Debug.Log($"{Tag} {LookId} -> {PanesPath}, {FxId} -> {AssetDatabase.GetAssetPath(fx)} (local only)");
        }

        /// <summary>The window without its frame (the island draws the wall) and without colliders (the map has its own).</summary>
        private static GameObject MakePanes(GameObject window)
        {
            var copy = (GameObject)PrefabUtility.InstantiatePrefab(window);
            try
            {
                PrefabUtility.UnpackPrefabInstance(copy, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                copy.name = LookId;
                var frame = copy.transform.Find("Frame");
                if (frame != null)
                {
                    Object.DestroyImmediate(frame.gameObject);
                }

                foreach (var collider in copy.GetComponentsInChildren<Collider>(true))
                {
                    Object.DestroyImmediate(collider);
                }

                foreach (var t in copy.GetComponentsInChildren<Transform>(true))
                {
                    t.gameObject.layer = 0;
                    t.gameObject.isStatic = false;
                }

                foreach (var part in new[] { "Intact", "Broken", "Scatter" })
                {
                    if (copy.transform.Find(part) == null)
                    {
                        Debug.LogWarning($"{Tag} {WindowPrefab} has no child {part}; that part of the window does not show.");
                    }
                }

                Directory.CreateDirectory(Path.GetDirectoryName(PanesPath));
                return PrefabUtility.SaveAsPrefabAsset(copy, PanesPath);
            }
            finally
            {
                Object.DestroyImmediate(copy);
            }
        }

        private static GameObject Find(string name)
        {
            foreach (var guid in AssetDatabase.FindAssets(name + " t:Prefab"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (LocalAssetBuildRules.IsPaidAsset(path) && asset != null && asset.name == name)
                {
                    return asset;
                }
            }

            return null;
        }
    }
}
