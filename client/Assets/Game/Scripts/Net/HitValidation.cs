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

        /// <summary>Where the client saw the target's feet when it fired (to measure the rewind alignment).</summary>
        public Vector3 TargetFeet;

        public bool IsHit => Region != HitboxRegion.None;

        public static FireClaim Miss => new FireClaim { TargetId = -1 };
    }

    public enum FireVerdict : byte
    {
        /// <summary>Rewound and raycast; see <see cref="FireResult.Hit"/>.</summary>
        Evaluated = 0,

        /// <summary>The client's view tick is older than the lag-compensation window.</summary>
        RejectedTooOld = 1,

        /// <summary>The shot starts too far from where the server has the shooter.</summary>
        RejectedOrigin = 2,

        /// <summary>No hitbox history yet (server just started).</summary>
        NoHistory = 3,

        /// <summary>Malformed request (zero direction, NaN).</summary>
        RejectedInvalid = 4,
    }

    public struct FireResult
    {
        public FireVerdict Verdict;
        public HitboxHit Hit;

        /// <summary>The tick whose hitbox poses were used.</summary>
        public NetTick RewoundTick;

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
    /// Server-side lag-compensated hit validation (ADR 001 section 10). Implemented in the server-only
    /// <c>Game.Net.Server</c> assembly, which registers itself in <see cref="NetServices.HitValidation"/>; that is
    /// null in client builds. The netcode adapter feeds poses every tick and forwards fire requests.
    /// </summary>
    public interface IHitValidationService
    {
        /// <summary>Stores where a player stands after the server simulated <paramref name="tick"/>.</summary>
        void RecordPose(NetTick tick, int entityId, Vector3 feet, float yaw);

        /// <summary>
        /// Rewinds the hitboxes to the tick the client saw, raycasts, restores, and logs the client claim against
        /// the server result.
        /// </summary>
        FireResult ValidateFire(int shooterId, int shooterClientId, Vector3 shooterFeet, NetTick serverTick,
            in FireRequest request, in FireClaim claim);

        FireStats Stats { get; }

        /// <summary>
        /// Forgets the recorded poses and the shot totals. Called when the server starts or stops, because the tick
        /// clock starts again at 0 with the next server in the same process (editor Host, Disconnect, Host).
        /// </summary>
        void Reset();
    }
}
