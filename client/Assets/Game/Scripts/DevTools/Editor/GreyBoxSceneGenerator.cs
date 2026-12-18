using System;
using System.Collections.Generic;
using System.IO;
using Game.Inventory;
using Game.Net;
using Game.Net.FishNet.Editor;
using Game.Player;
using Game.SafeZone.Editor;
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
    /// as cover, crouch-height (1.3 m) covers, a crouch tunnel with a 1.3 m ceiling and its bot route (ADR 003 step S8),
    /// a vault lane (thin walls of 0.5, 1.0, 1.2 and 1.5 m and a deep 1 m box) with its bot route (step S12),
    /// two ramps onto a platform, player spawn markers, a directional light and a main camera.
    /// Phase 1 adds the netcode: the networked player and load-dummy prefabs, their interest conditions, the
    /// spawnable-prefab list and a configured NetworkManager object (<see cref="NetSceneSetup"/>). Materials are plain URP Lit colours in
    /// <c>Assets/Game/Placeholders/Materials</c>. The scene becomes the first (boot) scene of the build scene list.
    /// Level geometry is on the Level layer (<see cref="GameLayers"/>), so camera collision and later level probes
    /// never see players; the main camera gets a <see cref="ThirdPersonCameraRig"/> with the third-person camera
    /// definition (<see cref="CameraDefinitionPath"/>, created with the defaults when missing) and its field of view.
    /// Its <see cref="MapInfo"/> only says which map it is: no places for zombies, one safe zone (ADR 020), and paths built at the start.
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

        /// <summary>The local player's debug shot tracer (client-only visual, step S10).</summary>
        public const string TracerMaterialPath = MaterialsFolder + "/GreyBox_Tracer.mat";
        public const string MuzzleFlashMaterialPath = MaterialsFolder + "/GreyBox_MuzzleFlash.mat";
        public const string ImpactMaterialPath = MaterialsFolder + "/GreyBox_Impact.mat";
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
                        $"{ScenePath} already exists and will be regenerated (manual edits are lost, except the loot spots). Continue?",
                        "Regenerate", "Cancel"))
                {
                    return;
                }

                LootLayout.WhileGenerating(Generate);
            });

        /// <summary>Batch-mode entry point: no dialogs, overwrites the existing scene.</summary>
        public static void CreateFromCommandLine() =>
            EditorTaskRunner.Run("Create Grey-Box Scene", () => LootLayout.WhileGenerating(Generate));

        private static void Generate()
        {
            EnsureFolder(MaterialsFolder);
            EnsureFolder(Path.GetDirectoryName(ScenePath)?.Replace('\\', '/'));

            var lit = FindUrpLitShader();
            var groundMaterial = CreateOrUpdateMaterial(GroundMaterialPath, lit, new Color(0.32f, 0.33f, 0.34f));
            var blockMaterial = CreateOrUpdateMaterial(BlockMaterialPath, lit, new Color(0.62f, 0.62f, 0.62f));
            var playerMaterial = CreateOrUpdateMaterial(PlayerMaterialPath, lit, new Color(0.85f, 0.45f, 0.15f));
            var dummyMaterial = CreateOrUpdateMaterial(DummyMaterialPath, lit, new Color(0.35f, 0.55f, 0.3f));
            var tracerMaterial = CreateOrUpdateMaterial(TracerMaterialPath, lit, new Color(1f, 0.85f, 0.2f));
            var flashMaterial = CreateOrUpdateMaterial(MuzzleFlashMaterialPath, lit, new Color(1f, 0.95f, 0.6f));
            var impactMaterial = CreateOrUpdateMaterial(ImpactMaterialPath, lit, new Color(0.12f, 0.1f, 0.08f));

            NetSceneSetup.CheckLayers();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // After NewScene: it unloads unused assets, which would destroy a definition loaded before it.
            var cameraDefinition = NetSceneSetup.LoadOrCreateDefinition<ThirdPersonCameraDefinition>(CameraDefinitionPath);

            BuildLighting();
            BuildCamera(cameraDefinition);
            BuildLevel(groundMaterial, blockMaterial);
            BuildLoot();
            BuildMapInfo();
            var spawnPoints = BuildSpawnPoints();
            StarterWeaponsGenerator.Ensure(); // the weapon catalog the bootstrap references (existing assets kept)
            NetSceneSetup.AddNetworking(playerMaterial, dummyMaterial, tracerMaterial, flashMaterial, impactMaterial, spawnPoints);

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

        internal static Camera BuildCamera(ThirdPersonCameraDefinition definition)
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
            return camera;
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

            BuildCrouchArea(level, blockMaterial);
            BuildVaultLane(level, blockMaterial);
        }

        /// <summary>
        /// Places with test loot (ADR 007): name, position, table, tier, crate slots (0 = on the ground). The zombie area and
        /// the spawns lie around them, so players and bots meet there. Only until somebody changed them in the Loot Editor:
        /// then <see cref="LootLayout"/> has them.
        /// </summary>
        private static readonly (string Name, Vector3 Position, string Table, int Tier, int CrateSlots)[] TestLoot =
        {
            ("Loot_Crates", new Vector3(-5.5f, 0f, 8.5f), "loot.house", 1, 0),
            ("Loot_LowWall", new Vector3(0f, 0f, -8f), "loot.ammo", 2, 0),
            ("Loot_East", new Vector3(17f, 0f, 2f), "loot.house", 2, 0),
            ("Loot_Corner", new Vector3(-19f, 0f, 13f), "loot.military", 3, 0),
            ("Loot_SouthEast", new Vector3(22f, 0f, -14f), "loot.ammo", 3, 0),
            ("Loot_Platform", new Vector3(-24f, 2f, -6f), "loot.military", 4, 8),
            ("Loot_Container", new Vector3(4f, 0f, 14.5f), "loot.military", 3, 8),
            ("Loot_NorthEast", new Vector3(28f, 0f, 22f), "loot.house", 2, 6),
        };

        private static void BuildLoot()
        {
            var layout = LootLayout.Load(LootLayout.GreyBox);
            if (layout != null)
            {
                layout.Build();
                return;
            }

            var root = new GameObject(LootLayout.RootName).transform;
            foreach (var (name, position, table, tier, crateSlots) in TestLoot)
            {
                var spot = new GameObject(name).AddComponent<LootSpot>();
                spot.transform.SetParent(root, false);
                spot.transform.position = position;
                (spot.TableId, spot.Tier, spot.CrateSlots) = (table, tier, crateSlots);
            }
        }

        private static void BuildMapInfo()
        {
            var info = new GameObject("Map").AddComponent<MapInfo>();
            info.MapId = LootLayout.GreyBox;
            info.RandomRespawn = false;
            SafeZoneContentGenerator.Ensure();
            SafeZoneBuilder.Add(info);
        }

        /// <summary>The vault lane runs along +X at this z (feet level), from <see cref="VaultLaneStartX"/>.</summary>
        public const float VaultLaneZ = 32f;

        public const float VaultLaneStartX = -17f;

        /// <summary>Width of the lane's obstacles across the lane (along z), metres.</summary>
        public const float VaultLaneWidth = 3f;

        /// <summary>
        /// The vault lane's obstacles in order (ADR 003 step S12): name, x of the near face (towards -X), top height and
        /// depth along the lane. With the default vault values (0.5-1.2 m, thin up to 0.6 m): over the 0.5, 1.0 and 1.2 m
        /// walls, onto the deep box, and a plain jump at the 1.5 m wall (too high).
        /// </summary>
        public static readonly (string Name, float FaceX, float Height, float Depth)[] VaultLaneObstacles =
        {
            ("Vault_Wall_050", -12f, 0.5f, 0.3f),
            ("Vault_Wall_100", -7f, 1.0f, 0.3f),
            ("Vault_Wall_120", -2f, 1.2f, 0.3f),
            ("Vault_Box_100_Deep", 3f, 1.0f, 3f),
            ("Vault_Wall_150_TooHigh", 11f, 1.5f, 0.3f),
        };

        /// <summary>
        /// ADR 003 step S12: the vault lane (<see cref="VaultLaneObstacles"/>, across the lane) and its bot route
        /// (<see cref="BotRoute.VaultLaneName"/>, empty objects: the lane's start, then each obstacle's face point, the
        /// middle of its near face on the ground). Bots run it and press Jump at each face.
        /// </summary>
        private static void BuildVaultLane(Transform level, Material blockMaterial)
        {
            var lane = Group("VaultLane", level);
            foreach (var (name, faceX, height, depth) in VaultLaneObstacles)
            {
                Box(name, lane, new Vector3(faceX + depth / 2f, height / 2f, VaultLaneZ),
                    new Vector3(depth, height, VaultLaneWidth), 0f, blockMaterial);
            }

            var route = Group(BotRoute.VaultLaneName, null);
            var start = new GameObject("Point_0").transform;
            start.SetParent(route, false);
            start.position = new Vector3(VaultLaneStartX, 0f, VaultLaneZ);
            for (var i = 0; i < VaultLaneObstacles.Length; i++)
            {
                var point = new GameObject($"Point_{i + 1}").transform;
                point.SetParent(route, false);
                point.position = new Vector3(VaultLaneObstacles[i].FaceX, 0f, VaultLaneZ);
            }
        }

        /// <summary>Clear height under the crouch tunnel's ceiling: the 1.2 m crouched capsule fits, the 1.8 m standing one does not.</summary>
        public const float CrouchTunnelClearance = 1.3f;

        /// <summary>The crouch tunnel runs along X, centred here (feet level), <see cref="CrouchTunnelLength"/> long.</summary>
        public static readonly Vector3 CrouchTunnelCentre = new Vector3(0f, 0f, -28f);

        public const float CrouchTunnelLength = 10f;
        public const float CrouchTunnelInnerWidth = 2.4f;

        /// <summary>
        /// ADR 003 step S8: a crouch tunnel (two 1.3 m side walls under a ceiling slab whose underside is
        /// <see cref="CrouchTunnelClearance"/> above the ground) and three crouch-height covers (1.3 m: they hide a crouched
        /// player's head, top 1.26 m, unlike the 1.1 m low walls). Plus the bot route through the tunnel
        /// (<see cref="BotRoute.CrouchTunnelName"/>, empty objects, no art): in front of one end, at that end, the middle,
        /// at the other end, past it. Bots crouch from the entrance to the middle, then ask to stand, which is refused
        /// until they are out.
        /// </summary>
        private static void BuildCrouchArea(Transform level, Material blockMaterial)
        {
            var tunnel = Group("CrouchTunnel", level);
            const float wall = 0.4f;
            const float slab = 0.3f;
            var c = CrouchTunnelCentre;
            var halfInner = CrouchTunnelInnerWidth / 2f;
            Box("Tunnel_WallNorth", tunnel, c + new Vector3(0f, CrouchTunnelClearance / 2f, halfInner + wall / 2f),
                new Vector3(CrouchTunnelLength, CrouchTunnelClearance, wall), 0f, blockMaterial);
            Box("Tunnel_WallSouth", tunnel, c + new Vector3(0f, CrouchTunnelClearance / 2f, -halfInner - wall / 2f),
                new Vector3(CrouchTunnelLength, CrouchTunnelClearance, wall), 0f, blockMaterial);
            Box("Tunnel_Ceiling", tunnel, c + new Vector3(0f, CrouchTunnelClearance + slab / 2f, 0f),
                new Vector3(CrouchTunnelLength, slab, CrouchTunnelInnerWidth + 2f * wall), 0f, blockMaterial);

            var cover = Group("CrouchCover", level);
            const float coverHeight = 1.3f;
            Box("CrouchCover_01", cover, new Vector3(-8f, coverHeight / 2f, -36f), new Vector3(3f, coverHeight, 0.5f), 0f, blockMaterial);
            Box("CrouchCover_02", cover, new Vector3(12f, coverHeight / 2f, -34f), new Vector3(3f, coverHeight, 0.5f), 30f, blockMaterial);
            Box("CrouchCover_03", cover, new Vector3(-30f, coverHeight / 2f, 8f), new Vector3(3f, coverHeight, 0.5f), 90f, blockMaterial);

            var route = Group(BotRoute.CrouchTunnelName, null);
            var half = CrouchTunnelLength / 2f;
            var xs = new[] { -half - 5f, -half - 1.5f, 0f, half + 1.5f, half + 5f };
            for (var i = 0; i < xs.Length; i++)
            {
                var point = new GameObject($"Point_{i}").transform;
                point.SetParent(route, false);
                point.position = c + new Vector3(xs[i], 0f, 0f);
            }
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
