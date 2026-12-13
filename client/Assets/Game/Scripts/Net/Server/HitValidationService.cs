using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Game.Net.Server
{
    /// <summary>
    /// Debug-fire hit validation (ADR 001 M6): checks a <see cref="FireRequest"/>, rewinds the
    /// <see cref="HitboxHistory"/> to the view time the client drew (tick + alpha, interpolated exactly like the
    /// client), raycasts, restores, and logs the client's claim next to the server result with the rewind cost.
    /// Phase 3 adds damage on top of the same result.
    /// </summary>
    public sealed class HitValidationService : IHitValidationService
    {
        /// <summary>Debug fire range, metres.</summary>
        public const float MaxRange = FireRequest.DebugRange;

        /// <summary>How far the shot origin may be from the shooter's eye on the server (prediction runs ahead).</summary>
        public const float MaxOriginOffset = 3f;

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
        /// Hard limit for any shooter: the oldest view time that is ever rewound, in ticks before the server tick that
        /// processes the shot. <see cref="MaxRoundTripTicks"/> (8) + <see cref="NetworkTimings.InterpolationDelayTicks"/>
        /// (3) + <see cref="AlignmentTicks"/> (3) = 14 (<see cref="MaxAgeTicks"/> at the round-trip cap). The history
        /// needs this many ticks plus the interpolation partner, so 16 frames
        /// (<see cref="HitboxHistory.DefaultCapacity"/>) suffice.
        /// </summary>
        public static readonly int MaxRewindTicks =
            MaxRoundTripTicks + NetworkTimings.InterpolationDelayTicks + AlignmentTicks;

        /// <summary>
        /// The oldest view time accepted from a shooter, in ticks before the server tick: its measured round trip
        /// (the state travels to the client, the shot back; capped at <see cref="MaxRoundTripTicks"/>) plus the
        /// interpolation delay plus <see cref="AlignmentTicks"/>. A client on a 10 ms connection therefore gets about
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
        private readonly StringBuilder _line = new StringBuilder(256);
        private FireStats _stats;
        private bool _hasClaimedPose;
        private HitboxPose _claimedPose;

        /// <summary>Used by <see cref="NetServices.HitValidation"/> (created by type name).</summary>
        public HitValidationService() : this(HitboxHistory.DefaultCapacity)
        {
        }

        public HitValidationService(int historyCapacity)
        {
            _history = new HitboxHistory(historyCapacity);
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

        public FireStats Stats => _stats;

        /// <summary>Logs one line per shot (on by default; tests turn it off).</summary>
        public bool LogShots { get; set; } = true;

        internal HitboxHistory History => _history;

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
            _stats = default;
        }

        public FireResult ValidateFire(int shooterId, int shooterClientId, Vector3 shooterFeet, NetTick serverTick,
            double shooterRoundTripTicks, in FireRequest request, in FireClaim claim, IHitTargetFilter targets = null)
        {
            var result = new FireResult { Hit = HitboxHit.Miss };
            var view = request.GetViewTime();
            result.AgeTicks = serverTick.Value - view.Value;
            result.MaxAgeTicks = MaxAgeTicks(shooterRoundTripTicks);
            var direction = request.Direction;

            if (!IsFinite(request.Origin) || !IsFinite(direction) || direction.sqrMagnitude < 1e-6f || !view.IsValid)
            {
                result.Verdict = FireVerdict.RejectedInvalid;
            }
            else if (_history.FrameCount == 0)
            {
                result.Verdict = FireVerdict.NoHistory;
            }
            else if (view.Tick > _history.NewestTick.Value || (view.Tick == _history.NewestTick.Value && view.Alpha > 0f))
            {
                // Newer than anything recorded: no client can have drawn it (the current tick is not recorded yet).
                result.Verdict = FireVerdict.RejectedFuture;
            }
            else if (result.AgeTicks > result.MaxAgeTicks || view.Tick < _history.OldestTick.Value)
            {
                result.Verdict = FireVerdict.RejectedTooOld;
            }
            else if (Vector3.Distance(request.Origin, shooterFeet + Vector3.up * HitboxLayout.EyeHeight) > MaxOriginOffset)
            {
                result.Verdict = FireVerdict.RejectedOrigin;
            }
            else
            {
                // Rewind, raycast, restore: the part that must stay well under 0.2 ms per shot (M6).
                direction.Normalize();
                var start = Stopwatch.GetTimestamp();
                using (var scope = _history.Rewind(view))
                {
                    _history.Raycast(request.Origin, direction, MaxRange, shooterId, out result.Hit, targets);
                    result.Rewound = scope.View;
                    result.RewindMicroseconds = (Stopwatch.GetTimestamp() - start) * 1_000_000d / Stopwatch.Frequency;

                    // Diagnostics only (not timed): the rewound pose of the player the client claims it hit.
                    _hasClaimedPose = claim.IsHit && _history.TryGetActivePose(claim.TargetId, out _claimedPose);
                }

                result.Verdict = FireVerdict.Evaluated;
            }

            Count(result, claim);
            if (LogShots)
            {
                Log(shooterId, shooterClientId, request, claim, result);
            }

            return result;
        }

        private void Count(in FireResult result, in FireClaim claim)
        {
            _stats.Shots++;
            if (result.Verdict != FireVerdict.Evaluated)
            {
                _stats.Rejected++;
                return;
            }

            _stats.RewindMicrosecondsTotal += result.RewindMicroseconds;
            _stats.RewindMicrosecondsMax = Math.Max(_stats.RewindMicrosecondsMax, result.RewindMicroseconds);
            var server = result.Hit.IsHit;
            var client = claim.IsHit;
            if (client)
            {
                _stats.ClientHits++;
            }

            if (server)
            {
                _stats.ServerHits++;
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

        private void Log(int shooterId, int shooterClientId, in FireRequest request, in FireClaim claim,
            in FireResult result)
        {
            var c = CultureInfo.InvariantCulture;
            _line.Clear();
            _line.Append("[Fire] shooter obj ").Append(shooterId).Append(" (client ").Append(shooterClientId)
                .Append(") view ").Append(request.Tick).Append('+').Append(request.Alpha.ToString("0.00", c))
                .Append(", age ").Append(result.AgeTicks.ToString("0.00", c)).Append(" of max ")
                .Append(result.MaxAgeTicks.ToString("0.00", c)).Append(" tick(s)");
            if (result.Verdict != FireVerdict.Evaluated)
            {
                _line.Append(" | ").Append(result.Verdict);
                Debug.Log(_line.ToString());
                return;
            }

            _line.Append(", rewound to ").Append(result.Rewound.ToString())
                .Append(" | client: ").Append(Describe(claim.IsHit, claim.TargetId, claim.Region, claim.Distance))
                .Append(" | server: ").Append(Describe(result.Hit.IsHit, result.Hit.EntityId, result.Hit.Region, result.Hit.Distance))
                .Append(" | ").Append(Verdict(claim, result.Hit));

            // How far the client's view of the target was from the rewound pose: the view-time alignment error.
            if (claim.IsHit && _hasClaimedPose)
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
