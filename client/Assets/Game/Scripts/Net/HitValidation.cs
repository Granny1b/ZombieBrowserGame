using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Net
{
    /// <summary>
    /// What the shooting client believes it hit (debug fire, ADR 001 M6), and where it started the shot. Sent next to the
    /// <see cref="FireRequest"/> only when the debug claim flag is on (<see cref="LaunchOptions.FireClaims"/>; editor,
    /// development builds and bots by default), so the server can log and count client view vs server result. Never used
    /// to decide anything (rule 1).
    /// </summary>
    public struct FireClaim
    {
        /// <summary>Where the client started the shot (its predicted eye). Logged only; the server uses its own state.</summary>
        public Vector3 ClientOrigin;

        /// <summary>Network object id of the player the client saw hit, or -1.</summary>
        public int TargetId;

        public HitboxRegion Region;
        public float Distance;

        /// <summary>
        /// The pose the client drew the target at when it fired (feet, yaw, pitch, posture), to measure the rewind
        /// alignment and compare the posture the server rewound to.
        /// </summary>
        public HitboxPose TargetPose;

        public bool IsHit => Region != HitboxRegion.None;

        public static FireClaim Miss => new FireClaim { TargetId = -1 };
    }

    public enum FireVerdict : byte
    {
        /// <summary>Rewound and raycast; see <see cref="FireResult.Hit"/>.</summary>
        Evaluated = 0,

        /// <summary>
        /// The client's view time is older than the shooter's lag-compensation window (its measured round trip, at
        /// most <see cref="NetworkTimings.MaxLagCompensationSeconds"/>, plus the interpolation delay and alignment).
        /// </summary>
        RejectedTooOld = 1,

        /// <summary>Unused since step S10 (the server rebuilds the origin); kept so the numbers of the others stay.</summary>
        RejectedOrigin = 2,

        /// <summary>No hitbox history yet (server just started).</summary>
        NoHistory = 3,

        /// <summary>Malformed request (zero direction, NaN, alpha outside [0, 1)).</summary>
        RejectedInvalid = 4,

        /// <summary>
        /// The client cannot have drawn the view time when it fired: it is not before the server tick the request arrived
        /// in, nor before the server tick in which its input was simulated (the client must have received the state of
        /// view tick + 1, when alpha &gt; 0, before it sent that input), or it is newer than the newest recorded tick.
        /// Stops a delayed request from pairing an old Fire press with target poses seen after it.
        /// </summary>
        RejectedFuture = 5,

        /// <summary>
        /// The shot hit a player, but its direction is further from the look (yaw/pitch) of its own input than the camera
        /// parallax allows at that distance (<see cref="ShotRules.AllowedDeviationDegrees"/>). A shot outside the bound that
        /// hits nobody is an evaluated miss instead (<see cref="FireResult.OutsideTolerance"/>): it has no effect.
        /// </summary>
        RejectedDirection = 6,

        /// <summary>
        /// The input tick is later than the packet's tick (the client's tick when it sent the request). A sanity check
        /// only: the packet tick is written by the client, so it is no anti-cheat check (the input-window and causality
        /// checks are).
        /// </summary>
        RejectedInputFuture = 7,

        /// <summary>The input tick is older than <see cref="ShotRules.InputWindowTicks"/> behind the newest simulated input.</summary>
        RejectedInputOld = 8,

        /// <summary>The input of that tick was simulated without Fire pressed (a D8 fallback tick never fires).</summary>
        RejectedNotFired = 9,

        /// <summary>That input tick was never simulated: newer ones ran, so its input was lost.</summary>
        RejectedInputMissing = 10,

        /// <summary>Not newer than this shooter's previous shot's input tick (one shot per input tick).</summary>
        RejectedDuplicate = 11,

        /// <summary>Too many shots of this shooter already wait for their input (<see cref="ShotRules.MaxPendingShots"/>).</summary>
        RejectedOverflow = 12,

        /// <summary>Its input tick was not simulated within <see cref="ShotRules.BufferTimeoutTicks"/>; dropped.</summary>
        TimedOut = 13,

        /// <summary>
        /// The shooter was dead when its input ran (ADR 005 W10): a request for an input the server simulated after the
        /// shooter's death tick, or for one not simulated yet while the shooter is dead (a dead player gets no weapon step).
        /// A shot whose input ran before the death still counts (a trade), even when its request is evaluated later.
        /// </summary>
        RejectedDead = 14,
    }

    /// <summary>
    /// The shooter's own server state right after the server simulated the input tick of a shot (ADR 003, D5): the shot
    /// starts at its eye and must point roughly where that input looked. Recorded by the netcode adapter after every
    /// simulated input that came from the client (never after a D8 fallback tick).
    /// </summary>
    public struct ShooterSnapshot
    {
        /// <summary>The owner's tick of the input (FishNet's replicate tick, the owner's local tick when it ran it).</summary>
        public uint InputTick;

        /// <summary>The server tick in which the server simulated it.</summary>
        public uint ServerTick;

        /// <summary>Feet after the step.</summary>
        public Vector3 Feet;

        /// <summary>Posture after the step (picks the eye height).</summary>
        public Posture Posture;

        /// <summary>Yaw and pitch of the sanitized input (the state's after the step), degrees.</summary>
        public float Yaw;

        public float Pitch;

        /// <summary>
        /// The server's own weapon step produced a shot on that input (ADR 005 W2): the only way a request for this input
        /// tick can be evaluated. Rate of fire, ammo, reload, switch, fire mode and vault ticks are enforced by that step.
        /// </summary>
        public bool Fire;

        /// <summary>The kind of the produced shot (<see cref="Fire"/>).</summary>
        public Combat.ShotKind Kind;

        /// <summary>Pellets of the produced shot (1 = a bullet).</summary>
        public byte Pellets;

        /// <summary>The spray index the shot was fired at (its recoil offset and bloom).</summary>
        public byte SprayIndex;

        /// <summary>
        /// The enforced recoil offset of the shot, millidegrees (<c>RecoilModel.Offset</c>; pitch positive up). Recorded
        /// since round 1; the direction check uses it from round 2 (ADR 005 W5).
        /// </summary>
        public int RecoilPitchMillideg;

        public int RecoilYawMillideg;

        /// <summary>The shooter aimed (ADS) on that input: the spread cone's ADS base (ADR 005 W6).</summary>
        public bool Aiming;

        /// <summary>The shooter's horizontal speed after the step, cm/s (the spread cone's moving penalty).</summary>
        public int SpeedCmPerS;

        /// <summary>
        /// The server's weapon step ran an active tick of a melee swing on that input (ADR 005 W7): the server sweeps it
        /// once the swing's request was validated.
        /// </summary>
        public bool SwingActive;

        /// <summary>
        /// The baked settings of the weapon that fired (or swung) on that input: range, falloff, damage, spread, projectile
        /// and melee values for the server's evaluation (plain struct, never a Game.Weapons type). Default when nothing
        /// fired: a default weapon has no damage, no spread and the shot rules' range.
        /// </summary>
        public Combat.WeaponSettings Weapon;

        /// <summary>The weapon's catalog index (the kill feed's weapon index; -1 = unknown).</summary>
        public int WeaponIndex;

        /// <summary>The loaded ammo's catalog index (-1 = none).</summary>
        public int AmmoKey;

        /// <summary>Where the shot starts: feet + the posture's eye height.</summary>
        public Vector3 Eye => HitboxLayout.Eye(Feet, Posture);

        /// <summary>The input's look direction.</summary>
        public Vector3 Look => AimMath.Forward(Yaw, Pitch);

        /// <summary>
        /// Where an honest shot of this input goes before spread: the look turned by the enforced recoil offset (ADR 005 W5,
        /// <see cref="AimMath.ShotLook"/>; the owner's aim adds the same offset). The direction check is measured against it.
        /// </summary>
        public Vector3 ShotLook => AimMath.ShotLook(Yaw, Pitch, RecoilPitchMillideg, RecoilYawMillideg);

        /// <summary>
        /// The server's snapshot of one simulated client input (ADR 003 D5, ADR 005 W2/W5/W7): from the state after the
        /// step (<paramref name="after"/>), the loadout after <c>WeaponLoadout.Apply</c> and the step's result. The weapon
        /// fields are filled when the step fired, started or ran a swing; the recoil offset comes from
        /// <see cref="ShotRecoil.Offset"/>, the function the owner aims with (cross-tested in <c>WeaponIntegrationTests</c>).
        /// </summary>
        public static ShooterSnapshot FromStep(uint inputTick, uint serverTick, in MotorState after,
            in Combat.WeaponLoadout loadout, in Combat.WeaponStepResult step)
        {
            var snapshot = new ShooterSnapshot
            {
                InputTick = inputTick,
                ServerTick = serverTick,
                Feet = after.Position,
                Posture = after.Posture,
                Yaw = after.Yaw,
                Pitch = after.Pitch,
                Fire = step.Fired || step.SwingStarted, // a swing's request names its start (ADR 005 W7)
                Aiming = after.Aiming,
                SpeedCmPerS = Mathf.RoundToInt(after.HorizontalVelocity.magnitude * 100f),
                SwingActive = step.SwingActive,
                WeaponIndex = -1,
                AmmoKey = -1,
            };
            if (step.Fired || step.SwingStarted || step.SwingActive)
            {
                // The weapon that fired or swings (the active slot after the step; a shot never switches in its tick).
                var slot = loadout.Get(after.Weapon.Slot);
                var settings = slot.Settings;
                snapshot.Weapon = settings;
                snapshot.WeaponIndex = slot.WeaponIndex;
                snapshot.AmmoKey = slot.AmmoKey;
                snapshot.Kind = settings.ShotKind;
                snapshot.Pellets = (byte)Mathf.Clamp(settings.PelletCount, 1, byte.MaxValue);
                if (step.Fired)
                {
                    snapshot.SprayIndex = step.ShotSprayIndex;
                    ShotRecoil.Offset(after, loadout, step, out snapshot.RecoilPitchMillideg, out snapshot.RecoilYawMillideg);
                }
            }

            return snapshot;
        }
    }

    /// <summary>
    /// The enforced recoil of the shot a weapon step fired (ADR 005 W5): which state, slot and spray index feed
    /// <see cref="Combat.RecoilModel.Offset"/>, in one place for the owner's aim (<c>WeaponFireSender.Fire</c>) and the
    /// server's snapshot (<see cref="ShooterSnapshot.FromStep"/>), so a one-sided change cannot make honest sprays
    /// <see cref="FireVerdict.RejectedDirection"/> (review finding on round 2; cross-tested by stepping the simulation).
    /// </summary>
    public static class ShotRecoil
    {
        /// <summary>
        /// The offset of the shot <paramref name="step"/> fired, millidegrees (pitch positive up): the weapon in the active
        /// slot after the step, the step's <see cref="Combat.WeaponStepResult.ShotSprayIndex"/> (the index before the shot
        /// was counted, not the state's incremented one) and the state's Aiming after the step. 0/0 when nothing fired
        /// (a swing, an unarmed or idle step).
        /// </summary>
        public static void Offset(in MotorState after, in Combat.WeaponLoadout loadout, in Combat.WeaponStepResult step,
            out int pitchMillideg, out int yawMillideg)
        {
            pitchMillideg = 0;
            yawMillideg = 0;
            if (!step.Fired || !after.Armed)
            {
                return;
            }

            Combat.RecoilModel.Offset(loadout.Get(after.Weapon.Slot).Settings, step.ShotSprayIndex, after.Aiming,
                out pitchMillideg, out yawMillideg);
        }

        /// <summary>The look of the state after the step turned by the shot's offset (<see cref="AimMath.ShotLook"/>).</summary>
        public static Vector3 ShotLook(in MotorState after, in Combat.WeaponLoadout loadout, in Combat.WeaponStepResult step)
        {
            Offset(after, loadout, step, out var pitch, out var yaw);
            return AimMath.ShotLook(after.Yaw, after.Pitch, pitch, yaw);
        }
    }

    /// <summary>A fire request as the server received it, with what is needed to validate it later.</summary>
    public struct FireSubmission
    {
        public int ShooterId;
        public int ShooterClientId;

        /// <summary>Server tick when the request arrived (the tick being simulated; lag-compensation ages count from it).</summary>
        public uint ArrivalTick;

        /// <summary>
        /// The client's tick when it sent the request (the packet's tick; a host's own player: the server's local tick).
        /// An input tick after it is rejected (<see cref="FireVerdict.RejectedInputFuture"/>).
        /// </summary>
        public uint SenderTick;

        /// <summary>The shooter's measured round trip, ticks (<see cref="RoundTripEstimate"/>), when the request arrived.</summary>
        public double RoundTripTicks;

        public FireRequest Request;

        /// <summary>The client's debug claim (<see cref="HasClaim"/>); default otherwise.</summary>
        public FireClaim Claim;

        /// <summary>The client sent a debug claim: only then is the shot counted in the client-vs-server totals.</summary>
        public bool HasClaim;

        /// <summary>
        /// Players the shooter could see at the view time; null = everyone. A request that has to wait for its input
        /// gets a snapshot of the players this allowed when it arrived (the filter's answer can change while it waits:
        /// a despawn report, a despawn).
        /// </summary>
        public IHitTargetFilter Targets;
    }

    /// <summary>What <see cref="IHitValidationService.SubmitFire"/> did with a request.</summary>
    public enum FireSubmitStatus : byte
    {
        /// <summary>Validated now (see the result's verdict).</summary>
        Validated = 0,

        /// <summary>Waiting until the server has simulated its input tick (or until it times out).</summary>
        Buffered = 1,

        /// <summary>Rejected before validation (see the result's verdict).</summary>
        Rejected = 2,
    }

    public struct FireResult
    {
        public FireVerdict Verdict;
        public HitboxHit Hit;

        /// <summary>The view time whose hitbox poses were used (the client's, when evaluated).</summary>
        public ViewTime Rewound;

        /// <summary>Server tick minus the client's view time, ticks.</summary>
        public double AgeTicks;

        /// <summary>The oldest age accepted for this shooter (from its measured round trip), ticks.</summary>
        public double MaxAgeTicks;

        /// <summary>Rewind + raycast + restore, microseconds.</summary>
        public double RewindMicroseconds;

        /// <summary>The input tick the shot named (<see cref="FireRequest.InputTick"/>).</summary>
        public uint InputTick;

        /// <summary>True when the origin was rebuilt from the shooter's recorded state of <see cref="InputTick"/>.</summary>
        public bool HasOrigin;

        /// <summary>The origin used: the shooter's eye after its input tick (server state).</summary>
        public Vector3 Origin;

        /// <summary>Server ticks the request waited for its input tick.</summary>
        public int BufferedTicks;

        /// <summary>Angle between the shot direction and the input's look, degrees (NaN when not checked).</summary>
        public float DirectionErrorDegrees;

        /// <summary>The largest angle allowed for this shot, degrees (NaN when not checked).</summary>
        public float AllowedDegrees;

        /// <summary>Distance to the first level surface along the shot (the max range when none).</summary>
        public float LevelDistance;

        /// <summary>
        /// A player's hitbox lies on the shot behind the first level surface: the shot hit the wall, not the player
        /// (WORLD_BLOCKED). <see cref="Hit"/> is a miss then.
        /// </summary>
        public bool Blocked;

        /// <summary>
        /// An evaluated miss whose direction is outside the parallax bound (<see cref="AllowedDegrees"/>): it reached no
        /// player, so there is nothing to reject. Counted in <see cref="FireStats.DirectionMissed"/>, not as a cheat signal.
        /// </summary>
        public bool OutsideTolerance;

        /// <summary>The kind the server evaluated (its own step's, <see cref="ShooterSnapshot.Kind"/>).</summary>
        public Combat.ShotKind Kind;

        /// <summary>How far the shot is heard, centimetres (<see cref="Combat.WeaponSettings.NoiseRadiusCm"/>).</summary>
        public int NoiseRadiusCm;

        /// <summary>Pellets (rays) evaluated in the rewind, and how many of them hit a player (ADR 005 W7).</summary>
        public int Pellets;

        public int PelletHits;

        /// <summary>
        /// A hit (the nearest of the shot's rays) lay beyond the weapon's <see cref="Combat.WeaponSettings.MaxRangeCm"/>:
        /// no damage, <see cref="Hit"/> is a miss.
        /// </summary>
        public bool OutOfRange;

        /// <summary>A projectile was launched (its hits come later, through the result sink).</summary>
        public bool ProjectileLaunched;

        /// <summary>A melee swing was registered (its active ticks are swept as they run; hits come through the sink).</summary>
        public bool SwingRegistered;

        /// <summary>
        /// The view time is more than <see cref="ShotRules.ViewTimeSuspectTicks"/> older than the latency-based estimate
        /// (arrival - round trip / 2 - interpolation; ADR 005 W7). Counted only, never enforced.
        /// </summary>
        public bool ViewTimeSuspect;
    }

    /// <summary>One counter per <see cref="FireVerdict"/> (the <c>verdicts</c> object of the server stats line).</summary>
    public struct FireVerdictCounts
    {
        public int Evaluated;
        public int TooOld;
        public int Origin;
        public int NoHistory;
        public int Invalid;
        public int Future;
        public int Direction;
        public int InputFuture;
        public int InputOld;
        public int NotFired;
        public int InputMissing;
        public int Duplicate;
        public int Overflow;
        public int TimedOut;
        public int Dead;

        /// <summary>Verdicts 0..<see cref="FireVerdict.RejectedDead"/>.</summary>
        public const int VerdictCount = (int)FireVerdict.RejectedDead + 1;

        public void Add(FireVerdict verdict)
        {
            switch (verdict)
            {
                case FireVerdict.Evaluated: Evaluated++; break;
                case FireVerdict.RejectedTooOld: TooOld++; break;
                case FireVerdict.RejectedOrigin: Origin++; break;
                case FireVerdict.NoHistory: NoHistory++; break;
                case FireVerdict.RejectedInvalid: Invalid++; break;
                case FireVerdict.RejectedFuture: Future++; break;
                case FireVerdict.RejectedDirection: Direction++; break;
                case FireVerdict.RejectedInputFuture: InputFuture++; break;
                case FireVerdict.RejectedInputOld: InputOld++; break;
                case FireVerdict.RejectedNotFired: NotFired++; break;
                case FireVerdict.RejectedInputMissing: InputMissing++; break;
                case FireVerdict.RejectedDuplicate: Duplicate++; break;
                case FireVerdict.RejectedOverflow: Overflow++; break;
                case FireVerdict.TimedOut: TimedOut++; break;
                case FireVerdict.RejectedDead: Dead++; break;
            }
        }

        public int Get(FireVerdict verdict) => verdict switch
        {
            FireVerdict.Evaluated => Evaluated,
            FireVerdict.RejectedTooOld => TooOld,
            FireVerdict.RejectedOrigin => Origin,
            FireVerdict.NoHistory => NoHistory,
            FireVerdict.RejectedInvalid => Invalid,
            FireVerdict.RejectedFuture => Future,
            FireVerdict.RejectedDirection => Direction,
            FireVerdict.RejectedInputFuture => InputFuture,
            FireVerdict.RejectedInputOld => InputOld,
            FireVerdict.RejectedNotFired => NotFired,
            FireVerdict.RejectedInputMissing => InputMissing,
            FireVerdict.RejectedDuplicate => Duplicate,
            FireVerdict.RejectedOverflow => Overflow,
            FireVerdict.TimedOut => TimedOut,
            FireVerdict.RejectedDead => Dead,
            _ => 0,
        };

        /// <summary>The JSON key of <paramref name="verdict"/> in the stats line (camelCase, stable).</summary>
        public static string Key(FireVerdict verdict) => verdict switch
        {
            FireVerdict.Evaluated => "evaluated",
            FireVerdict.RejectedTooOld => "tooOld",
            FireVerdict.RejectedOrigin => "origin",
            FireVerdict.NoHistory => "noHistory",
            FireVerdict.RejectedInvalid => "invalid",
            FireVerdict.RejectedFuture => "future",
            FireVerdict.RejectedDirection => "direction",
            FireVerdict.RejectedInputFuture => "inputFuture",
            FireVerdict.RejectedInputOld => "inputOld",
            FireVerdict.RejectedNotFired => "notFired",
            FireVerdict.RejectedInputMissing => "inputMissing",
            FireVerdict.RejectedDuplicate => "duplicate",
            FireVerdict.RejectedOverflow => "overflow",
            FireVerdict.TimedOut => "timedOut",
            FireVerdict.RejectedDead => "dead",
            _ => "unknown",
        };
    }

    /// <summary>Which shots the server logs one <c>[Fire]</c> line for (<c>-fireLog</c>, <see cref="LaunchOptions.FireLog"/>).</summary>
    public enum FireLogMode : byte
    {
        /// <summary>Default: no per-shot lines (the totals are in the server-stats line).</summary>
        Off = 0,

        /// <summary>Only shots that were not evaluated (any rejection or timeout).</summary>
        Rejected = 1,

        /// <summary>Every rejection plus one evaluated shot in <see cref="FireLogPolicy.SampleEvery"/>.</summary>
        Sampled = 2,

        /// <summary>Every shot (the Phase 2 behaviour; M6-style measurements).</summary>
        All = 3,
    }

    /// <summary>The server's per-shot log policy.</summary>
    public struct FireLogPolicy
    {
        public FireLogMode Mode;

        /// <summary><see cref="FireLogMode.Sampled"/>: log every this many evaluated shots (at least 1).</summary>
        public int SampleEvery;

        public static FireLogPolicy Off => default;
        public static FireLogPolicy All => new FireLogPolicy { Mode = FireLogMode.All };

        /// <summary>Whether shot number <paramref name="shotIndex"/> (0-based, counted over all shots) gets a line.</summary>
        public bool ShouldLog(bool rejected, long shotIndex) => Mode switch
        {
            FireLogMode.All => true,
            FireLogMode.Rejected => rejected,
            FireLogMode.Sampled => rejected || shotIndex % Math.Max(1, SampleEvery) == 0,
            _ => false,
        };

        /// <summary>The <c>-fireLog</c> value: off, rejected, all, or the sample interval.</summary>
        public override string ToString() => Mode switch
        {
            FireLogMode.All => "all",
            FireLogMode.Rejected => "rejected",
            FireLogMode.Sampled => Math.Max(1, SampleEvery).ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => "off",
        };
    }

    /// <summary>Running totals of validated shots (for the server stats line and the M6 numbers).</summary>
    public struct FireStats
    {
        public int Shots;
        public int Rejected;

        /// <summary>Every shot by verdict (the per-verdict counters of the stats line).</summary>
        public FireVerdictCounts Verdicts;

        /// <summary>
        /// Evaluated shots that carried a debug claim: the client-vs-server counters below (<see cref="ClientHits"/> ..
        /// <see cref="Mismatched"/>) count only these.
        /// </summary>
        public int Claimed;

        public int ClientHits;
        /// <summary>Evaluated shots the server saw hit a player (with or without a claim).</summary>
        public int ServerHits;

        /// <summary>Client and server hit the same player.</summary>
        public int Confirmed;

        /// <summary>The client saw a hit, the server a miss.</summary>
        public int ClientOnly;

        /// <summary>The server hit a player the client saw as a miss.</summary>
        public int ServerOnly;

        /// <summary>Both hit, but different players.</summary>
        public int Mismatched;

        /// <summary>Evaluated shots that would have hit a player behind level geometry (WORLD_BLOCKED; counted as misses).</summary>
        public int Blocked;

        /// <summary>Rejected: a hit with the direction too far from the input's look (<see cref="FireVerdict.RejectedDirection"/>).</summary>
        public int DirectionRejected;

        /// <summary>Evaluated misses outside the direction bound (<see cref="FireResult.OutsideTolerance"/>; no effect).</summary>
        public int DirectionMissed;

        /// <summary>Dropped: the input tick was not simulated in time (<see cref="FireVerdict.TimedOut"/>).</summary>
        public int TimedOut;

        /// <summary>Rejected for the input tick (future, too old, not fired, missing, duplicate) or a full buffer.</summary>
        public int InputTickRejected;

        /// <summary>Shots that waited for their input tick, and the longest wait, server ticks.</summary>
        public int Buffered;

        public int BufferedTicksMax;

        /// <summary>
        /// Evaluated shots whose validation ran a rewind (bullets, pellets, projectile launches; not melee swing starts,
        /// which only register the swing): the denominator of <see cref="RewindMicrosecondsMean"/>.
        /// </summary>
        public int RewindSamples;

        public double RewindMicrosecondsTotal;
        public double RewindMicrosecondsMax;

        /// <summary>Evaluated shots whose view time was suspiciously old (<see cref="FireResult.ViewTimeSuspect"/>; counter only).</summary>
        public int ViewTimeSuspect;

        /// <summary>Rays evaluated for pellet shots (shotguns) and how many hit a player.</summary>
        public int Pellets;

        public int PelletHits;

        /// <summary>Hits beyond the weapon's max range (no damage).</summary>
        public int OutOfRange;

        /// <summary>
        /// Hits handed to the result sink (bullets, pellets, projectiles and melee; what the damage service gets, so it
        /// equals the damage service's <c>hits</c> when nothing else feeds it).
        /// </summary>
        public int SinkHits;

        /// <summary>Projectiles launched, and how they ended: a player, the level, or the max flight time or range.</summary>
        public int ProjectilesLaunched;

        public int ProjectileHits;
        public int ProjectileLevelHits;
        public int ProjectilesExpired;

        /// <summary>Melee swings registered, active ticks swept, and swings that hit a player (one target per swing).</summary>
        public int MeleeSwings;

        public int MeleeSweeps;
        public int MeleeHits;

        /// <summary>
        /// Projectile chords flown (one rewind + raycast each, one per tick per bullet in flight) and their cost
        /// (rewind, raycasts, restore), microseconds: total and the largest single chord.
        /// </summary>
        public int ProjectileChords;

        public double ProjectileMicrosecondsTotal;
        public double ProjectileMicrosecondsMax;

        /// <summary>The cost of the melee sweeps (<see cref="MeleeSweeps"/>: rewind, sweep, restore), microseconds.</summary>
        public double MeleeMicrosecondsTotal;

        public double MeleeMicrosecondsMax;

        public double RewindMicrosecondsMean => RewindSamples > 0 ? RewindMicrosecondsTotal / RewindSamples : 0d;

        public double ProjectileMicrosecondsMean => ProjectileChords > 0 ? ProjectileMicrosecondsTotal / ProjectileChords : 0d;

        public double MeleeMicrosecondsMean => MeleeSweeps > 0 ? MeleeMicrosecondsTotal / MeleeSweeps : 0d;
    }

    /// <summary>
    /// Which players a shot may hit. The server only lets a shot hit a player at a view time whose states the
    /// shooter's client was sent (<see cref="SentStateLog"/>), so a target outside the shooter's interest area at
    /// that time cannot be hit unseen, whatever the interest set is when the shot arrives.
    /// </summary>
    public interface IHitTargetFilter
    {
        /// <param name="view">The view time whose poses are being tested (the shot's rewound view time).</param>
        bool CanHit(int entityId, ViewTime view);
    }

    /// <summary>
    /// Server: one client's round trip in server ticks, measured with pings the client echoes (the server tick a ping
    /// was sent at comes back with the pong). It bounds how far that client's shots may be rewound
    /// (<see cref="IHitValidationService.SubmitFire"/>), so a low-latency client cannot claim old view times.
    /// The estimate is the largest of the last <see cref="SampleCount"/> samples (a few seconds), so honest jitter is
    /// covered. Only pongs for pings that were really sent and not answered yet count: a client cannot invent old ticks.
    /// It can still answer late, which makes it look like a slower connection (true of any ping); the hard limit
    /// <see cref="NetworkTimings.MaxLagCompensationSeconds"/> caps that. Until the first pong the round trip is unknown
    /// (<see cref="NotMeasured"/>) and the window is the cap: a client can get that anyway by answering late, and
    /// assuming 0 would reject every honest shot of a slower client right after it spawns.
    /// </summary>
    public sealed class RoundTripEstimate
    {
        public const int SampleCount = 8;

        /// <summary>
        /// A round trip that was not measured yet (no pong so far): <see cref="IHitValidationService.SubmitFire"/>
        /// then allows the largest window.
        /// </summary>
        public const double NotMeasured = double.NaN;

        /// <summary>Unanswered pings kept; older ones are forgotten (their pongs are then ignored).</summary>
        public const int MaxPending = 16;

        private readonly uint[] _samples = new uint[SampleCount];
        private readonly Queue<uint> _pending = new Queue<uint>(MaxPending);
        private int _count;
        private int _next;

        /// <summary>True once a pong was received.</summary>
        public bool HasSample => _count > 0;

        /// <summary>The largest recent round trip, ticks; 0 before the first pong (see <see cref="TicksOrNotMeasured"/>).</summary>
        public double Ticks
        {
            get
            {
                uint max = 0;
                for (var i = 0; i < _count; i++)
                {
                    max = Math.Max(max, _samples[i]);
                }

                return max;
            }
        }

        /// <summary><see cref="Ticks"/>, or <see cref="NotMeasured"/> before the first pong.</summary>
        public double TicksOrNotMeasured => HasSample ? Ticks : NotMeasured;

        public void Reset()
        {
            _pending.Clear();
            _count = 0;
            _next = 0;
        }

        public void OnPingSent(uint tick)
        {
            if (_pending.Count == MaxPending)
            {
                _pending.Dequeue();
            }

            _pending.Enqueue(tick);
        }

        /// <summary>
        /// A pong for the ping sent at <paramref name="sentTick"/> arrived during server tick <paramref name="now"/>.
        /// Returns false (and ignores it) when no such ping is waiting.
        /// </summary>
        public bool OnPong(uint sentTick, uint now)
        {
            if (sentTick > now || !_pending.Contains(sentTick))
            {
                return false;
            }

            while (_pending.Count > 0 && _pending.Peek() <= sentTick)
            {
                _pending.Dequeue();
            }

            _samples[_next] = now - sentTick;
            _next = (_next + 1) % SampleCount;
            _count = Math.Min(_count + 1, SampleCount);
            return true;
        }
    }

    /// <summary>
    /// Server-side lag-compensated hit validation (ADR 001 section 10). Implemented in the server-only
    /// <c>Game.Net.Server</c> assembly, which registers itself in <see cref="NetServices.HitValidation"/>; that is
    /// null in client builds. The netcode adapter feeds poses every tick and forwards fire requests.
    /// </summary>
    public interface IHitValidationService
    {
        /// <summary>
        /// Stores where a player stands after the server simulated <paramref name="tick"/>: exactly the dequantized values
        /// its observers are sent (<see cref="HitboxPose.FromSample"/>).
        /// </summary>
        void RecordPose(NetTick tick, in HitboxPose pose);

        /// <summary>
        /// Server, after every input of <paramref name="shooterId"/> that came from its client was simulated: the shooter's
        /// state right after it (the shot origin and look of that input tick). Validates the shots that waited for this
        /// input tick, and rejects waiting shots of older ticks (their input was lost).
        /// </summary>
        void RecordShooterInput(int shooterId, in ShooterSnapshot snapshot);

        /// <summary>
        /// Server: a fire request arrived. Validated at once when its input tick was already simulated, else buffered
        /// until <see cref="RecordShooterInput"/> reaches it (or rejected: input tick in the future, too old, not a Fire
        /// press, lost, a duplicate, or too many waiting). Validation rebuilds the origin from the shooter's recorded
        /// state, checks the direction against that input's look, clamps the shot at the first level surface, then
        /// rewinds the hitboxes to the view time the client drew (<see cref="FireRequest.Tick"/> +
        /// <see cref="FireRequest.Alpha"/>, interpolated like the client did), raycasts, restores and logs the client
        /// claim against the server result.
        /// </summary>
        /// <param name="submission">
        /// Its round trip bounds the view time: at most the round trip (capped at
        /// <see cref="NetworkTimings.MaxLagCompensationSeconds"/>) plus the interpolation delay and alignment before the
        /// arrival tick. 0 for a host's own player; <see cref="RoundTripEstimate.NotMeasured"/> (NaN) before the first
        /// measurement, which allows the capped window.
        /// </param>
        FireSubmitStatus SubmitFire(in FireSubmission submission, out FireResult result);

        /// <summary>Server, every tick for every player: drops its shots that waited longer than the buffer timeout.</summary>
        void UpdateShooter(int shooterId, uint serverTick);

        /// <summary>Server: the player despawned; forget its recorded inputs, drop its waiting shots, projectiles and swing.</summary>
        void ForgetShooter(int shooterId);

        /// <summary>
        /// Where every result goes (ADR 005 W7: replaces the discarded <c>out</c> result, also for buffered shots): resolved
        /// shots and every hit (bullets, pellets, projectile chords, melee sweeps). The damage service by default
        /// (<see cref="NetServices.HitValidation"/>); null = results are only counted.
        /// </summary>
        Combat.IShotResultSink ResultSink { get; set; }

        /// <summary>
        /// Server, once per tick after the tick's inputs ran (the adapter's post-tick, before the damage flush): advances
        /// projectiles in flight by one chord (ADR 005 W7).
        /// </summary>
        void Tick(uint serverTick);

        /// <summary>
        /// Server: <paramref name="shooterId"/> died in server tick <paramref name="serverTick"/> (the damage flush).
        /// Requests for inputs simulated later are <see cref="FireVerdict.RejectedDead"/>; earlier ones still count.
        /// </summary>
        void MarkDead(int shooterId, uint serverTick);

        /// <summary>Server: the player lives again under the same id (a respawn in place); its new inputs count.</summary>
        void MarkAlive(int shooterId);

        /// <summary>The combat rules the server evaluates with (spread seed mode; ADR 005 W6, W29).</summary>
        void Configure(in Combat.CombatRulesSettings rules);

        /// <summary>
        /// Debug measurement switch (<c>-zeroSpread</c>, ADR 005 W29): no spread on the server, so a client's claim and the
        /// server's ray can be compared (round 2's hit-confirmation run). Never on in a real match.
        /// </summary>
        bool ZeroSpread { get; set; }

        /// <summary>Projectiles in flight (tests and stats).</summary>
        int ProjectilesInFlight { get; }

        FireStats Stats { get; }

        /// <summary>Which shots get a <c>[Fire]</c> log line (default <see cref="FireLogPolicy.Off"/>; <c>-fireLog</c>).</summary>
        FireLogPolicy LogPolicy { get; set; }

        /// <summary>
        /// Forgets the recorded poses and the shot totals. Called when the server starts or stops, because the tick
        /// clock starts again at 0 with the next server in the same process (editor Host, Disconnect, Host).
        /// </summary>
        void Reset();
    }
}
