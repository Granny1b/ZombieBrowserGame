using FishNet.Connection;
using FishNet.Object;
using Game.Player;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>
    /// Debug hitscan for the lag-compensation test (ADR 001 M6) with the step S10 aim model (ADR 003, D5). The owner
    /// resolves its aim after it simulated the tick with the Fire press: the camera picks the aim point
    /// (<see cref="AimResolver"/>: the camera ray from the eye's depth on, against the level and the drawn hitboxes of
    /// the other players), the shot goes from the predicted eye (feet + the posture's eye height) to it and stops at the
    /// first level surface. It sends a <see cref="FireRequest"/> (direction, the input tick of the Fire press, and the
    /// exact view time other players were drawn at: <see cref="FishNetRemoteView.Current"/>, tick + alpha) plus, for the
    /// log only, what it believes it hit (<see cref="FireClaim"/>: the same eye ray against exactly the interpolated
    /// poses it draws, up to the level). A short tracer from a visual muzzle shows the shot (client only). The server
    /// hands the request to <see cref="NetServices.HitValidation"/>, which waits until it has simulated that input tick,
    /// rebuilds the origin from its own state, checks the direction and the level, rewinds and logs client vs server.
    /// Players aim with the camera centre; bots turn their input's look to the torso of the nearest player they draw for
    /// the shot tick and fire only when their eye can see it.
    /// The server pings the owner every <see cref="PingIntervalTicks"/> ticks to measure its round trip
    /// (<see cref="RoundTripEstimate"/>), which bounds how old a view time it may claim.
    /// </summary>
    [RequireComponent(typeof(FishNetPredictedMotor))]
    public sealed class FishNetDebugFire : NetworkBehaviour, IHitTargetFilter, IAimTargets, IAimProvider
    {
        [Tooltip("Bots: random aim error, degrees (each axis), so some shots miss.")]
        [SerializeField] private float _botSpreadDegrees = 0.5f;

        private FishNetPredictedMotor _motor;
        private CharacterVisual _visual;
        private ShotTracer _tracer;
        private System.Random _random;
        private bool _warnedNoValidation;
        private bool _serverTicking;

        // Bot, owner: the player the shot of this tick aims at (chosen before the tick is simulated).
        private FishNetPredictedMotor _botTarget;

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

        /// <summary>Owner: shots the client resolved as blocked by level geometry (the crosshair's blocked state).</summary>
        public int BlockedShots { get; private set; }

        /// <summary>
        /// Bot: Fire presses it did not send a request for: sprinting (turning to the target would end the sprint), the
        /// target's pitch outside the posture's limits, or the eye's line to the target blocked by level geometry (an honest
        /// client does not shoot into a wall at a player behind it).
        /// </summary>
        public int BotShotsSkipped { get; private set; }

        private static bool IsBot => NetServices.Launch != null && NetServices.Launch.Mode == LaunchMode.Bot;

        private static ShotRules Rules => HitboxLayout.Active.Shots;

        private void Awake()
        {
            _motor = GetComponent<FishNetPredictedMotor>();
            _visual = GetComponentInChildren<CharacterVisual>(true);
            _tracer = GetComponentInChildren<ShotTracer>(true);
        }

        public override void OnStartServer()
        {
            _roundTrip.Reset();
            _firstPingSent = false;
            TimeManager.OnTick += ServerPing;
            _pinging = true;
            TimeManager.OnTick += ServerTick;
            _serverTicking = true;
            // JIT the target filter (and the send log it reads) now, not inside the first timed rewind.
            _ = ((IHitTargetFilter)this).CanHit(ObjectId, default);
        }

        public override void OnStopServer()
        {
            if (_pinging && TimeManager != null)
            {
                TimeManager.OnTick -= ServerPing;
            }

            if (_serverTicking && TimeManager != null)
            {
                TimeManager.OnTick -= ServerTick;
            }

            _pinging = false;
            _serverTicking = false;
            NetServices.HitValidation?.ForgetShooter(ObjectId); // drops its shots still waiting for their input
        }

        /// <summary>Server, every tick: drop this player's shots that waited too long for their input tick.</summary>
        private void ServerTick() => NetServices.HitValidation?.UpdateShooter(ObjectId, TimeManager.Tick);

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

        /// <summary>
        /// Owner, bots only, before the tick with Fire pressed is simulated: turns the input's look to the torso of the
        /// nearest drawn player (keeping the world direction of the move), so the server's direction check sees the look
        /// the shot needs. Drops the Fire press when the shot would not be honest or valid (see <see cref="BotShotsSkipped"/>).
        /// </summary>
        public PlayerInput PrepareShot(PlayerInput input)
        {
            _botTarget = null;
            if (!IsOwner || !IsBot || !input.Has(PlayerButtons.Fire))
            {
                return input;
            }

            var state = _motor.State;
            var eye = HitboxLayout.Eye(state.Position, state.Posture);
            var target = NearestOtherPlayer(eye);
            if (target == null)
            {
                return input; // nothing drawn: fires along its look
            }

            AimMath.YawPitch(HitboxLayout.TorsoCentre(target.VisualPose) - eye, out var yaw, out var pitch);
            var limits = _motor.Settings.Pitch(state.Posture);
            // Not while vaulting (no shot in a vault tick, step S12), nor with Jump pressed (turning the look would turn
            // a vault probe away from the obstacle the bot runs at).
            if (input.Has(PlayerButtons.Sprint) || input.Has(PlayerButtons.Jump) || state.VaultTicksLeft > 0 ||
                !Mathf.Approximately(limits.Clamp(pitch), pitch))
            {
                BotShotsSkipped++;
                input.Buttons &= ~PlayerButtons.Fire;
                return input;
            }

            // Same world move direction under the new facing.
            var move = Quaternion.Euler(0f, input.Yaw - yaw, 0f) * new Vector3(input.Move.x, 0f, input.Move.y);
            input.Move = new Vector2(move.x, move.z);
            input.Yaw = yaw;
            input.Pitch = pitch;
            _botTarget = target;
            return input;
        }

        /// <summary>
        /// Owner, right after the tick with Fire pressed was simulated (<paramref name="inputTick"/> = the tick FishNet
        /// gave that replicate, the local tick): resolves the shot from the predicted state after it (the server uses its
        /// own state after the same input) and sends the request.
        /// </summary>
        public void Fire(uint inputTick)
        {
            if (!IsOwner)
            {
                return;
            }

            var state = _motor.State;
            var eye = HitboxLayout.Eye(state.Position, state.Posture);
            var look = AimMath.Forward(state.Yaw, state.Pitch);
            var rules = Rules;
            Vector3 direction;
            float range;
            var blocked = false;
            if (IsBot)
            {
                var target = _botTarget;
                _botTarget = null;
                if (target != null && target.IsDrawn)
                {
                    var torso = HitboxLayout.TorsoCentre(target.VisualPose);
                    var toTarget = torso - eye;
                    if (PhysicsLevelRaycaster.Instance.Raycast(eye, toTarget.normalized, toTarget.magnitude, out _))
                    {
                        BotShotsSkipped++; // its eye cannot see the target: an honest client does not shoot
                        return;
                    }

                    direction = (Quaternion.Euler(Spread(), Spread(), 0f) * toTarget).normalized;
                }
                else
                {
                    direction = look;
                }

                range = PhysicsLevelRaycaster.Instance.Raycast(eye, direction, rules.MaxRange, out var level)
                    ? level
                    : rules.MaxRange;
            }
            else
            {
                // The camera ray of the frame the player saw (the rig placed it last LateUpdate with the look this input
                // carries), re-based on this eye in TryResolveAim.
                var rig = _motor.Rig;
                var camera = Camera.main;
                var hasCamera = rig != null && rig.HasPose || camera != null;
                var cameraPosition = rig != null && rig.HasPose ? rig.Pose.Position
                    : camera != null ? camera.transform.position : eye;
                if (hasCamera && TryResolveAim(cameraPosition, look, out var aim))
                {
                    direction = aim.Direction;
                    range = aim.ShotRange;
                    blocked = aim.Blocked;
                }
                else
                {
                    direction = look;
                    range = PhysicsLevelRaycaster.Instance.Raycast(eye, direction, rules.MaxRange, out var level)
                        ? level
                        : rules.MaxRange;
                }
            }

            var claim = ClaimHit(eye, direction, range);
            var view = CurrentViewTime();
            var request = new FireRequest
            {
                Origin = eye, Direction = direction, InputTick = inputTick, Tick = view.Tick, Alpha = view.Alpha,
            };

            ShotsFired++;
            if (claim.IsHit)
            {
                ClaimedHits++;
            }

            if (blocked)
            {
                BlockedShots++;
            }

            ShowTracer(eye, state.Yaw, eye + direction * (claim.IsHit ? claim.Distance : range));
            FireServerRpc(request, claim);
        }

        /// <summary>Client only: the debug tracer from the visual muzzle to where the shot ends.</summary>
        private void ShowTracer(Vector3 eye, float yaw, Vector3 end)
        {
            var rig = _motor.Rig;
            if (_tracer == null || rig == null)
            {
                return;
            }

            var settings = rig.Settings;
            var muzzle = ShotTracer.MuzzlePoint(_visual != null ? _visual.Animator : null, eye, yaw, rig.ShoulderLeft,
                settings.MuzzleFallbackOffset);
            _tracer.Show(muzzle, end, settings.TracerSeconds, settings.TracerWidth);
        }

        /// <summary>
        /// Owner: where a shot taken now would go, for a camera at <paramref name="cameraPosition"/> (the rig's last pose)
        /// looking along <paramref name="cameraForward"/>: from the predicted eye to the aim point the camera ray finds.
        /// The camera ray is first re-based on the predicted eye (<see cref="AimResolver.RebaseCamera"/>, by the rig's
        /// pivot), so the pivot's lag (graphics smoothing, the eased eye height after a crouch) never puts it further from
        /// the eye than the shoulder offset the server's parallax radius covers. The crosshair state (per frame) and the
        /// shot use the same re-based ray.
        /// </summary>
        public bool TryResolveAim(Vector3 cameraPosition, Vector3 cameraForward, out AimResolution aim)
        {
            if (_motor == null)
            {
                aim = default;
                return false;
            }

            var state = _motor.State;
            var rig = _motor.Rig;
            var eye = HitboxLayout.Eye(state.Position, state.Posture);
            if (rig != null && rig.HasPose)
            {
                cameraPosition = AimResolver.RebaseCamera(cameraPosition, rig.Pose.Pivot, eye);
            }

            var margin = rig != null ? rig.Settings.BlockedMargin : ThirdPersonCameraSettings.Default.BlockedMargin;
            aim = AimResolver.Resolve(cameraPosition, cameraForward, eye, Rules.MaxRange, margin,
                PhysicsLevelRaycaster.Instance, this);
            return true;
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

            // The client's tick when it sent this request (the packet's tick): no input after it can exist yet. A host's
            // own client shares the server's clock.
            var senderTick = Owner.IsLocalClient ? TimeManager.LocalTick : TimeManager.LastPacketTick.LastRemoteTick;
            service.SubmitFire(new FireSubmission
            {
                ShooterId = ObjectId,
                ShooterClientId = OwnerId,
                ArrivalTick = TimeManager.Tick,
                SenderTick = senderTick,
                RoundTripTicks = RoundTripTicks,
                Request = request,
                Claim = claim,
                Targets = this,
            }, out _);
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
        /// the interpolated server state at the reported view time, i.e. exactly the pose the server rewinds to. The
        /// ray stops at <paramref name="range"/> (the first level surface), as the server's does.
        /// </summary>
        private FireClaim ClaimHit(Vector3 origin, Vector3 direction, float range)
        {
            var nearest = NearestDrawnHit(origin, direction, range, out var region, out var distance);
            return nearest != null
                ? new FireClaim { TargetId = nearest.ObjectId, Region = region, Distance = distance, TargetPose = nearest.VisualPose }
                : FireClaim.Miss;
        }

        /// <summary>The drawn hitboxes of the other players (the aim point's player candidates).</summary>
        bool IAimTargets.Raycast(Vector3 origin, Vector3 direction, float maxDistance, out HitboxHit hit)
        {
            var nearest = NearestDrawnHit(origin, direction, maxDistance, out var region, out var distance);
            hit = nearest != null
                ? new HitboxHit { EntityId = nearest.ObjectId, Region = region, Distance = distance }
                : HitboxHit.Miss;
            return nearest != null;
        }

        private FishNetPredictedMotor NearestDrawnHit(Vector3 origin, Vector3 direction, float maxDistance,
            out HitboxRegion region, out float distance)
        {
            FishNetPredictedMotor nearest = null;
            region = HitboxRegion.None;
            distance = maxDistance;
            foreach (var other in FishNetPredictedMotor.Spawned)
            {
                if (other == _motor || !other.IsDrawn) // hidden: the view is before its first state
                {
                    continue;
                }

                if (HitboxLayout.Raycast(other.VisualPose, origin, direction, distance, out var r, out var d))
                {
                    nearest = other;
                    region = r;
                    distance = d;
                }
            }

            return nearest;
        }
    }
}
