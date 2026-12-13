using System;
using System.Collections.Generic;
using System.IO;
using Game.Net;
using Game.Net.FishNet.Editor;
using Game.Player;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Generates the grey-box test level entirely from code, so it can be regenerated at any time:
    /// a 400 m × 400 m ground (room for interest-management tests), boundary walls, crates / low walls / a container
    /// as cover, two ramps onto a platform, player spawn markers, a directional light and a main camera.
    /// Phase 1 adds the netcode: the networked player and load-dummy prefabs, their interest conditions, the
    /// spawnable-prefab list and a configured NetworkManager object (<see cref="NetSceneSetup"/>). Materials are plain URP Lit colours in
    /// <c>Assets/Game/Placeholders/Materials</c>. The scene becomes the first (boot) scene of the build scene list.
    /// Level geometry is on the Level layer (<see cref="GameLayers"/>), so camera collision and later level probes
    /// never see players; the main camera gets a <see cref="ThirdPersonCameraRig"/> with the third-person camera
    /// definition (<see cref="CameraDefinitionPath"/>, created with the defaults when missing) and its field of view.
    /// Running it again regenerates the scene and updates the generated assets in place (same GUIDs).
    ///
    /// Command line (exit code 0 = success, 1 = failure):
    /// <code>
    /// Unity.exe -batchmode -nographics -quit -projectPath client -logFile greybox.log
    ///           -executeMethod Game.DevTools.Editor.GreyBoxSceneGenerator.CreateFromCommandLine
    /// </code>
    /// </summary>
    public static class GreyBoxSceneGenerator
    {
        public const string ScenePath = "Assets/Game/Scenes/GreyBox.unity";
        public const string MaterialsFolder = "Assets/Game/Placeholders/Materials";
        public const string GroundMaterialPath = MaterialsFolder + "/GreyBox_Ground.mat";
        public const string BlockMaterialPath = MaterialsFolder + "/GreyBox_Block.mat";
        public const string PlayerMaterialPath = MaterialsFolder + "/GreyBox_Player.mat";
        public const string DummyMaterialPath = MaterialsFolder + "/GreyBox_Dummy.mat";
        public const string CameraDefinitionPath = NetSceneSetup.CharacterContentFolder + "/PlayerCamera.asset";

        /// <summary>Unity's template scene. It is kept in the project but removed from the build list (see <see cref="UpdateBuildSettings"/>).</summary>
        public const string TemplateSampleScenePath = "Assets/Scenes/SampleScene.unity";

        private const string UrpLitShaderName = "Universal Render Pipeline/Lit";
        private const string UrpLitShaderAssetPath = "Packages/com.unity.render-pipelines.universal/Shaders/Lit.shader";

        private const float GroundSize = 400f; // metres, square
        private const StaticEditorFlags LevelStaticFlags =
            StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic;

        [MenuItem("Tools/Setup/Create Grey-Box Scene", priority = 1)]
        public static void CreateFromMenu() =>
            EditorTaskRunner.Run("Create Grey-Box Scene", () =>
            {
                if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                {
                    return; // user cancelled
                }

                if (File.Exists(ScenePath) && !EditorUtility.DisplayDialog(
                        "Create Grey-Box Scene",
                        $"{ScenePath} already exists and will be regenerated (manual edits are lost). Continue?",
                        "Regenerate", "Cancel"))
                {
                    return;
                }

                Generate();
            });

        /// <summary>Batch-mode entry point: no dialogs, overwrites the existing scene.</summary>
        public static void CreateFromCommandLine() => EditorTaskRunner.Run("Create Grey-Box Scene", Generate);

        private static void Generate()
        {
            EnsureFolder(MaterialsFolder);
            EnsureFolder(Path.GetDirectoryName(ScenePath)?.Replace('\\', '/'));

            var lit = FindUrpLitShader();
            var groundMaterial = CreateOrUpdateMaterial(GroundMaterialPath, lit, new Color(0.32f, 0.33f, 0.34f));
            var blockMaterial = CreateOrUpdateMaterial(BlockMaterialPath, lit, new Color(0.62f, 0.62f, 0.62f));
            var playerMaterial = CreateOrUpdateMaterial(PlayerMaterialPath, lit, new Color(0.85f, 0.45f, 0.15f));
            var dummyMaterial = CreateOrUpdateMaterial(DummyMaterialPath, lit, new Color(0.35f, 0.55f, 0.3f));

            NetSceneSetup.CheckLayers();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // After NewScene: it unloads unused assets, which would destroy a definition loaded before it.
            var cameraDefinition = NetSceneSetup.LoadOrCreateDefinition<ThirdPersonCameraDefinition>(CameraDefinitionPath);

            BuildLighting();
            BuildCamera(cameraDefinition);
            BuildLevel(groundMaterial, blockMaterial);
            var spawnPoints = BuildSpawnPoints();
            NetSceneSetup.AddNetworking(playerMaterial, dummyMaterial, spawnPoints);

            if (!EditorSceneManager.SaveScene(scene, ScenePath))
            {
                throw new InvalidOperationException($"Could not save the scene to {ScenePath}.");
            }

            UpdateBuildSettings();
            AssetDatabase.SaveAssets();

            Debug.Log($"[Create Grey-Box Scene] Saved {ScenePath} ({scene.rootCount} root objects). " +
                      $"Build scene list: {string.Join(", ", Array.ConvertAll(EditorBuildSettings.scenes, s => s.path))}");
        }

        // ---------------------------------------------------------------- materials

        private static Shader FindUrpLitShader()
        {
            var shader = Shader.Find(UrpLitShaderName);
            if (shader == null)
            {
                // Shader.Find only sees shaders that are loaded; the asset path works right after a fresh import.
                shader = AssetDatabase.LoadAssetAtPath<Shader>(UrpLitShaderAssetPath);
            }

            if (shader == null)
            {
                throw new InvalidOperationException(
                    $"Shader '{UrpLitShaderName}' not found. Is com.unity.render-pipelines.universal installed?");
            }

            return shader;
        }

        private static Material CreateOrUpdateMaterial(string path, Shader shader, Color color)
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            var isNew = material == null;
            if (isNew)
            {
                material = new Material(shader);
            }
            else
            {
                material.shader = shader;
            }

            material.SetColor("_BaseColor", color);
            material.SetFloat("_Smoothness", 0.1f);
            material.SetFloat("_Metallic", 0f);
            material.enableInstancing = true;

            if (isNew)
            {
                AssetDatabase.CreateAsset(material, path);
            }
            else
            {
                EditorUtility.SetDirty(material);
            }

            return material;
        }

        // ---------------------------------------------------------------- scene content

        private static void BuildLighting()
        {
            var lightGo = new GameObject("Directional Light");
            lightGo.transform.SetPositionAndRotation(new Vector3(0f, 30f, 0f), Quaternion.Euler(50f, -30f, 0f));
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.color = new Color(1f, 0.96f, 0.88f);
            light.intensity = 1.2f;
            light.shadows = LightShadows.Soft;
            RenderSettings.sun = light;
            RenderSettings.ambientMode = AmbientMode.Skybox;
        }

        private static void BuildCamera(ThirdPersonCameraDefinition definition)
        {
            var cameraGo = new GameObject("Main Camera") { tag = "MainCamera" };
            cameraGo.transform.position = new Vector3(0f, 14f, -34f);
            cameraGo.transform.LookAt(new Vector3(0f, 0f, 4f));
            var camera = cameraGo.AddComponent<Camera>();
            camera.nearClipPlane = 0.1f;
            camera.farClipPlane = 500f;
            camera.fieldOfView = definition != null ? definition.Settings.FieldOfView : ThirdPersonCameraSettings.Default.FieldOfView;
            cameraGo.AddComponent<AudioListener>();
            var rig = cameraGo.AddComponent<ThirdPersonCameraRig>(); // idle until the local player spawns
            var so = new SerializedObject(rig);
            so.FindProperty("_definition").objectReferenceValue = definition;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void BuildLevel(Material groundMaterial, Material blockMaterial)
        {
            var level = new GameObject("Level").transform;

            // Ground: Unity's plane is 10 × 10 m at scale 1.
            var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            Place(ground, "Ground", level, Vector3.zero, Vector3.zero,
                new Vector3(GroundSize / 10f, 1f, GroundSize / 10f), groundMaterial);

            // Boundary walls (4 m high, 1 m thick) so nothing walks off the edge.
            var walls = Group("Boundary", level);
            const float half = GroundSize / 2f;
            const float wallHeight = 4f;
            Box("Wall_North", walls, new Vector3(0f, wallHeight / 2f, half + 0.5f), new Vector3(GroundSize + 2f, wallHeight, 1f), 0f, blockMaterial);
            Box("Wall_South", walls, new Vector3(0f, wallHeight / 2f, -half - 0.5f), new Vector3(GroundSize + 2f, wallHeight, 1f), 0f, blockMaterial);
            Box("Wall_East", walls, new Vector3(half + 0.5f, wallHeight / 2f, 0f), new Vector3(1f, wallHeight, GroundSize), 0f, blockMaterial);
            Box("Wall_West", walls, new Vector3(-half - 0.5f, wallHeight / 2f, 0f), new Vector3(1f, wallHeight, GroundSize), 0f, blockMaterial);

            // Cover: crates (1 m), crouch-height low walls (1.1 m), full-height walls (3 m), a shipping container.
            var cover = Group("Cover", level);
            Box("Crate_01", cover, new Vector3(-6f, 0.5f, 6f), Vector3.one, 0f, blockMaterial);
            Box("Crate_02", cover, new Vector3(-5f, 0.5f, 6.2f), Vector3.one, 12f, blockMaterial);
            Box("Crate_03", cover, new Vector3(-5.5f, 1.5f, 6.1f), Vector3.one, -8f, blockMaterial);
            Box("Crate_04", cover, new Vector3(8f, 0.5f, -10f), Vector3.one, 30f, blockMaterial);
            Box("Crate_05", cover, new Vector3(18f, 0.5f, 14f), Vector3.one, 0f, blockMaterial);
            Box("LowWall_01", cover, new Vector3(0f, 0.55f, -6f), new Vector3(4f, 1.1f, 0.4f), 0f, blockMaterial);
            Box("LowWall_02", cover, new Vector3(-14f, 0.55f, -14f), new Vector3(4f, 1.1f, 0.4f), 45f, blockMaterial);
            Box("LowWall_03", cover, new Vector3(14f, 0.55f, 2f), new Vector3(0.4f, 1.1f, 5f), 0f, blockMaterial);
            Box("Wall_01", cover, new Vector3(-20f, 1.5f, 10f), new Vector3(8f, 3f, 0.5f), 0f, blockMaterial);
            Box("Wall_02", cover, new Vector3(-16.25f, 1.5f, 13.75f), new Vector3(0.5f, 3f, 8f), 0f, blockMaterial);
            Box("Wall_03", cover, new Vector3(24f, 1.5f, -18f), new Vector3(10f, 3f, 0.5f), -20f, blockMaterial);
            Box("Container_01", cover, new Vector3(4f, 1.3f, 18f), new Vector3(6f, 2.6f, 2.4f), 15f, blockMaterial);
            Box("Pillar_01", cover, new Vector3(-28f, 2f, -24f), new Vector3(1.5f, 4f, 1.5f), 0f, blockMaterial);
            Box("Pillar_02", cover, new Vector3(30f, 2f, 26f), new Vector3(1.5f, 4f, 1.5f), 0f, blockMaterial);

            // Raised platform (2 m) reachable by two ramps, for height/angle testing.
            var platform = Group("Platform", level);
            const float platformHeight = 2f;
            var platformCenter = new Vector3(-24f, platformHeight / 2f, -6f);
            Box("Platform_Top", platform, platformCenter, new Vector3(8f, platformHeight, 8f), 0f, blockMaterial);
            Ramp("Ramp_East", platform, platformCenter, platformHeight, 8f, 4f, 90f, blockMaterial);
            Ramp("Ramp_North", platform, platformCenter, platformHeight, 8f, 4f, 0f, blockMaterial);
        }

        private static Transform[] BuildSpawnPoints()
        {
            var spawns = Group("SpawnPoints", null);
            var positions = new[]
            {
                new Vector3(-40f, 0f, -40f), new Vector3(40f, 0f, -40f),
                new Vector3(-40f, 0f, 40f), new Vector3(40f, 0f, 40f),
            };
            var result = new Transform[positions.Length];
            for (var i = 0; i < positions.Length; i++)
            {
                var spawn = new GameObject($"PlayerSpawn_{i + 1:00}").transform;
                spawn.SetParent(spawns, false);
                spawn.position = positions[i];
                spawn.rotation = Quaternion.LookRotation(-positions[i].normalized, Vector3.up); // face the centre
                result[i] = spawn;
            }

            return result;
        }

        // ---------------------------------------------------------------- helpers

        private static Transform Group(string name, Transform parent)
        {
            var group = new GameObject(name).transform;
            group.SetParent(parent, false);
            return group;
        }

        private static void Box(string name, Transform parent, Vector3 position, Vector3 size, float yaw, Material material)
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Place(cube, name, parent, position, new Vector3(0f, yaw, 0f), size, material);
        }

        /// <summary>
        /// A slab of <paramref name="width"/> × <paramref name="length"/> that rises from the ground to the top of
        /// a square platform at <paramref name="platformCenter"/>, leaving it on the side given by <paramref name="yaw"/>
        /// (0 = towards +Z, 90 = towards +X).
        /// </summary>
        private static void Ramp(string name, Transform parent, Vector3 platformCenter, float height, float length,
            float width, float yaw, Material material)
        {
            const float thickness = 0.3f;
            var pitch = Mathf.Asin(height / length) * Mathf.Rad2Deg;
            var horizontalRun = Mathf.Sqrt(length * length - height * height);
            var platformHalf = 4f; // Platform_Top is 8 m wide
            var outward = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
            var center = new Vector3(platformCenter.x, 0f, platformCenter.z)
                         + outward * (platformHalf + horizontalRun / 2f)
                         + Vector3.up * (height / 2f - thickness / 2f);

            var slab = GameObject.CreatePrimitive(PrimitiveType.Cube);
            // Positive pitch tilts the slab's +Z end down, so the far end (away from the platform) touches the ground.
            Place(slab, name, parent, center, new Vector3(pitch, yaw, 0f), new Vector3(width, thickness, length), material);
        }

        private static void Place(GameObject go, string name, Transform parent, Vector3 position, Vector3 euler,
            Vector3 scale, Material material)
        {
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(position, Quaternion.Euler(euler));
            go.transform.localScale = scale;
            go.GetComponent<MeshRenderer>().sharedMaterial = material;
            go.layer = GameLayers.Level;
            GameObjectUtility.SetStaticEditorFlags(go, LevelStaticFlags);
        }

        private static void EnsureFolder(string assetFolder)
        {
            if (string.IsNullOrEmpty(assetFolder) || AssetDatabase.IsValidFolder(assetFolder))
            {
                return;
            }

            var parent = Path.GetDirectoryName(assetFolder)?.Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(assetFolder));
        }

        /// <summary>
        /// GreyBox becomes scene 0 (the boot scene of every build). Unity's template SampleScene is removed from the
        /// build list: it is not our content, only adds size to the WebGL download, and the asset stays in the project.
        /// Any other scenes already in the list keep their order and enabled state.
        /// </summary>
        private static void UpdateBuildSettings()
        {
            var scenes = new List<EditorBuildSettingsScene> { new EditorBuildSettingsScene(ScenePath, true) };
            foreach (var existing in EditorBuildSettings.scenes)
            {
                if (existing.path == ScenePath || existing.path == TemplateSampleScenePath)
                {
                    continue;
                }

                scenes.Add(existing);
            }

            EditorBuildSettings.scenes = scenes.ToArray();
        }
    }
}
