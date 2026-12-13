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
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    public sealed class FishNetPredictedMotor : NetworkBehaviour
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

        /// <summary>Authoritative state for a tick. Wraps the library-free <see cref="MotorState"/>.</summary>
        public struct ReconcileData : IReconcileData
        {
            public MotorState State;
            private uint _tick;

            public ReconcileData(MotorState state)
            {
                State = state;
                _tick = 0;
            }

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
        private Vector3 _stepVelocity; // displacement of the newest simulated tick / tick time (owner, server): animation
        private bool _remoteAirborne; // remote views: last known airborne estimate (held while the estimate is Unknown)
        private IPlayerInputSource _input;
        private bool _subscribed;
        private FishNetDebugFire _fire;

        // Server: false until the first input of the (remote) owner has been simulated. See WaitsForOwnerInput.
        private bool _ownerInputStarted;
        private int _loggedCorrections;

        // Remote view (a client that neither owns this player nor runs the server).
        private bool _isRemoteView;
        private PoseBuffer _remoteStates;
        private Vector3 _drawnFeet;
        private bool _smootherStopped;
        private bool _drawn = true; // false while a remote player's view time is before its first received state
        private uint _earliestStateTick; // the earliest tick stored since this client spawned the player (acknowledged)
        private bool _hasEarliestState;
        private Renderer[] _renderers;

        // Host view (a host's client, for a player it does not own): drawn at the newest recorded server state.
        private bool _isHostView;
        private Vector3 _recordedFeet; // server: the feet recorded for lag compensation after the last tick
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
        /// Where this player is drawn, which is what a client aims at: for a remote player the interpolated server
        /// state at <see cref="FishNetRemoteView.Current"/> (exactly what the server rewinds to); on a host, for a player
        /// it does not own, the state recorded after the tick simulated before last frame's render;
        /// else the smoothed graphics.
        /// </summary>
        public Vector3 VisualPosition => _isRemoteView || _isHostView ? _drawnFeet
            : _graphics != null ? _graphics.position : transform.position;

        /// <summary>
        /// This player's state as the server sends it to other clients and records it for lag compensation: feet and
        /// yaw quantized (<see cref="PoseQuantization"/>), so both sides start from bit-identical states.
        /// </summary>
        public QuantizedPose QuantizedState => new QuantizedPose
        {
            ObjectId = ObjectId,
            Feet = PoseQuantization.ToGrid(_state.Position),
            Yaw = PoseQuantization.PackYaw(_state.Yaw),
        };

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
        }

        /// <summary>The motor settings this player simulates with (baked from its movement definition).</summary>
        public PlayerMotorSettings Settings => _settings;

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
            _state = new MotorState { Position = transform.position, Yaw = transform.eulerAngles.y };
            _stepVelocity = Vector3.zero;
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
                _drawnFeet = transform.position;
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
                    _recordedFeet = PoseQuantization.Quantize(_state.Position);
                    _drawnFeet = _recordedFeet;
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
                _input = new BotInputSource(seed: OwnerId * 7919 + 17, launch.Strafe, transform.eulerAngles.y,
                    _settings.SprintSpeed);
                Debug.Log($"[Bot] controlling player object {ObjectId} as client {OwnerId}{(launch.Strafe ? " (strafe)" : string.Empty)}");
                return;
            }

            var sampler = gameObject.AddComponent<PlayerInputSampler>();
            sampler.SetYaw(transform.eulerAngles.y);
            _input = sampler;
            if (!GameInfo.IsDedicatedServer)
            {
                // Stand for now; when posture is simulated (step S8), set the rig's EyeHeight from the predicted posture.
                ThirdPersonCameraRig.Follow(_graphics != null ? _graphics : transform, sampler,
                    HitboxLayout.Active.EyeHeight(Posture.Stand));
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
            if (input.Has(PlayerButtons.Fire) && _fire != null)
            {
                _fire.Fire(input); // a request to the server; never part of prediction replays
            }

            Simulate(new ReplicateData(input));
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
                var pose = QuantizedState;
                _recordedFeet = PoseQuantization.FromGrid(pose.Feet);
                _hasRecordedPose = true;
                NetServices.HitValidation?.RecordPose(new NetTick(TimeManager.Tick), ObjectId, _recordedFeet,
                    PoseQuantization.UnpackYaw(pose.Yaw));
            }
        }

        /// <summary>
        /// Client: the server state of <paramref name="tick"/> for this player arrived (<see cref="FishNetPlayerStates"/>).
        /// Returns false when this client does not draw the player from states (owner, host).
        /// <paramref name="earliest"/> is true when it is the earliest state stored since this client spawned the player
        /// (its first, or an older one that arrived late): the server must be told (<see cref="PlayerStatesAckBroadcast"/>).
        /// </summary>
        internal bool AddRemoteState(uint tick, Vector3 feet, float yaw, out bool earliest)
        {
            earliest = false;
            if (!_isRemoteView)
            {
                return false;
            }

            if (_remoteStates.Add(tick, feet, yaw) && (!_hasEarliestState || tick < _earliestStateTick))
            {
                _earliestStateTick = tick;
                _hasEarliestState = true;
                earliest = true;
            }

            return true;
        }

        private void LateUpdate()
        {
            PlaceView();
            DriveAnimation();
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

                _drawnFeet = _recordedFeet;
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
            if (_remoteStates.TrySample(view, out var feet, out var yaw, out _))
            {
                _drawnFeet = feet;
                transform.SetPositionAndRotation(feet, Quaternion.Euler(0f, yaw, 0f));
            }
        }

        /// <summary>
        /// Client visuals only (ADR 003, "Animation"): the Animator parameters from this player's state, never from root
        /// motion. Owner and host views: the simulated state (velocity of the newest tick's step, so reconcile
        /// corrections do not show; Grounded from <see cref="MotorState"/>). Remote views: the interpolated poses at the
        /// view time (velocity over the last tick, airborne estimated from the heights and held while the states it
        /// needs are missing). Smoothing is the driver's.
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
                        NetworkTimings.ServerTickRate, _settings.Gravity, _animation.Settings.RemoteFallingSpeed,
                        out var velocity, out var airborne))
                {
                    return;
                }

                // Unknown (states missing): keep the previous estimate, so a gap never lands a jump in mid-air.
                if (airborne != AirborneEstimate.Unknown)
                {
                    _remoteAirborne = airborne == AirborneEstimate.Airborne;
                }

                input = new CharacterAnimInput
                {
                    Velocity = velocity,
                    Yaw = transform.eulerAngles.y,
                    Grounded = !_remoteAirborne,
                };
            }
            else
            {
                input = new CharacterAnimInput
                {
                    Velocity = _stepVelocity,
                    Yaw = _state.Yaw,
                    Grounded = _state.Grounded,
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
            _remoteAirborne = false; // no estimate carried across a hidden spell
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
                    "nearest other player {5:0.00} m",
                    error, _predictionStats?.Reconciles ?? 0, clientTick, serverTick, TimeManager.LocalTick,
                    NearestOtherPlayerDistance()));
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

            Reconcile(new ReconcileData(_state));
        }

        [Replicate]
        private void Simulate(ReplicateData data, ReplicateState state = ReplicateState.Invalid, Channel channel = Channel.Unreliable)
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

            if (!known)
            {
                input = new PlayerInput { Yaw = _state.Yaw }; // stand still, keep facing
            }

            // Only the server pushes (ADR 004 step 1); the owner predicts without it and is corrected by the reconcile.
            var push = IsServerStarted ? ServerSeparationPush() : Vector3.zero;
            var dt = (float)TimeManager.TickDelta;
            var before = _state.Position;
            _state = PlayerMotorSimulation.Step(_state, input, dt, _settings, _body, push);
            _stepVelocity = dt > 0f ? (_state.Position - before) / dt : Vector3.zero; // visuals only (DriveAnimation)
            transform.rotation = Quaternion.Euler(0f, _state.Yaw, 0f);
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
            _state = data.State;
            _body.Teleport(_state.Position);
            transform.rotation = Quaternion.Euler(0f, _state.Yaw, 0f);
        }
    }
}
