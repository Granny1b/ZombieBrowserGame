namespace Game.Windows
{
    /// <summary>
    /// The bytes of one window message (ADR 024 W10), without an engine: version, count, then the broken bits and the fresh
    /// bits (broken since that client's last message), one bit per window, low bit first. Eight windows: 4 bytes.
    /// </summary>
    public static class WindowCodec
    {
        /// <summary>Raise with every change of the bytes; it is in the join hash.</summary>
        public const byte Version = 1;

        public const int HeaderSize = 2;

        public static int BitBytes(int count) => (count + 7) / 8;

        public static int Size(int count) => HeaderSize + 2 * BitBytes(count);

        public static int MaxSize => Size(WindowSet.MaxWindows);

        /// <summary>Writes the message into <paramref name="to"/> (at least <see cref="Size"/> bytes); returns its length.</summary>
        public static int Write(int count, ulong broken, ulong fresh, byte[] to)
        {
            var mask = Mask(count);
            broken &= mask;
            fresh &= broken;
            to[0] = Version;
            to[1] = (byte)count;
            var n = BitBytes(count);
            for (var i = 0; i < n; i++)
            {
                to[HeaderSize + i] = (byte)(broken >> (8 * i));
                to[HeaderSize + n + i] = (byte)(fresh >> (8 * i));
            }

            return HeaderSize + 2 * n;
        }

        /// <summary>
        /// Reads a message of exactly <paramref name="length"/> bytes. False for another version, more windows than fit, a
        /// wrong length, a bit past the count or a fresh window that is not broken; never reads past the length.
        /// </summary>
        public static bool TryRead(byte[] from, int length, out int count, out ulong broken, out ulong fresh)
        {
            count = 0;
            broken = fresh = 0;
            if (from == null || length < HeaderSize || length > from.Length || from[0] != Version || from[1] > WindowSet.MaxWindows)
            {
                return false;
            }

            var c = from[1];
            if (length != Size(c))
            {
                return false;
            }

            var n = BitBytes(c);
            ulong b = 0, f = 0;
            for (var i = 0; i < n; i++)
            {
                b |= (ulong)from[HeaderSize + i] << (8 * i);
                f |= (ulong)from[HeaderSize + n + i] << (8 * i);
            }

            var mask = Mask(c);
            if ((b & ~mask) != 0 || (f & ~b) != 0)
            {
                return false;
            }

            (count, broken, fresh) = (c, b, f);
            return true;
        }

        public static ulong Mask(int count) => count >= 64 ? ulong.MaxValue : (1UL << count) - 1;
    }
}
