using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Net
{
    /// <summary>
    /// What the shooting client believes it hit (debug fire, ADR 001 M6). Sent next to the <see cref="FireRequest"/>
    /// only so the server can log client view vs server result. Never used to decide anything (rule 1).
    /// </summary>
    public struct FireClaim
    {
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

        /// <summary>The shot starts too far from where the server has the shooter.</summary>
        RejectedOrigin = 2,

        /// <summary>No hitbox history yet (server just started).</summary>
        NoHistory = 3,

        /// <summary>Malformed request (zero direction, NaN, alpha outside [0, 1)).</summary>
        RejectedInvalid = 4,

        /// <summary>The client's view time is newer than the newest tick the server recorded (it cannot have seen it).</summary>
        RejectedFuture = 5,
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
    }

    /// <summary>Running totals of validated shots (for the server stats line and the M6 numbers).</summary>
    public struct FireStats
    {
        public int Shots;
        public int Rejected;
        public int ClientHits;
        public int ServerHits;

        /// <summary>Client and server hit the same player.</summary>
        public int Confirmed;

        /// <summary>The client saw a hit, the server a miss.</summary>
        public int ClientOnly;

        /// <summary>The server hit a player the client saw as a miss.</summary>
        public int ServerOnly;

        /// <summary>Both hit, but different players.</summary>
        public int Mismatched;

        public double RewindMicrosecondsTotal;
        public double RewindMicrosecondsMax;

        public double RewindMicrosecondsMean => Shots - Rejected > 0 ? RewindMicrosecondsTotal / (Shots - Rejected) : 0d;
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
    /// (<see cref="IHitValidationService.ValidateFire"/>), so a low-latency client cannot claim old view times.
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
        /// A round trip that was not measured yet (no pong so far): <see cref="IHitValidationService.ValidateFire"/>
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
        /// Rewinds the hitboxes to the view time the client drew (<see cref="FireRequest.Tick"/> +
        /// <see cref="FireRequest.Alpha"/>, interpolated like the client did), raycasts, restores, and logs the client
        /// claim against the server result. <paramref name="serverTick"/> is the tick being simulated now (its poses
        /// are not recorded yet).
        /// </summary>
        /// <param name="shooterRoundTripTicks">
        /// The shooter's measured round trip (<see cref="RoundTripEstimate"/>), ticks: the view time may be at most this
        /// (capped at <see cref="NetworkTimings.MaxLagCompensationSeconds"/>) plus the interpolation delay and
        /// alignment old. 0 for a host's own player; <see cref="RoundTripEstimate.NotMeasured"/> (NaN) before the first
        /// measurement, which allows the capped window.
        /// </param>
        /// <param name="targets">Players the shooter could see at the view time; null = everyone.</param>
        FireResult ValidateFire(int shooterId, int shooterClientId, Vector3 shooterFeet, NetTick serverTick,
            double shooterRoundTripTicks, in FireRequest request, in FireClaim claim, IHitTargetFilter targets = null);

        FireStats Stats { get; }

        /// <summary>
        /// Forgets the recorded poses and the shot totals. Called when the server starts or stops, because the tick
        /// clock starts again at 0 with the next server in the same process (editor Host, Disconnect, Host).
        /// </summary>
        void Reset();
    }
}
