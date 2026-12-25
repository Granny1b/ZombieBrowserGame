using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Game.Net;
using UnityEngine;

namespace Game.Weather.Server
{
    /// <summary>
    /// The clock of this server's world (ADR 048 D3), and what admins may do with it. By itself it follows the real clock, so a
    /// restart goes on where the day was. What an admin changed lives in memory only: a restart takes the settings again.
    /// </summary>
    public sealed class DayService : IDayServer
    {
        private const string LogTag = "[Day]";
        private const uint SecondTicks = NetworkTimings.ServerTickRate;

        private readonly DayLaunchOptions _options;
        private readonly Func<double> _realMinutes;
        private DayState _state = DayState.None;
        private uint _tick, _lastSet;
        private bool _started, _wasSet;

        /// <param name="day">Null = this map has no day.</param>
        /// <param name="realMinutes">The real clock, minutes since some moment that never changes.</param>
        public DayService(DayProfile day, DayLaunchOptions options, Func<double> realMinutes)
        {
            (_options, _realMinutes) = (options, realMinutes);
            Mode = options.Mode;
            if (Mode != WeatherMode.Off && day == null)
            {
                Debug.LogWarning($"{LogTag} this map has no day: always its own evening");
                Mode = WeatherMode.Off;
            }

            Controls = new IWorldControl[]
            {
                new Control(WorldSettingId.TimeOfDay, request => (Set(request, SetTime, out var what), what)),
                new Control(WorldSettingId.LightMinutes, request => (Set(request, SetLight, out var what), what)),
                new Control(WorldSettingId.NightMinutes, request => (Set(request, SetNight, out var what), what)),
                new Control(WorldSettingId.NightLight, request => (Set(request, SetNightLight, out var what), what)),
            };
        }

        public WeatherMode Mode { get; private set; }

        public DayState State => _state;

        public IReadOnlyList<IWorldControl> Controls { get; }

        public void Tick(uint tick)
        {
            _tick = tick;
            if (_started || Mode == WeatherMode.Off)
            {
                return;
            }

            _started = true;
            _state.LightMinutes = (ushort)_options.LightMinutes;
            _state.NightMinutes = (ushort)_options.NightMinutes;
            _state.NightLight = (byte)_options.NightLight;
            var isFixed = Mode == WeatherMode.Fixed;
            _state = _state.MoveTo(tick, isFixed ? _options.Minutes : Usual(0d), 0, !isFixed, isFixed);
        }

        /// <summary>The time that the real clock gives, some real minutes from now.</summary>
        private double Usual(double later) => _state.TimeOf(DayState.Wrap(_realMinutes() + later, _state.Round));

        private WorldSettingResult SetTime(in WorldSettingRequest request, out string what)
        {
            what = string.Empty;
            if (!request.Automatic && (request.Value >= 24 || request.Strength > DayChoices.GoesOn) || request.Seconds > WorldSettingRequest.MaxSeconds)
            {
                return WorldSettingResult.Wrong;
            }

            var seconds = Math.Max(WeatherService.ShortestChangeSeconds, (int)request.Seconds);
            var length = WeatherState.Ticks(seconds);
            if (request.Automatic)
            {
                if (!_state.Held)
                {
                    what = "leaves the time of day to the server, as it was";
                    return WorldSettingResult.Done;
                }

                var usual = Usual(seconds / 60d);
                _state = _state.MoveTo(_tick, usual, length, true, false);
                what = $"leaves the time of day to the server: {DayState.Words(usual)}";
                return WorldSettingResult.Done;
            }

            var goesOn = request.Strength == DayChoices.GoesOn;
            _state = _state.MoveTo(_tick, request.Value * 60d, length, goesOn, true);
            what = $"time of day {DayState.Words(request.Value * 60d)} over {seconds} s, {(goesOn ? "going on from there" : "standing still")}";
            return WorldSettingResult.Done;
        }

        private WorldSettingResult SetLight(in WorldSettingRequest request, out string what) =>
            SetLength(request, DayChoices.LightMinutes, _options.LightMinutes, "daylight", (state, tick, minutes) => state.WithLengths(tick, minutes, state.NightMinutes), out what);

        private WorldSettingResult SetNight(in WorldSettingRequest request, out string what) =>
            SetLength(request, DayChoices.NightMinutes, _options.NightMinutes, "the night", (state, tick, minutes) => state.WithLengths(tick, state.LightMinutes, minutes), out what);

        private WorldSettingResult SetLength(in WorldSettingRequest request, ushort[] choices, int usual, string name, Func<DayState, uint, ushort, DayState> with, out string what)
        {
            what = string.Empty;
            if (!request.Automatic && request.Value >= choices.Length)
            {
                return WorldSettingResult.Wrong;
            }

            var minutes = request.Automatic ? (ushort)usual : choices[request.Value];
            _state = with(_state, _tick, minutes);
            what = $"{name} lasts {minutes} real minutes";
            return WorldSettingResult.Done;
        }

        private WorldSettingResult SetNightLight(in WorldSettingRequest request, out string what)
        {
            what = string.Empty;
            if (!request.Automatic && request.Value >= DayChoices.NightLights.Length)
            {
                return WorldSettingResult.Wrong;
            }

            _state = _state.Next();
            _state.NightLight = request.Automatic ? (byte)_options.NightLight : DayChoices.NightLights[request.Value];
            what = $"light at night {_state.NightLight} %";
            return WorldSettingResult.Done;
        }

        private delegate WorldSettingResult Change(in WorldSettingRequest request, out string what);

        private WorldSettingResult Set(in WorldSettingRequest request, Change change, out string what)
        {
            what = string.Empty;
            if (Mode == WeatherMode.Off || !_started)
            {
                return WorldSettingResult.Off;
            }

            // Each change is a message to everybody.
            if (_wasSet && _tick - _lastSet < SecondTicks)
            {
                return WorldSettingResult.TooSoon;
            }

            var result = change(request, out what);
            if (result == WorldSettingResult.Done)
            {
                (_wasSet, _lastSet) = (true, _tick);
            }

            return result;
        }

        public void AppendJson(StringBuilder json)
        {
            json.Append("{\"mode\":\"").Append(Mode.ToString().ToLowerInvariant()).Append('"');
            if (Mode != WeatherMode.Off && _started)
            {
                json.Append(",\"time\":\"").Append(DayState.Words(_state.At(_tick))).Append("\",\"runs\":").Append(_state.Runs ? "true" : "false")
                    .Append(",\"held\":").Append(_state.Held ? "true" : "false")
                    .Append(",\"light\":").Append(_state.LightMinutes.ToString(CultureInfo.InvariantCulture))
                    .Append(",\"night\":").Append(_state.NightMinutes.ToString(CultureInfo.InvariantCulture));
            }

            json.Append('}');
        }

        private sealed class Control : IWorldControl
        {
            private readonly Func<WorldSettingRequest, (WorldSettingResult, string)> _set;

            public Control(WorldSettingId id, Func<WorldSettingRequest, (WorldSettingResult, string)> set) => (Id, _set) = (id, set);

            public WorldSettingId Id { get; }

            public WorldSettingResult Set(in WorldSettingRequest request, out string what)
            {
                WorldSettingResult result;
                (result, what) = request.Setting == Id ? _set(request) : (WorldSettingResult.Wrong, string.Empty);
                return result;
            }
        }
    }
}
