using UnityEngine;

namespace Game.Net.Combat
{
    /// <summary>
    /// A stretch of air a server-confirmed attack crossed (ADR 024 W4): a bullet or one pellet up to what stopped it, one
    /// chord of a projectile, or one melee sweep with its radius. What it hit is not in here; glass never changes a hit.
    /// </summary>
    public struct ShotPass
    {
        public Vector3 Origin;

        /// <summary>Unit length.</summary>
        public Vector3 Direction;

        /// <summary>Metres from <see cref="Origin"/>.</summary>
        public float Distance;

        /// <summary>0 for a ray; a melee sweep's radius in metres.</summary>
        public float Radius;

        public int ShooterId;
        public int ShooterClientId;
        public ShotKind Kind;

        /// <summary>The server tick it was judged in.</summary>
        public uint Tick;
    }

    /// <summary>Gets every <see cref="ShotPass"/> of the server. Main thread; must not allocate or throw.</summary>
    public interface IShotPassSink
    {
        void OnPass(in ShotPass pass);
    }

    /// <summary>
    /// Server: who wants to know where attacks went (ADR 024 W4; ADR 014 connection point "an attack crossed the air from A to
    /// B"). A slot of its own, apart from <see cref="IHitValidationService.ResultSink"/>, which the zombies replace. Null =
    /// nobody. Only shots the server evaluated inside the direction bound give passes, so a modified client cannot sweep the
    /// air with shots it did not aim.
    /// </summary>
    public static class ShotPasses
    {
        public static IShotPassSink Sink { get; set; }

        /// <summary>Hands a pass on when somebody listens and it is a real stretch of air.</summary>
        public static void Raise(in ShotPass pass)
        {
            if (Sink != null && pass.Distance > 1e-4f)
            {
                Sink.OnPass(pass);
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Sink = null;
    }
}
