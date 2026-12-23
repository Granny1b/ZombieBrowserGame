using System;
using System.Collections.Generic;
using System.Globalization;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Game.Net;
using UnityEngine;

namespace Game.Missions.Server
{
    /// <summary>
    /// The rules of the missions (ADR 013). A client only says that F is down at a mission; whether the character is there,
    /// alive, at the right step and long enough is decided here, in server ticks. Progress belongs to the character; the
    /// steps and waiting times are saved with it (ADR 039), the time spent on a step is not. A step that a member of a party completes counts for the members close by as well (ADR 019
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

            /// <summary>The API was not told of the last change: what it has is older than this.</summary>
            public bool IsUnsaved;

            public bool IsFresh => Step == 0 && Ticks == 0 && !Waits;
        }

        private sealed class Character
        {
            public Progress[] Missions;
            public readonly GuardCalls Guards = new GuardCalls();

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
        private readonly MissionGuards _guards = new MissionGuards();
        private MissionPlaces _places;
        private IMissionWorld _world;
        private float _waitSeconds;
        private uint _tick;
        private uint _calls; // for guards, so far

        public void Begin(MissionPlaces places, IMissionWorld world, float waitSeconds = -1f)
        {
            _places = places;
            _world = world;
            _waitSeconds = waitSeconds;
            _characters.Clear();
            _guards.Begin(world);
        }

        public void Join(Guid who, IReadOnlyList<MissionProgressDto> saved = null)
        {
            if (!_characters.TryGetValue(who, out var character))
            {
                _characters.Add(who, character = new Character { Missions = new Progress[_places.Count] });
            }

            character.Holds = -1;
            character.Reset = true;
            StopAll(character);
            if (saved != null)
            {
                Restore(who, character, saved);
            }
        }

        /// <summary>
        /// The character was somewhere else since this server saw it, or never here. What it has in memory only counts where
        /// the API was not told of it.
        /// </summary>
        private void Restore(Guid who, Character character, IReadOnlyList<MissionProgressDto> saved)
        {
            for (var i = 0; i < character.Missions.Length; i++)
            {
                ref var now = ref character.Missions[i];
                if (now.IsUnsaved || !_places.Has(i))
                {
                    continue;
                }

                var definition = _places.Catalog.Missions[i];
                var found = Read(definition, saved, out var isCut);
                if (found.Waits && now.Waits && (int)(now.WaitsUntil - _tick) > 0 && (int)(found.WaitsUntil - now.WaitsUntil) >= 0)
                {
                    continue; // what it brings is older. A wait that is over says nothing: it may have done the mission elsewhere since
                }

                if (found.Waits || now.Waits || found.Step != now.Step)
                {
                    if (found.Waits || now.Waits || found.Step < now.Step)
                    {
                        character.Guards.EndRun(i, definition.Steps.Length); // else it went on elsewhere
                    }

                    now = found; // else it is the same run: the time of a stay and the guards that came stay as they are
                }

                if (isCut)
                {
                    // Else the shorter time would begin again with every visit.
                    now.IsUnsaved = !_world.Save(who, Ended(definition, WaitOf(definition)));
                }
            }
        }

        /// <summary>A mission or a step that no longer exists starts anew.</summary>
        /// <param name="isCut">It would have waited longer than today's rule says.</param>
        private Progress Read(MissionDefinition definition, IReadOnlyList<MissionProgressDto> saved, out bool isCut)
        {
            isCut = false;
            var progress = new Progress();
            foreach (var one in saved)
            {
                if (one == null || one.missionId != definition.Id)
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(one.openAgainAt) &&
                    DateTime.TryParse(one.openAgainAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var openAgainAt))
                {
                    // Never longer than the rule of today: the owner may have made it shorter, or a clock was wrong.
                    var left = (openAgainAt.ToUniversalTime() - _world.UtcNow).TotalSeconds;
                    isCut = left > WaitOf(definition);
                    left = Math.Min(left, WaitOf(definition));
                    progress.Waits = left > 0d;
                    progress.WaitsUntil = _tick + (uint)Math.Ceiling(Math.Max(0d, left) * NetworkTimings.ServerTickRate);
                }

                if (!progress.Waits && one.started && one.step > 0 && one.step < definition.Steps.Length)
                {
                    progress.Step = (byte)one.step;
                }

                break;
            }

            return progress;
        }

        private float WaitOf(MissionDefinition definition) => _waitSeconds >= 0f ? _waitSeconds : definition.RepeatMinutes * 60f;

        /// <summary>What is saved of a mission that is done.</summary>
        private MissionProgressDto Ended(MissionDefinition definition, float wait) => new MissionProgressDto
        {
            missionId = definition.Id,
            openAgainAt = wait > 0f
                ? _world.UtcNow.AddSeconds(wait).ToString(ContractFormats.DateTimeUtc, CultureInfo.InvariantCulture)
                : string.Empty,
        };

        public void Leave(Guid who)
        {
            if (!_characters.TryGetValue(who, out var character))
            {
                return;
            }

            character.Holds = -1;
            StopAll(character);
            if (character.Guards.IsEmpty && Array.TrueForAll(character.Missions, m => m.IsFresh && !m.IsUnsaved))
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
            _guards.Tick(tick);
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
            CallGuards(character, mission, player);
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
                if (step.Guard.IsSet && step.Guard.When == MissionGuardWhen.OnNoise)
                {
                    CallGuard(character, mission, now.Step, player);
                }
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

        /// <summary>The guards that come at the noise are called where it is made.</summary>
        private void CallGuards(Character character, int mission, in MissionPlayer player)
        {
            var steps = _places.Catalog.Missions[mission].Steps;
            var at = character.Missions[mission].Step;
            if (at == 0 || !player.IsAlive)
            {
                return; // the mission has not begun
            }

            if (steps[at].Guard.IsSet && steps[at].Guard.When == MissionGuardWhen.OnArrival &&
                IsWithin(player.Feet, _places.Of(mission, at), MissionGuards.ArrivalM))
            {
                CallGuard(character, mission, at, player);
            }

            for (var step = 0; at == steps.Length - 1 && step < steps.Length; step++)
            {
                if (steps[step].Guard.IsSet && steps[step].Guard.When == MissionGuardWhen.AtLastStep)
                {
                    CallGuard(character, mission, step, player);
                }
            }
        }

        /// <summary>
        /// Once per run of the mission, and a party counts as one, wherever its members are and also while one is dead: else
        /// they could take turns. Who is in a run keeps the call until that run ends, also after leaving the party; who has not
        /// begun keeps it only while it is with the one who called. A later run needs a newer call (<see cref="GuardCalls"/>).
        /// </summary>
        private void CallGuard(Character character, int mission, int step, in MissionPlayer player)
        {
            if (character.Guards.Now(mission, step) != 0u)
            {
                return;
            }

            // The newest call of the party, if there is one.
            var call = character.Guards.Offered(mission, step, out var by);
            if (call != 0u && !_world.AreTogether(player.Who, by))
            {
                call = 0u;
            }

            foreach (var other in _characters)
            {
                if (other.Key != player.Who && _world.AreTogether(player.Who, other.Key))
                {
                    call = Math.Max(call, other.Value.Guards.Now(mission, step));
                }
            }

            var hadThem = character.Guards.Take(mission, step, call);
            if (!hadThem)
            {
                call = ++_calls;
                character.Guards.Take(mission, step, call);
            }

            foreach (var other in _characters)
            {
                var theirs = other.Value.Missions[mission];
                if (other.Key == player.Who || theirs.Waits || !_world.AreTogether(player.Who, other.Key))
                {
                    continue; // who waits is not in a run
                }

                if (theirs.Step > 0)
                {
                    other.Value.Guards.Take(mission, step, call);
                }
                else
                {
                    other.Value.Guards.Offer(mission, step, call, player.Who);
                }
            }

            if (hadThem)
            {
                return;
            }

            var definition = _places.Catalog.Missions[mission];
            var guard = definition.Steps[step].Guard;
            var at = character.Missions[mission].Step;
            var coming = _guards.Call(mission, step, guard, _places.Of(mission, step), _tick,
                () => character.Missions[mission].Step == at && character.Guards.Now(mission, step) == call);
            Debug.Log($"{LogTag} {coming} guard(s) {guard.ZombieId} called to {definition.Id} step {step + 1} by {player.Who}");
        }

        /// <summary>Seen from above.</summary>
        private static bool IsWithin(Vector3 a, Vector3 b, float metres)
        {
            var (x, z) = (a.x - b.x, a.z - b.z);
            return x * x + z * z <= metres * metres;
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
                now.IsUnsaved = !_world.Save(player.Who, new MissionProgressDto
                {
                    missionId = definition.Id, started = true, step = step + 1, openAgainAt = string.Empty,
                });
                return true;
            }

            var wait = WaitOf(definition);
            if (!_world.GiveReward(player, definition, Ended(definition, wait), out var isSaved))
            {
                Debug.LogError($"{LogTag} no reward crate for {definition.Id}; its last step can be done again.");
                return false;
            }

            now.IsUnsaved = !isSaved;
            character.Guards.EndRun(mission, definition.Steps.Length);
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
                        if (player.Who == completion.Who || !player.IsAlive ||
                            !IsWithin(player.Feet, place, SharedWithinM) ||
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
