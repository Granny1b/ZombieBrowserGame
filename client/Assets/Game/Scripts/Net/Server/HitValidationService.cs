using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Game.Net.Combat;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Game.Net.Server
{
    /// <summary>
    /// Debug-fire hit validation (ADR 001 M6; ADR 003 D5, step S10). A <see cref="FireRequest"/> names the input tick
    /// that carried its Fire press; the request waits (<see cref="ShooterInputs"/>, bounded, with a timeout) until the
    /// server has simulated that input, then the origin is rebuilt from the shooter's own state right after it (feet +
    /// the posture's eye height; the client's origin is only logged), the direction is checked against that input's
    /// look within the camera parallax (<see cref="ShotRules.AllowedDeviationDegrees"/>), the shot is clamped at the
    /// first level surface (<see cref="ILevelRaycaster"/>; static geometry needs no rewind), and the
    /// <see cref="HitboxHistory"/> is rewound to the view time the client drew (tick + alpha, interpolated exactly like
    /// the client), raycast and restored. Logs the client's claim next to the server result with the rewind cost.
    /// <para>
    /// ADR 005 round 2 (W5-W7, W10): one evaluation path with the shot kinds of the server's own weapon step
    /// (<see cref="ShooterSnapshot.Kind"/>). The direction is checked against the look turned by the enforced recoil
    /// offset (<see cref="ShooterSnapshot.ShotLook"/>, the same <see cref="AimMath.ShotLook"/> the owner aims with). Bullets
    /// and pellets: the client's un-spread direction is turned by the server's spread (<see cref="SpreadModel"/>: authored
    /// pellets shared, jitter and every cone sample from a per-match secret in Hybrid mode), all rays in one rewind, hits
    /// beyond the weapon's max range dropped. Projectiles go to <see cref="ServerProjectiles"/>, melee swings to
    /// <see cref="ServerMelee"/>. Every hit and every resolved request goes to <see cref="ResultSink"/> (the damage service),
    /// also for requests that waited for their input. A shooter's requests for inputs that ran after its death are
    /// <see cref="FireVerdict.RejectedDead"/>. A view time far older than the latency estimate is counted
    /// (<see cref="FireStats.ViewTimeSuspect"/>), not enforced.
    /// </para>
    /// <para>
    /// Causality (review round 4): the view time must be before the server tick the request arrived in and before the
    /// server tick in which its input was simulated (the client drew it before it sent that input), so a request sent
    /// late cannot pair an old Fire press (and the eye of that tick) with target poses the client saw after it. The view
    /// checks a waiting request can pass are done when it arrives, and so is its target filter
    /// (<see cref="HitboxHistory.CollectTargets"/>): a despawn report or despawn while it waits does not change it.
    /// </para>
    /// <para>
    /// Counts what each account does (<see cref="ShooterRecord"/>, ADR 042). The numbers change nothing about a shot.
    /// </para>
    /// </summary>
    public sealed class HitValidationService : IHitValidationService, IShooterRecords
    {
        /// <summary>
        /// Ticks allowed on top of the shooter's measured round trip and the interpolation delay: the view clock
        /// averages a little behind its 3-tick target and jitters (measured 3.0-3.8 ticks behind the newest state), and
        /// the shot and the ping it is compared with each wait up to a tick for a send or a read.
        /// </summary>
        public const int AlignmentTicks = 3;

        /// <summary>
        /// The longest round trip lag compensation covers, ticks: ceil(<see cref="NetworkTimings.MaxLagCompensationSeconds"/>
        /// x 30) = 8 for 250 ms.
        /// </summary>
        public static readonly int MaxRoundTripTicks =
            Mathf.CeilToInt(NetworkTimings.MaxLagCompensationSeconds * NetworkTimings.ServerTickRate);

        /// <summary>
        /// Hard limit for any shooter: the oldest view time that is ever rewound, in ticks before the server tick the
        /// shot arrived in. <see cref="MaxRoundTripTicks"/> (8) + <see cref="NetworkTimings.InterpolationDelayTicks"/>
        /// (3) + <see cref="AlignmentTicks"/> (3) = 14 (<see cref="MaxAgeTicks"/> at the round-trip cap). A shot may then
        /// wait up to <see cref="ShotRules.MaxBufferTimeoutTicks"/> for its input, so the history needs this many ticks
        /// plus that plus the interpolation partner (<see cref="HitboxHistory.DefaultCapacity"/>).
        /// </summary>
        public static readonly int MaxRewindTicks =
            MaxRoundTripTicks + NetworkTimings.InterpolationDelayTicks + AlignmentTicks;

        /// <summary>
        /// The oldest view time accepted from a shooter, in ticks before the server tick the shot arrived in: its measured
        /// round trip (the state travels to the client, the shot back; capped at <see cref="MaxRoundTripTicks"/>) plus
        /// the interpolation delay plus <see cref="AlignmentTicks"/>. A client on a 10 ms connection therefore gets about
        /// 6-7 ticks, not 14. Older shots are rejected (<see cref="FireVerdict.RejectedTooOld"/>). A round trip that
        /// was not measured yet (<see cref="RoundTripEstimate.NotMeasured"/>, NaN) gets the cap; a negative one 0.
        /// </summary>
        public static double MaxAgeTicks(double roundTripTicks)
        {
            var roundTrip = double.IsNaN(roundTripTicks) ? MaxRoundTripTicks
                : roundTripTicks > 0d ? Math.Min(roundTripTicks, MaxRoundTripTicks)
                : 0d;
            return roundTrip + NetworkTimings.InterpolationDelayTicks + AlignmentTicks;
        }

        /// <summary>At most this many rays per shot (the weapon definitions' wire limit: 16 pellets).</summary>
        public const int MaxPellets = 16;

        private readonly HitboxHistory _history;
        private readonly ILevelRaycaster _level;
        private readonly Dictionary<int, ShooterInputs> _shooters = new Dictionary<int, ShooterInputs>();
        private readonly Stack<ArrivalTargets> _targetPool = new Stack<ArrivalTargets>();
        private readonly StringBuilder _line = new StringBuilder(256);
        private readonly ServerProjectiles _projectiles;
        private readonly ServerMelee _melee;
        private readonly Action<IHitTargetFilter> _releaseTargets;
        private readonly ShooterRecords _records = new ShooterRecords();
        private readonly CountingSink _countingSink;
        private FireStats _stats;
        private bool _hasClaimedPose;
        private HitboxPose _claimedPose;
        private SpreadSeedMode _spreadMode = SpreadSeedMode.Hybrid;

        // The rays of the shot being evaluated: emitted to the sink only when the shot is not rejected (no allocation).
        private readonly PendingHit[] _pendingHits = new PendingHit[MaxPellets];

        // The air each pellet of the shot being evaluated crossed (ADR 024 W4), handed on once the shot is in the bound.
        private readonly ShotPass[] _passes = new ShotPass[MaxPellets];
        private int _passCount;
        private int _pendingCount;

        // Set while a shot's targets went to a projectile or a swing (released when that ends, not after validation).
        private bool _targetsRetained;

        private struct PendingHit
        {
            public HitboxHit Hit;
            public Vector3 VictimFeet;
            public byte Pellet;
        }

        /// <summary>Used by <see cref="NetServices.HitValidation"/> (created by type name): level occlusion by Unity physics.</summary>
        public HitValidationService() : this(HitboxHistory.DefaultCapacity)
        {
        }

        public HitValidationService(int historyCapacity) : this(historyCapacity, null)
        {
        }

        /// <param name="level">Level occlusion; null = <see cref="PhysicsLevelRaycaster"/> (tests pass fake geometry).</param>
        public HitValidationService(int historyCapacity, ILevelRaycaster level)
        {
            _history = new HitboxHistory(historyCapacity);
            _level = level ?? PhysicsLevelRaycaster.Instance;
            _releaseTargets = ReleaseTargets;
            _countingSink = new CountingSink(this);
            _projectiles = new ServerProjectiles(_history, _level, _releaseTargets);
            _melee = new ServerMelee(_history, _level, _releaseTargets);
            MatchSecret = NewSecret();
            WarmUp();
        }

        /// <summary>
        /// The per-match spread secret (ADR 005 W6, Hybrid): mixed into every cone sample and pellet jitter, never sent.
        /// Random per service (a new server process or <see cref="Reset"/> draws a new one); tests set it.
        /// </summary>
        public uint MatchSecret { get; set; }

        private static uint NewSecret()
        {
            var bytes = new byte[4];
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }

            return BitConverter.ToUInt32(bytes, 0);
        }

        /// <inheritdoc/>
        public IShotResultSink ResultSink { get; set; }

        /// <inheritdoc/>
        public bool ZeroSpread { get; set; }

        /// <summary>Where cone and pellet randomness comes from (ADR 005 W6; from the combat rules).</summary>
        public SpreadSeedMode SpreadSeedMode
        {
            get => _spreadMode;
            set => _spreadMode = value;
        }

        public void Configure(in CombatRulesSettings rules) => _spreadMode = rules.SpreadSeedMode;

        public int ProjectilesInFlight => _projectiles.InFlight;

        /// <summary>Melee swings waiting for (or in) their active ticks (tests).</summary>
        public int SwingsActive => _melee.Active;

        public void Tick(uint serverTick) => _projectiles.Tick(serverTick, _countingSink);

        /// <summary>For hits that come later than their shot (bullets in flight, swings): counts and hands on.</summary>
        private sealed class CountingSink : IShotResultSink
        {
            private readonly HitValidationService _service;

            public CountingSink(HitValidationService service) => _service = service;

            public void OnShotResolved(in FireSubmission submission, in FireResult result) =>
                _service.ResultSink?.OnShotResolved(submission, result);

            public void OnHit(in ShotHit hit, in WeaponSettings weapon)
            {
                if (!CrowdIds.IsCrowd(hit.VictimId))
                {
                    _service._records.Find(hit.AttackerId)?.CountHit(hit.Region, hit.DistanceCm);
                }

                _service.ResultSink?.OnHit(hit, weapon);
            }
        }

        // ------------------------------------------------------------------ numbers per account (IShooterRecords)

        public bool TryGetNumbers(Guid account, out ShooterNumbers numbers)
        {
            var known = _records.TryGet(account, out var record);
            numbers = known ? record.Numbers : default;
            return known;
        }

        public void CountKill(int entityId)
        {
            if (_records.Find(entityId) is { } record)
            {
                record.Numbers.Kills++;
            }
        }

        public void CountThrottled(int entityId, int ticks)
        {
            if (_records.Find(entityId) is { } record)
            {
                record.Numbers.Throttled += ticks;
            }
        }

        public OddSigns Judge(Guid account, uint tick, out ShooterNumbers recent)
        {
            recent = default;
            return _records.TryGet(account, out var record) ? record.Judge(tick, out recent) : OddSigns.None;
        }

        // ------------------------------------------------------------------

        public void MarkDead(int shooterId, uint serverTick)
        {
            var shooter = Shooter(shooterId);
            shooter.Dead = true;
            shooter.DeathServerTick = serverTick;
        }

        public void MarkAlive(int shooterId)
        {
            if (_shooters.TryGetValue(shooterId, out var shooter))
            {
                shooter.Dead = false;
                shooter.DeathServerTick = 0;
            }
        }

        /// <summary>
        /// Runs a rewind once on a throw-away history, so the JIT compiles that code before the first real shot (the
        /// first shot of a server otherwise took about 1 ms instead of a few microseconds).
        /// </summary>
        private static void WarmUp()
        {
            var history = new HitboxHistory(2);
            history.Record(new NetTick(1), 1, Vector3.zero, 0f);
            history.Record(new NetTick(2), 1, Vector3.right, 0f);
            var start = Stopwatch.GetTimestamp();
            using (history.Rewind(new ViewTime(1, 0.5f)))
            {
                history.Raycast(new Vector3(0f, 1f, -5f), Vector3.forward, 10f, -1, out _);
                history.Raycast(new Vector3(0f, 1f, -5f), Vector3.forward, 10f, -1, out _, WarmUpFilter.Instance);
                history.TryGetActivePose(1, out _);
            }

            _ = (Stopwatch.GetTimestamp() - start) * 1_000_000d / Stopwatch.Frequency;
        }

        private sealed class WarmUpFilter : IHitTargetFilter
        {
            public static readonly WarmUpFilter Instance = new WarmUpFilter();
            public bool CanHit(int entityId, ViewTime view) => true;
        }

        /// <summary>
        /// The players a waiting request's filter allowed when it arrived (at its view time; pooled). The live filter can
        /// change while the request waits for its input: the client's despawn report clears its acknowledgements
        /// (<see cref="SentStateLog.OnStoppedDrawing"/>), a despawned player is no longer found. The death rule still
        /// applies at every view the request's projectile or swing is tested at later (<see cref="DeadAtView"/>; review
        /// finding on round 2: a blend of the frame before a death keeps the dead player's pose).
        /// </summary>
        private sealed class ArrivalTargets : IHitTargetFilter
        {
            public readonly List<int> Allowed = new List<int>(16);
            private readonly HitValidationService _service;

            public ArrivalTargets(HitValidationService service) => _service = service;

            public bool CanHit(int entityId, ViewTime view) =>
                Allowed.Contains(entityId) && !_service.DeadAtView(entityId, view);
        }

        /// <summary>
        /// A player that died (<see cref="MarkDead"/>) is out of lag compensation (ADR 005 W10) at any view that blends into
        /// its death tick or later: it records no pose from that tick on, and a blend with only the "from" side recorded
        /// would keep that pose. The same rule as the adapter's live filter; applied by the pooled arrival filters.
        /// </summary>
        internal bool DeadAtView(int entityId, ViewTime view) => CrowdIds.IsCrowd(entityId)
            ? CrowdServices.Server != null && CrowdServices.Server.IsDeadAt(entityId, view)
            : _shooters.TryGetValue(entityId, out var player) && player.Dead &&
            view.Tick + (view.Alpha > 0f ? 1u : 0u) >= player.DeathServerTick;

        private void Release(in FireSubmission submission)
        {
            if (_targetsRetained)
            {
                _targetsRetained = false; // a projectile or swing keeps them until it ends
                return;
            }

            ReleaseTargets(submission.Targets);
        }

        private void ReleaseTargets(IHitTargetFilter filter)
        {
            if (filter is ArrivalTargets targets)
            {
                targets.Allowed.Clear();
                _targetPool.Push(targets);
            }
        }

        public FireStats Stats
        {
            get
            {
                var stats = _stats;
                stats.ProjectilesLaunched = _projectiles.Launched;
                stats.ProjectileHits = _projectiles.Hits;
                stats.ProjectileLevelHits = _projectiles.LevelHits;
                stats.ProjectilesExpired = _projectiles.Expired;
                stats.MeleeSwings = _melee.Swings;
                stats.MeleeSweeps = _melee.Sweeps;
                stats.MeleeHits = _melee.Hits;
                stats.SinkHits += _projectiles.Hits + _melee.Hits; // the hitscan loop counts its own
                stats.ProjectileChords = _projectiles.Chords;
                stats.ProjectileMicrosecondsTotal = _projectiles.MicrosecondsTotal;
                stats.ProjectileMicrosecondsMax = _projectiles.MicrosecondsMax;
                stats.MeleeMicrosecondsTotal = _melee.MicrosecondsTotal;
                stats.MeleeMicrosecondsMax = _melee.MicrosecondsMax;
                return stats;
            }
        }

        /// <summary>
        /// Which shots get a <c>[Fire]</c> line. Off by default (round 1 of Phase 3: at 60 bots the per-shot lines were
        /// most of the server log); the bootstrap sets it from <c>-fireLog</c>.
        /// </summary>
        public FireLogPolicy LogPolicy { get; set; } = FireLogPolicy.Off;

        /// <summary>Shorthand for tests and tools: true = every shot, false = none.</summary>
        public bool LogShots
        {
            get => LogPolicy.Mode != FireLogMode.Off;
            set => LogPolicy = value ? FireLogPolicy.All : FireLogPolicy.Off;
        }

        internal HitboxHistory History => _history;

        /// <summary>The shot rules in use (from <see cref="HitboxLayout.Active"/>).</summary>
        private static ShotRules Rules => HitboxLayout.Active.Shots;

        /// <summary>A standing pose with pitch 0 (tests and tools).</summary>
        public void RecordPose(NetTick tick, int entityId, Vector3 feet, float yaw) =>
            RecordPose(tick, new HitboxPose { EntityId = entityId, Feet = feet, Yaw = yaw });

        public void RecordPose(NetTick tick, in HitboxPose pose)
        {
            var restarts = _history.Restarts;
            _history.Record(tick, pose);
            if (_history.Restarts != restarts)
            {
                // Normally prevented by Reset() on server start/stop; logged once per restart, never per tick.
                Debug.LogWarning($"[Fire] hitbox history: tick went back to {tick.Value}; old poses dropped");
            }
        }

        public void Reset()
        {
            _projectiles.Clear();
            _melee.Clear();
            _history.Clear();
            _shooters.Clear();
            _records.Clear();
            _stats = default;
            _targetsRetained = false;
            MatchSecret = NewSecret();
        }

        /// <summary>Shots of <paramref name="shooterId"/> waiting for their input tick (tests and stats).</summary>
        public int PendingCount(int shooterId) => _shooters.TryGetValue(shooterId, out var s) ? s.Waiting.Count : 0;

        private ShooterInputs Shooter(int shooterId)
        {
            if (!_shooters.TryGetValue(shooterId, out var shooter))
            {
                shooter = new ShooterInputs();
                _shooters[shooterId] = shooter;
            }

            return shooter;
        }

        public void RecordShooterInput(int shooterId, in ShooterSnapshot snapshot)
        {
            var shooter = Shooter(shooterId);
            shooter.Record(snapshot);
            var waiting = shooter.Waiting;
            for (var i = 0; i < waiting.Count;)
            {
                var submission = waiting[i];
                var inputTick = submission.Request.InputTick;
                if (inputTick > snapshot.InputTick)
                {
                    i++;
                    continue;
                }

                waiting.RemoveAt(i);
                if (inputTick < snapshot.InputTick)
                {
                    // Inputs run in tick order: a later one ran, so this one was lost and never will.
                    Reject(submission, FireVerdict.RejectedInputMissing, snapshot.ServerTick);
                }
                else if (shooter.RanAfterDeath(snapshot.ServerTick))
                {
                    Reject(submission, FireVerdict.RejectedDead, snapshot.ServerTick);
                }
                else if (!snapshot.Fire)
                {
                    Reject(submission, FireVerdict.RejectedNotFired, snapshot.ServerTick);
                }
                else
                {
                    Validate(submission, snapshot, Elapsed(submission.ArrivalTick, snapshot.ServerTick),
                        snapshot.ServerTick, shooter);
                }

                Release(submission);
            }

            // A validated swing sweeps its active inputs as they run (ADR 005 W7).
            _melee.OnInput(shooterId, snapshot, shooter, _countingSink);
        }

        public FireSubmitStatus SubmitFire(in FireSubmission submission, out FireResult result)
        {
            var rules = Rules;
            var shooter = Shooter(submission.ShooterId);
            _records.Of(submission.ShooterId); // while its body is there: it may be gone when a waiting shot is decided
            var inputTick = submission.Request.InputTick;
            FireVerdict verdict;
            if (inputTick > submission.SenderTick)
            {
                verdict = FireVerdict.RejectedInputFuture;
            }
            else if (shooter.HasShot && inputTick <= shooter.LastShotInputTick)
            {
                verdict = FireVerdict.RejectedDuplicate;
            }
            else if (shooter.HasInputs && (long)inputTick + rules.InputWindowTicks < shooter.NewestInputTick)
            {
                verdict = FireVerdict.RejectedInputOld;
            }
            else if (shooter.TryGet(inputTick, out var snapshot))
            {
                shooter.HasShot = true;
                shooter.LastShotInputTick = inputTick;
                if (shooter.RanAfterDeath(snapshot.ServerTick) || !snapshot.Fire)
                {
                    result = Reject(submission, shooter.RanAfterDeath(snapshot.ServerTick)
                        ? FireVerdict.RejectedDead
                        : FireVerdict.RejectedNotFired, submission.ArrivalTick);
                    return FireSubmitStatus.Rejected;
                }

                result = Validate(submission, snapshot, 0, submission.ArrivalTick, shooter);
                if (_targetsRetained)
                {
                    _targetsRetained = false; // the shooter's live filter: nothing pooled to keep
                }

                return FireSubmitStatus.Validated;
            }
            else if (shooter.HasInputs && inputTick <= shooter.NewestInputTick)
            {
                verdict = FireVerdict.RejectedInputMissing;
            }
            else if (shooter.Dead)
            {
                // Not simulated yet, and the shooter is dead: its later inputs get no weapon step (ADR 005 W10).
                verdict = FireVerdict.RejectedDead;
            }
            else if (shooter.Waiting.Count >= rules.MaxPendingShots)
            {
                verdict = FireVerdict.RejectedOverflow;
            }
            else if ((verdict = CheckArrival(submission)) == FireVerdict.Evaluated)
            {
                // Everything about the view time is known now (ages count from the arrival, and the view must be before
                // it); so are the players the shooter may hit at it. Only the input's state is still missing.
                var buffered = submission;
                if (submission.Targets != null)
                {
                    var targets = _targetPool.Count > 0 ? _targetPool.Pop() : new ArrivalTargets(this);
                    var start = Stopwatch.GetTimestamp();
                    _history.CollectTargets(submission.Request.GetViewTime(), submission.ShooterId, submission.Targets,
                        targets.Allowed);
                    ShotTimes.Arrival.Add((Stopwatch.GetTimestamp() - start) * 1_000_000d / Stopwatch.Frequency);
                    buffered.Targets = targets;
                }

                shooter.HasShot = true;
                shooter.LastShotInputTick = inputTick;
                shooter.Waiting.Add(buffered);
                result = new FireResult { Hit = HitboxHit.Miss, InputTick = inputTick };
                return FireSubmitStatus.Buffered;
            }

            result = Reject(submission, verdict, submission.ArrivalTick);
            return FireSubmitStatus.Rejected;
        }

        public void UpdateShooter(int shooterId, uint serverTick)
        {
            if (!_shooters.TryGetValue(shooterId, out var shooter) || shooter.Waiting.Count == 0)
            {
                return;
            }

            var timeout = Rules.BufferTimeoutTicks;
            var waiting = shooter.Waiting;
            for (var i = 0; i < waiting.Count;)
            {
                if (Elapsed(waiting[i].ArrivalTick, serverTick) > timeout)
                {
                    var submission = waiting[i];
                    waiting.RemoveAt(i);
                    Reject(submission, FireVerdict.TimedOut, serverTick);
                    Release(submission);
                }
                else
                {
                    i++;
                }
            }
        }

        public void ForgetShooter(int shooterId)
        {
            _projectiles.Forget(shooterId);
            _melee.Forget(shooterId);
            if (_shooters.TryGetValue(shooterId, out var shooter))
            {
                foreach (var submission in shooter.Waiting)
                {
                    Reject(submission, FireVerdict.TimedOut, submission.ArrivalTick);
                    Release(submission);
                }

                _shooters.Remove(shooterId);
            }

            _records.ForgetBody(shooterId);
        }

        private static int Elapsed(uint from, uint to) => to > from ? (int)Math.Min(to - from, int.MaxValue) : 0;

        /// <summary>
        /// The checks a request that must wait for its input can pass or fail when it arrives: a valid direction and view
        /// time, a view time before the arrival tick (<see cref="CheckView"/>) and within the shooter's window. Evaluated =
        /// passed. The rest (the causality limit of the input's server tick, the direction bound) needs the input's state.
        /// </summary>
        private FireVerdict CheckArrival(in FireSubmission submission)
        {
            var request = submission.Request;
            if (!IsFinite(request.Direction) || request.Direction.sqrMagnitude < 1e-6f)
            {
                return FireVerdict.RejectedInvalid;
            }

            var view = request.GetViewTime();
            return CheckView(view, submission.ArrivalTick, submission.ArrivalTick - view.Value,
                MaxAgeTicks(submission.RoundTripTicks));
        }

        /// <summary>
        /// The view-time checks. <paramref name="limitTick"/>: the view time (plus the next tick when alpha &gt; 0, the
        /// state it was blended towards) must be before it, i.e. the client had received every state it drew before the
        /// request (arrival tick) and before the shot's input (the server tick that input was simulated in) was sent.
        /// Honest clients always meet it (a host draws the tick before the one it fires in); a client that sends an old
        /// Fire press late with its current view time does not.
        /// </summary>
        private FireVerdict CheckView(ViewTime view, uint limitTick, double ageTicks, double maxAgeTicks)
        {
            if (!view.IsValid)
            {
                return FireVerdict.RejectedInvalid;
            }

            if (_history.FrameCount == 0)
            {
                return FireVerdict.NoHistory;
            }

            var viewEnd = (long)view.Tick + (view.Alpha > 0f ? 1 : 0);
            if (viewEnd >= limitTick || viewEnd > _history.NewestTick.Value)
            {
                // Newer than the client can have drawn, or than anything recorded (the current tick is not recorded yet).
                return FireVerdict.RejectedFuture;
            }

            if (ageTicks > maxAgeTicks || view.Tick < _history.OldestTick.Value)
            {
                return FireVerdict.RejectedTooOld;
            }

            return FireVerdict.Evaluated;
        }

        private FireResult Reject(in FireSubmission submission, FireVerdict verdict, uint serverTick)
        {
            var request = submission.Request;
            var view = request.GetViewTime();
            var result = new FireResult
            {
                Verdict = verdict,
                Hit = HitboxHit.Miss,
                InputTick = request.InputTick,
                AgeTicks = submission.ArrivalTick - view.Value,
                MaxAgeTicks = MaxAgeTicks(submission.RoundTripTicks),
                BufferedTicks = Elapsed(submission.ArrivalTick, serverTick),
                DirectionErrorDegrees = float.NaN,
                AllowedDegrees = float.NaN,
            };

            CountAndLog(submission, result);
            return result;
        }

        private FireResult Validate(in FireSubmission submission, in ShooterSnapshot shooter, int bufferedTicks,
            uint nowTick, ShooterInputs inputs)
        {
            var result = Evaluate(submission, shooter, nowTick, inputs);
            result.BufferedTicks = bufferedTicks;
            CountAndLog(submission, result);
            return result;
        }

        /// <summary>
        /// Validates a shot whose input was simulated (the shooter's state after it is <paramref name="shooter"/>),
        /// counts and logs it: the synchronous core of <see cref="SubmitFire"/> (tests call it directly).
        /// </summary>
        /// <param name="serverTick">The tick the request arrived in (the view time's age counts from it).</param>
        public FireResult ValidateFire(int shooterId, int shooterClientId, in ShooterSnapshot shooter, NetTick serverTick,
            double shooterRoundTripTicks, in FireRequest request, in FireClaim claim, IHitTargetFilter targets = null)
        {
            var submission = new FireSubmission
            {
                ShooterId = shooterId,
                ShooterClientId = shooterClientId,
                ArrivalTick = serverTick.Value,
                SenderTick = request.InputTick,
                RoundTripTicks = shooterRoundTripTicks,
                Request = request,
                Claim = claim,
                HasClaim = true,
                Targets = targets,
            };
            var result = Validate(submission, shooter, 0, serverTick.Value, Shooter(shooterId));
            _targetsRetained = false; // the caller's filter: nothing pooled
            return result;
        }

        /// <summary>
        /// The weapon's hit range, metres: its <see cref="WeaponSettings.MaxRangeCm"/> within the shot rules' range (a
        /// weapon without one, e.g. a default in tests, uses the rules' range).
        /// </summary>
        public static float WeaponRange(in WeaponSettings weapon, float rulesRange) =>
            weapon.MaxRangeCm > 0 ? Mathf.Min(rulesRange, weapon.MaxRangeCm / 100f) : rulesRange;

        /// <summary>
        /// The spread cone of a shot, millidegrees (ADR 005 W6): hip or ADS base + moving penalty + bloom of the spray
        /// index, x the crouch factor; 0 with <see cref="ZeroSpread"/>.
        /// </summary>
        public int ConeMillideg(in ShooterSnapshot shooter) =>
            ZeroSpread ? 0 : SpreadModel.ConeMillideg(shooter.Weapon, shooter.SprayIndex, shooter.Aiming,
                shooter.Posture == Posture.Crouch, shooter.SpeedCmPerS);

        /// <summary>
        /// The direction of ray <paramref name="pellet"/> of a shot: the client's un-spread <paramref name="direction"/>
        /// turned by the server's spread offset (<see cref="SpreadModel.PelletOffset"/>, seeded by shooter and input tick;
        /// the secret part from <see cref="MatchSecret"/> in Hybrid mode).
        /// </summary>
        public Vector3 PelletDirection(int shooterId, in ShooterSnapshot shooter, Vector3 direction, int coneMillideg,
            int pellet)
        {
            if (coneMillideg <= 0)
            {
                return direction;
            }

            SpreadModel.PelletOffset(shooter.Weapon, coneMillideg, pellet,
                SpreadModel.SharedSeed(shooterId, shooter.InputTick),
                SpreadModel.SecretSeed(MatchSecret, shooterId, shooter.InputTick), _spreadMode, out var pitch, out var yaw);
            return AimMath.Turn(direction, pitch, yaw);
        }

        private FireResult Evaluate(in FireSubmission submission, in ShooterSnapshot shooter, uint nowTick,
            ShooterInputs inputs)
        {
            var rules = Rules;
            var shooterId = submission.ShooterId;
            var request = submission.Request;
            var claim = submission.Claim;
            var targets = submission.Targets;
            var serverTick = submission.ArrivalTick;
            var result = new FireResult
            {
                Hit = HitboxHit.Miss,
                InputTick = request.InputTick,
                HasOrigin = true,
                Origin = shooter.Eye,
                DirectionErrorDegrees = float.NaN,
                AllowedDegrees = float.NaN,
                LevelDistance = rules.MaxRange,
                Kind = shooter.Kind,
                NoiseRadiusCm = shooter.Weapon.NoiseRadiusCm,
            };
            var view = request.GetViewTime();
            result.AgeTicks = serverTick - view.Value;
            result.MaxAgeTicks = MaxAgeTicks(submission.RoundTripTicks);
            var direction = request.Direction;
            _hasClaimedPose = false;
            _pendingCount = 0;
            _passCount = 0;

            if (!IsFinite(direction) || direction.sqrMagnitude < 1e-6f || !IsFinite(result.Origin))
            {
                result.Verdict = FireVerdict.RejectedInvalid;
                return result;
            }

            if ((result.Verdict = CheckView(view, Math.Min(serverTick, shooter.ServerTick), result.AgeTicks,
                    result.MaxAgeTicks)) != FireVerdict.Evaluated)
            {
                return result; // rejected for its view time (invalid, no history, not before its arrival or its input's server tick, too old)
            }

            // Valve-style cross-check (ADR 005 W7), counted only: the claimed view against the latency estimate.
            if (!double.IsNaN(submission.RoundTripTicks))
            {
                var expected = serverTick - Math.Max(0d, submission.RoundTripTicks) * 0.5d - NetworkTimings.InterpolationDelayTicks;
                result.ViewTimeSuspect = view.Value < expected - rules.ViewTimeSuspectTicks;
            }

            if (shooter.Kind == ShotKind.Melee)
            {
                // The swing is swept from the server's own eye and look on its active inputs; the request only names its
                // start and the view time. One target per swing (ServerMelee).
                result.SwingRegistered = true;
                _targetsRetained = true;
                _melee.Start(new SwingStart
                {
                    ShooterId = shooterId,
                    ShooterClientId = submission.ShooterClientId,
                    InputTick = shooter.InputTick,
                    View = view,
                    WeaponIndex = shooter.WeaponIndex,
                    AmmoKey = shooter.AmmoKey,
                    Targets = targets,
                }, inputs, _countingSink);
                return result;
            }

            direction.Normalize();
            var origin = result.Origin;
            var range = rules.MaxRange;
            var weaponRange = WeaponRange(shooter.Weapon, range);
            var projectile = shooter.Kind == ShotKind.Projectile;
            var cone = ConeMillideg(shooter);
            var pellets = projectile ? 1 : Mathf.Clamp(shooter.Weapon.PelletCount, 1, MaxPellets);
            result.Pellets = projectile ? 0 : pellets;

            // Static level geometry: no rewind. The shot never reaches anything behind the first surface.
            if (!_level.Raycast(origin, direction, range, out var levelDistance) || levelDistance > range)
            {
                levelDistance = range;
            }

            result.LevelDistance = levelDistance;
            var anyHit = false;
            var anyBlocked = false;

            // Rewind, raycast, restore: the part that must stay well under 0.2 ms per shot (M6). The raycast covers
            // the whole range, so a player behind the wall is seen (WORLD_BLOCKED) and the direction check knows how
            // far the aim point can have been. Every pellet is tested inside the same rewind.
            float near;
            var start = Stopwatch.GetTimestamp();
            using (var scope = _history.Rewind(view))
            {
                _history.Raycast(origin, direction, range, shooterId, out var central, targets);

                // Where the shot first comes within the near-miss margin of a hitbox it may hit: the parallax distance
                // of a shot aimed at a near player that misses it by a little (alignment, a silhouette edge).
                near = central.IsHit ? central.Distance : range;
                if (rules.NearMissMargin > 0f &&
                    _history.Raycast(origin, direction, near, shooterId, out var graze, targets, rules.NearMissMargin) &&
                    graze.Distance > 0f) // an eye inside the margin of a body it does not hit says nothing about the aim
                {
                    near = graze.Distance;
                }

                if (!projectile)
                {
                    var nearest = float.PositiveInfinity;
                    for (var p = 0; p < pellets; p++)
                    {
                        HitboxHit hit;
                        float pelletLevel;
                        var pelletDirection = direction;
                        if (p == 0 && cone <= 0)
                        {
                            hit = central; // no spread: the client's ray itself
                            pelletLevel = levelDistance;
                        }
                        else
                        {
                            pelletDirection = PelletDirection(shooterId, shooter, direction, cone, p);
                            if (!_level.Raycast(origin, pelletDirection, range, out pelletLevel) || pelletLevel > range)
                            {
                                pelletLevel = range;
                            }

                            _history.Raycast(origin, pelletDirection, range, shooterId, out hit, targets);
                        }

                        // The air this pellet crossed: up to the level, the weapon's range or the player it stops in.
                        var passed = Mathf.Min(pelletLevel, weaponRange);
                        if (hit.IsHit && hit.Distance < passed)
                        {
                            passed = hit.Distance;
                        }

                        _passes[_passCount++] = new ShotPass
                        {
                            Origin = origin, Direction = pelletDirection, Distance = passed, ShooterId = shooterId,
                            ShooterClientId = submission.ShooterClientId, Kind = shooter.Kind, Tick = nowTick,
                        };

                        if (!hit.IsHit)
                        {
                            continue;
                        }

                        if (hit.Distance > pelletLevel)
                        {
                            anyBlocked = true; // behind the wall: the wall was hit
                            continue;
                        }

                        if (hit.Distance > weaponRange)
                        {
                            result.OutOfRange = true;
                            continue;
                        }

                        anyHit = true;
                        _history.TryGetActivePose(hit.EntityId, out var victim);
                        _pendingHits[_pendingCount++] = new PendingHit { Hit = hit, VictimFeet = victim.Feet, Pellet = (byte)p };
                        if (hit.Distance < nearest)
                        {
                            nearest = hit.Distance;
                            result.Hit = hit;
                        }
                    }
                }

                result.Rewound = scope.View;
                result.RewindMicroseconds = (Stopwatch.GetTimestamp() - start) * 1_000_000d / Stopwatch.Frequency;

                // Diagnostics only (not timed): the rewound pose of the player the client claims it hit.
                _hasClaimedPose = claim.IsHit && _history.TryGetActivePose(claim.TargetId, out _claimedPose);
            }

            // The camera picked the aim point; the eye shoots at it. The nearer that point, the further the shot may
            // turn from the camera's look, which is the input's look turned by the enforced recoil offset (ADR 005 W5):
            // what the shot reaches (or nearly reaches) first bounds it.
            var reached = Mathf.Min(near, levelDistance);
            result.AllowedDegrees = rules.AllowedDeviationDegrees(reached);
            result.DirectionErrorDegrees = Vector3.Angle(direction, shooter.ShotLook);
            result.Blocked = !anyHit && anyBlocked;
            result.PelletHits = _pendingCount;
            result.Verdict = FireVerdict.Evaluated;
            if (!(result.DirectionErrorDegrees <= result.AllowedDegrees))
            {
                if (anyHit || projectile)
                {
                    // A hit the input's look cannot have aimed at: the cheat signal. No ray of it counts. A projectile's
                    // hits come later, so one outside the bound is never launched (it could still hit).
                    result.Verdict = FireVerdict.RejectedDirection;
                    result.Hit = HitboxHit.Miss;
                    result.PelletHits = 0;
                    _pendingCount = 0;
                    return result;
                }

                // A miss has no effect, so there is nothing to reject (an honest near miss lands here too).
                result.OutsideTolerance = true;
            }

            if (projectile)
            {
                // The bullet flies in the shooter's timeline (ServerProjectiles): spread applied once, hits later.
                result.ProjectileLaunched = true;
                _targetsRetained = true;
                _projectiles.Launch(new ProjectileLaunch
                {
                    ShooterId = shooterId,
                    ShooterClientId = submission.ShooterClientId,
                    InputTick = shooter.InputTick,
                    ShotServerTick = shooter.ServerTick,
                    View = view,
                    Origin = origin,
                    Direction = PelletDirection(shooterId, shooter, direction, cone, 0),
                    Weapon = shooter.Weapon,
                    WeaponIndex = shooter.WeaponIndex,
                    AmmoKey = shooter.AmmoKey,
                    Targets = targets,
                }, nowTick, _countingSink);
                return result;
            }

            if (!result.OutsideTolerance)
            {
                for (var i = 0; i < _passCount; i++)
                {
                    ShotPasses.Raise(_passes[i]);
                }
            }

            _passCount = 0;
            var sink = ResultSink;
            var isCounted = false; // a shot is one hit, however many pellets: the first one on a player tells where
            for (var i = 0; i < _pendingCount; i++)
            {
                ref readonly var pending = ref _pendingHits[i];
                _stats.SinkHits++;
                if (!isCounted && !CrowdIds.IsCrowd(pending.Hit.EntityId))
                {
                    isCounted = true;
                    _records.Of(shooterId)?.CountHit(pending.Hit.Region, Mathf.RoundToInt(pending.Hit.Distance * 100f));
                }

                sink?.OnHit(new ShotHit
                {
                    AttackerId = shooterId,
                    AttackerClientId = submission.ShooterClientId,
                    VictimId = pending.Hit.EntityId,
                    Region = pending.Hit.Region,
                    Part = pending.Hit.Part,
                    Pellet = pending.Pellet,
                    DistanceCm = Mathf.RoundToInt(pending.Hit.Distance * 100f),
                    Kind = shooter.Kind,
                    InputTick = shooter.InputTick,
                    ShotServerTick = shooter.ServerTick,
                    WeaponIndex = shooter.WeaponIndex,
                    AmmoKey = shooter.AmmoKey,
                    Origin = origin,
                    VictimFeet = pending.VictimFeet,
                }, shooter.Weapon);
            }

            _pendingCount = 0;
            return result;
        }

        private void CountAndLog(in FireSubmission submission, in FireResult result)
        {
            var index = _stats.Shots;
            Count(result, submission.Claim, submission.HasClaim);
            _records.Of(submission.ShooterId)?.Count(result, submission.RoundTripTicks);
            if (LogPolicy.ShouldLog(result.Verdict != FireVerdict.Evaluated, index))
            {
                Log(submission, result);
            }

            ResultSink?.OnShotResolved(submission, result);
        }

        private void Count(in FireResult result, in FireClaim claim, bool hasClaim)
        {
            _stats.Shots++;
            _stats.Verdicts.Add(result.Verdict);
            if (result.BufferedTicks > 0)
            {
                _stats.Buffered++;
                _stats.BufferedTicksMax = Math.Max(_stats.BufferedTicksMax, result.BufferedTicks);
            }

            if (result.Verdict != FireVerdict.Evaluated)
            {
                _stats.Rejected++;
                switch (result.Verdict)
                {
                    case FireVerdict.RejectedDirection:
                        _stats.DirectionRejected++;
                        break;
                    case FireVerdict.TimedOut:
                        _stats.TimedOut++;
                        break;
                    case FireVerdict.RejectedInputFuture:
                    case FireVerdict.RejectedInputOld:
                    case FireVerdict.RejectedNotFired:
                    case FireVerdict.RejectedInputMissing:
                    case FireVerdict.RejectedDuplicate:
                    case FireVerdict.RejectedOverflow:
                        _stats.InputTickRejected++;
                        break;
                }

                return;
            }

            if (result.Blocked)
            {
                _stats.Blocked++;
            }

            if (result.OutsideTolerance)
            {
                _stats.DirectionMissed++;
            }

            if (result.ViewTimeSuspect)
            {
                _stats.ViewTimeSuspect++;
            }

            if (result.OutOfRange)
            {
                _stats.OutOfRange++;
            }

            if (result.Kind == ShotKind.Pellets)
            {
                _stats.Pellets += result.Pellets;
                _stats.PelletHits += result.PelletHits;
            }

            if (!result.SwingRegistered)
            {
                // A swing start runs no rewind (its sweeps are timed in ServerMelee): kept out of the mean.
                _stats.RewindSamples++;
                _stats.RewindMicrosecondsTotal += result.RewindMicroseconds;
                _stats.RewindMicrosecondsMax = Math.Max(_stats.RewindMicrosecondsMax, result.RewindMicroseconds);
                ShotTimes.Rewind.Add(result.RewindMicroseconds);
            }
            var server = result.Hit.IsHit;
            if (server)
            {
                _stats.ServerHits++;
            }

            if (!hasClaim || result.ProjectileLaunched || result.SwingRegistered)
            {
                return; // no debug claim, or a kind whose hits come later (projectile, swing): nothing to compare
            }

            _stats.Claimed++;
            var client = claim.IsHit;
            if (client)
            {
                _stats.ClientHits++;
            }

            if (client && server)
            {
                if (claim.TargetId == result.Hit.EntityId)
                {
                    _stats.Confirmed++;
                }
                else
                {
                    _stats.Mismatched++;
                }
            }
            else if (client)
            {
                _stats.ClientOnly++;
            }
            else if (server)
            {
                _stats.ServerOnly++;
            }
        }

        private void Log(in FireSubmission submission, in FireResult result)
        {
            var shooterId = submission.ShooterId;
            var shooterClientId = submission.ShooterClientId;
            var request = submission.Request;
            var claim = submission.Claim;
            var hasClaim = submission.HasClaim;
            var c = CultureInfo.InvariantCulture;
            _line.Clear();
            _line.Append("[Fire] shooter obj ").Append(shooterId).Append(" (client ").Append(shooterClientId)
                .Append(") input ").Append(request.InputTick)
                .Append(result.HasOrigin ? " (origin: server state after it" : " (origin: none")
                .Append(", buffered ").Append(result.BufferedTicks).Append(" tick(s))")
                .Append(" view ").Append(request.Tick).Append('+').Append(request.Alpha.ToString("0.00", c))
                .Append(", age ").Append(result.AgeTicks.ToString("0.00", c)).Append(" of max ")
                .Append(result.MaxAgeTicks.ToString("0.00", c)).Append(" tick(s)");
            if (!float.IsNaN(result.DirectionErrorDegrees))
            {
                _line.Append(" | dir error ").Append(result.DirectionErrorDegrees.ToString("0.00", c)).Append(" of ")
                    .Append(result.AllowedDegrees.ToString("0.00", c)).Append(" deg")
                    .Append(result.OutsideTolerance ? " (outside: a miss)" : string.Empty).Append(", level at ")
                    .Append(result.LevelDistance.ToString("0.00", c)).Append(" m");
            }

            if (hasClaim && result.HasOrigin && IsFinite(claim.ClientOrigin))
            {
                _line.Append(", client origin off ").Append(Vector3.Distance(claim.ClientOrigin, result.Origin).ToString("0.000", c))
                    .Append(" m");
            }

            if (result.Verdict != FireVerdict.Evaluated)
            {
                _line.Append(" | ").Append(result.Verdict);
                Debug.Log(_line.ToString());
                return;
            }

            _line.Append(", ").Append(result.Kind);
            if (result.Pellets > 1)
            {
                _line.Append(' ').Append(result.PelletHits).Append('/').Append(result.Pellets).Append(" pellets hit");
            }

            if (result.ViewTimeSuspect)
            {
                _line.Append(", VIEW TIME SUSPECT");
            }

            _line.Append(", rewound to ").Append(result.Rewound.ToString())
                .Append(" | client: ").Append(hasClaim ? Describe(claim.IsHit, claim.TargetId, claim.Region, claim.Distance) : "no claim")
                .Append(" | server: ").Append(Describe(result.Hit.IsHit, result.Hit.EntityId, result.Hit.Region, result.Hit.Distance))
                .Append(" | ").Append(result.Blocked ? "WORLD_BLOCKED"
                    : result.ProjectileLaunched ? "PROJECTILE (hits as it flies)"
                    : result.SwingRegistered ? "SWING (swept on its active ticks)"
                    : hasClaim ? Verdict(claim, result.Hit)
                    : result.Hit.IsHit ? "SERVER HIT" : "server miss");

            // How far the client's view of the target was from the rewound pose: the view-time alignment error.
            if (hasClaim && claim.IsHit && _hasClaimedPose)
            {
                _line.Append(" | target offset ").Append(Vector3.Distance(claim.TargetPose.Feet, _claimedPose.Feet).ToString("0.000", c)).Append(" m");
                if (_claimedPose.Posture != Posture.Stand || claim.TargetPose.Posture != _claimedPose.Posture)
                {
                    _line.Append(", posture ").Append(_claimedPose.Posture);
                    if (claim.TargetPose.Posture != _claimedPose.Posture)
                    {
                        _line.Append(" (client drew ").Append(claim.TargetPose.Posture).Append(')');
                    }
                }

                if (_history.TryFindClosestTick(claim.TargetId, claim.TargetPose.Feet, out var closest, out var closestDistance))
                {
                    _line.Append(" (closest tick ").Append(closest.Value).Append(", ")
                        .Append(((long)closest.Value - result.Rewound.Tick).ToString("+0;-0;0", c)).Append(", ")
                        .Append(closestDistance.ToString("0.00", c)).Append(" m)");
                }
            }

            _line.Append(" | rewind ").Append(result.RewindMicroseconds.ToString("0.0", c)).Append(" us");
            Debug.Log(_line.ToString());
        }

        private static string Describe(bool hit, int target, HitboxRegion region, float distance) =>
            hit
                ? $"HIT obj {target} {region} at {distance.ToString("0.00", CultureInfo.InvariantCulture)} m"
                : "miss";

        private static string Verdict(in FireClaim claim, in HitboxHit hit)
        {
            if (claim.IsHit && hit.IsHit)
            {
                return claim.TargetId == hit.EntityId ? "CONFIRMED" : "MISMATCH";
            }

            return claim.IsHit ? "CLIENT ONLY" : hit.IsHit ? "SERVER ONLY" : "both miss";
        }

        private static bool IsFinite(Vector3 v) =>
            !float.IsNaN(v.x) && !float.IsNaN(v.y) && !float.IsNaN(v.z) &&
            !float.IsInfinity(v.x) && !float.IsInfinity(v.y) && !float.IsInfinity(v.z);
    }
}
