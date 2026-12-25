using System.Collections.Generic;
using FishNet.Component.Transforming.Beta;
using FishNet.Connection;
using FishNet.Object;
using FishNet.Object.Prediction;
using FishNet.Object.Synchronizing;
using FishNet.Transporting;
using Game.Core;
using Game.Net.Combat;
using Game.Player;
using Game.Weapons;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>
    /// Thin FishNet adapter around <see cref="PlayerMotorSimulation"/>: client-side prediction with server
    /// reconciliation. Every tick the owner samples input and simulates it locally ([Replicate]); the server runs
    /// the same step with the received input and sends back the resulting state ([Reconcile], to the owner only).
    /// When the client's prediction disagrees, FishNet resets it to the server state and replays the newer inputs.
    /// The owner's "Graphics" child is smoothed between ticks by its NetworkTickSmoother.
    /// Other clients do not predict this player (state forwarding is off on the prefab): the server sends every
    /// observer its authoritative state each tick (<see cref="FishNetPlayerStates"/>, one message per client for all
    /// players it observes), and the client draws it interpolated at <see cref="FishNetRemoteView"/>'s view time, a
    /// fixed delay behind the newest received tick, never extrapolated, and hidden until the view reaches its first
    /// state. A shot reports that view time, and the server rewinds to the same interpolation.
    /// Weapons (ADR 005 W1-W3): <see cref="MotorState.Weapon"/> is stepped after the motor in the same replicate, on the
    /// owner (prediction and replays) and on the server, from the input's held Trigger and weapon byte and the player's
    /// <see cref="WeaponLoadout"/> (the starter kit of <see cref="FishNetBootstrap.ActiveWeapons"/>; holstered magazines
    /// and reserve are server-owned: the owner keeps the server's <c>WeaponInventoryTargetRpc</c> messages and its own
    /// prediction per tick in an <see cref="OwnerLoadoutHistory"/>, which every reconcile and replay applies). The weapon step never runs on a fallback tick. The server records a shot exactly
    /// when its own step produced one (<see cref="ShooterSnapshot.Fire"/>, W2), so it enforces rate of fire, ammo, reload,
    /// switch and fire mode by construction. The owner sends the shot (<see cref="WeaponFireSender"/>) and would play FX
    /// only on the first prediction of a tick (Ticked, not Replayed), never in a replay.
    /// Also: the server records each player's pose
    /// per tick for lag compensation (<see cref="NetServices.HitValidation"/>); the owning client measures how far
    /// each reconcile moved it (<see cref="INetStats.Prediction"/>).
    /// Players do not collide with each other (Player x Player is off in the layer matrix); the server pushes
    /// overlapping players apart instead (<see cref="SoftSeparation"/>, ADR 004), from the poses every player had at the
    /// start of the tick. The owner does not predict that push.
    /// A tick whose input did not reach the server in time is simulated with the player's last known input without its
    /// edge buttons (ADR 003, D8; <c>-inputFallback stand</c> restores the Phase 1 "stand still", <c>hold</c> skips the
    /// step), for at most <see cref="PlayerMotorSettings.InputRepeatTicks"/> ticks in a row; then the player stops.
    /// Death (ADR 005 W10, round 2): while <see cref="FishNetPlayerCombat.IsDead"/> the player simulates
    /// <see cref="PlayerMotorSimulation.DeathInput"/> (input lock) with no weapon step, the server keeps reconciling the
    /// owner (so the owner's body, which predicted alive ticks until the dead flag arrived, converges to the server's
    /// corpse; review finding on round 2) but records no hitbox pose (so it leaves the lag-compensation targets), it pushes nobody, clients draw it falling over
    /// (procedural) and never aim at it; <see cref="FishNetPlayerSpawner"/> replaces it with a fresh player after the
    /// death screen time. Remote shot effects (ADR 005 W11): the broadcast's fired flag (<see cref="PoseFlags.Fired"/>,
    /// set from the server's own step of that tick) shows a muzzle flash and tracer (or a visual bullet, or nothing for a
    /// melee swing) on the remote interpolation timeline, from the drawn pose of that tick, with the weapon of
    /// <see cref="FishNetPlayerCombat.EquippedIndex"/>.
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    public sealed partial class FishNetPredictedMotor : NetworkBehaviour, IPlayerMotorView, IServerReplicateCatchUp
    {
        /// <summary>Replicated input. Wraps the library-free <see cref="PlayerInput"/>.</summary>
        public struct ReplicateData : IReplicateData
        {
            public PlayerInput Input;
            private uint _tick;

            public ReplicateData(PlayerInput input)
            {
                Input = input;
                _tick = 0;
            }

            public void Dispose() { }
            public uint GetTick() => _tick;
            public void SetTick(uint value) => _tick = value;
        }

        /// <summary>
        /// Authoritative state for a tick. Wraps the library-free <see cref="MotorState"/>. On the wire it is
        /// <see cref="MotorStateCodec"/> (custom serializer <see cref="FishNetReconcileSerializers"/>, lossless: 33 B on
        /// the ground, 37 in the air, 66-70 during a vault, instead of 69 B auto-serialized before the vault rise; armed
        /// +3 B, +8 B while the weapon's timers run: 36 / 41 B on the ground).
        /// </summary>
        public struct ReconcileData : IReconcileData
        {
            public MotorState State;
            private uint _tick;
            private bool _corrupt;

            public ReconcileData(MotorState state) : this(state, false) { }

            public ReconcileData(MotorState state, bool corrupt)
            {
                State = state;
                _tick = 0;
                _corrupt = corrupt;
            }

            /// <summary>The received bytes did not decode (<see cref="MotorStateCodec.Read{TReader}"/>); never sent.</summary>
            public bool Corrupt => _corrupt;

            public void Dispose() { }
            public uint GetTick() => _tick;
            public void SetTick(uint value) => _tick = value;
        }

        [Tooltip("Movement tuning (shared by server and clients). Without one the code defaults are used.")]
        [SerializeField] private CharacterMovementDefinition _movement;

        [Tooltip("Smoothed graphics child; the local camera rig (ThirdPersonCameraRig) tracks it.")]
        [SerializeField] private Transform _graphics;

        [Tooltip("Client-only character model by asset ID (on the graphics child). Optional: without it the placeholder stays.")]
        [SerializeField] private CharacterVisual _visual;

        [Tooltip("Client-only: the weapon in the hands (ADR 005 round 4).")]
        [SerializeField] private PlayerWeaponView _weaponView;

        [Tooltip("Writes the Animator parameters from this player's state every frame (on the graphics child). Optional.")]
        [SerializeField] private PlayerAnimationDriver _animation;

        /// <summary>A dead player's procedural fall takes this long, seconds (client visual).</summary>
        public const float DeathFallSeconds = 0.45f;

        /// <summary>No starter-kit weapon override.</summary>
        private const byte NoKitOverride = 255;

        // Server -> everyone (read by the owner when it builds its spawn loadout): the catalog index of the weapon the
        // server put in this player's kit for -botWeapon (ADR 005 round 2), 255 = the plain kit. Set before the spawn, so
        // it arrives with the spawn message, before OnStartNetwork.
        private readonly SyncVar<byte> _kitWeapon =
            new SyncVar<byte>(NoKitOverride, new SyncTypeSettings(WritePermission.ServerOnly, ReadPermission.Observers));

        private int _kitOverride = StarterKitNoOverride; // server: what the spawner asked for
        private int _kitBuiltWith = StarterKitNoOverride; // the override the current loadout was built with
        private const int StarterKitNoOverride = -1;

        private FishNetPlayerCombat _combat;
        private ShotFx _shotFx;
        private TracerPool _tracers;
        private PlayerAudio _audio;

        /// <summary>The sounds of this player; null on servers and bots.</summary>
        internal PlayerAudio Audio => _audio;
        private RemoteShotCursor _shotCursor;
        private bool _firedThisTick; // server: this tick's weapon step fired or started a swing (the broadcast's flag)


        private static readonly List<FishNetPredictedMotor> SpawnedList = new List<FishNetPredictedMotor>();
        private static readonly Dictionary<int, FishNetPredictedMotor> SpawnedById = new Dictionary<int, FishNetPredictedMotor>();

        // Server: the other players near this one at the start of the tick (soft separation). Main thread only.
        private static readonly List<SoftSeparationNeighbour> Neighbours = new List<SoftSeparationNeighbour>();

        private PlayerMotorSettings _settings = PlayerMotorSettings.Default;
        private CharacterControllerBody _body;
        private MotorState _state;
        private IPlayerInputSource _input;
        private PlayerInputSampler _sampler; // owner with keyboard and mouse: per-frame pitch for its animation
        private ThirdPersonCameraRig _rig; // owner: the local camera (pitch limits follow the predicted posture)

        // Server: the newest input that arrived, repeated without its edge buttons for ticks whose input did not (D8).
        private PlayerInput _lastKnownInput;

        // Server: ticks in a row without this player's input (0 after a known one); past InputRepeatTicks it stops (D8).
        private int _missedInputTicks;

        /// <summary>
        /// Server: ticks simulated with <see cref="PlayerMotorSimulation.FallbackInput"/> because a client's input was
        /// missing (all players, since start; in the server stats as <c>inputFallbackTicks</c>, ADR 003 D8).
        /// </summary>
        public static long ServerFallbackTicks { get; private set; }

        /// <summary>
        /// Server, players with a remote owner: the depth of this player's input queue each tick and the input ticks
        /// never simulated (ADR 005 round 1; per client in the server stats as <c>inputQueue</c>).
        /// </summary>
        public InputQueueStats InputQueue { get; } = new InputQueueStats();

        private object _replicateQueue;
        private System.Func<object, int> _replicateQueueCount;
        private bool _replicateQueueProbed;

        // Server, players with a remote owner: the bounded catch-up and its step budget (ADR 005 W22), configured from the
        // launch options on spawn. FishNet (embedded, ZGZ patch (a)) asks it after each tick's queued input ran.
        private readonly InputCatchUp _catchUp = new InputCatchUp(InputCatchUpSettings.Default);

        /// <summary>
        /// Server: reconciles built since start (one per player and tick once its owner's input started; FishNet sends
        /// them to the owner while it has input resends left), their payload bytes (<see cref="MotorStateCodec.Size"/>,
        /// which <see cref="FishNetReconcileSerializers.Verify"/> checks FishNet writes), the largest, and how many carried
        /// the vault block. In the server stats as <c>reconcile</c> (step S13).
        /// </summary>
        public static long ServerReconciles { get; private set; }

        /// <inheritdoc cref="ServerReconciles"/>
        public static long ServerReconcileBytes { get; private set; }

        /// <inheritdoc cref="ServerReconciles"/>
        public static int ServerReconcileMaxBytes { get; private set; }

        /// <inheritdoc cref="ServerReconciles"/>
        public static long ServerReconcileVaultBlocks { get; private set; }

        /// <summary>Owner: reconciles that did not decode and were replaced by its own predicted state of that tick (never expected; logged once).</summary>
        public static int CorruptReconciles { get; private set; }

        private static bool _serializerChecked;
        private bool _subscribed;
        private WeaponFireSender _fire;

        /// <summary>Owner: vaults its prediction started (step S12; in the bots' <c>[Bot]</c> line).</summary>
        public int OwnerVaults { get; private set; }

        // Server: false until the first input of the (remote) owner has been simulated. See WaitsForOwnerInput.
        private bool _ownerInputStarted;

        /// <summary>
        /// Owner: its predicted state after each tick it simulated (replays overwrite it), by tick, so a reconcile that does not
        /// decode can reset the owner to its own state of that tick and FishNet's replays after it reproduce the present
        /// (review round 4: ignoring it left the present state, and the replays applied every newer input a second time).
        /// More ticks than FishNet keeps inputs for a replay at 250 ms.
        /// </summary>
        private const int PredictedStateCapacity = 64;

        private readonly uint[] _predictedTicks = new uint[PredictedStateCapacity];
        private readonly MotorState[] _predictedStates = new MotorState[PredictedStateCapacity];

        // Owner (not a host): its server-owned weapon values (holstered magazines, reserves; ADR 005 W1: not part of the
        // reconcile): its own prediction per tick and the server's WeaponInventory messages, which every restore and
        // replay applies (review det-2; tested without FishNet in OwnerLoadoutHistoryTests).
        private readonly OwnerLoadoutHistory _ammoHistory = new OwnerLoadoutHistory();

        // Server and owner: the player's weapons (server-owned; the owner's are last-known values).
        private WeaponLoadout _loadout;

        // Owner: what the weapon step of the tick just simulated from OnTick did (first prediction only, never a replay).
        private WeaponStepResult _ownerStep;
        private bool _ownerStepTicked;

        /// <summary>Server: WeaponInventory messages sent to owners since start (ADR 005 W1; server stats).</summary>
        public static long ServerInventoryMessages { get; private set; }

        /// <summary>Server: reconciles that carried the weapon timer block (ADR 005 wire budget; server stats).</summary>
        public static long ServerReconcileWeaponTimerBlocks { get; private set; }

        /// <summary>Server: reconciles sent to dead owners (their body converges to the server's corpse; server stats).</summary>
        public static long ServerReconcilesDead { get; private set; }

        /// <summary>Server: shots its own weapon steps produced (all players, since start; ADR 005 W2).</summary>
        public static long ServerShotsProduced { get; private set; }

        /// <summary>Server: melee swings its own weapon steps started (all players, since start; ADR 005 W7).</summary>
        public static long ServerSwingsStarted { get; private set; }
        private int _loggedCorrections;

        // Remote view (a client that neither owns this player nor runs the server).
        private bool _isRemoteView;
        private PoseBuffer _remoteStates;
        private HitboxPose _drawnPose; // remote and host views: the pose drawn this frame (what shots are claimed against)
        private bool _smootherStopped;
        private bool _drawn = true; // false while a remote player's view time is before its first received state
        private uint _earliestStateTick; // the earliest tick stored since this client spawned the player (acknowledged)
        private bool _hasEarliestState;
        private Renderer[] _renderers;

        // Host view (a host's client, for a player it does not own): drawn at the newest recorded server state.
        private bool _isHostView;
        private Vector3 _recordedFeet; // server: the feet recorded for lag compensation after the last tick
        private HitboxPose _recordedPose; // server: the whole pose recorded after the last tick (a host view draws it)
        private bool _hasRecordedPose; // server: _recordedFeet is set (false until this player's first post-tick)

        // Server: which ticks of this player's state went to which client (lag compensation's target filter).
        private readonly SentStateLog _sentStates = new SentStateLog();

        // Prediction error measurement (owning client only).
        private PredictionErrorStats _predictionStats;
        private Vector3 _positionBeforeReconcile;

        /// <summary>Player motors spawned in this process (server: all; client: the ones it observes).</summary>
        public static IReadOnlyList<FishNetPredictedMotor> Spawned => SpawnedList;

        public MotorState State => _state;

        /// <summary>
        /// The pose this player is drawn at, which is what a client aims at and claims hits against (feet, yaw, pitch and
        /// posture: the hitboxes follow the posture, step S9): for a remote player the interpolated server state at
        /// <see cref="FishNetRemoteView.Current"/> (exactly what the server rewinds to); on a host, for a player it does
        /// not own, the state recorded after the tick simulated before last frame's render; else the smoothed graphics
        /// with the predicted state's yaw, pitch and posture.
        /// </summary>
        public HitboxPose VisualPose => _isRemoteView || _isHostView
            ? _drawnPose
            : new HitboxPose
            {
                EntityId = ObjectId,
                Feet = _graphics != null ? _graphics.position : transform.position,
                Yaw = _state.Yaw,
                Pitch = _state.Pitch,
                Posture = _state.Posture,
            };

        /// <summary>The feet of <see cref="VisualPose"/>.</summary>
        public Vector3 VisualPosition => _isRemoteView || _isHostView ? _drawnPose.Feet
            : _graphics != null ? _graphics.position : transform.position;

        /// <summary>
        /// This player's state as the server sends it to other clients and records it for lag compensation: feet, yaw and
        /// pitch quantized (<see cref="PoseQuantization"/>) plus the discrete flags (posture, aiming, airborne,
        /// sprinting), so both sides start from bit-identical states.
        /// </summary>
        public QuantizedPose QuantizedState => PoseQuantization.Quantize(ObjectId, _state, _firedThisTick);

        /// <summary>
        /// Dead (ADR 005 W10): the server's verdict on the server, the dead SyncVar on clients. Dead players are
        /// input-locked and never aimed at or claimed hit.
        /// </summary>
        public bool IsDeadView => _combat != null && _combat.IsDead;

        /// <summary>Client only: the weapon in this player's hands (null in an old prefab).</summary>
        public PlayerWeaponView WeaponView => _weaponView;

        /// <summary>The player's combat component (health, death, equipped weapon).</summary>
        public FishNetPlayerCombat Combat => _combat;

        /// <summary>
        /// Server, before the spawn: put the catalog weapon <paramref name="weaponIndex"/> in this player's starter kit
        /// (<see cref="Game.Weapons.StarterKitDefinition.TryBuild(Game.Weapons.WeaponCatalog,int,out WeaponLoadout,out WeaponState)"/>,
        /// <c>-botWeapon</c>); -1 = the plain kit. Sent to every client with the spawn, so the owner builds the same.
        /// </summary>
        public void ServerSetKitOverride(int weaponIndex)
        {
            _kitOverride = weaponIndex >= 0 && weaponIndex < NoKitOverride ? weaponIndex : StarterKitNoOverride;
            _kitWeapon.Value = _kitOverride >= 0 ? (byte)_kitOverride : NoKitOverride;
        }

        /// <summary>
        /// Client: the earliest server tick it stored a state of this remote player for since spawning it (and
        /// acknowledged to the server). The server lets this client's shots hit the player only from there on.
        /// </summary>
        public bool TryGetEarliestStateTick(out uint tick)
        {
            tick = _earliestStateTick;
            return _isRemoteView && _hasEarliestState;
        }

        /// <summary>
        /// False while this client's view time is before the first state it received for this remote player: it is
        /// hidden then (and cannot be aimed at or claimed hit), because the server would not let a shot hit it there
        /// (<see cref="SentStates"/>).
        /// </summary>
        public bool IsDrawn => !_isRemoteView || _drawn;

        /// <summary>Server: the ticks of this player's state sent to each client (<see cref="FishNetPlayerStates"/>).</summary>
        public SentStateLog SentStates => _sentStates;

        /// <summary>The spawned player motor with this network object id in this process.</summary>
        public static bool TryGetSpawned(int objectId, out FishNetPredictedMotor motor) =>
            SpawnedById.TryGetValue(objectId, out motor) && motor != null;

        /// <summary>
        /// True when this client draws at least one remote player, so the view clock was advanced to it. A player that
        /// just spawned does not count: it stays hidden until the clock (advanced in LateUpdate) reaches its first
        /// state, and until then the clock may still stand where it stopped when the last remote player left.
        /// </summary>
        public static bool AnyDrawnRemotePlayer
        {
            get
            {
                foreach (var motor in SpawnedList)
                {
                    if (motor._isRemoteView && motor._drawn)
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            SpawnedList.Clear();
            SpawnedById.Clear();
            ServerReconciles = 0;
            ServerReconcileBytes = 0;
            ServerReconcileMaxBytes = 0;
            ServerReconcileVaultBlocks = 0;
            ServerReconcileWeaponTimerBlocks = 0;
            ServerReconcilesDead = 0;
            ServerInventoryMessages = 0;
            ServerShotsProduced = 0;
            ServerSwingsStarted = 0;
            CorruptReconciles = 0;
            _serializerChecked = false;
        }

        /// <summary>The motor settings this player simulates with (baked from its movement definition).</summary>
        public PlayerMotorSettings Settings => _settings;

        /// <summary>The player's weapons (server: authoritative; owner: last-known holstered magazines and reserve).</summary>
        public WeaponLoadout Loadout => _loadout;

        /// <summary>Owner with a camera: the local camera rig (aim display, tracer settings); else null.</summary>
        public ThirdPersonCameraRig Rig => _rig;

        private void Awake()
        {
            if (_movement != null)
            {
                _settings = _movement.Bake();
            }
            else
            {
                Debug.LogWarning("[Player] NetPlayer has no CharacterMovementDefinition; using the code defaults " +
                                 "(regenerate with Tools > Setup > Create Grey-Box Scene).");
            }

            // The movement asset, not the values the prefab was saved with, is what both sides simulate and what the
            // [Defs] hash describes: apply it to the controller (capsule, step offset, slope limit, skin width).
            var controller = GetComponent<CharacterController>();
            var stale = CharacterMovementDefinition.Differences(_movement, controller, Posture.Stand);
            if (stale.Count > 0)
            {
                Debug.LogWarning("[Player] NetPlayer prefab's CharacterController differs from the movement definition (" +
                                 string.Join(", ", stale) + "); using the definition. The placeholder body is still " +
                                 "sized from the old values: regenerate with Tools > Setup > Create Grey-Box Scene.");
            }

            CharacterMovementDefinition.Apply(_movement, controller, Posture.Stand);
            _body = new CharacterControllerBody(controller);
            _fire = GetComponent<WeaponFireSender>();
            _combat = GetComponent<FishNetPlayerCombat>();
            _shotFx = GetComponentInChildren<ShotFx>(true);
            _tracers = GetComponentInChildren<TracerPool>(true);
            if (PlayerAudio.Wanted && _graphics != null)
            {
                _audio = _graphics.gameObject.AddComponent<PlayerAudio>();
            }

            // The model (client only) must exist before the renderers are collected for the remote-view hiding.
            if (_visual != null)
            {
                _visual.EnsureBuilt();
            }

            _renderers = GetComponentsInChildren<Renderer>(true);
        }

        public override void OnStartNetwork()
        {
            CheckReconcileSerializer();
            if (IsServerStarted)
            {
                AddToInventory();
            }

            // Server and owner start from the same state (full stamina, at rest) and the same starter kit (ADR 005 W10),
            // with the server's weapon override for this player when it set one (-botWeapon; the SyncVar on clients).
            BuildSpawnState(IsServerStarted ? _kitOverride : KitWeaponFromSyncVar());
            _shotCursor.Reset();
            _firedThisTick = false;
            _ownerStep = default;
            _ownerStepTicked = false;
            _lastKnownInput = new PlayerInput { Yaw = _state.Yaw };
            _missedInputTicks = 0;
            _ownerInputStarted = false;
            _hasRecordedPose = false;
            _loggedCorrections = 0;
            _sentStates.Clear();
            InputQueue.Reset();
            // ADR 005 W22: auto (the default) follows the D8 fallback (on only with hold); LaunchOptions resolves it already.
            _catchUp.Configure((NetServices.Launch?.InputCatchUp ?? InputCatchUpSettings.Default)
                .ForFallback(NetServices.Launch?.InputFallback ?? LaunchOptions.DefaultInputFallback));
            _replicateQueue = null;
            _replicateQueueProbed = false;
            TimeManager.OnTick += OnTick;
            TimeManager.OnPostTick += OnPostTick;
            _subscribed = true;
            SpawnedList.Add(this);
            SpawnedById[ObjectId] = this;
        }

        private int KitWeaponFromSyncVar() => _kitWeapon.Value == NoKitOverride ? StarterKitNoOverride : _kitWeapon.Value;

        /// <summary>The spawn state and starter loadout (server and owner build the same from the same kit and override).</summary>
        private void BuildSpawnState(int kitOverride)
        {
            _state = PlayerMotorSimulation.Spawn(transform.position, transform.eulerAngles.y, _settings);
            var catalog = FishNetBootstrap.ActiveWeapons;
            if (TryReadSpawnLoadout(out _loadout, out var first))
            {
                _state.Armed = true; // also with empty hands: a weapon can come into them
                _state.Weapon = first;
            }
            else if (catalog != null && catalog.StarterKit != null &&
                catalog.StarterKit.TryBuild(catalog, kitOverride, out var loadout, out var weapon))
            {
                _loadout = loadout;
                _state.Armed = true;
                _state.Weapon = weapon;
            }
            else
            {
                _loadout = default;
            }

            _kitBuiltWith = kitOverride;
            _ammoHistory.Reset(_loadout);
            _changeWatch = NetServices.Launch?.Mode == LaunchMode.Bot ? new LoadoutChangeWatch() : null;
        }

        public override void OnStartServer()
        {
            if (_combat != null)
            {
                _combat.ServerSetEquipped(_state.Armed ? _loadout.WeaponIndexAt(_state.Weapon.Slot) : -1);
            }
        }

        public override void OnStopServer() => RemoveFromInventory();

        public override void OnStopNetwork()
        {
            if (_subscribed && TimeManager != null)
            {
                TimeManager.OnTick -= OnTick;
                TimeManager.OnPostTick -= OnPostTick;
            }

            if (_predictionStats != null && PredictionManager != null)
            {
                PredictionManager.OnPreReconcile -= OnPreReconcile;
                PredictionManager.OnPostReconcile -= OnPostReconcile;
            }

            _predictionStats = null;
            _subscribed = false;
            SpawnedList.Remove(this);
            if (SpawnedById.TryGetValue(ObjectId, out var registered) && registered == this)
            {
                SpawnedById.Remove(ObjectId);
            }

            SetDrawn(true); // a pooled object comes back visible
        }

        public override void OnStartClient()
        {
            if (!IsOwner)
            {
                _drawnPose = new HitboxPose
                {
                    EntityId = ObjectId, Feet = transform.position, Yaw = transform.eulerAngles.y, Posture = Posture.Stand,
                };
                _smootherStopped = false;
                _hasEarliestState = false;
                if (!IsServerStarted)
                {
                    _remoteStates ??= new PoseBuffer();
                    _remoteStates.Clear();
                    _shotCursor.Reset();
                    _isRemoteView = true;
                    SetDrawn(false); // until the view reaches its first state
                }
                else
                {
                    // A host draws other players at their newest recorded server state (no interpolation).
                    _recordedPose = HitboxPose.FromSample(ObjectId, PoseQuantization.Dequantize(TimeManager.Tick, QuantizedState));
                    _recordedFeet = _recordedPose.Feet;
                    _drawnPose = _recordedPose;
                    _isHostView = true;
                }

                return;
            }

            NetServices.LocalPlayer = transform;
            if (!IsServerStarted && KitWeaponFromSyncVar() != _kitBuiltWith && _spawnLoadout.Value == null)
            {
                // The override did not reach OnStartNetwork (it normally does: sync types come with the spawn). Nothing
                // was predicted yet, so rebuild from the server's value.
                BuildSpawnState(KitWeaponFromSyncVar());
            }

            if (!IsServerStarted) // a host's own player is never reconciled
            {
                _predictionStats = NetServices.Stats?.Prediction;
                if (_predictionStats != null)
                {
                    PredictionManager.OnPreReconcile += OnPreReconcile;
                    PredictionManager.OnPostReconcile += OnPostReconcile;
                }
            }

            var launch = NetServices.Launch;
            if (launch != null && launch.Mode == LaunchMode.Bot)
            {
                // Walking bots also take the grey box's crouch tunnel (step S8: stand-ups refused under it) and its vault
                // lane (step S12: vaults over and onto obstacles, and a jump at the one that is too high) now and then.
                var route = launch.Strafe ? null : BotRoute.FromScene();
                var vaultRoute = launch.Strafe ? null : BotRoute.FromScene(BotRoute.VaultLaneName);
                // A respawn is a new player object: a new walk (own seed per life), the same combat totals.
                var seed = OwnerId * 7919 + 17 + BotAim.Spawns * 104729;
                _input = new BotInputSource(seed, launch.Strafe, transform.eulerAngles.y, route, vaultRoute);
                var forcedSlot = _kitBuiltWith >= 0 && _state.Armed ? _state.Weapon.Slot : -1;
                GetComponent<BotAim>()?.OnOwnerSpawned(seed, forcedSlot);
                var kitWeapon = _kitBuiltWith >= 0 ? FishNetBootstrap.WeaponIdAt(_kitBuiltWith) : null;
                Debug.Log($"[Bot] controlling player object {ObjectId} as client {OwnerId} (life {BotAim.Spawns})" +
                          $"{(launch.Strafe ? " (strafe)" : string.Empty)}{(route != null ? $" (route {BotRoute.CrouchTunnelName}, {route.Points.Length} points)" : string.Empty)}" +
                          $"{(vaultRoute != null ? $" (route {BotRoute.VaultLaneName}, {vaultRoute.Points.Length} points)" : string.Empty)}" +
                          (kitWeapon != null ? $" (weapon {kitWeapon} forced in slot {forcedSlot})"
                              : launch.BotWeapon != null ? $" (botWeapon {launch.BotWeapon} NOT applied by the server: plain kit; is it started with -allowDevLoadout?)" : string.Empty));
                return;
            }

            var sampler = gameObject.AddComponent<PlayerInputSampler>();
            sampler.SetYaw(transform.eulerAngles.y);
            sampler.SetWeapons(this); // starts at the spawned slot and fire mode, so the first input changes nothing
            _input = sampler;
            _sampler = sampler;
            if (!GameInfo.IsDedicatedServer)
            {
                // The eye height and pitch limits of the predicted posture, updated in LateUpdate.
                _rig = ThirdPersonCameraRig.Follow(_graphics != null ? _graphics : transform, sampler,
                    HitboxLayout.Active.EyeHeight(_state.Posture), _settings.Pitch(_state.Posture));
                if (_rig != null)
                {
                    _rig.Aim = _fire; // the crosshair's blocked state (step S10)
                }
            }
        }

        public override void OnStopClient()
        {
            if (_isRemoteView && _hasEarliestState)
            {
                // Drawn a few ticks behind the newest state, so the last ones were never drawn, and from now on not at
                // all: the server must stop counting this player's acknowledged states for this client's shots.
                FishNetPlayerStates.SendStoppedDrawing(ClientManager, ObjectId);
            }

            _hasEarliestState = false;
            _isRemoteView = false;
            _isHostView = false;
            _sampler = null;
            if (_rig != null && ReferenceEquals(_rig.Aim, _fire))
            {
                _rig.Aim = null;
            }

            _rig = null;
            SetDrawn(true);
            if (IsOwner && NetServices.LocalPlayer == transform)
            {
                NetServices.LocalPlayer = null;
            }
        }

        private void OnTick()
        {
            if (IsServerStarted)
            {
                _firedThisTick = false; // set by this tick's step (the broadcast after it carries it)
            }

            if (!IsOwner || _input == null)
            {
                if (IsServerStarted && !IsOwner && Owner.IsValid && !Owner.IsLocalClient)
                {
                    if (!_replicateQueueProbed)
                    {
                        _replicateQueueProbed = true;
                        _replicateQueue = ReplicateQueueProbe.FindQueue(this, nameof(Simulate), out _replicateQueueCount);
                    }

                    // Server: the client's inputs waiting before this tick consumes one (FishNet caps the queue at 15).
                    if (_replicateQueue != null)
                    {
                        InputQueue.RecordDepth(_replicateQueueCount(_replicateQueue));
                    }

                    _catchUp.BeginTick(); // the step budget's tick (ADR 005 W22), before this tick's input runs
                }

                Simulate(default);
                return;
            }

            var input = _input.Sample(_state.Position, (float)TimeManager.TickDelta);
            if (_fire != null && !IsDeadView) // dead: input-locked anyway (the step uses DeathInput)
            {
                input = _fire.PrepareInput(input); // bots: weapon byte, reloads, look turned to the target (or trigger dropped)
            }

            var before = _state;
            _ownerStepTicked = false;
            Simulate(new ReplicateData(input));
            if (before.VaultTicksLeft == 0 && _state.VaultTicksLeft > 0)
            {
                OwnerVaults++;
            }

            // After the step, from this tick's first prediction only (never a replay; ADR 005 W12): the shot starts at the
            // eye of the state after this input, as the server rebuilds it from its own state after the same input tick.
            // FishNet gave this replicate the local tick (ADR 003, D5). Sent only when the owner's own weapon step
            // produced a shot or started a melee swing (ADR 005 W7: the request of kind melee names the swing's start;
            // the server sweeps its active ticks); the server's step must produce the same one (else RejectedNotFired).
            if (_ownerStepTicked && (_ownerStep.Fired || _ownerStep.SwingStarted) && _fire != null)
            {
                _fire.Fire(TimeManager.LocalTick, _firedLoadout.Get(_firedState.Weapon.Slot).Settings.ShotKind, _ownerStep,
                    _firedState, _firedLoadout);
            }

            if (_ownerStepTicked && _ownerStep.DryFire)
            {
                _audio?.DryFire();
            }

            if (_ownerStepTicked && _ownerStep.SwingActive && _ownerStep.SwingActiveIndex == 0 && _fire != null)
            {
                _fire.ShowMeleeWall(_state, _loadout.Get(_state.Weapon.Slot).Settings);
            }

            // The crouch toggle follows a stand-up the simulation did for a Jump or Sprint (never a refused one); the
            // weapon presses the prediction consumed bound how many the sampler may queue (2-bit counters).
            if (_sampler != null)
            {
                _sampler.FollowSimulatedPosture(_state.Posture);
                _sampler.FollowSimulatedWeapon(_state.Weapon);
            }
        }

        private void OnPostTick()
        {
            // Server and clients both build the reconcile: the server sends it (to the owner), the owning client keeps
            // it as a fallback.
            CreateReconcile();

            if (IsServerStarted)
            {
                // The same state, under the same tick, goes into the hitbox history and to the observers
                // (FishNetPlayerStates, sent in this post-tick too): a client that draws this player at view time T + a
                // is shown exactly the poses the server rewinds to for T + a. Both quantized the same way.
                var tick = TimeManager.Tick;
                var sample = PoseQuantization.Dequantize(tick, QuantizedState);
                _recordedPose = HitboxPose.FromSample(ObjectId, sample);
                _recordedFeet = sample.Feet;
                _hasRecordedPose = true;
                if (!IsDeadView)
                {
                    // A dead player leaves lag compensation (ADR 005 W10): no pose from its death tick on, so no rewind
                    // after its death finds it (the target filter drops the blend into that tick as well).
                    NetServices.HitValidation?.RecordPose(new NetTick(tick), _recordedPose);
                }

                if (_isHostView && _firedThisTick)
                {
                    QueueShotFx(_recordedPose.Feet, _recordedPose.Yaw, _recordedPose.Pitch, _recordedPose.Posture);
                }
            }
        }

        /// <summary>
        /// Client: the server state of <c>sample.Tick</c> for this player arrived (<see cref="FishNetPlayerStates"/>,
        /// dequantized). Returns false when this client does not draw the player from states (owner, host).
        /// <paramref name="earliest"/> is true when it is the earliest state stored since this client spawned the player
        /// (its first, or an older one that arrived late): the server must be told (<see cref="PlayerStatesAckBroadcast"/>).
        /// </summary>
        internal bool AddRemoteState(in PoseSample sample, out bool earliest)
        {
            earliest = false;
            if (!_isRemoteView)
            {
                return false;
            }

            var tick = sample.Tick;
            if (_remoteStates.Add(sample) && (!_hasEarliestState || tick < _earliestStateTick))
            {
                _earliestStateTick = tick;
                _hasEarliestState = true;
                earliest = true;
            }

            return true;
        }

        private void LateUpdate()
        {
            if (IsOwner && !_devSmoothingChecked)
            {
                ApplyDevSmoothingOverride();
            }

            PlaceView();
            UpdateRemoteShotFx();
            ShowPlaceholderPosture();
            DriveAnimation();
            ShowWorn();
            ShowWeapon();
            DrawShotFx();
            Sound();
            ShowDeath();
            if (_rig != null)
            {
                // The predicted posture's values; the rig smooths the eye height (EyeHeightSmoothTime).
                _rig.EyeHeight = HitboxLayout.Active.EyeHeight(_state.Posture);
                _rig.PitchLimits = _settings.Pitch(_state.Posture);
                var feel = default(WeaponFeel);
                _rig.Weapon = new WeaponCameraInput
                {
                    HasFeel = _weaponView != null && _weaponView.TryGetFeel(out feel),
                    Feel = feel,
                    Crouched = _state.Posture == Posture.Crouch,
                    Reloading = _state.Armed && _state.Weapon.Phase == WeaponPhase.Reloading,
                    Fold = _weaponView != null ? _weaponView.Fold : 0f,
                };
                ShowRecoil();
            }
        }

        /// <summary>
        /// The camera shows the recoil the next shot will have: the function the shot itself uses (<see cref="ShotRecoil"/>),
        /// at the spray index the weapon is at now. So what is under the crosshair is what the next bullet hits.
        /// </summary>
        private void ShowRecoil()
        {
            int pitch = 0, yaw = 0;
            if (_state.Armed && !IsDeadView)
            {
                RecoilModel.Offset(_loadout.Get(_state.Weapon.Slot).Settings, _state.Weapon.SprayIndex, _state.Aiming,
                    out pitch, out yaw);
            }

            _rig.SetRecoil(pitch, yaw);
        }

        /// <summary>Where the owner's weapon points, degrees (positive down): this frame's mouse look with the recoil the camera shows.</summary>
        private float OwnerPitch => (_sampler != null ? _sampler.Pitch : _state.Pitch) + (_rig != null ? _rig.Recoil.y : 0f);

        private void PlaceView()
        {
            if (_isHostView)
            {
                // Host: the graphics sit on the root at the newest server state, and that state is what a shot is
                // claimed against and rewound to (NetRoundTrip reports the tick simulated before this render).
                if (!_smootherStopped)
                {
                    StopSpectatorSmoothing();
                }

                _drawnPose = _recordedPose;
                return;
            }

            if (!_isRemoteView)
            {
                return;
            }

            if (!_smootherStopped)
            {
                StopSpectatorSmoothing();
            }

            // After this frame's network messages (read in Update): place the player at the view time.
            var view = FishNetRemoteView.Advance();
            SetDrawn(_remoteStates.Count > 0 && view.Tick >= _remoteStates.OldestTick);
            if (_remoteStates.TrySample(view, out PoseSample pose, out _))
            {
                _drawnPose = HitboxPose.FromSample(ObjectId, pose);
                transform.SetPositionAndRotation(pose.Feet, Quaternion.Euler(0f, pose.Yaw, 0f));
            }
        }

        /// <summary>
        /// Client, remote views (ADR 005 W11): every received state with the fired flag whose tick the view time reached
        /// since the last frame shows its shot effects once, at that state's pose (<see cref="RemoteShotCursor"/>).
        /// </summary>
        private void UpdateRemoteShotFx()
        {
            if (!_isRemoteView || !_drawn || _remoteStates == null)
            {
                return;
            }

            _shotCursor.Begin(_remoteStates, FishNetRemoteView.Current.Tick);
            while (_shotCursor.Next(_remoteStates, out var fired))
            {
                QueueShotFx(fired.Feet, fired.Yaw, fired.Pitch, fired.Posture);
            }
        }

        private struct ShownShot
        {
            public Vector3 Feet;
            public float Yaw, Pitch;
            public Posture Posture;
        }

        private ShownShot[] _shownShots;
        private int _shownShotCount;

        /// <summary>
        /// Client: another player fired or swung. The weapon reacts at once; the effects are drawn after it took its pose
        /// (<see cref="DrawShotFx"/>), so they start at the muzzle that is seen.
        /// </summary>
        private void QueueShotFx(Vector3 feet, float yaw, float pitch, Posture posture)
        {
            if (GameInfo.IsDedicatedServer)
            {
                return;
            }

            if (FishNetBootstrap.TryGetWeaponSettings(_combat != null ? _combat.EquippedIndex : -1, out var weapon) && weapon.IsMelee)
            {
                if (_isRemoteView && _weaponView != null)
                {
                    _weaponView.Swing(); // a host view follows the simulated swing instead
                    _audio?.Swing(_combat != null ? _combat.EquippedIndex : -1);
                }

                return;
            }

            _weaponView?.Shot();
            _shownShots ??= new ShownShot[16]; // the shot cursor catches up at most 15 ticks
            if (_shownShotCount < _shownShots.Length)
            {
                _shownShots[_shownShotCount++] = new ShownShot { Feet = feet, Yaw = yaw, Pitch = pitch, Posture = posture };
            }
        }

        private void DrawShotFx()
        {
            for (var i = 0; i < _shownShotCount; i++)
            {
                var shot = _shownShots[i];
                ShowShotFx(shot.Feet, shot.Yaw, shot.Pitch, shot.Posture);
            }

            _shownShotCount = 0;
            if (_fire != null)
            {
                _fire.DrawShots();
            }
        }

        /// <summary>
        /// Client: another player's shot effects (placeholders; ADR 005 W11): the weapon in its hand
        /// (<see cref="FishNetPlayerCombat.EquippedIndex"/>) decides: a visual bullet for a projectile weapon, else a muzzle flash and a tracer per pellet (the authored
        /// pattern, cosmetic: the server's spread is secret) to the first level surface within the weapon's range, with an
        /// impact there. The look is the pose's own (the recoil kick is not on the wire). No allocation.
        /// </summary>
        private void ShowShotFx(Vector3 feet, float yaw, float pitch, Posture posture)
        {
            var hasWeapon = FishNetBootstrap.TryGetWeaponSettings(_combat != null ? _combat.EquippedIndex : -1, PartsAt(-1), out var weapon);
            var camera = CameraSettings();
            var eye = HitboxLayout.Eye(feet, posture);
            var look = AimMath.Forward(yaw, pitch);
            if (_weaponView == null || !_weaponView.TryGetMuzzle(out var muzzle))
            {
                muzzle = TracerPool.MuzzlePoint(_visual != null ? _visual.Animator : null, eye, yaw, false,
                    camera.MuzzleFallbackOffset);
            }

            var range = hasWeapon && weapon.MaxRangeCm > 0 ? weapon.MaxRangeCm / 100f : HitboxLayout.Active.Shots.MaxRange;
            muzzle = TracerPool.ClearMuzzle(PhysicsLevelRaycaster.Instance, muzzle, eye, look,
                PhysicsLevelRaycaster.Instance.Raycast(eye, look, range, out var ahead) ? ahead : range);
            if (_shotFx != null)
            {
                _shotFx.Flash(muzzle, look, CameraFeel.ShotStrength(weapon));
            }

            _audio?.Shot(_combat != null ? _combat.EquippedIndex : -1, muzzle, false);
            EjectCase(weapon);

            if (hasWeapon && weapon.Projectile)
            {
                if (_shotFx != null)
                {
                    _shotFx.Projectile(muzzle, look, weapon.MuzzleVelocityCmPerS / 100f, ProjectileModel.ZeroRiseCmPerS(weapon) / 100f,
                        ProjectileModel.GravityCmPerS2(weapon) / 100f, Mathf.Max(1, weapon.MaxFlightTicks) / (float)NetworkTimings.ServerTickRate,
                        range);
                }

                return;
            }

            var pattern = hasWeapon ? weapon.PelletPattern : null;
            var pellets = hasWeapon && weapon.PelletCount > 1 ? Mathf.Min(weapon.PelletCount, 8) : 1;
            for (var i = 0; i < pellets; i++)
            {
                var direction = look;
                if (pellets > 1 && pattern != null && i < pattern.Length)
                {
                    var cone = weapon.SpreadHipMillideg;
                    direction = AimMath.Turn(look, pattern[i].YPermille * cone / 1000, pattern[i].XPermille * cone / 1000);
                }

                var hitLevel = PhysicsLevelRaycaster.Instance.Raycast(eye, direction, range, out var distance);
                var end = eye + direction * distance;
                if (_tracers != null)
                {
                    _tracers.Show(muzzle, end, camera.TracerSeconds, camera.TracerWidth);
                }

                if (hitLevel && _shotFx != null)
                {
                    _shotFx.Impact(end, -direction, pellets > 1 ? 0.6f : CameraFeel.ShotStrength(weapon));
                }
            }
        }

        /// <summary>Client: an empty case leaves the weapon (not a revolver's or a pump's, which keep theirs for now).</summary>
        internal void EjectCase(in WeaponSettings weapon)
        {
            var fx = CombatFx.Instance;
            if (fx == null || weapon.Class == WeaponClass.Melee || weapon.PerShellReload || _weaponView == null || !_weaponView.TryGetMuzzle(out var muzzle))
            {
                return;
            }

            var body = Quaternion.Euler(0f, _isRemoteView || _isHostView ? _drawnPose.Yaw : _state.Yaw, 0f);
            var from = Vector3.Lerp(transform.position + Vector3.up * (muzzle.y - transform.position.y), muzzle, 0.45f);
            fx.Case(from, body * Vector3.forward, body * Vector3.right, transform.position.y, weapon.Class == WeaponClass.Pistol ? 1f : 1.5f);
        }

        /// <summary>Client: what this player does, for its sounds.</summary>
        private void Sound()
        {
            if (_audio == null || !IsClientStarted)
            {
                return;
            }

            var now = new PlayerAudioInput { Magazine = -1, Dead = IsDeadView };
            if (_isRemoteView)
            {
                if (!_drawn || !CharacterAnimationMath.SampleRemote(_remoteStates, FishNetRemoteView.Current, NetworkTimings.ServerTickRate,
                        out var velocity, out var pose))
                {
                    return;
                }

                now.WeaponIndex = _combat != null ? _combat.EquippedIndex : -1;
                now.Phase = pose.Reloading ? WeaponPhase.Reloading : WeaponPhase.Ready;
                now.Feet = pose.Feet;
                now.Speed = new Vector2(velocity.x, velocity.z).magnitude;
                now.VerticalSpeed = velocity.y;
                now.Grounded = !pose.Airborne;
                now.Crouched = pose.Posture == Posture.Crouch;
                now.Vaulting = pose.Vaulting;
            }
            else
            {
                var slot = _loadout.Get(_state.Weapon.Slot);
                now.Local = IsOwner;
                now.WeaponIndex = _state.Armed && slot.HasWeapon ? slot.WeaponIndex : -1;
                now.Phase = _state.Weapon.Phase;
                now.Stage = _state.Weapon.Stage;
                now.Magazine = _state.Weapon.Magazine;
                now.Feet = _state.Position;
                now.Speed = _state.HorizontalVelocity.magnitude;
                now.VerticalSpeed = _state.VerticalVelocity;
                now.Grounded = _state.Grounded;
                now.Crouched = _state.Posture == Posture.Crouch;
                now.Vaulting = _state.VaultTicksLeft > 0;
            }

            _audio.Rig = _rig;
            _audio.Follow(now, Time.deltaTime);
        }

        private static ThirdPersonCameraSettings CameraSettings()
        {
            var local = NetServices.LocalPlayer;
            var rig = local != null && local.TryGetComponent<FishNetPredictedMotor>(out var motor) ? motor.Rig : null;
            return rig != null ? rig.Settings : ThirdPersonCameraSettings.Default;
        }

        /// <summary>
        /// Client: a dead player falls over backwards (procedural, ADR 005 W10) from the moment its dead flag arrived; the
        /// graphics child (pivot at the feet) is tilted and its weapon laid down (ADR 034), after its tick smoother was stopped
        /// (the owner's too: it no longer moves). The object is despawned at the respawn, so nothing is restored.
        /// </summary>
        private void ShowDeath()
        {
            if (_graphics == null || _combat == null || !IsClientStarted || !_combat.IsDead || _combat.DiedAtTime < 0f)
            {
                return;
            }

            if (!_smootherStopped)
            {
                StopSpectatorSmoothing();
                if (!_smootherStopped)
                {
                    return; // the smoother is not started yet; next frame
                }
            }

            var t = Mathf.Clamp01((Time.time - _combat.DiedAtTime) / DeathFallSeconds);
            DeathPose.Lie(_graphics, t, _weaponView != null && _weaponView.SomethingOnTheBack);
            if (_weaponView != null)
            {
                _weaponView.Fall(transform, t, Time.deltaTime);
            }
        }

        /// <summary>
        /// Client: without a character model (the committed capsule) the placeholder is squashed to the posture's
        /// capsule height, so clean clones show crouching too: the owner's and host's predicted or simulated posture, a
        /// remote player's drawn (interpolated) posture, which is the one its hitboxes use.
        /// </summary>
        private void ShowPlaceholderPosture()
        {
            if (_visual == null || !IsClientStarted)
            {
                return;
            }

            var posture = _isRemoteView || _isHostView ? _drawnPose.Posture : _state.Posture;
            var stand = _settings.Capsule(Posture.Stand).Height;
            _visual.ShowPlaceholderHeight(stand > 0f ? _settings.Capsule(posture).Height / stand : 1f);
        }

        /// <summary>
        /// Client visuals only (ADR 003, "Animation"): the Animator parameters from this player's state, never from root
        /// motion. Owner and host views: the simulated state (<see cref="MotorState.HorizontalVelocity"/> and the vertical
        /// velocity, which a reconcile correction never jumps and the server's push is not part of; Grounded, posture
        /// and aiming from <see cref="MotorState"/>; the owner's pitch from
        /// its sampler every frame, a host view's from the state). Remote views: the interpolated poses at the view time
        /// (velocity over the last tick; airborne, posture, aiming and pitch from the broadcast, step S5). Smoothing is
        /// the driver's.
        /// </summary>
        private void DriveAnimation()
        {
            if (_animation == null || _animation.Animator == null || !IsClientStarted)
            {
                return;
            }

            CharacterAnimInput input;
            if (_isRemoteView)
            {
                if (!_drawn || !CharacterAnimationMath.SampleRemote(_remoteStates, FishNetRemoteView.Current,
                        NetworkTimings.ServerTickRate, out var velocity, out var pose))
                {
                    return;
                }

                input = CharacterAnimationMath.RemoteInput(velocity, pose);
            }
            else
            {
                input = new CharacterAnimInput
                {
                    Velocity = new Vector3(_state.HorizontalVelocity.x, _state.VerticalVelocity,
                        _state.HorizontalVelocity.y),
                    Yaw = _state.Yaw,
                    Grounded = _state.Grounded,
                    Posture = _state.Posture,
                    Aiming = _state.Aiming,
                    AimPitch = -OwnerPitch,
                    Vaulting = _state.VaultTicksLeft > 0,
                };
            }

            input.Dead = IsDeadView;
            _animation.Drive(input, Time.deltaTime);
        }

        /// <summary>
        /// Client visuals only (ADR 005 W11, W18): the weapon in the hands, every frame after the body was placed and
        /// animated. Owner and host views: the simulated weapon state and loadout. Remote views: the equipped weapon's
        /// SyncVar and the flags at the view time (aiming, sprinting, reloading); shots and swings come from
        /// <see cref="QueueShotFx"/>. The look is the same one <see cref="DriveAnimation"/> bends the body by.
        /// </summary>
        private void ShowWeapon()
        {
            if (_weaponView == null || !IsClientStarted || GameInfo.IsDedicatedServer || _weaponView.Fallen)
            {
                return; // a fallen weapon is ShowDeath's
            }

            var input = new WeaponViewInput { Own = IsOwner };
            if (_isRemoteView)
            {
                if (!_drawn || !_remoteStates.TrySample(FishNetRemoteView.Current, out PoseSample pose, out _))
                {
                    return;
                }

                input.WeaponIndex = _combat != null ? _combat.EquippedIndex : -1;
                input.AimPitch = -pose.Pitch;
                input.Posture = pose.Posture;
                input.Anim = new WeaponAnimInput
                {
                    Phase = pose.Reloading ? WeaponPhase.Reloading : WeaponPhase.Ready,
                    StageSecondsLeft = -1f,
                    Aiming = pose.Aiming,
                    Sprinting = pose.Sprinting,
                    Vaulting = pose.Vaulting,
                };
            }
            else
            {
                var weapon = _state.Weapon;
                var slot = _loadout.Get(weapon.Slot);
                input.WeaponIndex = _state.Armed && slot.HasWeapon ? slot.WeaponIndex : -1;
                input.AimPitch = -OwnerPitch;
                input.Posture = _state.Posture;
                input.Anim = new WeaponAnimInput
                {
                    Phase = weapon.Phase,
                    Stage = weapon.Stage,
                    StageSecondsLeft = weapon.PhaseTicks / (float)NetworkTimings.ServerTickRate,
                    Aiming = _state.Aiming,
                    Sprinting = _state.Sprinting,
                    Vaulting = _state.VaultTicksLeft > 0,
                    MagazineEmpty = weapon.Magazine == 0,
                };
            }

            input.Parts = input.WeaponIndex >= 0 ? PartsAt(-1) : 0UL;
            HearSilencer(input.WeaponIndex, input.Parts);
            if (IsDeadView)
            {
                // The weapon step stopped with the player: the body just holds the weapon, and no longer follows the mouse.
                input.Anim = default;
                if (!_isRemoteView)
                {
                    input.AimPitch = -_state.Pitch;
                }
            }

            if (!IsDeadView) // the body keeps what it carried when it died, like its helmet (ADR 028 H1)
            {
                _weaponView.Carry(CarriedAt(0), PartsAt(0), CarriedAt(1), PartsAt(1), CarriedAt(2), PartsAt(2), CarriedAt(3), PartsAt(3));
            }

            _weaponView.Inspect = _sampler != null ? LookOver(input.WeaponIndex) : -1f;
            _weaponView.Show(input, Time.deltaTime);
        }

        private WeaponInspect _inspect;

        /// <summary>How far the player is with looking the weapon over (V): only here, nobody else sees it.</summary>
        private float LookOver(int weapon) => _inspect.Step(new WeaponInspectInput
        {
            Pressed = _sampler.InspectPressed,
            WeaponIndex = weapon,
            AtRest = WeaponInspect.AtRest(_state) && !_weaponView.Raised,
            Aims = _sampler.AimHeld,
            Fires = _sampler.TriggerHeld,
            ScreenOpen = PlayerInputSampler.ScreenOpen || PlayerInputSampler.Typing,
            Dead = IsDeadView,
            HealthCentiHp = _combat != null ? _combat.HealthCentiHp : 0,
            Seconds = _weaponView.TryGetFeel(out var feel) ? feel.InspectSeconds : 0f,
        }, Time.deltaTime);

        private (int Weapon, ulong Parts) _heardOf = (-1, 0UL);

        /// <summary>Shots of a silenced weapon are quiet and without a flash, for whoever sees or hears them.</summary>
        private void HearSilencer(int weapon, ulong parts)
        {
            if (_heardOf == (weapon, parts))
            {
                return;
            }

            _heardOf = (weapon, parts);
            var silenced = FishNetBootstrap.TryGetWeaponSettings(weapon, parts, out var settings) && settings.Silenced;
            if (_shotFx != null)
            {
                _shotFx.Silenced = silenced;
            }

            if (_audio != null)
            {
                _audio.Silenced = silenced;
            }
        }

        private void SetDrawn(bool drawn)
        {
            if (_drawn == drawn)
            {
                return;
            }

            _drawn = drawn;
            if (_renderers == null)
            {
                return;
            }

            foreach (var r in _renderers)
            {
                if (r != null)
                {
                    r.enabled = drawn;
                }
            }

            _weaponView?.FollowBody(); // what it carries and wears was made later
        }

        /// <summary>
        /// The graphics child's tick smoother only serves the owner. For a remote player it would add its own delay
        /// on top of the interpolation (on a host: a tick behind the state that shots are rewound to), so it is
        /// stopped and the graphics sit exactly on the root.
        /// </summary>
        private bool _devSmoothingChecked;

        /// <summary>
        /// Development builds only: <c>?smooth=N</c> in the WebGL page URL (or <c>-smooth N</c> on the command line)
        /// sets the owner's NetworkTickSmoother interpolation to N ticks (1-8), to compare motion smoothness without a
        /// rebuild. Release builds use the prefab's value.
        /// </summary>
        private void ApplyDevSmoothingOverride()
        {
            if (!Debug.isDebugBuild || _graphics == null || !_graphics.TryGetComponent<NetworkTickSmoother>(out var smoother))
            {
                _devSmoothingChecked = true;
                return;
            }

            var universal = smoother.SmootherController?.UniversalSmoother;
            if (universal == null)
            {
                return; // not initialised yet; try again next frame
            }

            _devSmoothingChecked = true;
            var value = DevSmoothingValue();
            if (value > 0)
            {
                universal.SetInterpolationValue((byte)value, forOwnerOrOfflineSmoother: true);
                Debug.Log($"[Motion] owner smoothing interpolation set to {value} tick(s) (dev override)");
            }
        }

        private static int DevSmoothingValue()
        {
            var url = Application.absoluteURL ?? string.Empty;
            var at = url.IndexOf("smooth=", System.StringComparison.Ordinal);
            if (at >= 0 && at + 7 < url.Length && int.TryParse(url.Substring(at + 7, 1), out var fromUrl) && fromUrl >= 1 && fromUrl <= 8)
            {
                return fromUrl;
            }

            var args = System.Environment.GetCommandLineArgs();
            for (var i = 0; i + 1 < args.Length; i++)
            {
                if (args[i] == "-smooth" && int.TryParse(args[i + 1], out var fromArgs) && fromArgs >= 1 && fromArgs <= 8)
                {
                    return fromArgs;
                }
            }

            return 0;
        }

        private void StopSpectatorSmoothing()
        {
            if (_graphics == null)
            {
                _smootherStopped = true;
                return;
            }

            // TryGetComponent, not GetComponent + ?.: in the editor a missing component is a fake-null object that
            // the C# ?. operator does not catch.
            if (_graphics.TryGetComponent<NetworkTickSmoother>(out var smoother))
            {
                var controller = smoother.SmootherController;
                if (controller == null)
                {
                    return; // not started yet; try again next frame
                }

                controller.StopSmoother();
            }

            _graphics.localPosition = Vector3.zero;
            _graphics.localRotation = Quaternion.identity;
            _smootherStopped = true;
        }

        // Reconcile resets the owner to the server state and replays its newer inputs; the distance between the
        // position before and after is the prediction error.
        private void OnPreReconcile(uint clientTick, uint serverTick) => _positionBeforeReconcile = transform.position;

        private void OnPostReconcile(uint clientTick, uint serverTick)
        {
            var error = Vector3.Distance(_positionBeforeReconcile, transform.position);
            _predictionStats?.Report(error);

            // Bots log their first few real corrections with the ticks, so a load test shows when they happen.
            if (error > 0.05f && _loggedCorrections < 10 && NetServices.Launch?.Mode == LaunchMode.Bot)
            {
                _loggedCorrections++;
                Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "[Bot] correction {0:0.000} m at reconcile {1} (client tick {2}, server tick {3}, local tick {4}); " +
                    "nearest other player {5:0.00} m; {6}{7}{8}",
                    error, _predictionStats?.Reconciles ?? 0, clientTick, serverTick, TimeManager.LocalTick,
                    NearestOtherPlayerDistance(), _state.Posture, _state.Sprinting ? ", sprinting" : string.Empty,
                    _input is BotInputSource { OnRoute: true } ? ", on route" : string.Empty));
            }
        }

        private float NearestOtherPlayerDistance()
        {
            var nearest = float.PositiveInfinity;
            foreach (var other in SpawnedList)
            {
                if (other != this)
                {
                    nearest = Mathf.Min(nearest, Vector3.Distance(other.VisualPosition, transform.position));
                }
            }

            return nearest;
        }

        /// <summary>
        /// Server -> owner, reliable (ADR 005 W1, "Other messages"): after the server's step of the owner's input
        /// <paramref name="inputTick"/> changed a server-owned value: the reserve of <paramref name="slot"/>'s ammo
        /// (a reload loaded rounds) and, with <paramref name="holstered"/>, the magazine the slot was holstered with.
        /// The owner keeps it (absolute, keyed by the input tick; <see cref="OwnerLoadoutHistory"/>): every later reconcile
        /// restores the server's values of its tick and every replay over <paramref name="inputTick"/> ends on them,
        /// whatever the arrival order. It counts an inventory correction when its prediction of that tick differed.
        /// </summary>
        [TargetRpc]
        private void WeaponInventoryTargetRpc(NetworkConnection target, uint inputTick, byte slot, byte magazine,
            ushort reserve, bool holstered, bool afterChange)
        {
            if (IsServerStarted)
            {
                return; // a host's own player shares the server's loadout
            }

            var corrected = _ammoHistory.OnInventory(inputTick, slot, magazine, reserve, holstered, afterChange);
            _predictionStats?.Weapon.ReportInventory(corrected, IsDeadView);
        }

        /// <summary>
        /// Server, for a player owned by a remote client, until its first input arrived: the player stands exactly
        /// at its spawn state (no gravity step) and no reconcile is sent. Without this the server simulated a few
        /// "no input" ticks at spawn and reconciled them under FishNet's estimate of the client's tick
        /// (NetworkBehaviour.Replicate_NonAuthoritative, ReplicateDefaultData: <c>Owner.PacketTick.Value() +
        /// StateInterpolation</c>), a tick for which the client had already predicted real input; the client was reset
        /// to the standing state and dropped those inputs: one correction of 3-4 ticks of walking (0.45-0.6 m) on
        /// spawn. The owner's prediction starts from the same spawn state, so the first reconcile now matches.
        /// </summary>
        private bool WaitsForOwnerInput => IsServerStarted && !IsOwner && Owner.IsValid && !_ownerInputStarted;

        public override void CreateReconcile()
        {
            if (WaitsForOwnerInput || IsAbandoned)
            {
                return;
            }

            // Also while dead (ADR 005 W10, review finding on round 2): the owner learns of its death about a round trip
            // after the death tick (the dead SyncVar) and predicts alive ticks until then; only reconciles from the death
            // tick on put its body where the server's corpse lies (its replays use DeathInput once the flag is known).
            // A dead body at rest costs about 33-36 B per tick until the respawn replaces the player.
            if (IsServerStarted)
            {
                var size = MotorStateCodec.Size(_state);
                ServerReconciles++;
                if (IsDeadView)
                {
                    ServerReconcilesDead++;
                }

                ServerReconcileBytes += size;
                ServerReconcileMaxBytes = Mathf.Max(ServerReconcileMaxBytes, size);
                if (_state.VaultTicksLeft > 0)
                {
                    ServerReconcileVaultBlocks++;
                }

                if (_state.Armed && !_state.Weapon.TimersAtRest)
                {
                    ServerReconcileWeaponTimerBlocks++;
                }
            }

            Reconcile(new ReconcileData(_state));
        }

        /// <summary>
        /// Once per process, when the first player spawns (FishNet's serializers are registered by then): logs whether
        /// FishNet uses <see cref="FishNetReconcileSerializers"/> for the reconcile and the bytes per sample state
        /// (<c>[Net] reconcile serializer ...</c>); an error if it does not (a generated serializer would still work, but
        /// at 69 B, and the bandwidth estimate in ADR 003 would be wrong).
        /// </summary>
        private static void CheckReconcileSerializer()
        {
            if (_serializerChecked)
            {
                return;
            }

            _serializerChecked = true;
            if (FishNetReconcileSerializers.Verify(out var report))
            {
                Debug.Log("[Net] reconcile serializer OK: " + report);
            }
            else
            {
                Debug.LogError("[Net] reconcile serializer is not MotorStateCodec: " + report);
            }
        }

        [Replicate]
        private void Simulate(ReplicateData data, ReplicateState state = ReplicateState.Invalid, Channel channel = Channel.Unreliable)
        {
            if (IsAbandoned)
            {
                StandAbandoned(); // FishNet gives an ownerless object an empty input every tick
                return;
            }

            SimulateStep(data, state);
            if (IsOwner && data.GetTick() != 0u)
            {
                if (!IsServerStarted)
                {
                    // The server's values for this tick when its message arrived, and a loadout change for it; then recorded.
                    _ammoHistory.AfterStep(data.GetTick(), ref _state.Weapon, ref _loadout);
                }

                // The predicted state after this tick (FishNet numbers the owner's replicates and reconciles by its local
                // tick); a replay overwrites it with the corrected one, so it is always the current prediction.
                var slot = (int)(data.GetTick() % PredictedStateCapacity);
                _predictedTicks[slot] = data.GetTick();
                _predictedStates[slot] = _state;
            }
        }

        private void SimulateStep(ReplicateData data, ReplicateState state)
        {
            // Runs on the owner (prediction and replays) and on the server. Never on other clients: with state
            // forwarding off FishNet does not call it there (NetworkBehaviour.Replicate_NonAuthoritative).
            var input = data.Input;
            var known = state.ContainsCreated(); // false: no input for this tick (not received yet, or lost)
            if (IsServerStarted && !IsOwner && Owner.IsValid && !_ownerInputStarted)
            {
                if (!known)
                {
                    return; // stay exactly at the spawn state until the owner's first input (WaitsForOwnerInput)
                }

                _ownerInputStarted = true;
            }

            if (known)
            {
                _lastKnownInput = input;
                _missedInputTicks = 0;
            }
            else
            {
                // ADR 003, D8: for up to InputRepeatTicks missing ticks in a row, repeat the last known input without
                // Jump/Fire (or, with -inputFallback stand, stand still keeping facing, pitch and posture; with hold, skip
                // the step), so a held aim, walk or crouch is not dropped on the server for a late tick. After that the
                // player stops, so a client that stopped sending (frozen, background tab) does not walk on.
                if (_missedInputTicks < int.MaxValue)
                {
                    _missedInputTicks++;
                }

                if (IsServerStarted && !IsOwner)
                {
                    ServerFallbackTicks++;
                }

                var mode = NetServices.Launch?.InputFallback ?? LaunchOptions.DefaultInputFallback;
                if (PlayerMotorSimulation.HoldsState(mode, _missedInputTicks, _settings))
                {
                    return; // the state stays as it was (no move, no gravity): a late input then catches up exactly
                }

                if (IsServerStarted && !IsOwner && PlayerMotorSimulation.RepeatsInput(mode, _missedInputTicks, _settings))
                {
                    // ADR 005 W22: this tick moves the player as if its input ran (repeat), so it is a step of the catch-up
                    // budget and earns no idle token: the late input for it never also runs as an extra on top of it.
                    _catchUp.CountRepeatedStep();
                }

                input = PlayerMotorSimulation.FallbackInput(_lastKnownInput, _state, mode, _missedInputTicks, _settings);
            }

            if (known && _items != null)
            {
                _lastInputTick = data.GetTick();
                _items.BeforeStep(_lastInputTick, ref _state.Weapon, ref _loadout);
            }

            // Only the server pushes (ADR 004 step 1); the owner predicts without it and is corrected by the reconcile.
            // A vaulting player is not pushed (the vault teleports along its arc, no Move), but still pushes others.
            // The weapon step follows the motor (ADR 005 W1), frozen on a fallback tick (W3: !known) and while dead
            // (W10: the input is locked to DeathInput).
            var push = IsServerStarted ? ServerSeparationPush() : Vector3.zero;
            var before = _state;
            _state = PlayerMotorSimulation.Step(_state, input, (float)TimeManager.TickDelta, _settings, _body, push,
                _loadout, known, alive: !IsDeadView, out var weapon);
            transform.rotation = Quaternion.Euler(0f, _state.Yaw, 0f);
            _loadout.Apply(weapon, before.Weapon);
            if (IsServerStarted)
            {
                _firedThisTick |= weapon.Fired || weapon.SwingStarted; // the broadcast's fired flag (ADR 005 W11)
            }

            if (IsOwner && state.ContainsTicked() && !state.ContainsReplayed())
            {
                _ownerStep = weapon; // first prediction of this tick: FX and the fire request (OnTick)
                _ownerStepTicked = true;
                _firedState = _state;
                _firedLoadout = _loadout;
            }

            if (IsServerStarted && !IsOwner && Owner.IsValid && (weapon.RoundsLoaded > 0 || weapon.Holstered))
            {
                // Server-owned values changed: tell the owner (reliable), keyed by the input tick that changed them.
                var changed = weapon.Holstered ? weapon.HolsteredSlot : before.Weapon.Slot;
                var entry = _loadout.Get(changed);
                ServerInventoryMessages++;
                WeaponInventoryTargetRpc(Owner, data.GetTick(), changed, entry.Magazine,
                    (ushort)Mathf.Clamp(entry.Reserve, 0, ushort.MaxValue), weapon.Holstered, false);
            }

            if (known && IsServerStarted && !IsOwner)
            {
                InputQueue.RecordSimulated(data.GetTick()); // a gap = inputs the queue dropped (ADR 005 round 1)
            }

            if (known && IsServerStarted)
            {
                // ADR 003, D5: a shot names the input tick whose weapon step fired; it starts at the eye of this state and
                // must point roughly where this input looked (the state's yaw/pitch are the sanitized input's). Only
                // inputs that came from the client: a fallback tick (D8) never runs the weapon step. ADR 005 W2: Fire is
                // the server's own step producing a shot (a vault tick, an empty magazine, a reload, a switch, a pending
                // rate or an unsupported mode never do). data.GetTick() is the owner's tick of this input (FishNet
                // numbers a client's replicates by its local tick; a host's own by the local tick).
                // The weapon fields and the recoil offset (ShotRecoil, the owner's function too) in one pure builder.
                var snapshot = ShooterSnapshot.FromStep(data.GetTick(), TimeManager.Tick, _state, _loadout, weapon);
                if (weapon.Fired)
                {
                    ServerShotsProduced++;
                }
                else if (weapon.SwingStarted)
                {
                    ServerSwingsStarted++;
                }

                NetServices.HitValidation?.RecordShooterInput(ObjectId, snapshot);

                // After everything that needs the weapon this input fired: rounds and weapons move between the items.
                _items?.AfterStep(data.GetTick(), weapon, before.Weapon, ref _state.Weapon, ref _loadout);
            }

            if (IsServerStarted && _combat != null)
            {
                _combat.ServerSetEquipped(_state.Armed ? _loadout.WeaponIndexAt(_state.Weapon.Slot) : -1);
                SendCarriedParts();
            }
        }

        /// <summary>
        /// Server (embedded FishNet, ZGZ patch (a)), after this tick's queued input ran: how many more of the
        /// <paramref name="queued"/> inputs run in this tick (ADR 005 W22: at most one, while more than 3 waited, within
        /// the step budget; <see cref="InputCatchUp"/>). FishNet runs each through <see cref="Simulate"/> as its own
        /// replicate, so every extra input is a full motor and weapon step with its own input tick, in order: the state
        /// after it is exactly the owner's prediction for that tick, its <see cref="ShooterSnapshot"/> is recorded under its
        /// own input tick (with this server tick, shared by both inputs), and the D8 counters see a known input. The
        /// hitbox history, the observers' broadcast and the soft-separation poses stay one per server tick: they record the
        /// state after the last input that ran in the tick (<see cref="OnPostTick"/>); the state between the two inputs is
        /// never drawn by any client, so it is never rewound to either.
        /// </summary>
        int IServerReplicateCatchUp.GetServerCatchUpReplicates(int queued)
        {
            if (!IsServerStarted || IsOwner || !Owner.IsValid || Owner.IsLocalClient)
            {
                return 0;
            }

            var extra = _catchUp.AfterConsume(queued, out var throttled);
            InputQueue.RecordCatchUp(extra, throttled);
            return extra;
        }

        /// <summary>
        /// Server: the soft-separation push for this tick, from the poses all players were recorded at after the
        /// previous tick (the same quantized feet the hitbox history and the observers get). Every player's push comes
        /// from that one snapshot, so the order in which the server simulates players does not matter.
        /// </summary>
        private Vector3 ServerSeparationPush()
        {
            if (!_hasRecordedPose || !(_settings.MaxPushSpeed > 0f) || !(_settings.PushRadius > 0f) || MapInfo.IsSafe(_recordedFeet))
            {
                return Vector3.zero; // nobody is shoved out of a safe zone
            }

            Neighbours.Clear();
            var radiusSquared = _settings.PushRadius * _settings.PushRadius;
            foreach (var other in SpawnedList)
            {
                if (other == this || !other._hasRecordedPose || other.IsDeadView)
                {
                    continue; // a dead body pushes nobody
                }

                var dx = other._recordedFeet.x - _recordedFeet.x;
                var dz = other._recordedFeet.z - _recordedFeet.z;
                if (dx * dx + dz * dz < radiusSquared)
                {
                    Neighbours.Add(new SoftSeparationNeighbour(other.ObjectId, other._recordedFeet));
                }
            }

            // Ascending ids, so the sum does not depend on the spawn order either.
            if (Neighbours.Count > 1)
            {
                Neighbours.Sort(NeighbourById.Instance);
            }

            return SoftSeparation.Compute(_recordedFeet, ObjectId, Neighbours, _settings);
        }

        private sealed class NeighbourById : IComparer<SoftSeparationNeighbour>
        {
            public static readonly NeighbourById Instance = new NeighbourById();
            public int Compare(SoftSeparationNeighbour a, SoftSeparationNeighbour b) => a.Id.CompareTo(b.Id);
        }

        [Reconcile]
        private void Reconcile(ReconcileData data, Channel channel = Channel.Unreliable)
        {
            var reconciled = data.State;
            if (data.Corrupt)
            {
                // Cannot happen between matching builds (the codec only rejects what its writer never writes). FishNet
                // replays every input after this tick next, from whatever this leaves: reset to the owner's own predicted
                // state of the tick, so the replays reproduce the present instead of applying those inputs twice.
                if (CorruptReconciles++ == 0)
                {
                    Debug.LogError("[Net] a reconcile did not decode (MotorStateCodec) and was replaced by the owner's own " +
                                   "prediction; are server and client the same build?");
                }

                var slot = (int)(data.GetTick() % PredictedStateCapacity);
                if (_predictedTicks[slot] != data.GetTick() || data.GetTick() == 0u)
                {
                    return; // not kept (cannot happen within FishNet's replay window): keep the present state
                }

                reconciled = _predictedStates[slot];
            }
            else if (_predictionStats != null && data.GetTick() != 0u)
            {
                // ADR 005 round 1: compare the owner's predicted weapon state of this tick with the server's, field by field.
                var kept = (int)(data.GetTick() % PredictedStateCapacity);
                if (_predictedTicks[kept] == data.GetTick())
                {
                    var predicted = _predictedStates[kept];
                    _predictionStats.Weapon.Compare(predicted.Armed, predicted.Weapon, reconciled.Armed, reconciled.Weapon,
                        IsDeadView);
                    if (_changeWatch != null)
                    {
                        WatchChanges(data.GetTick(), predicted, reconciled);
                    }
                }
            }

            // The replays that follow start from the server's holstered magazines and reserves after this tick (the spawn
            // loadout plus every WeaponInventory message up to it; review det-2), not from the owner's own prediction.
            if (!IsServerStarted)
            {
                _ammoHistory.Restore(data.GetTick(), ref _loadout);
            }

            _state = reconciled;

            // The replays that follow start from this state: the controller must have its posture's capsule.
            var shape = _settings.Capsule(_state.Posture);
            _body.SetShape(shape.Height, shape.Radius);
            _body.Teleport(_state.Position);
            transform.rotation = Quaternion.Euler(0f, _state.Yaw, 0f);
        }
    }
}
