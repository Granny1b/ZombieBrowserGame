using FishNet.Connection;
using FishNet.Object;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>
    /// Debug hitscan for the lag-compensation test (ADR 001 M6). The owner sends a <see cref="FireRequest"/>
    /// (origin, direction, and the exact view time other players were drawn at: <see cref="FishNetRemoteView.Current"/>,
    /// tick + alpha) plus, for the log only, what it believes it hit (<see cref="FireClaim"/>: a raycast against the
    /// hitboxes of the other players at exactly the interpolated poses it draws). The server hands both to
    /// <see cref="NetServices.HitValidation"/>, which rewinds to the same interpolation, raycasts, restores and logs
    /// client vs server.
    /// Players aim with the camera centre; bots aim at the nearest player they see, with a little spread.
    /// The server pings the owner every <see cref="PingIntervalTicks"/> ticks to measure its round trip
    /// (<see cref="RoundTripEstimate"/>), which bounds how old a view time it may claim.
    /// </summary>
    [RequireComponent(typeof(FishNetPredictedMotor))]
    public sealed class FishNetDebugFire : NetworkBehaviour, IHitTargetFilter
    {
        [Tooltip("Bots: random aim error, degrees (each axis), so some shots miss.")]
        [SerializeField] private float _botSpreadDegrees = 0.5f;

        private FishNetPredictedMotor _motor;
        private System.Random _random;
        private uint _lastServerFireTick;
        private bool _warnedNoValidation;

        /// <summary>Server: the owner's round trip, ticks, from pings (bounds the rewind of its shots).</summary>
        private readonly RoundTripEstimate _roundTrip = new RoundTripEstimate();
        private bool _pinging;
        private bool _firstPingSent;

        // Host, owner: the newest tick simulated when the last frame was rendered (what other players were drawn at).
        private uint _hostDrawnTick;
        private bool _hasHostDrawnTick;

        /// <summary>Server: ping the owner every this many ticks (0.5 s at 30 Hz).</summary>
        public const uint PingIntervalTicks = 15;

        /// <summary>Owner: shots sent, and how many of them the client saw as hits.</summary>
        public int ShotsFired { get; private set; }

        public int ClaimedHits { get; private set; }

        private void Awake() => _motor = GetComponent<FishNetPredictedMotor>();

        public override void OnStartServer()
        {
            _roundTrip.Reset();
            _firstPingSent = false;
            _lastServerFireTick = 0;
            TimeManager.OnTick += ServerPing;
            _pinging = true;
            // JIT the target filter (and the send log it reads) now, not inside the first timed rewind.
            _ = ((IHitTargetFilter)this).CanHit(ObjectId, default);
        }

        public override void OnStopServer()
        {
            if (_pinging && TimeManager != null)
            {
                TimeManager.OnTick -= ServerPing;
            }

            _pinging = false;
        }

        /// <summary>
        /// The server's estimate of the owner's round trip, ticks: 0 for a host's own player,
        /// <see cref="RoundTripEstimate.NotMeasured"/> before the first pong (the window is then the cap).
        /// </summary>
        public double RoundTripTicks => Owner.IsValid && !Owner.IsLocalClient ? _roundTrip.TicksOrNotMeasured : 0d;

        private void ServerPing()
        {
            var tick = TimeManager.Tick;
            if (!IsSpawned || !Owner.IsActive || Owner.IsLocalClient)
            {
                return;
            }

            // The first ping goes out on the first tick after the spawn (the spawn message is already on its way), not
            // at the next interval: until its pong the window is the cap.
            if (tick % PingIntervalTicks != 0u && _firstPingSent)
            {
                return;
            }

            _firstPingSent = true;
            _roundTrip.OnPingSent(tick);
            PingTargetRpc(Owner, tick);
        }

        /// <summary>Owner: echo the ping at once (reliable, like the pong).</summary>
        [TargetRpc]
        private void PingTargetRpc(NetworkConnection target, uint serverTick) => PongServerRpc(serverTick);

        [ServerRpc]
        private void PongServerRpc(uint serverTick) => _roundTrip.OnPong(serverTick, TimeManager.Tick);

        /// <summary>Owner, once per tick with Fire pressed (called by the motor before it simulates the tick).</summary>
        public void Fire(PlayerInput input)
        {
            if (!IsOwner)
            {
                return;
            }

            var origin = HitboxLayout.Eye(_motor.State.Position, _motor.State.Posture);
            var direction = Aim(origin, input.Yaw);
            var claim = ClaimHit(origin, direction);
            var view = CurrentViewTime();
            var request = new FireRequest { Origin = origin, Direction = direction, Tick = view.Tick, Alpha = view.Alpha };

            ShotsFired++;
            if (claim.IsHit)
            {
                ClaimedHits++;
            }

            FireServerRpc(request, claim);
        }

        [ServerRpc]
        private void FireServerRpc(FireRequest request, FireClaim claim)
        {
            var service = NetServices.HitValidation;
            if (service == null)
            {
                if (!_warnedNoValidation)
                {
                    Debug.LogWarning("[Fire] no hit validation service in this build; debug fire ignored.");
                    _warnedNoValidation = true;
                }

                return;
            }

            var tick = TimeManager.Tick;
            if (tick == _lastServerFireTick)
            {
                return; // at most one shot per player and tick
            }

            _lastServerFireTick = tick;
            service.ValidateFire(ObjectId, OwnerId, _motor.State.Position, new NetTick(tick), RoundTripTicks, request,
                claim, this);
        }

        /// <summary>
        /// Server: a shot can only hit a player at a view time whose states the shooter's client was sent, i.e. where it
        /// could have drawn it (<see cref="FishNetPredictedMotor.SentStates"/>). Not the observer set when the shot
        /// arrives: interest may have changed since the view time (up to 14 ticks ago). Called for each recorded
        /// player during the rewound raycast, with the rewound view time.
        /// </summary>
        bool IHitTargetFilter.CanHit(int entityId, ViewTime view)
        {
            if (!Owner.IsValid)
            {
                return true;
            }

            if (!FishNetPredictedMotor.TryGetSpawned(entityId, out var target))
            {
                return false;
            }

            // A host's own client is sent no states: it shows the live server state of the players it observes.
            return Owner.IsLocalClient
                ? target.Observers.Contains(Owner)
                : target.SentStates.WasSent(Owner.ClientId, view);
        }

        /// <summary>Host, owner: remember which tick the other players are drawn at in the frame about to render.</summary>
        private void LateUpdate()
        {
            if (!IsOwner || !IsServerStarted)
            {
                return;
            }

            // Ticks run in Update; Tick is incremented after each tick's post-tick, so the newest simulated (and
            // recorded) tick is Tick - 1. Other players render at the state recorded after it.
            var tick = TimeManager.Tick;
            _hostDrawnTick = tick > 0u ? tick - 1u : 0u;
            _hasHostDrawnTick = true;
        }

        /// <summary>
        /// The view time other players are drawn at right now. Fire runs in the owner's tick, before this frame's
        /// LateUpdate, so the remote players still stand where the last frame drew them, at this view time.
        /// </summary>
        private ViewTime CurrentViewTime()
        {
            if (IsServerStarted)
            {
                // Host: other players are drawn at the state recorded after the newest tick simulated before the last
                // render (not Tick - 1 now: a frame that runs two ticks has not drawn the first one's state yet).
                if (_hasHostDrawnTick)
                {
                    return new ViewTime(_hostDrawnTick, 0f);
                }

                var tick = TimeManager.Tick;
                return new ViewTime(tick > 1u ? tick - 2u : 0u, 0f);
            }

            if (FishNetRemoteView.Clock.IsRunning && FishNetPredictedMotor.AnyDrawnRemotePlayer)
            {
                return FishNetRemoteView.Current;
            }

            // No other player is drawn (nothing to hit, and the view clock stands still without their states; a player
            // spawned this frame is not drawn yet and the clock is still where it stopped). A recent tick keeps the
            // request inside the server's window, but it must be before the earliest state of every hidden player:
            // the server lets a shot hit a player from the earliest state this client acknowledged on, and this client
            // has not drawn any of them. Players without a stored state were not acknowledged, so they cannot be hit, and
            // for despawned players the client reported that it stopped drawing them (PlayerStatesStopBroadcast, sent
            // before this shot on the same reliable channel), so the server no longer counts their acknowledged states.
            var newest = TimeManager.LastPacketTick.LastRemoteTick;
            var delay = (uint)NetworkTimings.InterpolationDelayTicks;
            var view = newest > delay ? newest - delay : 0u;
            foreach (var other in FishNetPredictedMotor.Spawned)
            {
                if (other.TryGetEarliestStateTick(out var earliest) && view >= earliest)
                {
                    view = earliest > 0u ? earliest - 1u : 0u;
                }
            }

            return new ViewTime(view, 0f);
        }

        private Vector3 Aim(Vector3 origin, float yaw)
        {
            var launch = NetServices.Launch;
            if (launch != null && launch.Mode == LaunchMode.Bot)
            {
                var target = NearestOtherPlayer(origin);
                var direction = target != null
                    ? (HitboxLayout.TorsoCentre(target.VisualPose) - origin).normalized // the drawn posture's torso
                    : Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
                var spread = Quaternion.Euler(Spread(), Spread(), 0f);
                return (spread * direction).normalized;
            }

            // Third-person: shoot from the eye towards what the screen centre looks at.
            var camera = Camera.main;
            if (camera != null)
            {
                var aimPoint = camera.transform.position + camera.transform.forward * FireRequest.DebugRange;
                return (aimPoint - origin).normalized;
            }

            return Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
        }

        private float Spread()
        {
            _random ??= new System.Random(OwnerId * 104729 + 3); // per bot, repeatable
            return (float)(_random.NextDouble() * 2.0 - 1.0) * _botSpreadDegrees;
        }

        private FishNetPredictedMotor NearestOtherPlayer(Vector3 origin)
        {
            FishNetPredictedMotor nearest = null;
            var best = NetInterest.PlayerViewDistance * NetInterest.PlayerViewDistance;
            foreach (var other in FishNetPredictedMotor.Spawned)
            {
                if (other == _motor || !other.IsDrawn)
                {
                    continue;
                }

                var distance = (other.VisualPosition - origin).sqrMagnitude;
                if (distance < best)
                {
                    best = distance;
                    nearest = other;
                }
            }

            return nearest;
        }

        /// <summary>
        /// What this client sees: the hitboxes of the other players where they are drawn. For remote players that is
        /// the interpolated server state at the reported view time, i.e. exactly the pose the server rewinds to.
        /// </summary>
        private FireClaim ClaimHit(Vector3 origin, Vector3 direction)
        {
            var claim = FireClaim.Miss;
            var nearest = FireRequest.DebugRange;
            foreach (var other in FishNetPredictedMotor.Spawned)
            {
                if (other == _motor || !other.IsDrawn) // hidden: the view is before its first state
                {
                    continue;
                }

                var pose = other.VisualPose;
                if (HitboxLayout.Raycast(pose, origin, direction, nearest, out var region, out var distance))
                {
                    nearest = distance;
                    claim = new FireClaim { TargetId = other.ObjectId, Region = region, Distance = distance, TargetPose = pose };
                }
            }

            return claim;
        }
    }
}
