using System;
using System.Globalization;
using System.Text;
using Game.Net;
using UnityEngine;

namespace Game.Weather.Server
{
    /// <summary>
    /// The weather of this server (ADR 044 W3, W8): draws the next kind from the map's plan with its own seed, and does what an
    /// admin asks for. State lives in memory only: a restart begins with the plan's first kind.
    /// </summary>
    public sealed class WeatherService : IWeatherServer
    {
        private const string LogTag = "[Weather]";

        /// <summary>No change is shorter, and an admin's changes come no faster: each one is a message to everybody.</summary>
        public const int ShortestChangeSeconds = 2;

        private const uint SecondTicks = NetworkTimings.ServerTickRate;

        private readonly WeatherCatalog _catalog;
        private readonly WeatherPlan _plan;
        private readonly float[] _mix;
        private readonly float _fast;
        private WeatherState _state = WeatherState.AllClear;
        private ulong _random;
        private uint _tick, _nextLook, _until, _lastSet;
        private bool _started, _wasSet;
        private int _now; // the kind it is or goes to
        private int _changes;

        public WeatherService(WeatherCatalog catalog, WeatherPlan plan, WeatherLaunchOptions options, ulong seed)
        {
            _catalog = catalog;
            _plan = plan;
            _fast = Mathf.Max(1f, options.Fast);
            _random = Mixed(options.Seed ?? seed);
            _mix = new float[catalog != null ? Math.Max(1, catalog.Kinds.Count) : 1];
            Mode = options.Mode;
            if (Mode == WeatherMode.Off)
            {
                return;
            }

            if (catalog == null || plan == null || plan.Turns.Count == 0)
            {
                Debug.LogWarning($"{LogTag} this map has no weather plan: always clear");
                Mode = WeatherMode.Off;
                return;
            }

            _now = catalog.IndexOf(plan.Turns[0].Weather);
            if (Mode == WeatherMode.Fixed)
            {
                var kind = catalog.IndexOf(options.Kind);
                if (kind >= 0 && plan.Has(catalog.Kinds[kind]))
                {
                    _now = kind;
                }
                else
                {
                    Debug.LogWarning($"{LogTag} -weather {options.Kind}: this map has no such weather. It stays off.");
                    Mode = WeatherMode.Off; // a misspelt "off" must not start the weather
                }
            }
        }

        public WeatherMode Mode { get; private set; }

        public WeatherState State => _state;

        public WorldSettingId Id => WorldSettingId.Weather;

        public void Tick(uint tick)
        {
            _tick = tick;
            if (Mode == WeatherMode.Off)
            {
                return;
            }

            if (!_started)
            {
                _started = true;
                Change(_now, WeatherState.Whole, 0, Mode == WeatherMode.Fixed);
                Stay(TurnOf(_now));
                return;
            }

            if (unchecked((int)(tick - _nextLook)) < 0)
            {
                return;
            }

            _nextLook = tick + SecondTicks;
            if (!_state.Held && unchecked((int)(tick - _until)) >= 0)
            {
                Choose(WeatherState.Ticks(_plan.ChangeSeconds / _fast));
            }
        }

        /// <summary>The next kind of the plan. When it is the one there is, it just stays.</summary>
        private void Choose(ushort lengthTicks)
        {
            var from = _catalog.Kinds[_now];
            var sum = 0L;
            foreach (var turn in _plan.Turns)
            {
                sum += WeatherPlan.MayFollow(turn, from) ? turn.Weight : 0;
            }

            WeatherTurn chosen = null;
            if (sum > 0)
            {
                var at = (long)(Next() % (ulong)sum);
                foreach (var turn in _plan.Turns)
                {
                    if (!WeatherPlan.MayFollow(turn, from))
                    {
                        continue;
                    }

                    at -= turn.Weight;
                    if (at < 0)
                    {
                        chosen = turn;
                        break;
                    }
                }
            }

            chosen ??= TurnOf(_now) ?? _plan.Turns[0];
            var kind = _catalog.IndexOf(chosen.Weather);
            var isSame = kind == _now && _state.To == kind && _state.ToShare == WeatherState.Whole && !_state.Held;
            _now = kind;
            if (!isSame)
            {
                Change(kind, WeatherState.Whole, lengthTicks, false);
                Debug.Log($"{LogTag} {Name(kind)} from now on, over {lengthTicks / (float)SecondTicks:0} s");
            }

            Stay(chosen);
        }

        private void Stay(WeatherTurn turn)
        {
            if (turn == null)
            {
                _until = _tick;
                return;
            }

            var share = (Next() >> 11) / (double)(1UL << 53);
            var minutes = turn.ShortestMinutes + (turn.LongestMinutes - turn.ShortestMinutes) * share;
            _until = _tick + (uint)Math.Max(1d, minutes * 60d * SecondTicks / _fast);
        }

        private void Change(int kind, int share, ushort lengthTicks, bool held)
        {
            _state = _state.Next(_tick, (byte)kind, (byte)share, lengthTicks, held, _mix);
            _changes++;
        }

        public WorldSettingResult Set(in WorldSettingRequest request, out string what)
        {
            what = string.Empty;
            if (Mode == WeatherMode.Off)
            {
                return WorldSettingResult.Off;
            }

            if (request.Setting != Id || request.Seconds > WorldSettingRequest.MaxSeconds ||
                !request.Automatic && (request.Strength < 1 || request.Strength > 100 || request.Value >= _catalog.Kinds.Count || !_plan.Has(_catalog.Kinds[request.Value])))
            {
                return WorldSettingResult.Wrong;
            }

            if (_wasSet && _tick - _lastSet < SecondTicks)
            {
                return WorldSettingResult.TooSoon;
            }

            (_wasSet, _lastSet) = (true, _tick);
            var seconds = Math.Max(ShortestChangeSeconds, (int)request.Seconds);
            var length = WeatherState.Ticks(seconds);
            if (request.Automatic)
            {
                if (!_state.Held)
                {
                    what = "leaves the weather to the server, as it was";
                    return WorldSettingResult.Done;
                }

                Choose(length);
                what = $"leaves the weather to the server: {Name(_now)}";
                return WorldSettingResult.Done;
            }

            _now = request.Value;
            Change(_now, (request.Strength * WeatherState.Whole + 50) / 100, length, true);
            what = $"weather {Name(_now)} at {request.Strength} % over {seconds} s, held";
            return WorldSettingResult.Done;
        }

        private WeatherTurn TurnOf(int kind) => _plan.Turns.Find(turn => turn.Weather == _catalog.Kinds[kind]);

        private string Name(int kind) => _catalog.Kinds[kind].Id;

        public void AppendJson(StringBuilder json)
        {
            json.Append("{\"mode\":\"").Append(Mode.ToString().ToLowerInvariant()).Append('"');
            if (Mode != WeatherMode.Off)
            {
                json.Append(",\"kind\":\"").Append(Name(_now)).Append("\",\"held\":").Append(_state.Held ? "true" : "false")
                    .Append(",\"there\":").Append(_state.Progress(_tick).ToString("0.00", CultureInfo.InvariantCulture))
                    .Append(",\"changes\":").Append(_changes);
            }

            json.Append('}');
        }

        /// <summary>xorshift64*.</summary>
        private ulong Next()
        {
            _random ^= _random >> 12;
            _random ^= _random << 25;
            _random ^= _random >> 27;
            return _random * 0x2545F4914F6CDD1Dul;
        }

        /// <summary>Small seeds would begin with small numbers.</summary>
        private static ulong Mixed(ulong seed)
        {
            seed = (seed ^ seed >> 30) * 0xBF58476D1CE4E5B9ul + 0x9E3779B97F4A7C15ul;
            seed = (seed ^ seed >> 27) * 0x94D049BB133111EBul;
            seed ^= seed >> 31;
            return seed != 0 ? seed : 1ul;
        }
    }
}
