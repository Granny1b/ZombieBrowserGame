using System.Collections.Generic;
using FishNet.Component.Transforming.Beta;
using FishNet.Object;
using FishNet.Object.Prediction;
using FishNet.Transporting;
using Game.Core;
using Game.Player;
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
    /// Also: the owner's Fire button triggers <see cref="FishNetDebugFire"/>; the server records each player's pose
    /// per tick for lag compensation (<see cref="NetServices.HitValidation"/>); the owning client measures how far
    /// each reconcile moved it (<see cref="INetStats.Prediction"/>).
    /// Players do not collide with each other (Player x Player is off in the layer matrix); the server pushes
    /// overlapping players apart instead (<see cref="SoftSeparation"/>, ADR 004), from the poses every player had at the
    /// start of the tick. The owner does not predict that push.
    /// A tick whose input did not reach the server in time is simulated with the player's last known input without its
    /// edge buttons (ADR 003, D8; <c>-inputFallback stand</c> restores the Phase 1 "stand still", <c>hold</c> skips the
    /// step), for at most <see cref="PlayerMotorSettings.InputRepeatTicks"/> ticks in a row; then the player stops.
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    public sealed class FishNetPredictedMotor : NetworkBehaviour, IPlayerMotorView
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
        /// the ground, 37 in the air, 66-70 during a vault, instead of 69 B auto-serialized before the vault rise).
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

        [Tooltip("Writes the Animator parameters from this player's state every frame (on the graphics child). Optional.")]
        [SerializeField] private PlayerAnimationDriver _animation;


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
        private FishNetDebugFire _fire;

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
        public QuantizedPose QuantizedState => PoseQuantization.Quantize(ObjectId, _state);

        /// <summary>
        /// Client: the earliest server tick it stored a state of this remote player for since spawning it (and
        /// acknowledged to the server). The server lets this client's shots hit the player only from there on.
        /// </summary>
        public bool TryGetEarliestStateTick(out uint tick)
        {
            tick = _earliestStateTick;
            return _isRemoteView && _hasEarliestState;
        }

        /// <summary>True on a client that draws this player from received server states (not owner, not host).</summary>
        public bool IsRemoteView => _isRemoteView;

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
            CorruptReconciles = 0;
            _serializerChecked = false;
        }

        /// <summary>The motor settings this player simulates with (baked from its movement definition).</summary>
        public PlayerMotorSettings Settings => _settings;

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
            _fire = GetComponent<FishNetDebugFire>();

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
            // Server and owner start from the same state (full stamina, at rest).
            _state = PlayerMotorSimulation.Spawn(transform.position, transform.eulerAngles.y, _settings);
            _lastKnownInput = new PlayerInput { Yaw = _state.Yaw };
            _missedInputTicks = 0;
            _ownerInputStarted = false;
            _hasRecordedPose = false;
            _loggedCorrections = 0;
            _sentStates.Clear();
            TimeManager.OnTick += OnTick;
            TimeManager.OnPostTick += OnPostTick;
            _subscribed = true;
            SpawnedList.Add(this);
            SpawnedById[ObjectId] = this;
        }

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
                _input = new BotInputSource(seed: OwnerId * 7919 + 17, launch.Strafe, transform.eulerAngles.y, route, vaultRoute);
                Debug.Log($"[Bot] controlling player object {ObjectId} as client {OwnerId}" +
                          $"{(launch.Strafe ? " (strafe)" : string.Empty)}{(route != null ? $" (route {BotRoute.CrouchTunnelName}, {route.Points.Length} points)" : string.Empty)}" +
                          $"{(vaultRoute != null ? $" (route {BotRoute.VaultLaneName}, {vaultRoute.Points.Length} points)" : string.Empty)}");
                return;
            }

            var sampler = gameObject.AddComponent<PlayerInputSampler>();
            sampler.SetYaw(transform.eulerAngles.y);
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
            if (!IsOwner || _input == null)
            {
                Simulate(default);
                return;
            }

            var input = _input.Sample(_state.Position, (float)TimeManager.TickDelta);
            var fire = input.Has(PlayerButtons.Fire) && _fire != null;
            if (fire)
            {
                input = _fire.PrepareShot(input); // bots turn their look to the target (or drop the press)
            }

            var before = _state;
            Simulate(new ReplicateData(input));
            if (before.VaultTicksLeft == 0 && _state.VaultTicksLeft > 0)
            {
                OwnerVaults++;
            }

            // After the step: the shot starts at the eye of the state after this input, as the server rebuilds it from
            // its own state after the same input tick. FishNet gave this replicate the local tick (ADR 003, D5). A
            // request to the server; never part of prediction replays. No shot in a vault tick (step S12): the server
            // records such an input as not fired.
            if (fire && input.Has(PlayerButtons.Fire) && !PlayerMotorSimulation.IsVaultTick(before, _state))
            {
                _fire.Fire(TimeManager.LocalTick);
            }

            // The crouch toggle follows a stand-up the simulation did for a Jump or Sprint (never a refused one).
            if (_sampler != null)
            {
                _sampler.FollowSimulatedPosture(_state.Posture);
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
                NetServices.HitValidation?.RecordPose(new NetTick(tick), _recordedPose);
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
            ShowPlaceholderPosture();
            DriveAnimation();
            if (_rig != null)
            {
                // The predicted posture's values; the rig smooths the eye height (EyeHeightSmoothTime).
                _rig.EyeHeight = HitboxLayout.Active.EyeHeight(_state.Posture);
                _rig.PitchLimits = _settings.Pitch(_state.Posture);
            }
        }

        private void PlaceView()
        {
            if (_isHostView)
            {
                // Host: the graphics sit on the root at the newest server state, and that state is what a shot is
                // claimed against and rewound to (FishNetDebugFire reports the tick simulated before this render).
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
                    AimPitch = -(_sampler != null ? _sampler.Pitch : _state.Pitch),
                    Vaulting = _state.VaultTicksLeft > 0,
                };
            }

            _animation.Drive(input, Time.deltaTime);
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
            if (WaitsForOwnerInput)
            {
                return;
            }

            if (IsServerStarted)
            {
                var size = MotorStateCodec.Size(_state);
                ServerReconciles++;
                ServerReconcileBytes += size;
                ServerReconcileMaxBytes = Mathf.Max(ServerReconcileMaxBytes, size);
                if (_state.VaultTicksLeft > 0)
                {
                    ServerReconcileVaultBlocks++;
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
            SimulateStep(data, state);
            if (IsOwner && data.GetTick() != 0u)
            {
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

                var mode = NetServices.Launch?.InputFallback ?? LostInputFallback.Repeat;
                if (PlayerMotorSimulation.HoldsState(mode, _missedInputTicks, _settings))
                {
                    return; // the state stays as it was (no move, no gravity): a late input then catches up exactly
                }

                input = PlayerMotorSimulation.FallbackInput(_lastKnownInput, _state, mode, _missedInputTicks, _settings);
            }

            // Only the server pushes (ADR 004 step 1); the owner predicts without it and is corrected by the reconcile.
            // A vaulting player is not pushed (the vault teleports along its arc, no Move), but still pushes others.
            var push = IsServerStarted ? ServerSeparationPush() : Vector3.zero;
            var before = _state;
            _state = PlayerMotorSimulation.Step(_state, input, (float)TimeManager.TickDelta, _settings, _body, push);
            transform.rotation = Quaternion.Euler(0f, _state.Yaw, 0f);

            if (known && IsServerStarted)
            {
                // ADR 003, D5: a shot names the input tick of its Fire press; it starts at the eye of this state and must
                // point roughly where this input looked (the state's yaw/pitch are the sanitized input's). Only inputs
                // that came from the client: a fallback tick (D8) never fires. data.GetTick() is the owner's tick of
                // this input (FishNet numbers a client's replicates by its local tick; a host's own by the local tick).
                NetServices.HitValidation?.RecordShooterInput(ObjectId, new ShooterSnapshot
                {
                    InputTick = data.GetTick(),
                    ServerTick = TimeManager.Tick,
                    Feet = _state.Position,
                    Posture = _state.Posture,
                    Yaw = _state.Yaw,
                    Pitch = _state.Pitch,
                    // A vault tick never fires (step S12; the owner drops the press too): the facing is locked to the vault.
                    Fire = input.Has(PlayerButtons.Fire) && !PlayerMotorSimulation.IsVaultTick(before, _state),
                });
            }
        }

        /// <summary>
        /// Server: the soft-separation push for this tick, from the poses all players were recorded at after the
        /// previous tick (the same quantized feet the hitbox history and the observers get). Every player's push comes
        /// from that one snapshot, so the order in which the server simulates players does not matter.
        /// </summary>
        private Vector3 ServerSeparationPush()
        {
            if (!_hasRecordedPose || !(_settings.MaxPushSpeed > 0f) || !(_settings.PushRadius > 0f))
            {
                return Vector3.zero;
            }

            Neighbours.Clear();
            var radiusSquared = _settings.PushRadius * _settings.PushRadius;
            foreach (var other in SpawnedList)
            {
                if (other == this || !other._hasRecordedPose)
                {
                    continue;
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

            _state = reconciled;

            // The replays that follow start from this state: the controller must have its posture's capsule.
            var shape = _settings.Capsule(_state.Posture);
            _body.SetShape(shape.Height, shape.Radius);
            _body.Teleport(_state.Position);
            transform.rotation = Quaternion.Euler(0f, _state.Yaw, 0f);
        }
    }
}
