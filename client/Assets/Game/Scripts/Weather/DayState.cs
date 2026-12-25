using System;
using System.Collections.Generic;
using System.Globalization;
using Game.Net;

namespace Game.Weather
{
    /// <summary>
    /// The clock of a server's world (ADR 048 D1): a time of day at a tick, and how fast it runs. What time it is at any other
    /// tick follows from that, so nothing is sent while it runs, and who joins later works out the same as the others.
    /// </summary>
    public struct DayState : IEquatable<DayState>
    {
        /// <summary>Minutes of a day in the game.</summary>
        public const double Day = 1440d;

        /// <summary>From here to there it is light, minutes: one part of the day has one speed and the rest another.</summary>
        public const double LightFrom = 6 * 60, LightTo = 20 * 60;

        public const int LeastMinutes = 1, MostMinutes = 1440;

        /// <summary>Percent of the light that the map's nights have.</summary>
        public const int LeastNightLight = 50, MostNightLight = 200;

        private const double LightLasts = LightTo - LightFrom;

        /// <summary>Goes up with every change. 0 = nobody has said anything yet: the map's own evening.</summary>
        public ushort Revision;

        /// <summary>The server's tick at which the clock begins to move from <see cref="From"/> to <see cref="To"/>.</summary>
        public uint StartTick;

        /// <summary>How long that takes. 0 = it is <see cref="To"/> at once.</summary>
        public ushort LengthTicks;

        /// <summary>Times of day, 65536 to a day.</summary>
        public ushort From, To;

        /// <summary>After that move the time goes on. Otherwise it stands still.</summary>
        public bool Runs;

        /// <summary>An admin or the server's settings chose the time.</summary>
        public bool Held;

        /// <summary>Real minutes from <see cref="LightFrom"/> to <see cref="LightTo"/>, and for the rest.</summary>
        public ushort LightMinutes, NightMinutes;

        public byte NightLight;

        /// <summary>No server, or one without a clock.</summary>
        public static DayState None => new DayState { LightMinutes = 60, NightMinutes = 20, NightLight = 100 };

        public static ushort Pack(double minutes) => (ushort)((long)Math.Round(Wrap(minutes, Day) / Day * 65536d) & 0xFFFF);

        public static double Unpack(ushort time) => time / 65536d * Day;

        /// <summary>Minutes since midnight, 0 to 1440.</summary>
        /// <param name="tick">The server's; a client draws between two of them.</param>
        public double At(double tick)
        {
            var passed = WeatherState.Since(StartTick, tick);
            var (from, to) = (Unpack(From), Unpack(To));
            if (passed < LengthTicks)
            {
                // The short way round: from 14:00 to 12:00 is two hours back, not a night and a morning.
                var way = Wrap(to - from + Day / 2d, Day) - Day / 2d;
                return Wrap(from + way * WeatherState.Ease(passed, LengthTicks), Day);
            }

            return Runs ? After(to, (passed - LengthTicks) / (60d * NetworkTimings.ServerTickRate)) : to;
        }

        /// <summary>The clock is on its way to a time that somebody chose.</summary>
        public bool IsMoving(double tick) => Revision != 0 && WeatherState.Since(StartTick, tick) < LengthTicks;

        /// <summary>The time some real minutes after another one.</summary>
        public double After(double time, double realMinutes) => TimeOf(Wrap(PlaceOf(time) + realMinutes, Round));

        /// <summary>Real minutes of a whole day.</summary>
        public double Round => (double)LightMinutes + NightMinutes;

        /// <summary>How many real minutes after <see cref="LightFrom"/> it is this time.</summary>
        public double PlaceOf(double time)
        {
            var since = Wrap(time - LightFrom, Day);
            return since < LightLasts ? since / LightLasts * LightMinutes : LightMinutes + (since - LightLasts) / (Day - LightLasts) * NightMinutes;
        }

        /// <summary>The other way round.</summary>
        public double TimeOf(double place) => Wrap(LightFrom + (place < LightMinutes
            ? place / LightMinutes * LightLasts
            : LightLasts + (place - LightMinutes) / NightMinutes * (Day - LightLasts)), Day);

        /// <summary>The same with a new number, so that everybody hears of it.</summary>
        public DayState Next()
        {
            var next = this;
            next.Revision = Revision == ushort.MaxValue ? (ushort)1 : (ushort)(Revision + 1);
            return next;
        }

        /// <summary>From the time it is now to another one.</summary>
        public DayState MoveTo(uint tick, double time, ushort lengthTicks, bool runs, bool held)
        {
            var next = Next();
            (next.From, next.To, next.StartTick, next.LengthTicks, next.Runs, next.Held) = (Pack(At(tick)), Pack(time), tick, lengthTicks, runs, held);
            return next;
        }

        /// <summary>Other lengths of day and night. The time does not jump: it goes on from where it is.</summary>
        public DayState WithLengths(uint tick, ushort light, ushort night)
        {
            var next = IsMoving(tick) ? Next() : MoveTo(tick, At(tick), 0, Runs, Held);
            (next.LightMinutes, next.NightMinutes) = (light, night);
            return next;
        }

        public static double Wrap(double value, double whole)
        {
            value -= Math.Floor(value / whole) * whole;
            return value >= whole ? 0d : value; // rounding
        }

        /// <summary>"07:05".</summary>
        public static string Words(double minutes)
        {
            var whole = (int)Math.Floor(Wrap(minutes + 0.05, Day)); // a time has steps of about a second
            return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", whole / 60, whole % 60);
        }

        public bool Equals(DayState o) =>
            Revision == o.Revision && StartTick == o.StartTick && LengthTicks == o.LengthTicks && From == o.From && To == o.To && Runs == o.Runs &&
            Held == o.Held && LightMinutes == o.LightMinutes && NightMinutes == o.NightMinutes && NightLight == o.NightLight;

        public override bool Equals(object obj) => obj is DayState other && Equals(other);

        public override int GetHashCode() => unchecked(Revision * 397 ^ (int)StartTick);
    }

    /// <summary>The bytes of the one message about the time (ADR 048 D1): 19. Refuses what the writer does not write.</summary>
    public static class DayCodec
    {
        /// <summary>Raise with every change of the bytes or of the clock's rules; it is in the join hash.</summary>
        public const byte Version = 1;

        public const int Size = 19;

        public static void Write<TWriter>(ref TWriter w, in DayState state) where TWriter : struct, IStateByteWriter
        {
            w.WriteByte(Version);
            Two(ref w, state.Revision);
            Two(ref w, (ushort)state.StartTick);
            Two(ref w, (ushort)(state.StartTick >> 16));
            Two(ref w, state.LengthTicks);
            Two(ref w, state.From);
            Two(ref w, state.To);
            w.WriteByte((byte)((state.Runs ? 1 : 0) | (state.Held ? 2 : 0)));
            Two(ref w, state.LightMinutes);
            Two(ref w, state.NightMinutes);
            w.WriteByte(state.NightLight);
        }

        public static bool TryRead<TReader>(ref TReader r, out DayState state) where TReader : struct, IStateByteReader
        {
            state = DayState.None;
            if (r.Remaining < Size || r.ReadByte() != Version)
            {
                return false;
            }

            var read = new DayState { Revision = Two(ref r) };
            read.StartTick = Two(ref r) | (uint)Two(ref r) << 16;
            read.LengthTicks = Two(ref r);
            read.From = Two(ref r);
            read.To = Two(ref r);
            var flags = r.ReadByte();
            (read.Runs, read.Held) = ((flags & 1) != 0, (flags & 2) != 0);
            read.LightMinutes = Two(ref r);
            read.NightMinutes = Two(ref r);
            read.NightLight = r.ReadByte();
            if (read.Revision == 0 || flags > 3 || !IsLength(read.LightMinutes) || !IsLength(read.NightMinutes) ||
                read.NightLight < DayState.LeastNightLight || read.NightLight > DayState.MostNightLight)
            {
                return false;
            }

            state = read;
            return true;
        }

        private static bool IsLength(int minutes) => minutes >= DayState.LeastMinutes && minutes <= DayState.MostMinutes;

        private static void Two<TWriter>(ref TWriter w, ushort value) where TWriter : struct, IStateByteWriter
        {
            w.WriteByte((byte)value);
            w.WriteByte((byte)(value >> 8));
        }

        private static ushort Two<TReader>(ref TReader r) where TReader : struct, IStateByteReader => (ushort)(r.ReadByte() | r.ReadByte() << 8);
    }

    /// <summary>What an admin can choose from (ADR 048 D5). The place in a list is on the wire; page and server are always the same version.</summary>
    public static class DayChoices
    {
        public static readonly ushort[] LightMinutes = { 10, 20, 30, 45, 60, 90, 120, 180, 240, 480 };
        public static readonly ushort[] NightMinutes = { 5, 10, 15, 20, 30, 45, 60, 90, 120, 240 };

        /// <summary>Percent. The first one is the darkest: not below <see cref="DayProfile.LeastLight"/> of the evening for any map.</summary>
        public static readonly byte[] NightLights = { 75, 100, 125, 150, 200 };

        /// <summary>After the clock was set: it goes on from there, or stands still.</summary>
        public const byte StandsStill = 0, GoesOn = 1;

        /// <summary>The nearest one in a list, for what the server's settings chose.</summary>
        public static int Nearest<T>(IReadOnlyList<T> list, int value) where T : IConvertible
        {
            var best = 0;
            for (var i = 1; i < list.Count; i++)
            {
                if (Math.Abs(list[i].ToInt32(null) - value) < Math.Abs(list[best].ToInt32(null) - value))
                {
                    best = i;
                }
            }

            return best;
        }
    }
}
