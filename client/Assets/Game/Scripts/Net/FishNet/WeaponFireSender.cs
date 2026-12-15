using FishNet.Object;
using Game.Net.Combat;
using Game.Player;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>
    /// Sends a player's shots to the server (the request side of the Phase 2 debug fire, split in ADR 005 round 1;
    /// ADR 001 M6, ADR 003 D5). The owner sends one request for every tick whose first prediction produced a shot in its
    /// weapon step (ADR 005 W2, W12; never in a replay). It resolves its aim after it simulated that tick: the camera
    /// picks the aim point (<see cref="AimResolver"/>: the camera ray from the eye's depth on, against the level and the
    /// drawn hitboxes of the other players), the shot goes from the predicted eye (feet + the posture's eye height) to it
    /// and stops at the first level surface. It sends a slim <see cref="FireRequest"/> (12 B <see cref="FireRequestWire"/>:
    /// direction, the input tick of the shot, the shot kind and the exact view time other players were drawn at,
    /// <see cref="NetRoundTrip.CurrentViewTime"/>, quantized as the server will see them). With the
    /// debug claim flag (<see cref="LaunchOptions.SendsFireClaims"/>: editor, development builds and bots by default) it
    /// also sends, for the server's log and client-vs-server totals only, what it believes it hit and where it started
    /// the shot (<see cref="FireClaim"/>). A tracer from a visual muzzle shows the shot (client only, <see cref="TracerPool"/>).
    /// The server hands the request to <see cref="NetServices.HitValidation"/>, which waits until it has simulated that
    /// input tick, rebuilds the origin from its own state, checks the direction and the level, rewinds and decides.
    /// Players aim with the camera centre; bots through <see cref="BotAim"/>.
    /// </summary>
    [RequireComponent(typeof(FishNetPredictedMotor), typeof(NetRoundTrip))]
    public sealed class WeaponFireSender : NetworkBehaviour, IHitTargetFilter, IAimTargets, IAimProvider
    {
        private FishNetPredictedMotor _motor;
        private NetRoundTrip _roundTrip;
        private BotAim _botAim;
        private CharacterVisual _visual;
        private TracerPool _tracers;
        private bool _warnedNoValidation;
        private bool _serverTicking;
        private bool _sendClaims;

        /// <summary>Owner: shots sent, and how many of them the client saw as hits (counted with or without claims).</summary>
        public int ShotsFired { get; private set; }

        public int ClaimedHits { get; private set; }

        /// <summary>Owner: shots the client resolved as blocked by level geometry (the crosshair's blocked state).</summary>
        public int BlockedShots { get; private set; }

        /// <summary>Owner: whether shots carry the debug <see cref="FireClaim"/>.</summary>
        public bool SendsClaims => _sendClaims;

        private static ShotRules Rules => HitboxLayout.Active.Shots;

        private void Awake()
        {
            _motor = GetComponent<FishNetPredictedMotor>();
            _roundTrip = GetComponent<NetRoundTrip>();
            _botAim = GetComponent<BotAim>();
            _visual = GetComponentInChildren<CharacterVisual>(true);
            _tracers = GetComponentInChildren<TracerPool>(true);
        }

        public override void OnStartClient()
        {
            var launch = NetServices.Launch;
            _sendClaims = launch != null ? launch.SendsFireClaims(Debug.isDebugBuild) : Debug.isDebugBuild;
        }

        public override void OnStartServer()
        {
            TimeManager.OnTick += ServerTick;
            _serverTicking = true;
            // JIT the target filter (and the send log it reads) now, not inside the first timed rewind.
            _ = ((IHitTargetFilter)this).CanHit(ObjectId, default);
        }

        public override void OnStopServer()
        {
            if (_serverTicking && TimeManager != null)
            {
                TimeManager.OnTick -= ServerTick;
            }

            _serverTicking = false;
            NetServices.HitValidation?.ForgetShooter(ObjectId); // drops its shots still waiting for their input
        }

        /// <summary>Server, every tick: drop this player's shots that waited too long for their input tick.</summary>
        private void ServerTick() => NetServices.HitValidation?.UpdateShooter(ObjectId, TimeManager.Tick);

        /// <summary>
        /// Owner, before every tick is simulated: bots fill in their weapon byte (presses, reloads, slot switches) and
        /// turn their look to their target while the trigger is held (or drop the trigger, <see cref="BotAim.PrepareInput"/>);
        /// players' inputs pass unchanged.
        /// </summary>
        public PlayerInput PrepareInput(PlayerInput input) =>
            _botAim != null && BotAim.IsBot ? _botAim.PrepareInput(input) : input;

        /// <summary>
        /// Owner, right after the first prediction of a tick whose weapon step fired (<paramref name="inputTick"/> = the
        /// tick FishNet gave that replicate, the local tick): resolves the shot from the predicted state after it (the
        /// server uses its own state after the same input) and sends the request.
        /// </summary>
        public void Fire(uint inputTick, ShotKind kind)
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
            if (BotAim.IsBot)
            {
                direction = look;
                if (_botAim != null && !_botAim.TryAim(eye, look, out direction, out _))
                {
                    return; // skipped: the eye cannot see the target
                }

                range = LevelRange(eye, direction, rules.MaxRange);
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
                    range = LevelRange(eye, direction, rules.MaxRange);
                }
            }

            // Quantized first (octahedral direction, alpha in 1/256): the claim and tracer use the server's ray.
            var view = _roundTrip.CurrentViewTime();
            var request = FireRequestCodec.Quantize(new FireRequest
            {
                Direction = direction, InputTick = inputTick, Tick = view.Tick, Alpha = view.Alpha, Kind = kind,
            });
            direction = request.Direction;
            var claim = ClaimHit(eye, direction, range);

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
            var wire = FireRequestCodec.Pack(request);
            if (_sendClaims)
            {
                claim.ClientOrigin = eye;
                FireClaimServerRpc(wire, claim);
            }
            else
            {
                FireServerRpc(wire);
            }
        }

        private static float LevelRange(Vector3 eye, Vector3 direction, float maxRange) =>
            PhysicsLevelRaycaster.Instance.Raycast(eye, direction, maxRange, out var level) ? level : maxRange;

        /// <summary>Client only: a tracer from the visual muzzle to where the shot ends.</summary>
        private void ShowTracer(Vector3 eye, float yaw, Vector3 end)
        {
            var rig = _motor.Rig;
            if (_tracers == null || rig == null)
            {
                return;
            }

            var settings = rig.Settings;
            var muzzle = TracerPool.MuzzlePoint(_visual != null ? _visual.Animator : null, eye, yaw, rig.ShoulderLeft,
                settings.MuzzleFallbackOffset);
            _tracers.Show(muzzle, end, settings.TracerSeconds, settings.TracerWidth);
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

        /// <summary>The slim request (12 B, <see cref="FishNetFireSerializers"/>); unpacked against the arrival tick.</summary>
        [ServerRpc]
        private void FireServerRpc(FireRequestWire request) => Submit(request, default, false);

        /// <summary>The same request with the client's debug claim (log and client-vs-server totals only).</summary>
        [ServerRpc]
        private void FireClaimServerRpc(FireRequestWire request, FireClaim claim) => Submit(request, claim, true);

        private void Submit(in FireRequestWire wire, in FireClaim claim, bool hasClaim)
        {
            var request = FireRequestCodec.Unpack(wire, TimeManager.Tick);
            var service = NetServices.HitValidation;
            if (service == null)
            {
                if (!_warnedNoValidation)
                {
                    Debug.LogWarning("[Fire] no hit validation service in this build; shot ignored.");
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
                RoundTripTicks = _roundTrip.RoundTripTicks,
                Request = request,
                Claim = claim,
                HasClaim = hasClaim,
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
