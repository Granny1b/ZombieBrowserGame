using System;

namespace Game.Survival
{
    /// <summary>
    /// The client's copy of its own needs (ADR 023 S7), the only thing the HUD reads. No netcode: the adapter calls
    /// <see cref="Set"/> with what the server sent and <see cref="Clear"/> when the connection or the player goes.
    /// </summary>
    public static class ClientSurvival
    {
        private static SurvivalStatus _status = SurvivalStatus.Healthy;

        /// <summary>The last one the server sent; <see cref="SurvivalStatus.Healthy"/> before the first.</summary>
        public static SurvivalStatus Status => _status;

        public static bool HasStatus { get; private set; }

        /// <summary>After <see cref="Set"/> brought something new, and after <see cref="Clear"/>.</summary>
        public static event Action Changed;

        public static void Set(in SurvivalStatus status)
        {
            if (HasStatus && _status.Equals(status))
            {
                return;
            }

            _status = status;
            HasStatus = true;
            Changed?.Invoke();
        }

        public static void Clear()
        {
            var had = HasStatus;
            _status = SurvivalStatus.Healthy;
            HasStatus = false;
            if (had)
            {
                Changed?.Invoke();
            }
        }
    }
}
