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
using Game.Core;
using Game.Net;
using Game.Player;
using Game.Weapons;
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
    /// <item>the NetworkManager object in the open scene, with every manager configured,</item>
    /// <item>the shared character definitions (<see cref="CharacterContentFolder"/>), created with the code defaults
    /// when missing and never overwritten (they are tuned in the inspector): the player prefab's CharacterController is
    /// built from the movement definition, and the bootstrap gets both (hitbox layout, settings hash).</item>
    /// <item>the committed asset registry (<see cref="AssetRegistryPath"/>), created when missing with the
    /// <c>character.player</c> ID mapped to nothing (the capsule stays); the player's graphics get a
    /// <see cref="CharacterVisual"/> for that ID (the git-ignored local override can map it to a Synty character) and a
    /// <see cref="PlayerAnimationDriver"/> with the client-only animation definition (<see cref="AnimationDefinitionPath"/>,
    /// created with the defaults when missing, never overwritten). The prefab references only committed assets.</item>
    /// </list>
    /// Physics layers (<see cref="GameLayers"/>): the player prefab is on Player, the load dummy on Zombie.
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

        public const string CharacterContentFolder = "Assets/Game/Content/Characters";
        public const string MovementDefinitionPath = CharacterContentFolder + "/PlayerMovement.asset";
        public const string HitboxDefinitionPath = CharacterContentFolder + "/PlayerHitboxes.asset";
        public const string AnimationDefinitionPath = CharacterContentFolder + "/PlayerAnimation.asset";

        /// <summary>The weapon content (ADR 005), created by <c>StarterWeaponsGenerator</c> (Game.DevTools.Editor).</summary>
        public const string WeaponContentFolder = "Assets/Game/Content/Weapons";

        public const string WeaponVisualsPath = WeaponContentFolder + "/WeaponVisuals.asset";
        public const string WeaponCatalogPath = WeaponContentFolder + "/WeaponCatalog.asset";

        /// <summary>The committed asset registry (IDs to placeholders; see <see cref="AssetRegistry"/>).</summary>
        public const string AssetRegistryPath = "Assets/Game/Content/AssetRegistry.asset";

        /// <summary>
        /// Creates or updates the net prefabs, then adds a configured NetworkManager to the open scene.
        /// Library-free signature, so callers (Game.DevTools.Editor) need no FishNet reference.
        /// </summary>
        public static GameObject AddNetworking(Material playerMaterial, Material dummyMaterial, Material tracerMaterial,
            Transform[] spawnPoints) =>
            AddNetworking(playerMaterial, dummyMaterial, tracerMaterial, null, null, spawnPoints);

        /// <summary>
        /// As above, with the placeholder shot effect materials (ADR 005 round 2: muzzle flash and impact; visual bullets use
        /// the tracer material). Null = that effect is not drawn.
        /// </summary>
        public static GameObject AddNetworking(Material playerMaterial, Material dummyMaterial, Material tracerMaterial,
            Material flashMaterial, Material impactMaterial, Transform[] spawnPoints)
        {
            _flashMaterial = flashMaterial;
            _impactMaterial = impactMaterial;
            CheckLayers();
            var movement = LoadOrCreateDefinition<CharacterMovementDefinition>(MovementDefinitionPath);
            var hitboxes = LoadOrCreateDefinition<HitboxLayoutDefinition>(HitboxDefinitionPath);
            var animation = LoadOrCreateDefinition<CharacterAnimationDefinition>(AnimationDefinitionPath);
            var registry = LoadOrCreateAssetRegistry();
            var prefabs = GeneratePrefabs(playerMaterial, dummyMaterial, tracerMaterial, movement, animation, registry,
                out var player, out var dummy);
            // Not created here: the grey-box generator runs the starter-weapons generator first. Missing = "weapons none".
            var weapons = AssetDatabase.LoadAssetAtPath<WeaponCatalog>(WeaponCatalogPath);
            if (weapons == null)
            {
                Debug.LogWarning($"[Net Setup] no weapon catalog at {WeaponCatalogPath}; the bootstrap logs 'weapons none'");
            }

            return CreateNetworkManager(prefabs, player, dummy, spawnPoints, movement, hitboxes, weapons);
        }

        /// <summary>
        /// A configured NetworkManager in the open scene, from the prefabs and definitions as they are (a map, ADR 008).
        /// Changes no asset, so a map uses exactly what the grey box uses.
        /// </summary>
        public static GameObject AddNetworkManager(Transform[] spawnPoints)
        {
            T Load<T>(string path) where T : Object
            {
                var asset = AssetDatabase.LoadAssetAtPath<T>(path);
                return asset != null ? asset : throw new InvalidOperationException($"{path} is missing. Run Tools > Setup > Create Grey-Box Scene first.");
            }

            return CreateNetworkManager(Load<SinglePrefabObjects>(PrefabObjectsPath),
                Load<GameObject>(PlayerPrefabPath).GetComponent<NetworkObject>(), Load<GameObject>(DummyPrefabPath).GetComponent<NetworkObject>(),
                spawnPoints, Load<CharacterMovementDefinition>(MovementDefinitionPath),
                Load<HitboxLayoutDefinition>(HitboxDefinitionPath), Load<WeaponCatalog>(WeaponCatalogPath));
        }

        /// <summary>The definition at <paramref name="path"/>; created with the code defaults when missing.</summary>
        public static T LoadOrCreateDefinition<T>(string path) where T : ScriptableObject
        {
            var asset = AssetDatabase.LoadAssetAtPath<T>(path);
            if (asset != null)
            {
                return asset;
            }

            EnsureFolder(Path.GetDirectoryName(path)?.Replace('\\', '/'));
            asset = ScriptableObject.CreateInstance<T>();
            AssetDatabase.CreateAsset(asset, path);
            Debug.Log($"[Net Setup] created {path} with the default values");
            return asset;
        }

        /// <summary>
        /// The committed registry; created when missing. Makes sure it lists <see cref="AssetRegistry.PlayerCharacterId"/>
        /// (added without a prefab: the capsule placeholder is built into the player prefab). Existing entries are kept.
        /// </summary>
        public static AssetRegistry LoadOrCreateAssetRegistry()
        {
            var registry = LoadOrCreateDefinition<AssetRegistry>(AssetRegistryPath);
            if (!registry.TryGet(AssetRegistry.PlayerCharacterId, out _))
            {
                registry.Set(new AssetRegistry.Entry { Id = AssetRegistry.PlayerCharacterId, Scale = 1f });
                EditorUtility.SetDirty(registry);
                AssetDatabase.SaveAssets();
                Debug.Log($"[Net Setup] {AssetRegistryPath}: added {AssetRegistry.PlayerCharacterId} (no prefab: capsule)");
            }

            return registry;
        }

        /// <summary>The layers the generated content uses must exist with our names (ProjectSettings/TagManager.asset).</summary>
        public static void CheckLayers()
        {
            foreach (var (index, name) in new[]
                     {
                         (GameLayers.Level, GameLayers.LevelName), (GameLayers.Player, GameLayers.PlayerName),
                         (GameLayers.Zombie, GameLayers.ZombieName), (GameLayers.Glass, GameLayers.GlassName),
                     })
            {
                if (LayerMask.LayerToName(index) != name)
                {
                    throw new InvalidOperationException(
                        $"Layer {index} is '{LayerMask.LayerToName(index)}', expected '{name}' (ProjectSettings/TagManager.asset).");
                }
            }

            if (!Physics.GetIgnoreLayerCollision(GameLayers.Player, GameLayers.Player))
            {
                Debug.LogWarning("[Net Setup] Player x Player collision is on in the physics layer matrix; ADR 004 turns it off.");
            }

            if (!Physics.GetIgnoreLayerCollision(GameLayers.Player, GameLayers.Glass))
            {
                Debug.LogWarning("[Net Setup] Player x Glass collision is on in the physics layer matrix; ADR 024 turns it off.");
            }
        }

        private static Material _flashMaterial;
        private static Material _impactMaterial;

        /// <summary>Creates or updates the observer conditions, the prefabs and the prefab list. Returns the list.</summary>
        private static SinglePrefabObjects GeneratePrefabs(Material playerMaterial, Material dummyMaterial,
            Material tracerMaterial, CharacterMovementDefinition movement, CharacterAnimationDefinition animation, AssetRegistry registry,
            out NetworkObject player, out NetworkObject dummy)
        {
            EnsureFolder(PrefabFolder);
            EnsureFolder(ObserverFolder);

            // Players: visible to clients whose player is within NetInterest.PlayerViewDistance, or looks at them through a scope.
            var playerDistance = CreateOrLoadAsset<PlayerSightCondition>(PlayerDistanceConditionPath);
            Set(playerDistance, so =>
            {
                so.FindProperty("_maximumDistance").floatValue = NetInterest.PlayerViewDistance;
                so.FindProperty("_hideDistancePercent").floatValue = NetInterest.PlayerHideMargin;
            });
            EditorUtility.SetDirty(playerDistance);
            // Crowds: a hash grid (cheap for many objects); the cell size lives on the HashGrid component.
            var crowdGrid = CreateOrLoadAsset<GridCondition>(CrowdGridConditionPath);

            player = GeneratePlayerPrefab(playerMaterial, tracerMaterial, playerDistance, movement, animation, registry);
            dummy = GenerateDummyPrefab(dummyMaterial, crowdGrid, movement.StandCapsule);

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

        private static NetworkObject GeneratePlayerPrefab(Material material, Material tracerMaterial, ObserverCondition interest,
            CharacterMovementDefinition movement, CharacterAnimationDefinition animation, AssetRegistry registry)
        {
            var shape = movement.StandCapsule;
            var root = new GameObject(Path.GetFileNameWithoutExtension(PlayerPrefabPath));
            try
            {
                // NetworkObject first: adding a NetworkBehaviour would otherwise add one by itself.
                var networkObject = root.AddComponent<NetworkObject>();
                // A player that leaves stands in the world for a moment (ADR 007 Q7, FishNetInventory).
                Set(networkObject, so => so.FindProperty("_preventDespawnOnDisconnect").boolValue = true);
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

                // From the movement definition (minMoveDistance 0: tiny per-tick moves must not be dropped in replays).
                var controller = root.AddComponent<CharacterController>();
                movement.ApplyTo(controller, Posture.Stand);

                // Graphics: the owner's are smoothed between ticks; the visible meshes have no colliders.
                var graphics = new GameObject("Graphics").transform;
                graphics.SetParent(root.transform, false);
                var body = Visual(PrimitiveType.Capsule, "Body", graphics, new Vector3(0f, shape.Height / 2f, 0f),
                    new Vector3(shape.Radius * 2f, shape.Height / 2f, shape.Radius * 2f), material);
                var visor = Visual(PrimitiveType.Cube, "Visor", graphics,
                    new Vector3(0f, shape.Height - 0.3f, shape.Radius - 0.05f),
                    new Vector3(0.4f, 0.12f, 0.2f), material); // shows which way the player faces

                // Client-only model by asset ID (the capsule above is the committed placeholder) and its animation.
                var driver = graphics.gameObject.AddComponent<PlayerAnimationDriver>();
                Set(driver, so => so.FindProperty("_definition").objectReferenceValue = animation);
                var visual = graphics.gameObject.AddComponent<CharacterVisual>();
                Set(visual, so =>
                {
                    so.FindProperty("_registry").objectReferenceValue = registry;
                    so.FindProperty("_assetId").stringValue = AssetRegistry.PlayerCharacterId;
                    so.FindProperty("_driver").objectReferenceValue = driver;
                    var placeholder = so.FindProperty("_placeholder");
                    placeholder.arraySize = 2;
                    placeholder.GetArrayElementAtIndex(0).objectReferenceValue = body;
                    placeholder.GetArrayElementAtIndex(1).objectReferenceValue = visor;
                });

                // Client-only tracers of the local player's shots (visual only; shots start at the eye, step S10; a pool
                // since ADR 005 round 1, so automatic fire keeps every line).
                var tracer = graphics.gameObject.AddComponent<TracerPool>();
                Set(tracer, so => so.FindProperty("_material").objectReferenceValue = tracerMaterial);

                // Client-only shot effects (ADR 005 round 2): muzzle flash, impacts, visual bullets of projectile weapons,
                // pooled; committed placeholder materials (weapon effects by asset id come in round 4).
                var shotFx = graphics.gameObject.AddComponent<ShotFx>();
                Set(shotFx, so =>
                {
                    so.FindProperty("_flashMaterial").objectReferenceValue = _flashMaterial;
                    so.FindProperty("_impactMaterial").objectReferenceValue = _impactMaterial;
                    so.FindProperty("_projectileMaterial").objectReferenceValue = tracerMaterial;
                });

                // Client-only: the weapon in the hands (ADR 005 round 4). The starter-weapons generator creates the visuals.
                var weaponView = graphics.gameObject.AddComponent<PlayerWeaponView>();
                Set(weaponView, so =>
                {
                    so.FindProperty("_registry").objectReferenceValue = registry;
                    so.FindProperty("_visuals").objectReferenceValue =
                        AssetDatabase.LoadAssetAtPath<WeaponVisualDefinition>(WeaponVisualsPath);
                    so.FindProperty("_placeholderMaterial").objectReferenceValue = material;
                    so.FindProperty("_visual").objectReferenceValue = visual;
                    so.FindProperty("_driver").objectReferenceValue = driver;
                });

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
                Set(motor, so =>
                {
                    so.FindProperty("_graphics").objectReferenceValue = graphics;
                    so.FindProperty("_movement").objectReferenceValue = movement;
                    so.FindProperty("_visual").objectReferenceValue = visual;
                    so.FindProperty("_animation").objectReferenceValue = driver;
                    so.FindProperty("_weaponView").objectReferenceValue = weaponView;
                });
                // Debug hitscan (ADR 001 M6, ADR 003 D5), split in ADR 005 round 1: the server-measured round trip and
                // view time, the bots' aim, and the fire request sender.
                root.AddComponent<NetRoundTrip>();
                root.AddComponent<BotAim>();
                root.AddComponent<WeaponFireSender>();
                root.AddComponent<FishNetPlayerCombat>(); // health SyncVar, hit confirm, damage notice (ADR 005 W9-W12)

                // Players do not collide with each other (ADR 004: Player x Player is off in the layer matrix).
                SetLayerRecursively(root, GameLayers.Player);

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
        private static NetworkObject GenerateDummyPrefab(Material material, ObserverCondition interest, CapsuleShape shape)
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

                Visual(PrimitiveType.Capsule, "Body", root.transform, new Vector3(0f, shape.Height / 2f, 0f),
                    new Vector3(shape.Radius * 2f, shape.Height / 2f, shape.Radius * 2f), material);
                Visual(PrimitiveType.Cube, "Visor", root.transform, new Vector3(0f, shape.Height - 0.3f, shape.Radius - 0.05f),
                    new Vector3(0.4f, 0.12f, 0.2f), material);
                SetLayerRecursively(root, GameLayers.Zombie); // crowd stand-ins; no collider, kept out of LevelMask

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
            Transform[] spawnPoints, CharacterMovementDefinition movement, HitboxLayoutDefinition hitboxes,
            WeaponCatalog weapons)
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
            Set(go.AddComponent<FishNetBootstrap>(), so =>
            {
                so.FindProperty("_movement").objectReferenceValue = movement;
                so.FindProperty("_hitboxes").objectReferenceValue = hitboxes;
                so.FindProperty("_weapons").objectReferenceValue = weapons;
            });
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

        private static void SetLayerRecursively(GameObject go, int layer)
        {
            go.layer = layer;
            foreach (Transform child in go.transform)
            {
                SetLayerRecursively(child.gameObject, layer);
            }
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

        private static GameObject Visual(PrimitiveType type, string name, Transform parent, Vector3 localPosition,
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

            return go;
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
