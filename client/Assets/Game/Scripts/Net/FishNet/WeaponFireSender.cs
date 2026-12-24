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
    /// Players aim with the camera centre; bots through <see cref="BotAim"/>. The owner also shows its own muzzle flash,
    /// impact and (projectile weapons) visual bullet at once (<see cref="ShotFx"/>; ADR 005 W12). Dead players (ADR 005
    /// W10) are never claimed hit, aimed at, or hit on the server at a view time after their death tick.
    /// </summary>
    [RequireComponent(typeof(FishNetPredictedMotor), typeof(NetRoundTrip))]
    public sealed class WeaponFireSender : NetworkBehaviour, IHitTargetFilter, IAimTargets, IAimProvider
    {
        private FishNetPredictedMotor _motor;
        private NetRoundTrip _roundTrip;
        private BotAim _botAim;
        private CharacterVisual _visual;
        private TracerPool _tracers;
        private ShotFx _shotFx;
        private bool _warnedNoValidation;
        private bool _serverTicking;
        private bool _sendClaims;

        /// <summary>Owner: shots sent, and how many of them the client saw as hits (counted with or without claims).</summary>
        public int ShotsFired { get; private set; }

        public int ClaimedHits { get; private set; }

        /// <summary>This process's owner shots and claimed hits over every player object it owned (respawns included).</summary>
        public static int TotalShotsFired { get; private set; }

        public static int TotalClaimedHits { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => TotalShotsFired = TotalClaimedHits = 0;

        /// <summary>Owner: shots the client resolved as blocked by level geometry (the crosshair's blocked state).</summary>
        public int BlockedShots { get; private set; }

        private static ShotRules Rules => HitboxLayout.Active.Shots;

        private void Awake()
        {
            _motor = GetComponent<FishNetPredictedMotor>();
            _roundTrip = GetComponent<NetRoundTrip>();
            _botAim = GetComponent<BotAim>();
            _visual = GetComponentInChildren<CharacterVisual>(true);
            _tracers = GetComponentInChildren<TracerPool>(true);
            _shotFx = GetComponentInChildren<ShotFx>(true);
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
        /// Owner, right after the first prediction of a tick whose weapon step fired or started a melee swing
        /// (<paramref name="inputTick"/> = the tick FishNet gave that replicate, the local tick): resolves the shot from the
        /// predicted state after it (the server uses its own state after the same input) and sends the request. The shot
        /// leaves along the look turned by the enforced recoil offset of the shot <paramref name="step"/> fired (ADR 005 W5,
        /// <see cref="ShotRecoil"/>, the function the server's snapshot uses for its direction check), so the tracer is the
        /// server's un-spread ray. A swing (<see cref="ShotKind.Melee"/>) sends the look and the view time only: the server sweeps
        /// its active ticks from its own eye and look.
        /// </summary>
        /// <param name="state">The state right after the step, before a loadout change of the same tick.</param>
        /// <param name="loadout">The weapons at that moment.</param>
        public void Fire(uint inputTick, ShotKind kind, in WeaponStepResult step, in MotorState state, in WeaponLoadout loadout)
        {
            if (!IsOwner)
            {
                return;
            }

            var eye = HitboxLayout.Eye(state.Position, state.Posture);
            var rules = Rules;
            Vector3 direction;
            float range;
            var blocked = false;
            var melee = kind == ShotKind.Melee;
            // The shot's recoil offset from the state after the step, the active slot and the step's spray index:
            // ShotRecoil, the same function the server's snapshot uses (ShooterSnapshot.FromStep; cross-tested). A swing
            // has none (0/0, the plain look).
            ShotRecoil.Offset(state, loadout, step, out var recoilPitch, out var recoilYaw);
            var look = AimMath.ShotLook(state.Yaw, state.Pitch, recoilPitch, recoilYaw);

            if (melee)
            {
                direction = look;
                range = 0f;
            }
            else if (BotAim.IsBot)
            {
                // Every shot the step fired gets its request (the trigger was held back before the tick when the target
                // could not be shot honestly): at the torso when aimed, else along the look.
                var aimed = false;
                direction = _botAim != null ? _botAim.Aim(eye, look, out aimed) : look;
                if (aimed)
                {
                    // The bot's look is on the torso; the shot leaves where the recoil kicks it, like a player's.
                    direction = AimMath.Turn(direction, recoilPitch, recoilYaw);
                }

                range = LevelRange(eye, direction, rules.MaxRange);
            }
            else
            {
                // The camera ray of the frame the player saw (the rig placed it last LateUpdate with the look this input
                // carries), turned by the shot's recoil offset and re-based on this eye in TryResolveAim.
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
            // The claim stops where the server's hit stops: at the level and at the weapon's own range (the server's
            // HitValidationService.WeaponRange), so a player drawn beyond the weapon's range is not claimed as a hit the
            // server would count OutOfRange. The tracer still runs to the level.
            var claimRange = range;
            if (state.Armed)
            {
                var weapon = loadout.Get(state.Weapon.Slot).Settings;
                if (weapon.MaxRangeCm > 0)
                {
                    claimRange = Mathf.Min(range, weapon.MaxRangeCm / 100f);
                }
            }

            var claim = melee ? FireClaim.Miss : ClaimHit(eye, direction, claimRange);

            ShotsFired++;
            TotalShotsFired++;
            if (claim.IsHit)
            {
                ClaimedHits++;
                TotalClaimedHits++;
            }

            if (blocked)
            {
                BlockedShots++;
            }

            if (!melee)
            {
                ShowShot(eye, state.Yaw, direction, claim.IsHit ? claim.Distance : range, !claim.IsHit && range < rules.MaxRange,
                    claim.IsHit ? claim.TargetId : -1, state.Armed, state.Armed ? loadout.Get(state.Weapon.Slot).Settings : default,
                    state.Armed ? loadout.WeaponIndexAt(state.Weapon.Slot) : -1);
            }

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

        /// <summary>A shot to draw at the end of the frame.</summary>
        private struct ShownShot
        {
            public Vector3 Eye, Direction;
            public float Yaw, Distance;
            public bool LevelEnd, Armed;
            public int WeaponIndex;
            public WeaponSettings Weapon;
        }

        private readonly ShownShot[] _shown = new ShownShot[8];
        private int _shownCount;

        /// <summary>
        /// Client only: the owner's own shot, in the frame it was fired (prediction): a muzzle flash, then a tracer from the visual muzzle to
        /// where the shot ends with an impact on the level (<paramref name="levelEnd"/>), or for a projectile weapon a
        /// visual bullet along the shot (it shows its own impact). Visual only.
        /// </summary>
        private void ShowShot(Vector3 eye, float yaw, Vector3 direction, float distance, bool levelEnd, int target,
            bool armed, in WeaponSettings weapon, int weaponIndex)
        {
            if (_motor.Rig == null)
            {
                return; // bots and the dedicated server draw nothing
            }

            _motor.WeaponView?.Shot();
            var strength = CameraFeel.ShotStrength(weapon);
            // A weapon with a feel says itself what a shot does to the picture; through a scope it goes by the recoil.
            var feels = _motor.WeaponView != null && _motor.WeaponView.TryGetFeel(out _) && _motor.Rig.Scope <= 0f;
            _motor.Rig.Shot(feels ? 1f : strength);
            ClientCombatEvents.RaiseLocalShot(strength);
            if (CrowdIds.IsCrowd(target))
            {
                CrowdServices.View?.OwnShot(target, eye + direction * distance, direction);
            }

            if (_shownCount == _shown.Length)
            {
                return; // a very long frame: these shots would lie on top of each other
            }

            _shown[_shownCount++] = new ShownShot
            {
                Eye = eye, Yaw = yaw, Direction = direction, Distance = distance, LevelEnd = levelEnd, Armed = armed,
                Weapon = weapon, WeaponIndex = weaponIndex,
            };
        }

        /// <summary>
        /// Draws the shots of this frame's ticks. The motor calls it in LateUpdate once the weapon is in its pose, so the
        /// flash and the tracer start at the muzzle the player sees.
        /// </summary>
        internal void DrawShots()
        {
            for (var i = 0; i < _shownCount; i++)
            {
                DrawShot(_shown[i]);
            }

            _shownCount = 0;
        }

        private void DrawShot(in ShownShot shot)
        {
            var rig = _motor.Rig;
            if (rig == null)
            {
                return;
            }

            var eye = shot.Eye;
            var direction = shot.Direction;
            var weapon = shot.Weapon;
            var settings = rig.Settings;
            var weaponView = _motor.WeaponView;
            if (weaponView == null || !weaponView.TryGetMuzzle(out var muzzle))
            {
                muzzle = TracerPool.MuzzlePoint(_visual != null ? _visual.Animator : null, eye, shot.Yaw, rig.ShoulderLeft,
                    settings.MuzzleFallbackOffset);
            }

            var end = eye + direction * shot.Distance;
            muzzle = TracerPool.ClearMuzzle(PhysicsLevelRaycaster.Instance, muzzle, eye, direction, shot.Distance);
            if (_shotFx != null)
            {
                var strength = CameraFeel.ShotStrength(weapon);
                _shotFx.Flash(muzzle, direction, strength, true);
                _motor.Audio?.Shot(shot.WeaponIndex, muzzle, true);
                _motor.EjectCase(weapon);
                if (shot.Armed && weapon.Projectile)
                {
                    var range = weapon.MaxRangeCm > 0 ? weapon.MaxRangeCm / 100f : Rules.MaxRange;
                    _shotFx.Projectile(muzzle, (end - muzzle).normalized, weapon.MuzzleVelocityCmPerS / 100f,
                        ProjectileModel.ZeroRiseCmPerS(weapon) / 100f, ProjectileModel.GravityCmPerS2(weapon) / 100f,
                        Mathf.Max(1, weapon.MaxFlightTicks) / (float)NetworkTimings.ServerTickRate, range);
                    return;
                }

                if (shot.Armed && weapon.PelletCount > 1)
                {
                    DrawPellets(shot, muzzle, settings);
                    return;
                }

                if (shot.LevelEnd)
                {
                    _shotFx.Impact(end, -direction, strength);
                }
            }

            if (_tracers != null)
            {
                _tracers.Show(muzzle, end, settings.TracerSeconds, settings.TracerWidth);
            }
        }

        /// <summary>The pellets of the own shot: the authored pattern (the server's has its own small jitter on top).</summary>
        private void DrawPellets(in ShownShot shot, Vector3 muzzle, in ThirdPersonCameraSettings settings)
        {
            var weapon = shot.Weapon;
            var range = weapon.MaxRangeCm > 0 ? weapon.MaxRangeCm / 100f : Rules.MaxRange;
            var cone = _motor.State.Aiming ? weapon.SpreadAdsMillideg : weapon.SpreadHipMillideg;
            for (var i = 0; i < weapon.PelletCount; i++)
            {
                var direction = shot.Direction;
                if (weapon.PelletPattern != null && i < weapon.PelletPattern.Length)
                {
                    direction = AimMath.Turn(direction, weapon.PelletPattern[i].YPermille * cone / 1000, weapon.PelletPattern[i].XPermille * cone / 1000);
                }

                var level = PhysicsLevelRaycaster.Instance.Raycast(shot.Eye, direction, range, out var distance);
                if (NearestDrawnHit(shot.Eye, direction, level ? distance : range, out var body, out _))
                {
                    level = false;
                    distance = body.Distance;
                }

                var end = shot.Eye + direction * distance;
                if (level) _shotFx.Impact(end, -direction, 0.6f);
                if (_tracers != null) _tracers.Show(muzzle, end, settings.TracerSeconds, settings.TracerWidth * 0.7f);
            }
        }

        /// <summary>Owner, client only: the axe comes down; on a wall it gives sparks and a knock (bodies are the server's word).</summary>
        internal void ShowMeleeWall(in MotorState state, in WeaponSettings weapon)
        {
            if (_motor.Rig == null)
            {
                return;
            }

            var eye = HitboxLayout.Eye(state.Position, state.Posture);
            var look = AimMath.Forward(state.Yaw, state.Pitch);
            var reach = weapon.ReachCm / 100f;
            if (PhysicsLevelRaycaster.Instance.Raycast(eye, look, reach, out var distance) && !NearestDrawnHit(eye, look, distance, out _, out _))
            {
                _shotFx?.Impact(eye + look * distance, -look, 0.8f);
                _motor.Audio?.MeleeContact(false);
                _motor.Rig.Shot(GameFeel.Active.MeleeKick * 0.7f);
            }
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
            // own client shares the server's clock. The result goes to the service's result sink (the damage service,
            // ADR 005 W7), also when the request has to wait for its input; the returned copy is not needed here.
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
            if (CrowdIds.IsCrowd(entityId))
            {
                return CrowdServices.Server != null && CrowdServices.Server.CanHit(Owner.ClientId, entityId, view);
            }

            if (!Owner.IsValid)
            {
                return true;
            }

            if (!FishNetPredictedMotor.TryGetSpawned(entityId, out var target))
            {
                return false;
            }

            // A dead player leaves lag compensation (ADR 005 W10): from its death tick on it records no pose, and a view
            // that blends into that tick or later never finds it (a blend with one recorded side would keep that pose).
            var combat = target.Combat;
            if (combat != null && combat.ServerDead &&
                view.Tick + (view.Alpha > 0 ? 1u : 0u) >= combat.ServerDeathTick)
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
            return NearestDrawnHit(origin, direction, range, out var hit, out var pose)
                ? new FireClaim { TargetId = hit.EntityId, Region = hit.Region, Distance = hit.Distance, TargetPose = pose }
                : FireClaim.Miss;
        }

        /// <summary>The drawn hitboxes of the other players and the zombies (the aim point's candidates).</summary>
        bool IAimTargets.Raycast(Vector3 origin, Vector3 direction, float maxDistance, out HitboxHit hit) =>
            NearestDrawnHit(origin, direction, maxDistance, out hit, out _);

        bool IAimTargets.ZombieWithin(Vector3 place, float metres) =>
            CrowdServices.View != null && CrowdServices.View.AnyWithin(place, metres);

        private bool NearestDrawnHit(Vector3 origin, Vector3 direction, float maxDistance, out HitboxHit hit, out HitboxPose pose)
        {
            if (CrowdServices.View == null || !CrowdServices.View.Raycast(origin, direction, maxDistance, out hit, out pose))
            {
                hit = HitboxHit.Miss;
                pose = default;
            }

            var players = FishNetPredictedMotor.Spawned;
            for (var i = 0; i < players.Count; i++) // by index: the aim asks in every frame, and an enumerator is garbage
            {
                var other = players[i];
                if (other == _motor || !other.IsDrawn || other.IsDeadView) // hidden (view before its first state) or dead
                {
                    continue;
                }

                if (HitboxLayout.Raycast(other.VisualPose, origin, direction, maxDistance, out HitboxHit candidate) &&
                    candidate.Beats(hit))
                {
                    hit = candidate;
                    hit.EntityId = other.ObjectId;
                    pose = other.VisualPose;
                }
            }

            return hit.IsHit;
        }
    }
}
