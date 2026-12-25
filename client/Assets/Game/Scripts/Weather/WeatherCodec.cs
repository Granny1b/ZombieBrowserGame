using Game.Net;

namespace Game.Weather
{
    /// <summary>
    /// The bytes of the one weather message (ADR 044 W2): 14 and two for each kind of the mix. Reading never goes past the end
    /// and refuses what the writer does not write.
    /// </summary>
    public static class WeatherCodec
    {
        /// <summary>Raise with every change of the bytes; it is in the join hash.</summary>
        public const byte Version = 2;

        private const int Head = 13; // and one at the end

        public static int Size(in WeatherState state) => Head + 2 * state.Parts + 1;

        public static void Write<TWriter>(ref TWriter w, in WeatherState state) where TWriter : struct, IStateByteWriter
        {
            w.WriteByte(Version);
            w.WriteByte((byte)state.Revision);
            w.WriteByte((byte)(state.Revision >> 8));
            for (var i = 0; i < 4; i++)
            {
                w.WriteByte((byte)(state.StartTick >> (8 * i)));
            }

            w.WriteByte((byte)state.LengthTicks);
            w.WriteByte((byte)(state.LengthTicks >> 8));
            w.WriteByte(state.To);
            w.WriteByte(state.ToShare);
            w.WriteByte((byte)(state.Held ? 1 : 0));
            w.WriteByte(state.Parts);
            for (var i = 0; i < state.Parts; i++)
            {
                w.WriteByte(state.KindAt(i));
                w.WriteByte(state.ShareAt(i));
            }

            w.WriteByte(state.Plan);
        }

        public static bool TryRead<TReader>(ref TReader r, out WeatherState state) where TReader : struct, IStateByteReader
        {
            state = default;
            if (r.Remaining < Head || r.ReadByte() != Version)
            {
                return false;
            }

            var read = new WeatherState { Revision = (ushort)(r.ReadByte() | r.ReadByte() << 8) };
            for (var i = 0; i < 4; i++)
            {
                read.StartTick |= (uint)r.ReadByte() << (8 * i);
            }

            read.LengthTicks = (ushort)(r.ReadByte() | r.ReadByte() << 8);
            read.To = r.ReadByte();
            read.ToShare = r.ReadByte();
            var held = r.ReadByte();
            read.Held = held == 1;
            read.Parts = r.ReadByte();
            if (read.Revision == 0 || held > 1 || read.Parts < 1 || read.Parts > WeatherState.MaxParts || r.Remaining < 2 * read.Parts + 1)
            {
                return false;
            }

            var sum = 0;
            for (var i = 0; i < read.Parts; i++)
            {
                var kind = r.ReadByte();
                var share = r.ReadByte();
                read.SetPart(i, kind, share);
                sum += share;
            }

            if (sum != WeatherState.Whole)
            {
                return false;
            }

            read.Plan = r.ReadByte();
            state = read;
            return true;
        }
    }
}
