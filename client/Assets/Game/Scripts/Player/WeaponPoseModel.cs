using Game.Net.Combat;
using Game.Weapons;
using UnityEngine;

namespace Game.Player
{
    /// <summary>What a player's weapon does in a frame, for <see cref="WeaponPoseModel"/>.</summary>
    public struct WeaponAnimInput
    {
        public WeaponPhase Phase;

        /// <summary>The phase's stage (<see cref="WeaponState.Stage"/>).</summary>
        public byte Stage;

        /// <summary>
        /// Seconds left in the stage: the owner and a host read it from the simulated state. Negative = not known (a remote
        /// player: only "reloading" and "fired" are on the wire, so the model runs its own clock).
        /// </summary>
        public float StageSecondsLeft;

        public bool Aiming;
        public bool Sprinting;
        public bool Vaulting;
        public bool Crouching;

        /// <summary>The body's smoothed speed to its right (x) and forward (y), m/s.</summary>
        public Vector2 Move;

        /// <summary>How fast the look turns right and up, degrees per second.</summary>
        public float YawRate, PitchRate;

        /// <summary>Degrees the chest is turned to the right by the steps of the body's clip.</summary>
        public float ChestSwing;

        /// <summary>The body touched the ground in this frame.</summary>
        public bool Landed;

        /// <summary>The magazine is empty (known for the owner and on a host only).</summary>
        public bool MagazineEmpty;
    }

    /// <summary>The weapon's timings in seconds, from its definition.</summary>
    public struct WeaponAnimTimings
    {
        public float Equip;
        public float Holster;
        public float ReloadTactical;
        public float ReloadEmpty;
        public bool PerShell;
        public float ReloadStart;
        public float ReloadPerRound;
        public float ReloadEnd;
        public float Windup;
        public float Active;
        public float Recovery;

        /// <summary>Seconds between two shots at the fastest rate.</summary>
        public float ShotInterval;

        public static WeaponAnimTimings Of(WeaponDefinition d) => new WeaponAnimTimings
        {
            Equip = d.EquipMs / 1000f,
            Holster = d.HolsterMs / 1000f,
            ReloadTactical = d.ReloadTacticalMs / 1000f,
            ReloadEmpty = d.ReloadEmptyMs / 1000f,
            PerShell = d.PerShellReload,
            ReloadStart = d.ReloadStartMs / 1000f,
            ReloadPerRound = d.ReloadPerRoundMs / 1000f,
            ReloadEnd = d.ReloadEndMs / 1000f,
            Windup = d.WindupMs / 1000f,
            Active = d.ActiveMs / 1000f,
            Recovery = d.RecoveryMs / 1000f,
            ShotInterval = d.Rpm > 0 ? 60f / d.Rpm : 1f,
        };
    }

    /// <summary>A place a hand can be.</summary>
    public enum HandAnchor : byte
    {
        /// <summary>The right hand's grip or the left hand's support point.</summary>
        Hold = 0,

        /// <summary>The magazine (or the loading port).</summary>
        Magazine = 1,

        /// <summary>The ammunition pouch on the body.</summary>
        Pouch = 2,

        /// <summary>The slide, bolt or lever.</summary>
        Action = 3,
    }

    /// <summary>A hand on its way from one anchor to another.</summary>
    public struct HandPath
    {
        public HandAnchor From;
        public HandAnchor To;

        /// <summary>0 = at <see cref="From"/>, 1 = at <see cref="To"/> (already eased).</summary>
        public float Blend;

        public static HandPath At(HandAnchor anchor) => new HandPath { From = anchor, To = anchor, Blend = 1f };
    }

    /// <summary>Where the weapon, its parts and the hands are in a frame.</summary>
    public struct WeaponPose
    {
        /// <summary>The weapon in the hold frame (see <see cref="WeaponVisualDefinition"/>).</summary>
        public Vector3 Position;

        public Quaternion Rotation;

        /// <summary>Degrees the upper body turns right under the head.</summary>
        public float TorsoYaw;

        /// <summary>Degrees the upper body straightens up (positive) under the head.</summary>
        public float TorsoPitch;

        /// <summary>0 = the hold frame sits on the right shoulder, 1 = on the chest (carried: the shoulders swing, the weapon less).</summary>
        public float Carry;

        /// <summary>0 = carried at the shoulder, 1 = aimed: the weapon keeps its place under the eye, whatever the body does.</summary>
        public float Aimed;

        /// <summary>How much of the clip's own chest turning is held back (0..1).</summary>
        public float Steady;

        /// <summary>Metres the recoil pushes the shoulder back now.</summary>
        public float Push;

        /// <summary>Degrees the head leans onto the weapon.</summary>
        public float HeadTilt;

        /// <summary>How much of the look pitch the weapon follows (0 while it is carried or put away).</summary>
        public float PitchWeight;

        /// <summary>0 = the left arm belongs to the body's clip, 1 = it follows <see cref="Left"/>.</summary>
        public float LeftArm;

        public HandPath Left;
        public HandPath Right;

        /// <summary>0 = in the hands, 1 = at the place on the body where it is put away (the view knows where that is).</summary>
        public float Stow;

        /// <summary>The left hand has let go of the weapon for a switch: it stays behind.</summary>
        public bool LeftLeaves;

        /// <summary>0 = held, 1 = it has reached the passing pose (and stays 1 beyond it).</summary>
        public float Passing;

        /// <summary>The passing pose's rotation in the body's space: the turn onto the back is measured from it.</summary>
        public Quaternion PassingRotation;

        /// <summary>1 = the right hand is on the grip; less = on its way: from where it was, or to <see cref="RightLeaves"/>.</summary>
        public float RightGrip;

        /// <summary>The right hand has put the weapon away and comes down in front of the body.</summary>
        public bool RightLeaves;

        /// <summary>Metres and degrees the hips move and turn with the weapon (body space): a swing, a hard kick.</summary>
        public Vector3 HipShift;

        public float HipYaw;

        /// <summary>0 = the weapon moves by this pose alone, 1 = it and the upper body follow the recorded motion (<see cref="WeaponPoseModel.SwingMotion"/>).</summary>
        public float Recorded;

        /// <summary>Where in the recorded motion it is now.</summary>
        public BodyMotion.Frame Motion;

        /// <summary>Metres the left foot stands ahead for it.</summary>
        public Vector3 Step;

        /// <summary>The left hand carries a round from the pouch to the weapon.</summary>
        public bool RoundInHand;

        /// <summary>The slide, 0 = closed, 1 = fully back.</summary>
        public float Slide;

        /// <summary>The bolt or lever, 0 = closed, 1 = fully open.</summary>
        public float Action;

        /// <summary>The magazine moves with the left hand.</summary>
        public bool MagazineInHand;

        /// <summary>Degrees a cylinder has turned.</summary>
        public float Spin;

        public bool MagazineHidden;

        /// <summary>A swing-out magazine (cylinder), 0 = in, 1 = out.</summary>
        public float MagazineOut;

        /// <summary>
        /// 0 right after the phase changed, 1 a moment later: the view eases the hands over it, so an interrupted reload
        /// does not make them jump.
        /// </summary>
        public float Settled;
    }

    /// <summary>
    /// The procedural weapon animation of one player (ADR 005 W18, W19), without scene objects: from the weapon phase, the
    /// shots and the body's state to a <see cref="WeaponPose"/>. Presentation only, never read by the simulation; its
    /// timings are the weapon's own, so a reload looks finished when it is. No allocation. Tests: <c>WeaponPoseModelTests</c>.
    /// </summary>
    public sealed class WeaponPoseModel
    {
        /// <summary>Seconds the blends take to come most of the way; they start and end softly.</summary>
        private const float AimTime = 0.085f, SprintTime = 0.135f, CrouchTime = 0.12f, ArmTime = 0.18f, ReleaseTime = 0.2f;

        /// <summary>The same for a weapon that comes out of a sprint because it fires.</summary>
        private const float QuickTime = 0.055f;

        /// <summary>It comes out of a sprint by a shot and is not up yet: the shot is drawn from where it is going (<see cref="Level"/>).</summary>
        public bool Fired => _quick && _sprint > 0.02f;

        /// <summary>Seconds after a shot in which a sprint pose does not come back.</summary>
        private const float FireHoldSeconds = 0.35f;

        /// <summary>The stage clock is corrected when it is this far (seconds) from the simulated one.</summary>
        private const float ClockTolerance = 0.12f;
        private const float MaxClockLead = 2f / 30f; // two ticks: ordinary frame and tick jitter

        /// <summary>Seconds a change of phase is eased over.</summary>
        private const float SettleSeconds = 0.23f;

        /// <summary>Degrees the back goes with an axe swing: up with it, then down behind it.</summary>
        private const float SwingBack = 8f, SwingLean = -24f;

        /// <summary>What the hips do with it: back and round with the axe, then round, forward and down behind the blow.</summary>
        private const float SwingHipBack = 16f, SwingHipThrough = -20f;

        private static readonly Vector3 SwingShiftBack = new Vector3(0.02f, 0f, -0.04f), SwingShiftThrough = new Vector3(-0.02f, -0.07f, 0.09f);

        /// <summary>The hand is off a weapon put away this many seconds before the stage ends, when the stage is long enough.</summary>
        private const float TorsoSeconds = 0.25f;
        private const float LetGoSeconds = 0.28f;

        private struct Key
        {
            public readonly float T;
            public readonly HandAnchor Anchor;

            public Key(float t, HandAnchor anchor)
            {
                T = t;
                Anchor = anchor;
            }
        }

        // Left hand over a reload, t = 0..1. The magazine is in the hand between the two Magazine stops.
        private static readonly Key[] TacticalLeft =
        {
            new Key(0.05f, HandAnchor.Hold), new Key(0.18f, HandAnchor.Magazine), new Key(0.23f, HandAnchor.Magazine),
            new Key(0.40f, HandAnchor.Pouch), new Key(0.48f, HandAnchor.Pouch), new Key(0.66f, HandAnchor.Magazine),
            new Key(0.74f, HandAnchor.Magazine), new Key(0.90f, HandAnchor.Hold),
        };

        private static readonly Key[] EmptyLeft =
        {
            new Key(0.04f, HandAnchor.Hold), new Key(0.14f, HandAnchor.Magazine), new Key(0.18f, HandAnchor.Magazine),
            new Key(0.31f, HandAnchor.Pouch), new Key(0.37f, HandAnchor.Pouch), new Key(0.51f, HandAnchor.Magazine),
            new Key(0.57f, HandAnchor.Magazine), new Key(0.69f, HandAnchor.Action), new Key(0.82f, HandAnchor.Action),
            new Key(0.94f, HandAnchor.Hold),
        };

        // Rounds put in by hand through an open bolt.
        private static readonly Key[] RoundsLeft =
        {
            new Key(0.14f, HandAnchor.Hold), new Key(0.28f, HandAnchor.Pouch), new Key(0.42f, HandAnchor.Magazine),
            new Key(0.48f, HandAnchor.Magazine), new Key(0.60f, HandAnchor.Pouch), new Key(0.74f, HandAnchor.Magazine),
            new Key(0.79f, HandAnchor.Magazine), new Key(0.89f, HandAnchor.Hold),
        };

        private static readonly Key[] ShellStartLeft = { new Key(0.15f, HandAnchor.Hold), new Key(1f, HandAnchor.Pouch) };

        private static readonly Key[] ShellRoundLeft =
        {
            new Key(0f, HandAnchor.Pouch), new Key(0.43f, HandAnchor.Magazine), new Key(0.5f, HandAnchor.Magazine),
            new Key(0.96f, HandAnchor.Pouch),
        };

        private static readonly Key[] ShellEndLeft = { new Key(0f, HandAnchor.Pouch), new Key(0.9f, HandAnchor.Hold) };

        private WeaponVisualDefinition.HoldProfile _hold;
        private WeaponVisualDefinition.Entry _entry;
        private WeaponAnimTimings _timings;

        private WeaponPhase _phase;
        private byte _stage;
        private float _time;
        private float _duration;
        private bool _reloadEmpty;

        // A remote player's own clock (StageSecondsLeft < 0).
        private WeaponPhase _ownPhase;
        private byte _ownStage;

        /// <summary>Share of a remote player's draw in which the old weapon is put away.</summary>
        private const float PutAwayShare = 0.4f;

        private float _drawShare = 1f;
        private float _torsoFrom, _sinceWeapon = 100f;
        private bool _fresh; // another weapon since the last phase: nothing to ease from

        private float _aim;
        private float _sprint;
        private Vector3 _carryPath;
        private float _crouch;
        private float _thrust;
        private bool _quick; // out of the sprint by a shot
        private float _aimSpeed, _sprintSpeed, _crouchSpeed, _leftArmSpeed;
        private float _leftArm = 1f;
        private float _sinceShot = 100f;
        private float _kick;
        private float _kickSlow;
        private float _age;
        private float _sincePhase = 100f;
        private Vector2 _lastMove;
        private Spring _swing, _yawLag, _pitchLag, _rollLag, _drop, _push; // the weapon's own weight: degrees and metres
        private WeaponVisualDefinition.HoldPose _shown;
        private WeaponVisualDefinition.HoldPose _phaseFrom;

        // The rest of the last shown pose, and what it was when the phase changed.
        private Loose _shownLoose = Loose.Rest;
        private Loose _looseFrom = Loose.Rest;

        /// <summary>A value that follows its target with a little overshoot.</summary>
        private struct Spring
        {
            public float Value, Speed;

            public void Follow(float target, float frequency, float damping, float dt)
            {
                // Semi-implicit and in short steps: stable at any frame rate.
                for (var left = Mathf.Min(dt, 0.1f); left > 0f; left -= 0.01f)
                {
                    var step = Mathf.Min(left, 0.01f);
                    Speed += ((target - Value) * frequency * frequency - 2f * damping * frequency * Speed) * step;
                    Value += Speed * step;
                }
            }
        }

        private struct Loose
        {
            public float PitchWeight, HeadTilt, RightOnAction, Action, MagazineOut, Stow, Passing;

            public static Loose Rest => new Loose { PitchWeight = 1f };

            public static Loose Mix(in Loose a, in Loose b, float t) => new Loose
            {
                PitchWeight = Mathf.Lerp(a.PitchWeight, b.PitchWeight, t), HeadTilt = Mathf.Lerp(a.HeadTilt, b.HeadTilt, t),
                RightOnAction = Mathf.Lerp(a.RightOnAction, b.RightOnAction, t), Action = Mathf.Lerp(a.Action, b.Action, t),
                MagazineOut = Mathf.Lerp(a.MagazineOut, b.MagazineOut, t), Stow = Mathf.Lerp(a.Stow, b.Stow, t),
                Passing = Mathf.Lerp(a.Passing, b.Passing, t),
            };
        }

        /// <summary>The recorded swing of this weapon, or null: then it goes through the three swing poses of its hold.</summary>
        public BodyMotion SwingMotion { get; set; }

        /// <summary>
        /// Somebody else moves the weapon between the body and the hands (<see cref="WeaponTransfer"/>): during a switch the pose
        /// stays the hold it would have without one.
        /// </summary>
        public bool Transfers { get; set; }

        /// <summary>How far the stage shown now has come, 0..1.</summary>
        public float StageProgress => _duration > 0f ? Mathf.Clamp01(_time / _duration) : 1f;

        public byte ShownStage => _stage;

        /// <summary>0..1: aimed, carried in a sprint or a vault.</summary>
        public float AimWeight => _aim;

        public float SprintWeight => _sprint;

        /// <summary>The way round the body between the hold and the carry in a sprint, times s (1 - s); 0 when a shot is due.</summary>
        public Vector3 CarryPath => _quick ? Vector3.zero : _carryPath;

        /// <summary>A shot is due: up from the sprint as fast as it goes.</summary>
        public bool ShotIsDue => _quick;

        public float SinceShot => _sinceShot;

        /// <summary>The reload shown now started with an empty magazine.</summary>
        public bool ReloadsEmpty => _reloadEmpty;

        /// <summary>The newest result of <see cref="Update"/>.</summary>
        public WeaponPose Pose { get; private set; } = new WeaponPose { Rotation = Quaternion.identity, RightGrip = 1f };

        /// <summary>The phase shown now (a remote player's own clock included).</summary>
        public WeaponPhase ShownPhase => _phase;

        /// <summary>
        /// Puts another weapon in the hands. <paramref name="draw"/> = play the draw (a remote player's switch; the owner's
        /// comes from the simulated phase anyway).
        /// </summary>
        public void SetWeapon(WeaponVisualDefinition.HoldProfile hold, in WeaponVisualDefinition.Entry entry,
            in WeaponAnimTimings timings, bool draw)
        {
            SetVisual(hold, entry);
            _timings = timings;
            _phase = WeaponPhase.Ready;
            _stage = 0;
            _time = 0f;
            _duration = 0f;
            _kick = 0f;
            _kickSlow = 0f;
            _sinceShot = 100f;
            _ownPhase = WeaponPhase.Ready;
            _ownStage = 0;
            _sincePhase = 100f;
            _shownLoose.RightOnAction = 0f; // another weapon: its bolt is shut and its magazine in
            _shownLoose.Action = 0f;
            _shownLoose.MagazineOut = 0f;
            _shownLoose.Stow = 0f;
            _shownLoose.Passing = 0f;
            _drawShare = 1f;
            _fresh = true;
            _torsoFrom = Pose.TorsoYaw; // the chest turns to the new weapon's stance
            _sinceWeapon = 0f;
            if (draw)
            {
                StartOwn(WeaponPhase.Switching, WeaponState.StageEquip);
                _drawShare = 1f - PutAwayShare;
                Enter(_ownPhase, _ownStage, false);
                _sincePhase = 100f; // another weapon: nothing to ease from
            }
        }

        /// <summary>
        /// A remote player changed to a weapon that takes <paramref name="equipSeconds"/> to draw: this one goes away first,
        /// in a share of that time. <see cref="PuttingAway"/> is false when it is done.
        /// </summary>
        public void PutAway(float equipSeconds)
        {
            StartOwn(WeaponPhase.Switching, WeaponState.StageHolster);
            Enter(_ownPhase, _ownStage, false);
            _duration = Mathf.Max(0.05f, equipSeconds * PutAwayShare);
        }

        public bool PuttingAway(float dt) => _ownPhase == WeaponPhase.Switching && _ownStage == WeaponState.StageHolster && _time + dt < _duration;

        /// <summary>The weapon as it is held when nothing moves it (ready or aimed), in the hold frame: where a shot leaves it.</summary>
        public WeaponVisualDefinition.HoldPose Level { get; private set; }

        /// <summary>Only the numbers changed (edited in play mode): nothing restarts.</summary>
        public void SetVisual(WeaponVisualDefinition.HoldProfile hold, in WeaponVisualDefinition.Entry entry)
        {
            _hold = hold;
            _entry = entry;
        }

        /// <summary>A shot left the weapon.</summary>
        public void Shot()
        {
            _sinceShot = 0f;
            _kick += 1f;
            _kickSlow += 1f;
            _kick = Mathf.Min(_kick, 1.6f); // automatic fire shakes, it does not climb away
            _kickSlow = Mathf.Min(_kickSlow, 1.6f);
            _thrust = Mathf.Max(_thrust, _sprint);
            _quick = _sprint > 0.05f;
            if (_ownPhase == WeaponPhase.Reloading || _ownPhase == WeaponPhase.Switching)
            {
                // A remote player fires: whatever its own clock still plays is over.
                StartOwn(WeaponPhase.Ready, 0);
                Enter(_ownPhase, _ownStage, false);
            }
        }

        /// <summary>A remote player's swing started (the owner's comes from the simulated phase).</summary>
        public void Swing()
        {
            StartOwn(WeaponPhase.Swing, WeaponState.StageWindup);
            Enter(_ownPhase, _ownStage, false); // now: the clock of the phase before has long run out
        }

        public WeaponPose Update(in WeaponAnimInput input, float dt)
        {
            if (_hold == null)
            {
                return Pose;
            }

            dt = Mathf.Max(0f, dt);
            _age += dt;
            _sinceShot += dt;
            _sincePhase += dt;
            _kick *= Mathf.Exp(-9f * dt);
            _kickSlow *= Mathf.Exp(-26f * dt);
            _time += dt;
            if (input.StageSecondsLeft >= 0f)
            {
                FollowSimulation(input);
            }
            else
            {
                FollowOwnClock(input);
            }

            _fresh = false; // only what starts in the first frame with a weapon is not eased in
            var busy = _phase == WeaponPhase.Reloading || _phase == WeaponPhase.Swing;
            var sprinting = (input.Sprinting || input.Vaulting) && !busy && _sinceShot > FireHoldSeconds;
            _aim = Approach(_aim, input.Aiming && !busy && !input.Vaulting ? 1f : 0f, ref _aimSpeed, AimTime, dt);
            _quick &= !sprinting && _sprint > 0f;
            _sprint = Approach(_sprint, sprinting ? 1f : 0f, ref _sprintSpeed, _quick ? QuickTime : SprintTime, dt);
            _crouch = Approach(_crouch, input.Crouching ? 1f : 0f, ref _crouchSpeed, CrouchTime, dt);

            var pose = new WeaponPose { Left = HandPath.At(HandAnchor.Hold), Right = HandPath.At(HandAnchor.Hold), RightGrip = 1f };
            pose.PassingRotation = Quaternion.Euler(_entry.OwnPoses ? _entry.OwnPassing.Euler : _hold.Passing.Euler);
            var leftArm = _entry.HasSupportHand && !input.Vaulting && (_hold.SupportWhileSprinting || !sprinting) ? 1f : 0f;
            var level = Mix(_hold.Ready, _hold.Aim, _aim);
            var hold = Mix(level, _entry.OwnPoses ? _entry.OwnSprint : _hold.Sprint, _sprint);
            hold.Position += _entry.HoldOffset * (1f - _sprint) + _entry.AdsOffset * (_aim * (1f - _sprint));
            level.Position += _entry.HoldOffset + _entry.AdsOffset * _aim;
            Level = level;
            pose.PitchWeight = (1f - 0.75f * _sprint) * (_entry.Hold == WeaponHold.TwoHandedMelee ? 0.6f : 1f); // an axe is carried, not pointed
            pose.Carry = _sprint;
            pose.TorsoPitch = _hold.CrouchTorsoPitch * _crouch;

            // Bent down: the stock a little further out of the shoulder; aimed, the left shoulder comes round with the arm.
            var standing = 1f - _sprint;
            hold.Position += Vector3.forward * (_crouch * standing * Mathf.Lerp(_entry.Hold == WeaponHold.TwoHandedMelee ? 0f : 0.045f, -0.02f, _aim));
            if (_entry.Hold == WeaponHold.Rifle || _entry.Hold == WeaponHold.Stockless)
            {
                hold.Position.y -= 0.085f * _crouch * standing * (1f - _aim); // the bent head comes down to the shoulder: the gun out of the face
            }

            if (_hold.LeanOut != 0f)
            {
                hold.Euler = (Quaternion.AngleAxis(-_hold.LeanOut * Mathf.Max(_crouch * standing, _sprint) * (1f - _aim), Vector3.forward) * Quaternion.Euler(hold.Euler)).eulerAngles;
            }

            hold.TorsoYaw += 8f * _crouch * standing * (_entry.Hold == WeaponHold.Pistol ? 0f : 1f);

            // Out of a sprint by a shot the weapon is level at once, the chest a moment later: it goes out in front first.
            _thrust *= Mathf.Exp(-16f * dt);
            hold.Position += Vector3.forward * (0.065f * _thrust);
            pose.Aimed = _aim * (1f - _sprint);
            pose.Steady = Mathf.Lerp(0.45f, 0.8f, _aim) * (1f - _sprint);

            // Round the chest and the elbow, not through them: forward, low on the way into the carry, high on the way out.
            // The way is chosen at either end, so turning back halfway does not jump.
            _carryPath = _sprint < 0.01f ? _entry.SprintPath : _sprint > 0.99f ? _entry.OwnPoses ? _entry.OwnSprintExit : _hold.SprintExit : _carryPath;
            hold.Position += _carryPath * (_sprint * (1f - _sprint) * (_quick ? 0f : 1f));
            pose.HeadTilt = _hold.AimHeadTilt * _aim * (1f - _sprint);

            var t = _duration > 0f ? Mathf.Clamp01(_time / _duration) : 1f;
            switch (_phase)
            {
                case WeaponPhase.Reloading:
                    Reload(t, ref pose, ref hold);
                    leftArm = 1f;
                    break;
                case WeaponPhase.Switching:
                    if (!Transfers)
                    {
                        Switch(t, ref pose, ref hold, ref leftArm);
                    }

                    break;
                case WeaponPhase.Swing:
                    Swing(t, ref pose, ref hold);
                    break;
                default:
                    Cycle(ref pose);
                    break;
            }

            pose.Settled = Ease(_sincePhase / SettleSeconds);
            var way = FromTheHands ? 1f : pose.Settled;
            hold = Mix(_phaseFrom, hold, way);
            _shown = hold;
            var loose = new Loose
            {
                PitchWeight = pose.PitchWeight, HeadTilt = pose.HeadTilt, Action = pose.Action, MagazineOut = pose.MagazineOut, Stow = pose.Stow, Passing = pose.Passing,
                RightOnAction = pose.Right.To == HandAnchor.Action ? pose.Right.Blend : 0f,
            };
            _shownLoose = Loose.Mix(_looseFrom, loose, pose.Settled);
            if (way >= 1f)
            {
                _shownLoose.PitchWeight = loose.PitchWeight;
                _shownLoose.HeadTilt = loose.HeadTilt;
                _shownLoose.Stow = loose.Stow;
                _shownLoose.Passing = loose.Passing;
            }

            pose.PitchWeight = _shownLoose.PitchWeight;
            pose.HeadTilt = _shownLoose.HeadTilt;
            pose.Action = _shownLoose.Action;
            pose.MagazineOut = _shownLoose.MagazineOut;
            pose.Stow = _shownLoose.Stow;
            pose.Passing = _shownLoose.Passing;
            pose.Right = _shownLoose.RightOnAction > 0f
                ? new HandPath { From = HandAnchor.Hold, To = HandAnchor.Action, Blend = _shownLoose.RightOnAction }
                : HandPath.At(HandAnchor.Hold);
            hold = AtTheCheek(hold, _shownLoose.RightOnAction);
            _leftArm = Approach(_leftArm, leftArm, ref _leftArmSpeed, leftArm > 0f ? ArmTime : ReleaseTime, dt);
            pose.LeftArm = _leftArm;
            Kick(ref pose, ref hold, input);
            Weight(ref hold, input, dt);
            pose.Position = hold.Position;
            pose.Rotation = Quaternion.Euler(hold.Euler);
            _sinceWeapon += dt;
            pose.TorsoYaw = Mathf.Lerp(_torsoFrom, hold.TorsoYaw, Ease(_sinceWeapon / TorsoSeconds));
            Pose = pose;
            return pose;
        }

        // ------------------------------------------------------------------ phase clock

        private void FollowSimulation(in WeaponAnimInput input)
        {
            if (input.Phase != _phase || input.Phase != WeaponPhase.Ready && input.Stage != _stage)
            {
                Enter(input.Phase, input.Stage, input.MagazineEmpty);
                if (_phase != WeaponPhase.Ready)
                {
                    _time = Mathf.Max(0f, _duration - input.StageSecondsLeft);
                }
            }
            else if (_phase != WeaponPhase.Ready)
            {
                // A correction, or the next shell (the same stage starts again).
                var simulated = _duration - input.StageSecondsLeft;
                if (Mathf.Abs(simulated - _time) > ClockTolerance)
                {
                    _time = Mathf.Max(0f, simulated);
                }

                // Never far ahead of it: the weapon step stands still while the player vaults, and the motion waits too.
                _time = Mathf.Min(_time, Mathf.Max(0f, simulated) + MaxClockLead);
            }
        }

        private void FollowOwnClock(in WeaponAnimInput input)
        {
            if (input.Phase == WeaponPhase.Reloading)
            {
                if (_ownPhase != WeaponPhase.Reloading)
                {
                    StartOwn(WeaponPhase.Reloading, _timings.PerShell ? WeaponState.StageShellStart : WeaponState.StageReloadWhole);
                }
                else if (_timings.PerShell && _time >= _duration)
                {
                    StartOwn(WeaponPhase.Reloading, WeaponState.StageShellRound);
                }
            }
            else if (_ownPhase == WeaponPhase.Reloading)
            {
                // The flag covers the whole reload, its closing stage too: when it drops the player can fire.
                StartOwn(WeaponPhase.Ready, 0);
            }
            else if (_ownPhase != WeaponPhase.Ready && _time >= _duration)
            {
                if (_ownPhase == WeaponPhase.Swing && _ownStage < WeaponState.StageRecovery)
                {
                    StartOwn(WeaponPhase.Swing, (byte)(_ownStage + 1));
                }
                else
                {
                    StartOwn(WeaponPhase.Ready, 0);
                }
            }

            if (_phase != _ownPhase || _stage != _ownStage)
            {
                Enter(_ownPhase, _ownStage, false);
            }
        }

        private void StartOwn(WeaponPhase phase, byte stage)
        {
            if (_ownPhase == phase && _ownStage == stage)
            {
                _time = 0f; // the same stage again (the next shell)
            }

            _ownPhase = phase;
            _ownStage = stage;
        }

        /// <summary>Put away from the hands, not from a draw that was broken off.</summary>
        private bool FromTheHands => !Transfers && _phase == WeaponPhase.Switching && _stage == WeaponState.StageHolster && _looseFrom.Passing < 0.01f;

        private void Enter(WeaponPhase phase, byte stage, bool magazineEmpty)
        {
            if (phase == WeaponPhase.Reloading && _phase != WeaponPhase.Reloading)
            {
                _reloadEmpty = magazineEmpty;
            }

            // Ease into another phase, and into the end of a shell reload: a trigger press starts that in mid-motion.
            if (phase != _phase || phase == WeaponPhase.Reloading && stage == WeaponState.StageShellEnd && stage != _stage)
            {
                _phaseFrom = _shown;
                _looseFrom = _shownLoose;
                _sincePhase = _fresh ? 100f : 0f;
            }

            _fresh = false;
            _phase = phase;
            _stage = phase == WeaponPhase.Ready ? (byte)0 : stage;
            _time = 0f;
            _duration = Duration(phase, stage);
        }

        private float Duration(WeaponPhase phase, byte stage)
        {
            switch (phase)
            {
                case WeaponPhase.Reloading:
                    switch (stage)
                    {
                        case WeaponState.StageShellStart: return _timings.ReloadStart;
                        case WeaponState.StageShellRound: return _timings.ReloadPerRound;
                        case WeaponState.StageShellEnd: return _timings.ReloadEnd;
                        default: return _reloadEmpty ? _timings.ReloadEmpty : _timings.ReloadTactical;
                    }
                case WeaponPhase.Switching:
                    return stage == WeaponState.StageHolster ? _timings.Holster : _timings.Equip * _drawShare;
                case WeaponPhase.Swing:
                    return stage == WeaponState.StageWindup ? _timings.Windup
                        : stage == WeaponState.StageActive ? _timings.Active : _timings.Recovery;
                default:
                    return 0f;
            }
        }

        // ------------------------------------------------------------------ motions

        /// <summary>Put away: by the passing pose to its place on the body, then the hand comes down. Drawn: the same way back.</summary>
        private void Switch(float t, ref WeaponPose pose, ref WeaponVisualDefinition.HoldPose hold, ref float leftArm)
        {
            float away; // 0 = held, 1 = in its place
            if (_stage == WeaponState.StageHolster)
            {
                var letGo = _hold.StowOnHip ? 0f : Mathf.Min(LetGoSeconds / _duration, 0.46f); // at the hip the hand is where it has to be
                var halfWay = Mathf.Clamp01((0.535f - _duration) * 5f); // in a short one the hand only gets to the front of the shoulder
                away = Mathf.Clamp01(t / (1f - letGo));
                pose.RightLeaves = letGo > 0f && away >= 1f;
                pose.RightGrip = pose.RightLeaves ? 1f - (1f - halfWay) * Quick((t - 1f + letGo) / letGo) : 1f;
                pose.LeftLeaves = true;
                leftArm = 0f; // the right hand puts it away alone
            }
            else
            {
                var reach = _hold.StowOnHip ? 0.44f : 0.56f;
                pose.RightGrip = Quick(t / reach);
                away = 1f - Mathf.Clamp01((t - reach) / (0.94f - reach));
                pose.LeftLeaves = away >= 0.3f;
                leftArm = pose.LeftLeaves ? 0f : leftArm;
            }

            if (FromTheHands)
            {
                // Only where it starts is eased, not the way: eased twice it would catch up with a jerk.
                var settled = Ease(_sincePhase / SettleSeconds);
                hold = Mix(_phaseFrom, hold, settled);
                pose.PitchWeight = Mathf.Lerp(_looseFrom.PitchWeight, pose.PitchWeight, settled);
                pose.HeadTilt = Mathf.Lerp(_looseFrom.HeadTilt, pose.HeadTilt, settled);
            }

            // By the passing pose, one move running into the other; to the hip the corner is cut more.
            var apart = _hold.StowOnHip ? 0.2f : 0.38f;
            var carried = Ease(away / (1f - apart));
            var passing = _entry.OwnPoses ? _entry.OwnPassing : _hold.Passing;
            hold = Mix(hold, passing, carried);
            hold.Position += (_entry.OwnPoses ? _entry.OwnPassArc : _hold.PassArc) * (carried * (1f - carried));
            pose.Passing = carried;
            pose.Stow = Ease((away - apart) / (1f - apart));
            pose.PitchWeight *= 1f - carried;
            pose.HeadTilt *= 1f - carried;
        }

        private void Reload(float t, ref WeaponPose pose, ref WeaponVisualDefinition.HoldPose hold)
        {
            float inReload;
            switch (_stage)
            {
                case WeaponState.StageShellStart:
                    inReload = Ease(t / 0.8f);
                    pose.Left = Along(ShellStartLeft, t);
                    pose.RoundInHand = t > 0.97f;
                    break;
                case WeaponState.StageShellRound:
                    inReload = 1f;
                    pose.Left = Along(ShellRoundLeft, t);
                    pose.RoundInHand = t < 0.47f || t > 0.95f;
                    hold.Position += Vector3.up * (0.012f * Bump(t, 0.5f, 0.12f));
                    break;
                case WeaponState.StageShellEnd:
                    inReload = 1f - Ease((t - 0.3f) / 0.7f);
                    pose.Left = Along(ShellEndLeft, t);
                    WorkAction(Mathf.Clamp01(t / 0.8f), ref pose);
                    break;
                default:
                    inReload = Ease(t / 0.12f) * (1f - Ease((t - 0.82f) / 0.18f));
                    WholeReload(t, ref pose, ref hold);
                    break;
            }

            hold = Mix(hold, _entry.OwnPoses ? _entry.OwnReload : _hold.Reload, inReload);
            pose.PitchWeight *= 1f - 0.5f * inReload;
            pose.HeadTilt *= 1f - inReload;
        }

        private void WholeReload(float t, ref WeaponPose pose, ref WeaponVisualDefinition.HoldPose hold)
        {
            if (_entry.ReloadMotion == WeaponReloadMotion.Rounds)
            {
                pose.Left = Along(RoundsLeft, t);
                pose.RoundInHand = t > RoundsLeft[1].T && t < RoundsLeft[2].T + 0.03f || t > RoundsLeft[4].T && t < RoundsLeft[5].T + 0.03f;
                if (_entry.Cycle != WeaponCycle.None)
                {
                    // The right hand opens the bolt, waits, and closes it at the end.
                    var take = Ease((t - 0.02f) / 0.05f) * (1f - Ease((t - 0.14f) / 0.05f)) +
                               Ease((t - 0.85f) / 0.05f) * (1f - Ease((t - 0.95f) / 0.05f));
                    pose.Right = new HandPath { From = HandAnchor.Hold, To = HandAnchor.Action, Blend = take };
                    pose.Action = Ease((t - 0.07f) / 0.06f) * (1f - Ease((t - 0.90f) / 0.05f));
                }

                return;
            }

            var keys = _reloadEmpty ? EmptyLeft : TacticalLeft;
            pose.Left = Along(keys, t);
            var grabbed = keys[2].T;
            var seated = keys[5].T;
            if (_entry.ReloadMotion == WeaponReloadMotion.SwingOut)
            {
                pose.MagazineOut = Ease((t - grabbed) / 0.08f) * (1f - Ease((t - seated) / 0.08f));
                pose.RoundInHand = t > keys[3].T && t < seated;
            }
            else
            {
                pose.MagazineInHand = t > grabbed && t < seated;
                pose.MagazineHidden = t > Mathf.Lerp(keys[2].T, keys[3].T, 0.6f) && t < Mathf.Lerp(keys[4].T, keys[5].T, 0.4f);
                hold.Position += Vector3.up * (0.02f * Bump(t, seated + 0.02f, 0.05f)); // the slap that seats it
            }

            if (_reloadEmpty)
            {
                pose.Slide = t < keys[7].T ? 1f : 1f - Ease((t - keys[8].T) / 0.04f);
                if (_entry.Cycle == WeaponCycle.None)
                {
                    // A gun whose slide is not held open gets it pulled here.
                    pose.Slide = Mathf.Max(LocksOpen ? pose.Slide : 0f,
                        Ease((t - keys[7].T) / 0.07f) * (1f - Ease((t - keys[8].T) / 0.03f)));
                }
            }
        }

        private bool LocksOpen => _entry.Hold == WeaponHold.Pistol;

        /// <summary>Between shots: the slide, and the bolt or lever the right hand works.</summary>
        private void Cycle(ref WeaponPose pose)
        {
            if (_entry.Cycle == WeaponCycle.None)
            {
                return; // Kick moves the slide
            }

            var length = Mathf.Clamp(_timings.ShotInterval - 0.25f, 0.25f, 0.8f);
            var t = (_sinceShot - 0.12f) / length;
            if (t > 0f && t < 1f)
            {
                WorkAction(t, ref pose);
            }
        }

        private void WorkAction(float t, ref WeaponPose pose)
        {
            if (_entry.Cycle == WeaponCycle.None)
            {
                return;
            }

            pose.Right = new HandPath
            {
                From = HandAnchor.Hold, To = HandAnchor.Action, Blend = Ease(t / 0.22f) * (1f - Ease((t - 0.76f) / 0.22f)),
            };
            pose.Action = Ease((t - 0.22f) / 0.24f) * (1f - Ease((t - 0.52f) / 0.22f));
        }

        /// <summary>A bolt is worked with the weapon up at the cheek: there the raised arm is clear of the stock.</summary>
        private WeaponVisualDefinition.HoldPose AtTheCheek(in WeaponVisualDefinition.HoldPose hold, float right)
        {
            if (_entry.Cycle != WeaponCycle.Bolt || right <= 0f)
            {
                return hold;
            }

            var up = _hold.Aim;
            up.Position += _entry.HoldOffset + _entry.AdsOffset + new Vector3(0.018f, 0f, 0f);
            var raised = Mix(hold, up, 0.6f * right * (1f - _aim));
            raised.Position += Vector3.forward * (0.025f * right * (1f - _aim) + 0.5f * right * right * (1f - right) * (1f - _aim)); // clear of the chest on the way
            raised.Position.x = Mathf.Lerp(hold.Position.x, raised.Position.x, right); // out first, then in
            return raised;
        }

        private void Swing(float t, ref WeaponPose pose, ref WeaponVisualDefinition.HoldPose hold)
        {
            if (SwingMotion != null && SwingMotion.Frames.Length > 1)
            {
                RecordedSwing(t, ref pose);
                return;
            }

            switch (_stage)
            {
                case WeaponState.StageWindup:
                    hold = Mix(hold, _hold.SwingRaised, Ease(t));
                    pose.TorsoPitch += SwingBack * Ease(t);
                    pose.HipYaw = SwingHipBack * Ease(t);
                    pose.HipShift = SwingShiftBack * Ease(t);
                    break;
                case WeaponState.StageActive:
                    pose.TorsoPitch += Mathf.Lerp(SwingBack, SwingLean, Ease(t));
                    pose.HipYaw = Mathf.Lerp(SwingHipBack, SwingHipThrough, Ease(t * 1.25f)); // the hips lead the arms
                    pose.HipShift = Vector3.Lerp(SwingShiftBack, SwingShiftThrough, Ease(t));

                    // Through the impact pose at the middle: fast and even.
                    hold = t < 0.5f ? Mix(_hold.SwingRaised, _hold.SwingImpact, t * 2f)
                        : Mix(_hold.SwingImpact, _hold.SwingFollow, t * 2f - 1f);
                    break;
                default:
                    hold = Mix(_hold.SwingFollow, hold, Ease((t - 0.2f) / 0.8f));
                    pose.TorsoPitch += SwingLean * (1f - Ease(t));
                    pose.HipYaw = SwingHipThrough * (1f - Ease(t));
                    pose.HipShift = SwingShiftThrough * (1f - Ease(t));
                    break;
            }
        }

        /// <summary>The recorded motion in the time the server gives each part of the swing, out of the hold and back into it.</summary>
        private void RecordedSwing(float t, ref WeaponPose pose)
        {
            float at;
            switch (_stage)
            {
                case WeaponState.StageWindup:
                    at = SwingMotion.Raised * t;
                    pose.Recorded = Ease(t / 0.75f);
                    pose.Step = SwingMotion.Step;
                    break;
                case WeaponState.StageActive:
                    at = Mathf.Lerp(SwingMotion.Raised, SwingMotion.Through, t);
                    pose.Recorded = 1f;
                    pose.Step = SwingMotion.Step;
                    break;
                default:
                    at = Mathf.Lerp(SwingMotion.Through, 1f, t);
                    pose.Recorded = 1f - Ease((t - 0.25f) / 0.75f);
                    pose.Step = t < 0.4f ? SwingMotion.Step : Vector3.zero;
                    break;
            }

            pose.Motion = SwingMotion.At(at);
            pose.HipShift = pose.Motion.Hips * pose.Recorded;
            pose.HipYaw = pose.Motion.HipYaw * pose.Recorded;
        }

        /// <summary>The weapon hangs behind a turn, a start and a landing, leans into a strafe, and swings past a little.</summary>
        private void Weight(ref WeaponVisualDefinition.HoldPose hold, in WeaponAnimInput input, float dt)
        {
            var steady = 1f - 0.6f * _aim;
            // The steps reach the weapon late and weaker: a heavy axe swings most, a pistol goes with the arm that runs.
            var melee = _entry.Hold == WeaponHold.TwoHandedMelee;
            var swing = Mathf.Clamp(input.ChestSwing, -25f, 25f) * (1f - 0.8f * _aim);
            _swing.Follow(swing, 14f, 0.8f, dt);
            hold.Euler.y += _swing.Value * (melee ? 0.5f : 0.1f);
            hold.Euler.z -= _swing.Value * (melee ? 0.45f : 0.12f);
            if (_entry.Hold == WeaponHold.Pistol)
            {
                hold.Position += new Vector3(0f, Mathf.Abs(_swing.Value) * 0.0012f, _swing.Value * -0.006f) * _sprint;
                hold.Euler.x += _swing.Value * 0.6f * _sprint;
            }
            else if (melee)
            {
                hold.Position.y += Mathf.Abs(_swing.Value) * 0.0025f * _sprint;
            }

            _yawLag.Follow(Mathf.Clamp(-input.YawRate * 0.022f, -7f, 7f), 13f, 0.62f, dt);
            _pitchLag.Follow(Mathf.Clamp(input.PitchRate * 0.02f, -5f, 5f), 13f, 0.62f, dt);
            _rollLag.Follow(Mathf.Clamp(-input.Move.x * 1.1f - input.YawRate * 0.012f, -7f, 7f), 10f, 0.7f, dt);
            var push = dt > 0f ? Mathf.Clamp((_lastMove.y - input.Move.y) / dt * 0.0012f, -0.025f, 0.025f) : 0f;
            _lastMove = input.Move;
            _push.Follow(push, 12f, 0.6f, dt);
            if (input.Landed)
            {
                _drop.Speed -= 0.55f;
            }

            _drop.Follow(0f, 14f, 0.5f, dt);
            hold.Euler += new Vector3(_pitchLag.Value - _drop.Value * 120f, _yawLag.Value, _rollLag.Value) * steady;
            hold.Position += new Vector3(_yawLag.Value * 0.0015f, _drop.Value, _push.Value) * steady;
        }

        private void Kick(ref WeaponPose pose, ref WeaponVisualDefinition.HoldPose hold, in WeaponAnimInput input)
        {
            // Two decays: up within a frame or two, back over about a quarter second.
            var kick = Mathf.Max(0f, _kick * 1.45f - _kickSlow * 0.45f) * Mathf.Lerp(1f, 0.7f, _aim);
            var rotation = Quaternion.Euler(hold.Euler);
            hold.Position += rotation * new Vector3(0f, _entry.KickPitch * 0.0012f, -_entry.KickBack) * kick;
            hold.Euler.x -= _entry.KickPitch * kick * (1f - _sprint); // still coming up out of a sprint the wrist has no room for it
            var body = kick * (1f - _sprint);
            pose.Push = _entry.KickBack * body;
            pose.TorsoPitch += _entry.KickBack * 130f * body; // the shoulder takes it, and the back and the hips after it
            hold.TorsoYaw += _entry.KickBack * 100f * body;
            pose.HipShift += Vector3.back * (_entry.KickBack * 0.35f * kick);

            // Alive: a slow sway from the hip, less while aiming.
            var sway = Mathf.Lerp(1f, 0.3f, _aim) * (1f - _sprint);
            hold.Euler.x += Mathf.Sin(_age * 1.7f) * 0.8f * sway;
            hold.Euler.y += Mathf.Sin(_age * 1.1f + 0.7f) * 0.7f * sway;

            if (_entry.Cycle == WeaponCycle.None && _phase != WeaponPhase.Reloading)
            {
                pose.Slide = Mathf.Max(pose.Slide, 1f - Mathf.Clamp01(_sinceShot / 0.08f));
                if (LocksOpen && input.MagazineEmpty)
                {
                    pose.Slide = 1f;
                }
            }
        }

        // ------------------------------------------------------------------ maths

        private static HandPath Along(Key[] keys, float t)
        {
            if (t <= keys[0].T)
            {
                return HandPath.At(keys[0].Anchor);
            }

            for (var i = 1; i < keys.Length; i++)
            {
                if (t < keys[i].T)
                {
                    var from = keys[i - 1];
                    return new HandPath
                    {
                        From = from.Anchor, To = keys[i].Anchor, Blend = Ease((t - from.T) / (keys[i].T - from.T)),
                    };
                }
            }

            return HandPath.At(keys[keys.Length - 1].Anchor);
        }

        private static WeaponVisualDefinition.HoldPose Mix(in WeaponVisualDefinition.HoldPose a,
            in WeaponVisualDefinition.HoldPose b, float t) =>
            t <= 0f ? a : t >= 1f ? b : new WeaponVisualDefinition.HoldPose
            {
                Position = Vector3.Lerp(a.Position, b.Position, t),
                Euler = Quaternion.Slerp(Quaternion.Euler(a.Euler), Quaternion.Euler(b.Euler), t).eulerAngles,
                TorsoYaw = Mathf.Lerp(a.TorsoYaw, b.TorsoYaw, t),
            };

        private static float Approach(float value, float target, ref float speed, float time, float dt)
        {
            if (Mathf.Abs(target - value) < 0.001f && Mathf.Abs(speed) < 0.05f)
            {
                speed = 0f;
                return target;
            }

            return dt > 0f ? Mathf.SmoothDamp(value, target, ref speed, time, float.PositiveInfinity, dt) : value;
        }

        private static float Ease(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }

        /// <summary>A long way in a short time: speeds up in the first third, an even speed, slows down in the last third.</summary>
        private static float Quick(float t)
        {
            const float ramp = 0.33f;
            t = Mathf.Clamp01(t);
            return t < ramp ? t * t / (2f * ramp * (1f - ramp))
                : t > 1f - ramp ? 1f - (1f - t) * (1f - t) / (2f * ramp * (1f - ramp))
                : (t - ramp * 0.5f) / (1f - ramp);
        }

        private static float Bump(float t, float centre, float halfWidth) =>
            Ease(1f - Mathf.Abs(t - centre) / halfWidth);
    }
}
