using FishNet.Broadcast;
using FishNet.CodeGenerating;
using FishNet.Serializing;
using Game.Weather;

namespace Game.Net.FishNet.Weather
{
    /// <summary>
    /// Server -> every authenticated client, reliable: the weather, once and then only when it changes (ADR 044 W2). The bytes
    /// are <see cref="WeatherCodec"/>'s. Not valid after reading corrupt data.
    /// </summary>
    [UseGlobalCustomSerializer]
    public struct WeatherBroadcast : IBroadcast
    {
        public WeatherState State;
        public bool Valid;
    }

    /// <summary>Server -> every authenticated client, reliable: the clock, once and then only when it is changed (ADR 048 D1).</summary>
    [UseGlobalCustomSerializer]
    public struct DayBroadcast : IBroadcast
    {
        public DayState State;
        public bool Valid;
    }

    internal static class WeatherSerializers
    {
        private struct ByteWriter : IStateByteWriter
        {
            public Writer Writer;
            public void WriteByte(byte value) => Writer.WriteUInt8Unpacked(value);
        }

        private struct ByteReader : IStateByteReader
        {
            public Reader Reader;
            public int Remaining => Reader.Remaining;
            public byte ReadByte() => Reader.ReadUInt8Unpacked();
        }

        public static void WriteWeatherBroadcast(this Writer writer, WeatherBroadcast value)
        {
            var adapter = new ByteWriter { Writer = writer };
            WeatherCodec.Write(ref adapter, value.State);
        }

        public static WeatherBroadcast ReadWeatherBroadcast(this Reader reader)
        {
            var adapter = new ByteReader { Reader = reader };
            var valid = WeatherCodec.TryRead(ref adapter, out var state);
            return new WeatherBroadcast { State = state, Valid = valid };
        }

        public static void WriteDayBroadcast(this Writer writer, DayBroadcast value)
        {
            var adapter = new ByteWriter { Writer = writer };
            DayCodec.Write(ref adapter, value.State);
        }

        public static DayBroadcast ReadDayBroadcast(this Reader reader)
        {
            var adapter = new ByteReader { Reader = reader };
            var valid = DayCodec.TryRead(ref adapter, out var state);
            return new DayBroadcast { State = state, Valid = valid };
        }
    }
}
