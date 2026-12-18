using System;
using System.Collections.Generic;
using Game.Net;
using UnityEngine;

namespace Game.Missions.Server
{
    /// <summary>
    /// The rules of the missions (ADR 013). A client only says that F is down at a mission; whether the character is there,
    /// alive, at the right step and long enough is decided here, in server ticks. Progress belongs to the character and lives
    /// as long as the server runs. A step that a member of a party completes counts for the members close by as well (ADR 019
    /// G7).
    /// </summary>
    public sealed class MissionServer : IMissionServer
    {
        public const int RequestsPerSecond = 10;
        public const int RequestBurst = 20;

        /// <summary>How often a loud step is heard while it runs.</summary>
        public const int NoiseEveryTicks = 2 * NetworkTimings.ServerTickRate;

        /// <summary>So close to the step's place, seen from above, a member of the party gets the step too.</summary>
        public const float SharedWithinM = 60f;

        private const string LogTag = "[Missions]";

        private struct Progress
        {
            public byte Step;
            public int Ticks;
            public bool Runs;
            public bool Waits;
            public uint WaitsUntil;
            public bool IsFinished;
            public bool IsDirty;

            public bool IsFresh => Step == 0 && Ticks == 0 && !Waits;
        }

        private sealed class Character
        {
            public Progress[] Missions;

            /// <summary>The mission it holds F for, -1 = none.</summary>
            public int Holds = -1;

            public float Tokens = RequestBurst;
            public bool Reset = true;
            public uint SeenTick;
        }

        /// <summary>A step that a player did itself in this tick.</summary>
        private struct Completion
        {
            public int Mission;
            public int Step;
            public Guid Who;
        }

        private readonly Dictionary<Guid, Character> _characters = new Dictionary<Guid, Character>();
        private readonly List<Completion> _completed = new List<Completion>();
        private readonly HashSet<(Guid, int)> _finished = new HashSet<(Guid, int)>(); // who finished which mission in this tick
        private MissionPlaces _places;
        private IMissionWorld _world;
        private float _waitSeconds;
        private uint _tick;

        public void Begin(MissionPlaces places, IMissionWorld world, float waitSeconds = -1f)
        {
            _places = places;
            _world = world;
            _waitSeconds = waitSeconds;
            _characters.Clear();
        }

        public void Join(Guid who)
        {
            if (!_characters.TryGetValue(who, out var character))
            {
                _characters.Add(who, character = new Character { Missions = new Progress[_places.Count] });
            }

            character.Holds = -1;
            character.Reset = true;
            StopAll(character);
        }

        public void Leave(Guid who)
        {
            if (!_characters.TryGetValue(who, out var character))
            {
                return;
            }

            character.Holds = -1;
            StopAll(character);
            if (Array.TrueForAll(character.Missions, m => m.IsFresh))
            {
                _characters.Remove(who); // nothing to remember
            }
        }

        public void Receive(Guid who, in MissionRequest request)
        {
            if (!_characters.TryGetValue(who, out var character))
            {
                return;
            }

            if (!request.Holds)
            {
                character.Holds = -1; // letting go always counts
                return;
            }

            if (character.Tokens < 1f)
            {
                return;
            }

            character.Tokens -= 1f;
            character.Holds = _places.Has(request.Mission) ? request.Mission : -1; // the tick checks the rest
        }

        public void Tick(uint tick, IReadOnlyList<MissionPlayer> players)
        {
            _tick = tick;
            for (var i = 0; i < players.Count; i++)
            {
                var player = players[i];
                if (_characters.TryGetValue(player.Who, out var character) && character.SeenTick != tick)
                {
                    character.SeenTick = tick; // never two steps in one tick, however many bodies there are
                    character.Tokens = Mathf.Min(RequestBurst, character.Tokens + (float)RequestsPerSecond / NetworkTimings.ServerTickRate);
                    for (var mission = 0; mission < _places.Count; mission++)
                    {
                        if (_places.Has(mission))
                        {
                            Step(character, mission, player);
                        }
                    }
                }
            }

            Share(players);
            foreach (var character in _characters.Values)
            {
                if (character.SeenTick != tick) // between two lives, or gone
                {
                    character.Holds = -1;
                    StopAll(character);
                }
            }
        }

        private void Step(Character character, int mission, in MissionPlayer player)
        {
            ref var now = ref character.Missions[mission];
            if (now.Waits)
            {
                if ((int)(_tick - now.WaitsUntil) < 0)
                {
                    Release(character, mission);
                    return;
                }

                now.Waits = false;
                now.IsDirty = true;
            }

            var definition = _places.Catalog.Missions[mission];
            var step = definition.Steps[now.Step];
            var place = _places.Of(mission, now.Step);
            var hold = step.Kind == MissionStepKind.Hold;
            var works = player.IsAlive && (!hold || character.Holds == mission) &&
                        MissionReach.IsNear(player.Feet, place, step.RadiusM) && (!hold || _world.IsInSight(player.Eye, place));
            if (!works)
            {
                Stop(ref now, hold);
                Release(character, mission);
                return;
            }

            if (!now.Runs)
            {
                now.Runs = true;
                now.IsDirty = true;
                if (now.Step == 0)
                {
                    Debug.Log($"{LogTag} character {player.Who} works on {definition.Id}");
                }
            }

            if (step.NoiseM > 0f && now.Ticks % NoiseEveryTicks == 0)
            {
                _world.MakeNoise(player, place, step.NoiseM);
            }

            if (++now.Ticks < step.Ticks)
            {
                return;
            }

            // Done. The next step needs F pressed again.
            var done = now.Step;
            if (Complete(character, mission, done, player))
            {
                _completed.Add(new Completion { Mission = mission, Step = done, Who = player.Who });
            }
        }

        /// <summary>The step is done, whatever the character was doing. False: there was no crate, so the last step is not.</summary>
        private bool Complete(Character character, int mission, int step, in MissionPlayer player)
        {
            ref var now = ref character.Missions[mission];
            var definition = _places.Catalog.Missions[mission];
            Stop(ref now, true);
            now.IsDirty = true;
            Release(character, mission);
            if (step + 1 < definition.Steps.Length)
            {
                now.Step = (byte)(step + 1);
                return true;
            }

            if (!_world.GiveReward(player, definition))
            {
                Debug.LogError($"{LogTag} no reward crate for {definition.Id}; its last step can be done again.");
                return false;
            }

            var wait = _waitSeconds >= 0f ? _waitSeconds : definition.RepeatMinutes * 60f;
            now.Step = 0;
            now.IsFinished = true;
            now.Waits = wait > 0f;
            now.WaitsUntil = _tick + (uint)Mathf.RoundToInt(wait * NetworkTimings.ServerTickRate);
            _finished.Add((player.Who, mission));
            Debug.Log($"{LogTag} character {player.Who} finished {definition.Id}");
            return true;
        }

        /// <summary>
        /// Gives every step of this tick to the members of the party close by who are not further on already. After everybody's
        /// own step, so the order of the players does not matter, and a step got this way is not handed on.
        /// </summary>
        private void Share(IReadOnlyList<MissionPlayer> players)
        {
            try
            {
                foreach (var completion in _completed)
                {
                    var place = _places.Of(completion.Mission, completion.Step);
                    for (var i = 0; i < players.Count; i++)
                    {
                        var player = players[i];
                        var away = player.Feet - place;
                        if (player.Who == completion.Who || !player.IsAlive ||
                            away.x * away.x + away.z * away.z > SharedWithinM * SharedWithinM ||
                            _finished.Contains((player.Who, completion.Mission)) || // else it would begin again at once
                            !_characters.TryGetValue(player.Who, out var character) || !_world.AreTogether(completion.Who, player.Who))
                        {
                            continue;
                        }

                        ref var now = ref character.Missions[completion.Mission];
                        if (!now.Waits && now.Step <= completion.Step)
                        {
                            Complete(character, completion.Mission, completion.Step, player);
                        }
                    }
                }
            }
            finally
            {
                _completed.Clear(); // a reward that went wrong is not given again in every tick
                _finished.Clear();
            }
        }

        /// <summary>Whoever walked off, or is done, has to press F again.</summary>
        private static void Release(Character character, int mission)
        {
            if (character.Holds == mission)
            {
                character.Holds = -1;
            }
        }

        private static void Stop(ref Progress now, bool startsAgain)
        {
            now.IsDirty |= now.Runs || startsAgain && now.Ticks > 0;
            now.Runs = false;
            now.Ticks = startsAgain ? 0 : now.Ticks;
        }

        private void StopAll(Character character)
        {
            for (var i = 0; i < character.Missions.Length; i++)
            {
                ref var now = ref character.Missions[i];
                if (now.Runs)
                {
                    Stop(ref now, _places.Catalog.Missions[i].Steps[now.Step].Kind == MissionStepKind.Hold);
                }
            }
        }

        public bool Compose(Guid who, MissionMessage message)
        {
            message.Clear();
            if (!_characters.TryGetValue(who, out var character))
            {
                return false;
            }

            message.Reset = character.Reset;
            for (var i = 0; i < character.Missions.Length; i++)
            {
                ref var now = ref character.Missions[i];
                if (character.Reset ? !now.IsFresh : now.IsDirty)
                {
                    message.States.Add(new MissionState
                    {
                        Mission = (byte)i, Step = now.Step, Runs = now.Runs, Progress = now.Ticks, IsFinished = now.IsFinished,
                        WaitSeconds = now.Waits ? Mathf.Max(1, Mathf.CeilToInt((int)(now.WaitsUntil - _tick) / (float)NetworkTimings.ServerTickRate)) : 0,
                    });
                }

                now.IsDirty = now.IsFinished = false;
            }

            character.Reset = false;
            return message.Reset || message.States.Count > 0;
        }
    }
}
