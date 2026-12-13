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
    /// <see cref="HitboxHistory"/> to the tick the client saw, raycasts, restores, and logs the client's claim next to
    /// the server result with the rewind cost. Phase 3 adds damage on top of the same result.
    /// </summary>
    public sealed class HitValidationService : IHitValidationService
    {
        /// <summary>Debug fire range, metres.</summary>
        public const float MaxRange = FireRequest.DebugRange;

        /// <summary>How far the shot origin may be from the shooter's eye on the server (prediction runs ahead).</summary>
        public const float MaxOriginOffset = 3f;

        /// <summary>Oldest view tick that is still rewound: <see cref="NetworkTimings.MaxLagCompensationSeconds"/> in ticks.</summary>
        public static readonly int MaxRewindTicks =
            Mathf.CeilToInt(NetworkTimings.MaxLagCompensationSeconds * NetworkTimings.ServerTickRate);

        private readonly HitboxHistory _history;
        private readonly StringBuilder _line = new StringBuilder(256);
        private FireStats _stats;

        /// <summary>Used by <see cref="NetServices.HitValidation"/> (created by type name).</summary>
        public HitValidationService() : this(HitboxHistory.DefaultCapacity)
        {
        }

        public HitValidationService(int historyCapacity)
        {
            _history = new HitboxHistory(historyCapacity);
        }

        public FireStats Stats => _stats;

        /// <summary>Logs one line per shot (on by default; tests turn it off).</summary>
        public bool LogShots { get; set; } = true;

        internal HitboxHistory History => _history;

        public void RecordPose(NetTick tick, int entityId, Vector3 feet, float yaw)
        {
            var restarts = _history.Restarts;
            _history.Record(tick, entityId, feet, yaw);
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
            in FireRequest request, in FireClaim claim)
        {
            var result = new FireResult { Hit = HitboxHit.Miss };
            var age = serverTick.Value >= request.Tick ? (long)serverTick.Value - request.Tick : 0L;
            var direction = request.Direction;

            if (!IsFinite(request.Origin) || !IsFinite(direction) || direction.sqrMagnitude < 1e-6f)
            {
                result.Verdict = FireVerdict.RejectedInvalid;
            }
            else if (age > MaxRewindTicks)
            {
                result.Verdict = FireVerdict.RejectedTooOld;
            }
            else if (Vector3.Distance(request.Origin, shooterFeet + Vector3.up * HitboxLayout.EyeHeight) > MaxOriginOffset)
            {
                result.Verdict = FireVerdict.RejectedOrigin;
            }
            else if (_history.FrameCount == 0)
            {
                result.Verdict = FireVerdict.NoHistory;
            }
            else
            {
                // Rewind, raycast, restore: the part that must stay well under 0.2 ms per shot (M6).
                direction.Normalize();
                var start = Stopwatch.GetTimestamp();
                using (var scope = _history.Rewind(new NetTick(request.Tick)))
                {
                    _history.Raycast(request.Origin, direction, MaxRange, shooterId, out result.Hit);
                    result.RewoundTick = scope.Tick;
                }

                result.RewindMicroseconds = (Stopwatch.GetTimestamp() - start) * 1_000_000d / Stopwatch.Frequency;
                result.Verdict = FireVerdict.Evaluated;
            }

            Count(result, claim);
            if (LogShots)
            {
                Log(shooterId, shooterClientId, request, claim, result, age);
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
            in FireResult result, long age)
        {
            var c = CultureInfo.InvariantCulture;
            _line.Clear();
            _line.Append("[Fire] shooter obj ").Append(shooterId).Append(" (client ").Append(shooterClientId)
                .Append(") view tick ").Append(request.Tick).Append(", age ").Append(age).Append(" tick(s)");
            if (result.Verdict != FireVerdict.Evaluated)
            {
                _line.Append(" | ").Append(result.Verdict);
                Debug.Log(_line.ToString());
                return;
            }

            _line.Append(", rewound to ").Append(result.RewoundTick.Value)
                .Append(" | client: ").Append(Describe(claim.IsHit, claim.TargetId, claim.Region, claim.Distance))
                .Append(" | server: ").Append(Describe(result.Hit.IsHit, result.Hit.EntityId, result.Hit.Region, result.Hit.Distance))
                .Append(" | ").Append(Verdict(claim, result.Hit));

            // How far the client's view of the target was from the rewound pose: the tick-alignment error.
            if (claim.IsHit && _history.TryGetPose(result.RewoundTick, claim.TargetId, out var pose))
            {
                _line.Append(" | target offset ").Append(Vector3.Distance(claim.TargetFeet, pose.Feet).ToString("0.00", c)).Append(" m");
                if (_history.TryFindClosestTick(claim.TargetId, claim.TargetFeet, out var closest, out var closestDistance))
                {
                    _line.Append(" (closest tick ").Append(closest.Value).Append(", ")
                        .Append(((long)closest.Value - result.RewoundTick.Value).ToString("+0;-0;0", c)).Append(", ")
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
