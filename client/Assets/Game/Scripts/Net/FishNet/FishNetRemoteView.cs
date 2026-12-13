using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>
    /// Client: the one <see cref="RemoteViewClock"/> that every remote (non-owned) player is drawn with. The
    /// <see cref="FishNetPredictedMotor"/> of each remote player feeds it the tick of every server state it receives and
    /// places itself at <see cref="Current"/> each frame; <see cref="FishNetDebugFire"/> reports <see cref="Current"/>
    /// with a shot, so the server rewinds to exactly what was drawn.
    /// </summary>
    public static class FishNetRemoteView
    {
        public static readonly RemoteViewClock Clock =
            new RemoteViewClock(NetworkTimings.ServerTickRate, NetworkTimings.InterpolationDelayTicks);

        /// <summary>The view time remote players are drawn at this frame (set in the motors' LateUpdate).</summary>
        public static ViewTime Current => Clock.Current;

        public static void OnStateReceived(uint tick) => Clock.OnStateReceived(tick, Time.unscaledTimeAsDouble);

        /// <summary>Moves the clock to this frame (once per frame, however many players call it).</summary>
        public static ViewTime Advance() => Clock.Advance(Time.unscaledTimeAsDouble, Time.frameCount);

        /// <summary>A new connection starts a new tick stream (a restarted server counts from 0 again).</summary>
        public static void Reset() => Clock.Reset();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Clock.Reset();
    }
}
