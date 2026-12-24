using System;

namespace Game.Admin
{
    /// <summary>
    /// Client: what the server tells everybody on the screen (ADR 045), for a part of the HUD. Every player has it, not only
    /// admins. The clock is the caller's, always the same one. Main thread only.
    /// </summary>
    public sealed class ClientNews
    {
        public static readonly ClientNews Local = new ClientNews();

        private float _endsAt;

        /// <summary>The newest line that is no countdown: a message, or that the restart is off. Kind None = there was none.</summary>
        public ServerNews Line { get; private set; }

        /// <summary>When <see cref="Line"/> came.</summary>
        public float LineAt { get; private set; }

        public bool IsRestarting { get; private set; }

        /// <summary>It comes back with other weapon numbers.</summary>
        public bool IsForWeapons { get; private set; }

        public void Apply(in ServerNews news, float now)
        {
            switch (news.Kind)
            {
                case ServerNewsKind.Restart:
                case ServerNewsKind.RestartForWeapons:
                    (IsRestarting, IsForWeapons, _endsAt) = (true, news.Kind == ServerNewsKind.RestartForWeapons, now + news.Seconds);
                    return;
                case ServerNewsKind.RestartStopped:
                    IsRestarting = false;
                    break;
                case ServerNewsKind.Message:
                    break;
                default:
                    return;
            }

            (Line, LineAt) = (news, now);
        }

        /// <summary>Whole seconds, never below 0: the server may wait at the end until everything can be stored.</summary>
        public bool TryGetRestart(float now, out int seconds)
        {
            seconds = IsRestarting ? (int)Math.Ceiling(Math.Max(0f, _endsAt - now)) : 0;
            return IsRestarting;
        }

        /// <summary>Another connection: that server says it anew.</summary>
        public void Clear()
        {
            Line = default;
            IsRestarting = IsForWeapons = false;
        }
    }
}
