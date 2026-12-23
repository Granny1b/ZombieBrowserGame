using System;
using System.Collections.Generic;
using Game.Net;

namespace Game.Weather
{
    /// <summary>
    /// The client's copy of the weather (ADR 044 W2), and what the admin panel shows of it. Without a word from the server it
    /// is clear. The only thing that looks and sounds may read.
    /// </summary>
    public sealed class ClientWeather : IWorldSetting
    {
        public static readonly ClientWeather Local = new ClientWeather();

        private WeatherCatalog _catalog;
        private string[] _names = Array.Empty<string>();
        private float[] _mix = new float[1];

        /// <summary>The server's tick as this client knows it, with the part of the running one.</summary>
        public Func<double> Clock = () => 0d;

        public WeatherState State { get; private set; } = WeatherState.AllClear;

        /// <summary>The server has weather: it said so.</summary>
        public bool HasServer => State.Revision != 0;

        public WeatherCatalog Catalog
        {
            get => _catalog;
            set
            {
                _catalog = value;
                var kinds = value != null ? value.Kinds : new List<WeatherDefinition>();
                _names = new string[kinds.Count];
                for (var i = 0; i < _names.Length; i++)
                {
                    _names[i] = kinds[i] != null ? kinds[i].DisplayName : "-";
                }

                _mix = new float[Math.Max(1, _names.Length)];
            }
        }

        public void Apply(in WeatherState state) => State = state;

        /// <summary>No server: clear.</summary>
        public void Reset() => State = WeatherState.AllClear;

        /// <summary>The share of every kind right now. A reused buffer: use it at once.</summary>
        public float[] Mix()
        {
            State.Mix(Clock(), _mix);
            return _mix;
        }

        public WorldSettingId Id => WorldSettingId.Weather;

        public string Name => "Weather";

        public IReadOnlyList<string> Choices => _names;

        public string Now
        {
            get
            {
                if (!HasServer)
                {
                    return "Always clear: this server runs without weather.";
                }

                var tick = Clock();
                if (!State.IsChanging(tick))
                {
                    return $"Now: {Goal}.";
                }

                var left = (int)Math.Ceiling(unchecked((int)(State.StartTick + State.LengthTicks - (uint)(long)tick)) / (double)NetworkTimings.ServerTickRate);
                return $"Now: changing to {Goal}, there in {left} s.";
            }
        }

        private string Goal
        {
            get
            {
                var name = State.To < _names.Length ? _names[State.To] : "a kind this page does not know";
                return State.ToShare == WeatherState.Whole ? name : $"{name} at {(State.ToShare * 100 + WeatherState.Whole / 2) / WeatherState.Whole} %";
            }
        }

        public string Decides => !HasServer ? string.Empty
            : State.Held ? "It is held: an admin or the server's settings chose it. It stays until you let the server decide."
            : "The server decides by itself.";

        public string Note => "Everybody on this server sees it. Only the look changes: zombies, shots and walking stay the same.";
    }
}
