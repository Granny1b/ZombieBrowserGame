using System.Collections.Generic;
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
    /// the same step with the received input and sends back the resulting state ([Reconcile]). When the client's
    /// prediction disagrees, FishNet resets it to the server state and replays the newer inputs.
    /// Other clients (spectators) run the forwarded inputs, and the "Graphics" child's NetworkTickSmoother
    /// interpolates the visuals between ticks.
    /// Also: the owner's Fire button triggers <see cref="FishNetDebugFire"/>; the server records each player's pose
    /// per tick for lag compensation (<see cref="NetServices.HitValidation"/>); the owning client measures how far
    /// each reconcile moved it (<see cref="INetStats.Prediction"/>).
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

        [SerializeField] private PlayerMotorSettings _settings = PlayerMotorSettings.Default;

        [Tooltip("Smoothed graphics child; the local follow camera tracks it.")]
        [SerializeField] private Transform _graphics;

        private static readonly List<FishNetPredictedMotor> SpawnedList = new List<FishNetPredictedMotor>();

        private CharacterControllerBody _body;
        private MotorState _state;
        private IPlayerInputSource _input;
        private ReplicateData _lastTickedInput;
        private bool _subscribed;
        private FishNetDebugFire _fire;

        // Prediction error measurement (owning client only).
        private PredictionErrorStats _predictionStats;
        private Vector3 _positionBeforeReconcile;

        /// <summary>Player motors spawned in this process (server: all; client: the ones it observes).</summary>
        public static IReadOnlyList<FishNetPredictedMotor> Spawned => SpawnedList;

        public MotorState State => _state;

        /// <summary>Where this player is drawn (the smoothed graphics), which is what a client aims at.</summary>
        public Vector3 VisualPosition => _graphics != null ? _graphics.position : transform.position;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => SpawnedList.Clear();

        private void Awake()
        {
            _body = new CharacterControllerBody(GetComponent<CharacterController>());
            _fire = GetComponent<FishNetDebugFire>();
        }

        public override void OnStartNetwork()
        {
            _state = new MotorState { Position = transform.position, Yaw = transform.eulerAngles.y };
            TimeManager.OnTick += OnTick;
            TimeManager.OnPostTick += OnPostTick;
            _subscribed = true;
            SpawnedList.Add(this);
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
        }

        public override void OnStartClient()
        {
            if (!IsOwner)
            {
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
                PlayerFollowCamera.Follow(_graphics != null ? _graphics : transform, sampler);
            }
        }

        public override void OnStopClient()
        {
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
            // Server and clients both build the reconcile: the server sends it, the client keeps it as a fallback.
            CreateReconcile();

            if (IsServerStarted)
            {
                NetServices.HitValidation?.RecordPose(new NetTick(TimeManager.Tick), ObjectId, _state.Position, _state.Yaw);
            }
        }

        // Reconcile resets the owner to the server state and replays its newer inputs; the distance between the
        // position before and after is the prediction error.
        private void OnPreReconcile(uint clientTick, uint serverTick) => _positionBeforeReconcile = transform.position;

        private void OnPostReconcile(uint clientTick, uint serverTick) =>
            _predictionStats?.Report(Vector3.Distance(_positionBeforeReconcile, transform.position));

        public override void CreateReconcile() => Reconcile(new ReconcileData(_state));

        [Replicate]
        private void Simulate(ReplicateData data, ReplicateState state = ReplicateState.Invalid, Channel channel = Channel.Unreliable)
        {
            var input = data.Input;
            var known = state.ContainsCreated(); // false: no input for this tick (not received yet, or lost)

            // Spectators: keep moving with the last known input for one tick past what we have received,
            // which hides most of the delay; anything further ahead stands still until real input arrives.
            if (!IsServerStarted && !IsOwner)
            {
                if (state.ContainsTicked())
                {
                    _lastTickedInput = data;
                }
                else if (state.IsFuture() && data.GetTick() - _lastTickedInput.GetTick() <= 1)
                {
                    input = _lastTickedInput.Input;
                    input.Buttons &= ~PlayerButtons.Jump; // do not guess one-shot actions
                    known = true;
                }
            }

            if (!known)
            {
                input = new PlayerInput { Yaw = _state.Yaw }; // stand still, keep facing
            }

            _state = PlayerMotorSimulation.Step(_state, input, (float)TimeManager.TickDelta, _settings, _body);
            transform.rotation = Quaternion.Euler(0f, _state.Yaw, 0f);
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
