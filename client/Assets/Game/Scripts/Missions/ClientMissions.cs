using System;
using Game.Net;
using UnityEngine;

namespace Game.Missions
{
    /// <summary>How a client's mission requests reach the server.</summary>
    public interface IMissionLink
    {
        void Send(in MissionRequest request);
    }

    /// <summary>
    /// What this client knows about its missions: only what the server said. The HUD and bots read it. Between two messages a
    /// running bar is drawn on by the clock; it never finishes a step by itself.
    /// Every "now" in here is <see cref="Time.unscaledTime"/>, which is also what the HUD's frame says. <see cref="Time.time"/>
    /// stands almost still while the browser tab is hidden, and the server's waiting times do not.
    /// </summary>
    public sealed class ClientMissions
    {
        private MissionState[] _states = Array.Empty<MissionState>();
        private float[] _heardAt = Array.Empty<float>();
        private float _askedAt;

        /// <summary>This process's own.</summary>
        public static ClientMissions Local { get; } = new ClientMissions();

        public IMissionLink Link { get; set; }

        /// <summary>The missions of the loaded map; null = none.</summary>
        public MissionPlaces Places { get; private set; }

        /// <summary>The mission F is held for, -1 = none.</summary>
        public int Holding { get; private set; } = -1;

        /// <summary>
        /// The mission the player follows, shown before all others; -1 = none. Doing a step of another one changes to that; a step
        /// that only the party did does not. Only this client knows.
        /// </summary>
        public int Tracked { get; private set; } = -1;

        /// <summary>The server said that a step is done: mission, and whether it was the last.</summary>
        public event Action<int, bool> StepDone;

        public void Begin(MissionPlaces places)
        {
            Places = places;
            Clear();
        }

        /// <summary>A new connection knows nothing.</summary>
        public void Clear()
        {
            var count = Places != null ? Places.Count : 0;
            _states = new MissionState[count];
            _heardAt = new float[count];
            Holding = Tracked = -1;
        }

        /// <summary>Follows a mission of this map; anything else = none.</summary>
        public void Track(int mission) => Tracked = Places != null && Places.Has(mission) ? mission : -1;

        public bool IsStarted(int mission) => _states[mission].Step > 0;

        public int StepOf(int mission) => _states[mission].Step;

        public bool Runs(int mission) => _states[mission].Runs;

        public MissionStep CurrentStep(int mission) => Places.Catalog.Missions[mission].Steps[_states[mission].Step];

        public Vector3 CurrentPlace(int mission) => Places.Of(mission, _states[mission].Step);

        public int WaitSeconds(int mission, float now)
        {
            var wait = _states[mission].WaitSeconds;
            return wait == 0 ? 0 : Mathf.Max(0, Mathf.CeilToInt(wait - (now - _heardAt[mission])));
        }

        /// <summary>How full the bar of the current step is, 0 to 1.</summary>
        public float Progress(int mission, float now)
        {
            var state = _states[mission];
            var ticks = state.Progress + (state.Runs ? (now - _heardAt[mission]) * NetworkTimings.ServerTickRate : 0f);
            return Mathf.Clamp01(ticks / CurrentStep(mission).Ticks);
        }

        public void Apply(MissionMessage message, float now)
        {
            if (message.Reset)
            {
                Clear();
            }

            foreach (var state in message.States)
            {
                if (Places == null || !Places.Has(state.Mission) || state.Step >= Places.Catalog.Missions[state.Mission].Steps.Length)
                {
                    continue; // another version's: the join should have refused it
                }

                var before = _states[state.Mission];
                _states[state.Mission] = state;
                _heardAt[state.Mission] = now;
                if (message.Reset || state.Step <= before.Step && !state.IsFinished)
                {
                    continue;
                }

                if (Holding == state.Mission)
                {
                    Holding = -1; // the next step needs F pressed again
                }

                if (state.IsFinished)
                {
                    Tracked = Tracked == state.Mission ? -1 : Tracked;
                }
                else if (Tracked >= 0 && before.Runs)
                {
                    // The player has turned to another one. The message does not say who did the step, but the server lets the
                    // bar run before every step that the player does itself, held or stayed at; one from the party comes without.
                    // Holding would not do: F may be up again before the answer is here, and staying needs no key.
                    Tracked = state.Mission;
                }

                StepDone?.Invoke(state.Mission, state.IsFinished);
            }
        }

        /// <summary>
        /// The mission whose current step can be done by holding F here, -1 = none. <paramref name="sight"/> is asked last: it
        /// costs a ray.
        /// </summary>
        public int FindHold(Vector3 feet, Vector3 eye, float now, Func<Vector3, Vector3, bool> sight)
        {
            for (var mission = 0; mission < _states.Length; mission++)
            {
                if (!Places.Has(mission) || WaitSeconds(mission, now) > 0)
                {
                    continue;
                }

                var step = CurrentStep(mission);
                var place = CurrentPlace(mission);
                var metres = mission == Holding ? step.RadiusM : Mathf.Max(0.3f, step.RadiusM - MissionReach.ClientMargin);
                if (step.Kind == MissionStepKind.Hold && MissionReach.IsNear(feet, place, metres) && sight(eye, place))
                {
                    return mission;
                }
            }

            return -1;
        }

        /// <summary>F is down at this mission. Say it once; the server answers with a running bar.</summary>
        public void Hold(int mission, float now)
        {
            if (Holding != mission)
            {
                Holding = mission;
                _askedAt = now;
                Link?.Send(new MissionRequest { Holds = true, Mission = (byte)mission });
            }
            else if (!_states[mission].Runs && now - _askedAt > 2f)
            {
                LetGo(); // the server does not agree that it counts
            }
        }

        public void LetGo()
        {
            if (Holding >= 0)
            {
                Link?.Send(new MissionRequest { Holds = false, Mission = (byte)Holding });
                Holding = -1;
            }
        }
    }
}
