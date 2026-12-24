using System;

namespace Game.Net
{
    /// <summary>What came of asking the server to start again (ADR 045).</summary>
    public enum RestartAnswer : byte
    {
        /// <summary>The countdown runs.</summary>
        Planned = 0,

        /// <summary>One runs already, perhaps another admin's.</summary>
        AlreadyPlanned = 1,

        /// <summary>None of <see cref="ServerRestart.IsChoice"/>.</summary>
        WrongTime = 2,

        /// <summary>Only a dedicated server that saves is started again by its container; any other one would just be gone.</summary>
        NotThisServer = 3,

        /// <summary>It is ending already, or saving has failed and it is about to.</summary>
        Ending = 4,

        /// <summary>The API does not answer right now: what is not stored yet would be lost.</summary>
        NotSaving = 5,

        /// <summary>It started only a moment ago (<see cref="ServerRestart.QuietSeconds"/>).</summary>
        TooSoon = 6,
    }

    /// <summary>How the server is doing when somebody wants it to start again.</summary>
    public struct RestartFacts
    {
        /// <summary>A dedicated server that saves its characters.</summary>
        public bool IsSavingServer;

        public bool IsEnding;

        /// <summary>The API answers and has what it was sent.</summary>
        public bool CanSave;

        /// <summary>Since the server started.</summary>
        public float SecondsUp;
    }

    /// <summary>
    /// Server: the countdown to its own end, after which the container starts it again (ADR 045). It belongs to nobody, so it goes
    /// on when the admin who asked for it dies or leaves. Only the rules: the adapter ends the process. Free of Unity.
    /// </summary>
    public sealed class ServerRestart
    {
        /// <summary>No restart this soon after a start: a mistake must not keep everybody out again and again.</summary>
        public const float QuietSeconds = 60f;

        private float _at = float.PositiveInfinity;

        public bool IsPlanned => !float.IsPositiveInfinity(_at);

        /// <summary>The countdowns there are, in seconds.</summary>
        public static bool IsChoice(float seconds) => seconds == 10f || seconds == 30f || seconds == 60f;

        /// <summary>What <see cref="TryStart"/> would say now, for whoever has something to do before it.</summary>
        public RestartAnswer Ask(in RestartFacts facts) =>
            !facts.IsSavingServer ? RestartAnswer.NotThisServer
            : facts.IsEnding ? RestartAnswer.Ending
            : IsPlanned ? RestartAnswer.AlreadyPlanned
            : !facts.CanSave ? RestartAnswer.NotSaving
            : facts.SecondsUp < QuietSeconds ? RestartAnswer.TooSoon
            : RestartAnswer.Planned;

        public RestartAnswer TryStart(float now, float seconds, in RestartFacts facts)
        {
            var answer = Ask(facts);
            if (answer != RestartAnswer.Planned)
            {
                return answer;
            }

            if (!IsChoice(seconds))
            {
                return RestartAnswer.WrongTime;
            }

            _at = now + seconds;
            return RestartAnswer.Planned;
        }

        /// <returns>False = there was none.</returns>
        public bool Stop()
        {
            var was = IsPlanned;
            _at = float.PositiveInfinity;
            return was;
        }

        /// <summary>Until the end; 0 also while it waits for saving (<see cref="Tick"/>).</summary>
        public bool TryGetSecondsLeft(float now, out float seconds)
        {
            seconds = IsPlanned ? Math.Max(0f, _at - now) : 0f;
            return IsPlanned;
        }

        /// <param name="canSave">
        /// When the API went away during the countdown, the end waits until it is back: nobody loses anything for a restart.
        /// </param>
        /// <returns>True once: end the server now.</returns>
        public bool Tick(float now, bool canSave) => now >= _at && canSave && Stop();
    }
}
