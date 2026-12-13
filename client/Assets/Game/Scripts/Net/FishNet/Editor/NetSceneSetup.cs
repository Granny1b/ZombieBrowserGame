using System;
using System.IO;
using FishNet.Component.Observing;
using FishNet.Component.Transforming;
using FishNet.Component.Transforming.Beta;
using FishNet.Managing;
using FishNet.Managing.Client;
using FishNet.Managing.Object;
using FishNet.Managing.Observing;
using FishNet.Managing.Predicting;
using FishNet.Managing.Scened;
using FishNet.Managing.Server;
using FishNet.Managing.Timing;
using FishNet.Managing.Transporting;
using FishNet.Object;
using FishNet.Observing;
using FishNet.Transporting;
using FishNet.Transporting.Multipass;
using FishNet.Transporting.Tugboat;
using Game.Net;
using UnityEditor;
using UnityEngine;
using BayouTransport = FishNet.Transporting.Bayou.Bayou;
using Object = UnityEngine.Object;

namespace Game.Net.FishNet.Editor
{
    /// <summary>
    /// Generates the networked parts of the grey-box level from code, so batch-mode builds never depend on
    /// FishNet's editor auto-refresh (its DefaultPrefabObjects generator is disabled in Assets/FishNet.Config.XML):
    /// <list type="bullet">
    /// <item>the player prefab (<see cref="PlayerPrefabPath"/>) and the load-dummy prefab (<see cref="DummyPrefabPath"/>),</item>
    /// <item>their interest-management conditions (<see cref="ObserverFolder"/>, values from <see cref="NetInterest"/>),</item>
    /// <item>an explicit spawnable-prefab list (<see cref="PrefabObjectsPath"/>),</item>
    /// <item>the NetworkManager object in the open scene, with every manager configured.</item>
    /// </list>
    /// Called by <c>GreyBoxSceneGenerator</c>; safe to run again (assets are updated in place, GUIDs kept).
    /// </summary>
    public static class NetSceneSetup
    {
        public const string PrefabFolder = "Assets/Game/Prefabs/Net";
        public const string PlayerPrefabPath = PrefabFolder + "/NetPlayer.prefab";
        public const string DummyPrefabPath = PrefabFolder + "/NetLoadDummy.prefab";
        public const string PrefabObjectsPath = PrefabFolder + "/NetPrefabs.asset";
        public const string ObserverFolder = PrefabFolder + "/Observers";
        public const string PlayerDistanceConditionPath = ObserverFolder + "/PlayerDistance.asset";
        public const string CrowdGridConditionPath = ObserverFolder + "/CrowdGrid.asset";

        /// <summary>
        /// Seconds without traffic before the server drops a client (and a client its server). FishNet's default;
        /// see the ServerManager setup for why it is not lower (hidden browser tabs).
        /// </summary>
        public const int RemoteTimeoutSeconds = 60;

        // Player capsule (metres). Root = feet.
        private const float PlayerHeight = 1.8f;
        private const float PlayerRadius = 0.35f;

        /// <summary>
        /// Creates or updates the net prefabs, then adds a configured NetworkManager to the open scene.
        /// Library-free signature, so callers (Game.DevTools.Editor) need no FishNet reference.
        /// </summary>
        public static GameObject AddNetworking(Material playerMaterial, Material dummyMaterial, Transform[] spawnPoints)
        {
            var prefabs = GeneratePrefabs(playerMaterial, dummyMaterial, out var player, out var dummy);
            return CreateNetworkManager(prefabs, player, dummy, spawnPoints);
        }

        /// <summary>Creates or updates the observer conditions, the prefabs and the prefab list. Returns the list.</summary>
        private static SinglePrefabObjects GeneratePrefabs(Material playerMaterial, Material dummyMaterial,
            out NetworkObject player, out NetworkObject dummy)
        {
            EnsureFolder(PrefabFolder);
            EnsureFolder(ObserverFolder);

            // Players: visible to clients whose player is within NetInterest.PlayerViewDistance.
            var playerDistance = CreateOrLoadAsset<DistanceCondition>(PlayerDistanceConditionPath);
            Set(playerDistance, so =>
            {
                so.FindProperty("_maximumDistance").floatValue = NetInterest.PlayerViewDistance;
                so.FindProperty("_hideDistancePercent").floatValue = NetInterest.PlayerHideMargin;
            });
            EditorUtility.SetDirty(playerDistance);
            // Crowds: a hash grid (cheap for many objects); the cell size lives on the HashGrid component.
            var crowdGrid = CreateOrLoadAsset<GridCondition>(CrowdGridConditionPath);

            player = GeneratePlayerPrefab(playerMaterial, playerDistance);
            dummy = GenerateDummyPrefab(dummyMaterial, crowdGrid);

            var prefabs = AssetDatabase.LoadAssetAtPath<SinglePrefabObjects>(PrefabObjectsPath);
            if (prefabs == null)
            {
                prefabs = ScriptableObject.CreateInstance<SinglePrefabObjects>();
                AssetDatabase.CreateAsset(prefabs, PrefabObjectsPath);
            }

            // PrefabId = index in this list: server and clients load the same asset, so the ids match.
            prefabs.Clear();
            prefabs.AddObject(player, checkForDuplicates: true, initializeAdded: false);
            prefabs.AddObject(dummy, checkForDuplicates: true, initializeAdded: false);
            EditorUtility.SetDirty(prefabs);
            AssetDatabase.SaveAssets();
            Debug.Log($"[Net Setup] {PrefabObjectsPath}: {prefabs.GetObjectCount()} spawnable prefab(s)");
            return prefabs;
        }

        private static NetworkObject GeneratePlayerPrefab(Material material, ObserverCondition interest)
        {
            var root = new GameObject(Path.GetFileNameWithoutExtension(PlayerPrefabPath));
            try
            {
                // NetworkObject first: adding a NetworkBehaviour would otherwise add one by itself.
                var networkObject = root.AddComponent<NetworkObject>();
                Set(networkObject, so =>
                {
                    so.FindProperty("_enablePrediction").boolValue = true;
                    so.FindProperty("_predictionType").intValue = 0; // Other (CharacterController, not a Rigidbody)
                    // Off: only the owner predicts. FishNet then sends reconciles to the owner only, forwards no inputs,
                    // and never runs the replicate on other clients; FishNetPredictedMotor sends observers the
                    // authoritative state per tick instead, and they interpolate it (exact lag compensation, ADR 001 M6).
                    so.FindProperty("_enableStateForwarding").boolValue = false;
                });
                AddObserver(root, interest);

                var controller = root.AddComponent<CharacterController>();
                controller.height = PlayerHeight;
                controller.radius = PlayerRadius;
                controller.center = new Vector3(0f, PlayerHeight / 2f, 0f);
                controller.stepOffset = 0.35f;
                controller.slopeLimit = 45f;
                controller.skinWidth = 0.04f;
                controller.minMoveDistance = 0f; // tiny per-tick moves must not be dropped (prediction replays)

                // Graphics: the owner's are smoothed between ticks; the visible meshes have no colliders.
                var graphics = new GameObject("Graphics").transform;
                graphics.SetParent(root.transform, false);
                Visual(PrimitiveType.Capsule, "Body", graphics, new Vector3(0f, PlayerHeight / 2f, 0f),
                    new Vector3(PlayerRadius * 2f, PlayerHeight / 2f, PlayerRadius * 2f), material);
                Visual(PrimitiveType.Cube, "Visor", graphics, new Vector3(0f, 1.5f, PlayerRadius - 0.05f),
                    new Vector3(0.4f, 0.12f, 0.2f), material); // shows which way the player faces

                // Only the owner uses it: other clients place the root at the interpolated server state every frame
                // and stop this smoother (FishNetPredictedMotor.StopSpectatorSmoothing), so its spectator settings
                // are unused.
                var smoother = graphics.gameObject.AddComponent<NetworkTickSmoother>();
                Set(smoother, so =>
                {
                    so.FindProperty("_initializationSettings.TargetTransform").objectReferenceValue = root.transform;
                    so.FindProperty("_controllerMovementSettings.InterpolationValue").intValue = 1;
                    so.FindProperty("_spectatorMovementSettings.InterpolationValue").intValue = 1;
                });

                var motor = root.AddComponent<FishNetPredictedMotor>();
                Set(motor, so => so.FindProperty("_graphics").objectReferenceValue = graphics);
                root.AddComponent<FishNetDebugFire>(); // debug hitscan for the lag-compensation test (M6)

                var prefab = PrefabUtility.SaveAsPrefabAsset(root, PlayerPrefabPath, out var saved);
                if (!saved || prefab == null)
                {
                    throw new InvalidOperationException($"Could not save {PlayerPrefabPath}.");
                }

                Debug.Log($"[Net Setup] {PlayerPrefabPath}: owner prediction, no state forwarding; remote players " +
                          $"interpolated {NetworkTimings.InterpolationDelayTicks} tick(s) behind the newest state");
                return prefab.GetComponent<NetworkObject>();
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        /// <summary>
        /// Server-owned load dummy: a capsule moved by the server (<see cref="FishNetLoadDummies"/>) and sent to
        /// observers by a server-authoritative NetworkTransform. No collider: dummies only load the network.
        /// </summary>
        private static NetworkObject GenerateDummyPrefab(Material material, ObserverCondition interest)
        {
            var root = new GameObject(Path.GetFileNameWithoutExtension(DummyPrefabPath));
            try
            {
                root.AddComponent<NetworkObject>(); // first, see GeneratePlayerPrefab
                AddObserver(root, interest);

                var networkTransform = root.AddComponent<NetworkTransform>();
                var interpolationTicks = NetworkTimings.InterpolationDelayTicks;
                Set(networkTransform, so =>
                {
                    so.FindProperty("_clientAuthoritative").boolValue = false; // the server moves it
                    so.FindProperty("_synchronizeScale").boolValue = false;
                    so.FindProperty("_interpolation").intValue = interpolationTicks; // spectator delay, ticks
                });

                Visual(PrimitiveType.Capsule, "Body", root.transform, new Vector3(0f, PlayerHeight / 2f, 0f),
                    new Vector3(PlayerRadius * 2f, PlayerHeight / 2f, PlayerRadius * 2f), material);
                Visual(PrimitiveType.Cube, "Visor", root.transform, new Vector3(0f, 1.5f, PlayerRadius - 0.05f),
                    new Vector3(0.4f, 0.12f, 0.2f), material);

                var prefab = PrefabUtility.SaveAsPrefabAsset(root, DummyPrefabPath, out var saved);
                if (!saved || prefab == null)
                {
                    throw new InvalidOperationException($"Could not save {DummyPrefabPath}.");
                }

                Debug.Log($"[Net Setup] {DummyPrefabPath}: NetworkTransform interpolation {interpolationTicks} tick(s)");
                return prefab.GetComponent<NetworkObject>();
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        /// <summary>Gives the prefab root its own interest condition, ignoring the ObserverManager defaults.</summary>
        private static void AddObserver(GameObject root, ObserverCondition condition)
        {
            var observer = root.GetComponent<NetworkObserver>();
            if (observer == null)
            {
                observer = root.AddComponent<NetworkObserver>();
            }

            Set(observer, so =>
            {
                so.FindProperty("_overrideType").intValue = (int)NetworkObserver.ConditionOverrideType.IgnoreManager;
                var list = so.FindProperty("_observerConditions");
                list.arraySize = 1;
                list.GetArrayElementAtIndex(0).objectReferenceValue = condition;
            });
        }

        /// <summary>Adds the configured NetworkManager object to the open scene.</summary>
        private static GameObject CreateNetworkManager(PrefabObjects prefabs, NetworkObject player, NetworkObject dummy,
            Transform[] spawnPoints)
        {
            var go = new GameObject("NetworkManager");

            // NetworkManager.Reset() logs an error while SpawnablePrefabs is still empty (FishNet would assign its
            // DefaultPrefabObjects, which we disabled). We assign our list on the next line, so silence that one log.
            NetworkManager networkManager;
            var logEnabled = Debug.unityLogger.logEnabled;
            Debug.unityLogger.logEnabled = false;
            try
            {
                networkManager = go.AddComponent<NetworkManager>();
            }
            finally
            {
                Debug.unityLogger.logEnabled = logEnabled;
            }

            networkManager.SpawnablePrefabs = prefabs;

            Set(go.AddComponent<TimeManager>(), so =>
            {
                so.FindProperty("_tickRate").intValue = NetworkTimings.ServerTickRate;
                // Tick-driven physics: the server and prediction replays simulate exactly one tick at a time.
                so.FindProperty("_physicsMode").intValue = (int)PhysicsMode.TimeManager;
            });
            Set(go.AddComponent<ServerManager>(), so =>
            {
                // The Linux build is also the bot client; FishNetBootstrap starts the server explicitly.
                so.FindProperty("_startOnHeadless").boolValue = false;
                // FishNet's default, on purpose: a hidden browser tab stops Unity's main loop (requestAnimationFrame)
                // and Bayou's keep-alive does not count as FishNet traffic, so a background tab is kicked after this
                // many seconds (release builds too) and then relies on the client's automatic reconnect.
                so.FindProperty("_remoteClientTimeoutDuration").intValue = RemoteTimeoutSeconds;
                so.FindProperty("_frameRate").intValue = 60;
            });
            Set(go.AddComponent<ClientManager>(), so =>
            {
                // Leave Application.targetFrameRate alone (in WebGL it would replace requestAnimationFrame).
                so.FindProperty("_changeFrameRate").boolValue = false;
                so.FindProperty("_remoteServerTimeoutDuration").intValue = RemoteTimeoutSeconds;
            });
            go.AddComponent<SceneManager>();
            go.AddComponent<PredictionManager>();
            // Interest management: no default conditions; each prefab carries its own NetworkObserver.
            go.AddComponent<ObserverManager>();
            Set(go.AddComponent<HashGrid>(), so =>
            {
                so.FindProperty("_gridAxes").intValue = (int)HashGrid.GridAxes.XZ; // ground plane
                // HashGrid cell size is ceil(accuracy / 2).
                so.FindProperty("_accuracy").intValue = NetInterest.CrowdGridCellSize * 2;
            });

            var bayou = go.AddComponent<BayouTransport>();
            bayou.SetPort(ServerStartOptions.DefaultPort);
            var tugboat = go.AddComponent<Tugboat>();
            Set(tugboat, so =>
            {
                so.FindProperty("_port").intValue = ServerStartOptions.DefaultUdpPort;
                so.FindProperty("_enableIpv6").boolValue = false; // Docker networks here are IPv4 only
            });
            // Counts payload bytes per client for the stats line and the net overlay.
            var multipass = go.AddComponent<FishNetCountingMultipass>();
            Set(multipass, so =>
            {
                var list = so.FindProperty("_transports");
                list.arraySize = 2;
                list.GetArrayElementAtIndex(0).objectReferenceValue = bayou;
                list.GetArrayElementAtIndex(1).objectReferenceValue = tugboat;
            });
            // Explicit: otherwise TransportManager takes the first Transport component it finds (Bayou).
            go.AddComponent<TransportManager>().Transport = multipass;

            go.AddComponent<FishNetSession>();
            go.AddComponent<FishNetBootstrap>();
            var spawner = go.AddComponent<FishNetPlayerSpawner>();
            Set(spawner, so =>
            {
                so.FindProperty("_playerPrefab").objectReferenceValue = player;
                var points = so.FindProperty("_spawnPoints");
                points.arraySize = spawnPoints?.Length ?? 0;
                for (var i = 0; i < points.arraySize; i++)
                {
                    points.GetArrayElementAtIndex(i).objectReferenceValue = spawnPoints[i];
                }
            });
            Set(go.AddComponent<FishNetLoadDummies>(), so => so.FindProperty("_dummyPrefab").objectReferenceValue = dummy);
            go.AddComponent<FishNetServerStats>(); // JSON stats line every -statsInterval seconds

            EditorUtility.SetDirty(networkManager);
            return go;
        }

        // ------------------------------------------------------------------ helpers

        private static void Set(Object target, Action<SerializedObject> edit)
        {
            var so = new SerializedObject(target);
            edit(so);
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private static T CreateOrLoadAsset<T>(string path) where T : ScriptableObject
        {
            var asset = AssetDatabase.LoadAssetAtPath<T>(path);
            if (asset == null)
            {
                asset = ScriptableObject.CreateInstance<T>();
                AssetDatabase.CreateAsset(asset, path);
            }

            return asset;
        }

        private static void Visual(PrimitiveType type, string name, Transform parent, Vector3 localPosition,
            Vector3 localScale, Material material)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            Object.DestroyImmediate(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPosition;
            go.transform.localScale = localScale;
            if (material != null)
            {
                go.GetComponent<MeshRenderer>().sharedMaterial = material;
            }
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
    }
}
