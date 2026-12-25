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
        private static readonly (string, byte)[] Amounts = { ("100 %", 100), ("75 %", 75), ("50 %", 50), ("25 %", 25) };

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

        public int Current => State.To < _names.Length ? State.To : 0;

        public IReadOnlyList<(string Name, byte Value)> Extras => Amounts;

        public bool TakesTime => true;

        /// <summary>For the World page: which plan the server chooses by (ADR 048 D4).</summary>
        /// <param name="mapId">The plans are this map's.</param>
        public IWorldSetting Profiles(string mapId) => new Profile(this, mapId);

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

                return $"Now: changing to {Goal}, there in {SecondsLeft(State.StartTick, State.LengthTicks, tick)} s.";
            }
        }

        internal static int SecondsLeft(uint start, ushort length, double tick) =>
            (int)Math.Ceiling(unchecked((int)(start + length - (uint)(long)tick)) / (double)NetworkTimings.ServerTickRate);

        private string Goal
        {
            get
            {
                var name = State.To < _names.Length ? _names[State.To] : "a kind this page does not know";
                return State.ToShare == WeatherState.Whole ? name : $"{name} at {(State.ToShare * 100 + WeatherState.Whole / 2) / WeatherState.Whole} %";
            }
        }

        public string Decides => !HasServer ? string.Empty
            : State.Held ? "It is held until you press Automatic."
            : "The server decides by itself.";

        public string Note => "Only the look and the sound change.";

        private sealed class Profile : IWorldSetting
        {
            private readonly ClientWeather _weather;

            public Profile(ClientWeather weather, string mapId)
            {
                _weather = weather;
                Choices = weather.Catalog != null ? weather.Catalog.PlansOf(mapId).ConvertAll(plan => plan.DisplayName) : new List<string>();
            }

            public WorldSettingId Id => WorldSettingId.WeatherProfile;
            public string Name => "Weather profile";
            public IReadOnlyList<string> Choices { get; }
            public int Current => _weather.State.Plan < Choices.Count ? _weather.State.Plan : 0;
            public IReadOnlyList<(string Name, byte Value)> Extras => Array.Empty<(string, byte)>();
            public bool TakesTime => true;
            public string Now => _weather.HasServer && Choices.Count > 0 ? $"Now: {Choices[Current]}." : "This server runs without weather.";
            public string Decides => string.Empty;
            public string Note => "What the server chooses from by itself. A new one starts at once.";
        }
    }
}
