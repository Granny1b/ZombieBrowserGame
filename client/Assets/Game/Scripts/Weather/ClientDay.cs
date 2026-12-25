using System;
using System.Collections.Generic;
using System.Linq;
using Game.Net;

namespace Game.Weather
{
    /// <summary>
    /// The client's copy of the server's clock (ADR 048 D1), and what the admin panel shows of it. Without a word from the server
    /// it is the map's own evening. The only thing that looks and sounds may read.
    /// </summary>
    public sealed class ClientDay
    {
        public static readonly ClientDay Local = new ClientDay();

        public DayState State { get; private set; } = DayState.None;

        /// <summary>The server has a clock: it said so.</summary>
        public bool HasServer => State.Revision != 0;

        /// <summary>Minutes since midnight. Only with <see cref="HasServer"/>.</summary>
        public double Minutes => State.At(Tick);

        /// <summary>The same clock as the weather's.</summary>
        public double Tick => ClientWeather.Local.Clock();

        /// <summary>For the World page, in the order they are shown.</summary>
        public IReadOnlyList<IWorldSetting> Settings { get; }

        public ClientDay()
        {
            var how = new[] { ("and goes on", DayChoices.GoesOn), ("and stands still", DayChoices.StandsStill) };
            Settings = new IWorldSetting[]
            {
                new Setting(this, WorldSettingId.TimeOfDay, "Time of day", Enumerable.Range(0, 24).Select(hour => DayState.Words(hour * 60)), how, true,
                    () => (int)(DayState.Wrap(Minutes + 0.05, DayState.Day) / 60d), Now, () => Decides, "Everybody on this server sees the same."),
                new Setting(this, WorldSettingId.LightMinutes, "Daylight", DayChoices.LightMinutes.Select(Lasts), null, false,
                    () => DayChoices.Nearest(DayChoices.LightMinutes, State.LightMinutes),
                    () => $"Now: from {DayState.Words(DayState.LightFrom)} to {DayState.Words(DayState.LightTo)} takes {State.LightMinutes} real minutes.", null, null),
                new Setting(this, WorldSettingId.NightMinutes, "Night", DayChoices.NightMinutes.Select(Lasts), null, false,
                    () => DayChoices.Nearest(DayChoices.NightMinutes, State.NightMinutes),
                    () => $"Now: from {DayState.Words(DayState.LightTo)} to {DayState.Words(DayState.LightFrom)} takes {State.NightMinutes} real minutes.", null, null),
                new Setting(this, WorldSettingId.NightLight, "Light at night", DayChoices.NightLights.Select(percent => $"{percent} %"), null, false,
                    () => DayChoices.Nearest(DayChoices.NightLights, State.NightLight),
                    () => $"Now: {State.NightLight} %.", null, null),
            };
        }

        public void Apply(in DayState state) => State = state;

        /// <summary>No server: the map's own evening.</summary>
        public void Reset() => State = DayState.None;

        private static string Lasts(ushort minutes) => minutes % 60 == 0 ? minutes == 60 ? "1 hour" : $"{minutes / 60} hours" : $"{minutes} minutes";

        private string Now()
        {
            var tick = Tick;
            return !State.IsMoving(tick) ? $"Now: {DayState.Words(State.At(tick))}{(State.Runs ? string.Empty : ", and it stands still")}."
                : $"Now: {DayState.Words(State.At(tick))}, on its way to {DayState.Words(DayState.Unpack(State.To))}, " +
                  $"there in {ClientWeather.SecondsLeft(State.StartTick, State.LengthTicks, tick)} s.";
        }

        private string Decides => State.Held ? "An admin or the server's settings chose it." : "The server decides by itself.";

        private sealed class Setting : IWorldSetting
        {
            private readonly ClientDay _day;
            private readonly Func<int> _current;
            private readonly Func<string> _now, _decides;

            public Setting(ClientDay day, WorldSettingId id, string name, IEnumerable<string> choices, (string, byte)[] extras, bool takesTime,
                Func<int> current, Func<string> now, Func<string> decides, string note)
            {
                (_day, _current, _now, _decides) = (day, current, now, decides);
                (Id, Name, Choices, Extras, TakesTime, Note) =
                    (id, name, choices.ToArray(), extras ?? Array.Empty<(string, byte)>(), takesTime, note ?? string.Empty);
            }

            public WorldSettingId Id { get; }
            public string Name { get; }
            public IReadOnlyList<string> Choices { get; }
            public IReadOnlyList<(string Name, byte Value)> Extras { get; }
            public bool TakesTime { get; }
            public int Current => _day.HasServer ? _current() : 0;
            public string Now => _day.HasServer ? _now() : "Always the evening: this server runs without a clock.";
            public string Decides => _day.HasServer && _decides != null ? _decides() : string.Empty;
            public string Note { get; }
        }
    }
}
