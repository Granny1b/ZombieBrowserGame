using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Core;
using Game.DevTools.Editor;
using Game.Net;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.Weather.Editor
{
    /// <summary>
    /// The local, git-ignored copies of the evening's sky, leaves and sea that know the weather (ADR 044 W4). Without them
    /// these three keep their own light. Batch: <c>-executeMethod Game.Weather.Editor.WeatherLocalLook.CreateFromCommandLine</c>;
    /// also part of Tools &gt; Setup &gt; Apply All Local Looks.
    /// </summary>
    public sealed class WeatherLocalLook : ILocalLook
    {
        private const string Tag = "[Weather look]";
        public const string Folder = LocalAssetRegistrySetup.LocalFolder + "/Weather";

        [MenuItem("Tools/Setup/Map Local Weather Look", priority = 8)]
        public static void Create() => LocalAssetRegistrySetup.Apply(new WeatherLocalLook());

        public static void CreateFromCommandLine() => EditorTaskRunner.Run("Map Local Weather Look", Create);

        public static string PathOf(WeatherShaders.Patch patch) => $"{Folder}/{patch.Copy.Substring(patch.Copy.LastIndexOf('/') + 1)}.shader";

        public void AddTo(AssetRegistry registry)
        {
            foreach (var patch in WeatherShaders.All)
            {
                var text = Made(patch, out var source);
                if (text == null)
                {
                    Debug.LogWarning($"{Tag} no shader {patch.Shader} on this PC; there it keeps its own light.");
                    continue;
                }

                var path = PathOf(patch);
                if (File.Exists(path) && File.ReadAllText(path) == text)
                {
                    continue;
                }

                Directory.CreateDirectory(Folder);
                File.WriteAllText(path, text);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                Debug.Log($"{Tag} {source} -> {path} (local only)");
            }
        }

        /// <summary>The text of the copy as it should be now; null = the shader is not on this PC.</summary>
        internal static string Made(WeatherShaders.Patch patch, out string source)
        {
            var shader = Shader.Find(patch.Shader);
            source = shader != null ? AssetDatabase.GetAssetPath(shader) : null;
            return string.IsNullOrEmpty(source) ? null : WeatherShaders.Apply(patch, File.ReadAllText(source), source);
        }

        /// <summary>The copy by the name of its original, or null when it was not made yet. An old one stops a build.</summary>
        internal static Shader CopyOf(WeatherShaders.Patch patch, bool building)
        {
            var path = PathOf(patch);
            var copy = AssetDatabase.LoadAssetAtPath<Shader>(path);
            var text = Made(patch, out _);
            if (copy != null && File.ReadAllText(path) == text)
            {
                return copy;
            }

            var problem = $"{Tag} the copy of {patch.Shader} is {(copy == null ? "missing" : "old")}: run Tools > Setup > Map Local Weather Look.";
            if (building)
            {
                throw new BuildFailedException(problem);
            }

            Debug.LogWarning(problem);
            return copy;
        }
    }

    /// <summary>
    /// Puts the copies into a map's scene while it is built or played, never into the saved scene. After the map's own web
    /// step (100), which makes materials of its own. Servers draw nothing and must not get any local art.
    /// </summary>
    public sealed class WeatherSceneProcessor : IProcessSceneWithReport
    {
        public int callbackOrder => 110;

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            var server = report != null && BuildPipeline.GetBuildTargetGroup(report.summary.platform) == BuildTargetGroup.Standalone &&
                         EditorUserBuildSettings.standaloneBuildSubtarget == StandaloneBuildSubtarget.Server;
            var info = scene.GetRootGameObjects().Select(root => root.GetComponent<MapInfo>()).FirstOrDefault(found => found != null);
            if (!server && info != null)
            {
                Apply(scene, report != null);
                WeatherRoofBaker.AddTo(info, report != null);
            }
        }

        /// <returns>How many materials were changed.</returns>
        public static int Apply(Scene scene, bool building)
        {
            var copies = new Dictionary<Shader, Shader>();
            var made = new Dictionary<Material, Material>();

            Material Changed(Material own)
            {
                if (own == null || own.shader == null)
                {
                    return own;
                }

                if (made.TryGetValue(own, out var known))
                {
                    return known;
                }

                if (!copies.TryGetValue(own.shader, out var copy))
                {
                    var patch = System.Array.Find(WeatherShaders.All, one => one.Shader == own.shader.name);
                    copies.Add(own.shader, copy = patch != null ? WeatherLocalLook.CopyOf(patch, building) : null);
                }

                return made[own] = copy != null ? new Material(own) { name = own.name, shader = copy, renderQueue = own.renderQueue } : own; // another shader may forget the order
            }

            foreach (var renderer in scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Renderer>(true)))
            {
                var materials = renderer.sharedMaterials;
                var changed = false;
                for (var i = 0; i < materials.Length; i++)
                {
                    var own = materials[i];
                    materials[i] = Changed(own);
                    changed |= !ReferenceEquals(own, materials[i]);
                }

                if (changed)
                {
                    renderer.sharedMaterials = materials;
                }
            }

            // The terrain's grass, see WeatherDetails.
            var pairs = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Terrain>()).Where(t => t.terrainData != null)
                .SelectMany(t => t.terrainData.detailPrototypes).Where(p => p.prototype != null).SelectMany(p => p.prototype.GetComponentsInChildren<Renderer>(true))
                .SelectMany(r => r.sharedMaterials).Distinct().Select(own => (Own: own, Copy: Changed(own))).Where(pair => !ReferenceEquals(pair.Own, pair.Copy)).ToArray();
            if (pairs.Length > 0)
            {
                var root = new GameObject("Weather details");
                SceneManager.MoveGameObjectToScene(root, scene);
                var details = root.AddComponent<WeatherDetails>();
                (details.Own, details.Copies) = (pairs.Select(pair => pair.Own).ToArray(), pairs.Select(pair => pair.Copy).ToArray());
            }

            RenderSettings.skybox = Changed(RenderSettings.skybox); // the scene being processed is the active one
            var count = made.Count(pair => !ReferenceEquals(pair.Key, pair.Value));
            Debug.Log($"[Weather look] {count} materials of {scene.name} know the weather");
            return count;
        }
    }
}
