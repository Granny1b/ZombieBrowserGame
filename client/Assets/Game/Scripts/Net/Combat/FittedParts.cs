using System.Collections.Generic;

namespace Game.Net.Combat
{
    /// <summary>
    /// The parts on a weapon as the weapon step and the wire carry them (ADR 034): one number per place, place n in byte n, 0 =
    /// nothing there. The same packing as <c>WeaponParts</c> of the items, which this assembly does not know.
    /// </summary>
    public static class FittedParts
    {
        public const int Places = 5;

        public static int At(ulong parts, int place) => (int)(parts >> 8 * place & 0xff);

        /// <summary>A byte with a bit per place that has a part, then those numbers: 1 to 6 bytes.</summary>
        public static void Write(List<byte> bytes, ulong parts)
        {
            bytes.Add(Mask(parts));
            for (var place = 0; place < Places; place++)
            {
                if (At(parts, place) != 0)
                {
                    bytes.Add((byte)At(parts, place));
                }
            }
        }

        /// <summary>Which places have a part, a bit each.</summary>
        public static byte Mask(ulong parts)
        {
            var mask = 0;
            for (var place = 0; place < Places; place++)
            {
                mask |= At(parts, place) != 0 ? 1 << place : 0;
            }

            return (byte)mask;
        }

        /// <summary>False for anything <see cref="Write"/> does not write.</summary>
        public static bool TryRead(byte[] bytes, ref int at, out ulong parts)
        {
            parts = 0;
            if (at >= bytes.Length || bytes[at] >= 1 << Places)
            {
                return false;
            }

            var mask = bytes[at++];
            for (var place = 0; place < Places; place++)
            {
                if ((mask >> place & 1) == 0)
                {
                    continue;
                }

                if (at >= bytes.Length || bytes[at] == 0)
                {
                    return false;
                }

                parts |= (ulong)bytes[at++] << 8 * place;
            }

            return true;
        }
    }
}
