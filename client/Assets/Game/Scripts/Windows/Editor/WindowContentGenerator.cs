using System.IO;
using Game.DevTools.Editor;
using UnityEditor;
using UnityEngine;

namespace Game.Windows.Editor
{
    /// <summary>
    /// Makes the window catalog (with the ADR 024 shop window) and the clean clone's pale glass when they are missing; never
    /// overwrites. Tools &gt; Setup &gt; Create Window Content, batch
    /// <c>-executeMethod Game.Windows.Editor.WindowContentGenerator.CreateFromCommandLine</c>.
    /// </summary>
    public static class WindowContentGenerator
    {
        public const string PaneMaterialPath = "Assets/Game/Content/Windows/WindowPane.mat";
        private const string ShaderName = "Game/FX Sprite";

        [MenuItem("Tools/Setup/Create Window Content", priority = 8)]
        public static void Create()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(WindowBuilder.CatalogPath));
            Directory.CreateDirectory(WindowLayout.Folder);
            var material = AssetDatabase.LoadAssetAtPath<Material>(PaneMaterialPath);
            if (material == null)
            {
                var shader = Shader.Find(ShaderName) ?? throw new System.InvalidOperationException($"No shader {ShaderName}.");
                material = new Material(shader) { name = "WindowPane" };
                material.SetColor("_BaseColor", new Color(0.78f, 0.9f, 1f, 0.16f));
                material.SetFloat("_DstBlend", 10f); // over what is behind, like smoke
                AssetDatabase.CreateAsset(material, PaneMaterialPath);
                Debug.Log($"[Windows] made {PaneMaterialPath}");
            }

            var catalog = WindowBuilder.LoadCatalog();
            if (catalog == null)
            {
                catalog = ScriptableObject.CreateInstance<WindowCatalog>();
                catalog.Variants.Add(WindowVariant.ShopDouble01());
                catalog.FallbackPane = material;
                AssetDatabase.CreateAsset(catalog, WindowBuilder.CatalogPath);
                Debug.Log($"[Windows] made {WindowBuilder.CatalogPath}");
            }
            else if (catalog.FallbackPane == null)
            {
                catalog.FallbackPane = material;
                EditorUtility.SetDirty(catalog);
            }

            AssetDatabase.SaveAssets();
        }

        public static void CreateFromCommandLine() => EditorTaskRunner.Run("Create Window Content", Create);
    }
}
