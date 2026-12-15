using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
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
    /// Phase 3 adds damage on top of the same result.
    /// <para>
    /// Causality (review round 4): the view time must be before the server tick the request arrived in and before the
    /// server tick in which its input was simulated (the client drew it before it sent that input), so a request sent
    /// late cannot pair an old Fire press (and the eye of that tick) with target poses the client saw after it. The view
    /// checks a waiting request can pass are done when it arrives, and so is its target filter
    /// (<see cref="HitboxHistory.CollectTargets"/>): a despawn report or despawn while it waits does not change it.
    /// </para>
    /// </summary>
    public sealed class HitValidationService : IHitValidationService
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

        private readonly HitboxHistory _history;
        private readonly ILevelRaycaster _level;
        private readonly Dictionary<int, ShooterInputs> _shooters = new Dictionary<int, ShooterInputs>();
        private readonly Stack<ArrivalTargets> _targetPool = new Stack<ArrivalTargets>();
        private readonly StringBuilder _line = new StringBuilder(256);
        private FireStats _stats;
        private bool _hasClaimedPose;
        private HitboxPose _claimedPose;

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
            WarmUp();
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
        /// (<see cref="SentStateLog.OnStoppedDrawing"/>), a despawned player is no longer found.
        /// </summary>
        private sealed class ArrivalTargets : IHitTargetFilter
        {
            public readonly List<int> Allowed = new List<int>(16);
            public bool CanHit(int entityId, ViewTime view) => Allowed.Contains(entityId);
        }

        private void Release(in FireSubmission submission)
        {
            if (submission.Targets is ArrivalTargets targets)
            {
                targets.Allowed.Clear();
                _targetPool.Push(targets);
            }
        }

        public FireStats Stats => _stats;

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
            _history.Clear();
            _shooters.Clear();
            _stats = default;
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
                else if (!snapshot.Fire)
                {
                    Reject(submission, FireVerdict.RejectedNotFired, snapshot.ServerTick);
                }
                else
                {
                    Validate(submission, snapshot, Elapsed(submission.ArrivalTick, snapshot.ServerTick));
                }

                Release(submission);
            }
        }

        public FireSubmitStatus SubmitFire(in FireSubmission submission, out FireResult result)
        {
            var rules = Rules;
            var shooter = Shooter(submission.ShooterId);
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
                if (!snapshot.Fire)
                {
                    result = Reject(submission, FireVerdict.RejectedNotFired, submission.ArrivalTick);
                    return FireSubmitStatus.Rejected;
                }

                result = Validate(submission, snapshot, 0);
                return FireSubmitStatus.Validated;
            }
            else if (shooter.HasInputs && inputTick <= shooter.NewestInputTick)
            {
                verdict = FireVerdict.RejectedInputMissing;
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
                    var targets = _targetPool.Count > 0 ? _targetPool.Pop() : new ArrivalTargets();
                    _history.CollectTargets(submission.Request.GetViewTime(), submission.ShooterId, submission.Targets,
                        targets.Allowed);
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
            if (!_shooters.TryGetValue(shooterId, out var shooter))
            {
                return;
            }

            foreach (var submission in shooter.Waiting)
            {
                Reject(submission, FireVerdict.TimedOut, submission.ArrivalTick);
                Release(submission);
            }

            _shooters.Remove(shooterId);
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

        private FireResult Validate(in FireSubmission submission, in ShooterSnapshot shooter, int bufferedTicks)
        {
            var result = Evaluate(submission.ShooterId, shooter, new NetTick(submission.ArrivalTick),
                submission.RoundTripTicks, submission.Request, submission.Claim, submission.Targets);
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
            return Validate(submission, shooter, 0);
        }

        private FireResult Evaluate(int shooterId, in ShooterSnapshot shooter, NetTick serverTick,
            double shooterRoundTripTicks, in FireRequest request, in FireClaim claim, IHitTargetFilter targets)
        {
            var rules = Rules;
            var result = new FireResult
            {
                Hit = HitboxHit.Miss,
                InputTick = request.InputTick,
                HasOrigin = true,
                Origin = shooter.Eye,
                DirectionErrorDegrees = float.NaN,
                AllowedDegrees = float.NaN,
                LevelDistance = rules.MaxRange,
            };
            var view = request.GetViewTime();
            result.AgeTicks = serverTick.Value - view.Value;
            result.MaxAgeTicks = MaxAgeTicks(shooterRoundTripTicks);
            var direction = request.Direction;
            _hasClaimedPose = false;

            if (!IsFinite(direction) || direction.sqrMagnitude < 1e-6f || !IsFinite(result.Origin))
            {
                result.Verdict = FireVerdict.RejectedInvalid;
            }
            else if ((result.Verdict = CheckView(view, Math.Min(serverTick.Value, shooter.ServerTick), result.AgeTicks,
                         result.MaxAgeTicks)) != FireVerdict.Evaluated)
            {
                // Rejected for its view time (invalid, no history, not before its arrival or its input's server tick, too old).
            }
            else
            {
                direction.Normalize();
                var origin = result.Origin;
                var range = rules.MaxRange;

                // Static level geometry: no rewind. The shot never reaches anything behind the first surface.
                if (!_level.Raycast(origin, direction, range, out var levelDistance) || levelDistance > range)
                {
                    levelDistance = range;
                }

                result.LevelDistance = levelDistance;

                // Rewind, raycast, restore: the part that must stay well under 0.2 ms per shot (M6). The raycast covers
                // the whole range, so a player behind the wall is seen (WORLD_BLOCKED) and the direction check knows how
                // far the aim point can have been.
                float near;
                var start = Stopwatch.GetTimestamp();
                using (var scope = _history.Rewind(view))
                {
                    _history.Raycast(origin, direction, range, shooterId, out result.Hit, targets);

                    // Where the shot first comes within the near-miss margin of a hitbox it may hit: the parallax distance
                    // of a shot aimed at a near player that misses it by a little (alignment, a silhouette edge).
                    near = result.Hit.IsHit ? result.Hit.Distance : range;
                    if (rules.NearMissMargin > 0f &&
                        _history.Raycast(origin, direction, near, shooterId, out var graze, targets, rules.NearMissMargin))
                    {
                        near = graze.Distance;
                    }

                    result.Rewound = scope.View;
                    result.RewindMicroseconds = (Stopwatch.GetTimestamp() - start) * 1_000_000d / Stopwatch.Frequency;

                    // Diagnostics only (not timed): the rewound pose of the player the client claims it hit.
                    _hasClaimedPose = claim.IsHit && _history.TryGetActivePose(claim.TargetId, out _claimedPose);
                }

                // The camera picked the aim point; the eye shoots at it. The nearer that point, the further the shot may
                // turn from the camera's (= the input's) look: what the shot reaches (or nearly reaches) first bounds it.
                var reached = Mathf.Min(near, levelDistance);
                result.AllowedDegrees = rules.AllowedDeviationDegrees(reached);
                result.DirectionErrorDegrees = Vector3.Angle(direction, shooter.Look);
                if (result.Hit.IsHit && result.Hit.Distance > levelDistance)
                {
                    result.Blocked = true;
                    result.Hit = HitboxHit.Miss;
                }

                result.Verdict = FireVerdict.Evaluated;
                if (!(result.DirectionErrorDegrees <= result.AllowedDegrees))
                {
                    if (result.Hit.IsHit)
                    {
                        // A hit the input's look cannot have aimed at: the cheat signal.
                        result.Verdict = FireVerdict.RejectedDirection;
                        result.Hit = HitboxHit.Miss;
                    }
                    else
                    {
                        // A miss has no effect, so there is nothing to reject (an honest near miss lands here too).
                        result.OutsideTolerance = true;
                    }
                }
            }

            return result;
        }

        private void CountAndLog(in FireSubmission submission, in FireResult result)
        {
            var index = _stats.Shots;
            Count(result, submission.Claim, submission.HasClaim);
            if (LogPolicy.ShouldLog(result.Verdict != FireVerdict.Evaluated, index))
            {
                Log(submission, result);
            }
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

            _stats.RewindMicrosecondsTotal += result.RewindMicroseconds;
            _stats.RewindMicrosecondsMax = Math.Max(_stats.RewindMicrosecondsMax, result.RewindMicroseconds);
            var server = result.Hit.IsHit;
            if (server)
            {
                _stats.ServerHits++;
            }

            if (!hasClaim)
            {
                return; // no debug claim: nothing to compare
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

            _line.Append(", rewound to ").Append(result.Rewound.ToString())
                .Append(" | client: ").Append(hasClaim ? Describe(claim.IsHit, claim.TargetId, claim.Region, claim.Distance) : "no claim")
                .Append(" | server: ").Append(Describe(result.Hit.IsHit, result.Hit.EntityId, result.Hit.Region, result.Hit.Distance))
                .Append(" | ").Append(result.Blocked ? "WORLD_BLOCKED"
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
