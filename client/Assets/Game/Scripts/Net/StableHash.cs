using System;

namespace Game.Net
{
    /// <summary>
    /// FNV-1a (32 bit) over exact bit patterns, for settings hashes that must be equal on server and clients when the
    /// values are equal (no culture, no float formatting, no <see cref="object.GetHashCode"/>, which may differ
    /// between runtimes).
    /// </summary>
    public static class StableHash
    {
        private const uint OffsetBasis = 2166136261u;
        private const uint Prime = 16777619u;

        public static uint Begin() => OffsetBasis;

        public static uint Add(uint hash, uint value)
        {
            for (var i = 0; i < 4; i++)
            {
                hash ^= (value >> (8 * i)) & 0xFFu;
                hash *= Prime;
            }

            return hash;
        }

        public static uint Add(uint hash, int value) => Add(hash, unchecked((uint)value));

        /// <summary>Adds the float's bits; -0 and +0 differ, every NaN is folded into one value.</summary>
        public static uint Add(uint hash, float value) =>
            Add(hash, float.IsNaN(value) ? 0x7FC00000 : BitConverter.SingleToInt32Bits(value));

        public static uint Add(uint hash, bool value) => Add(hash, value ? 1u : 0u);

        /// <summary>Adds the length and every UTF-16 code unit (null hashes like the empty string).</summary>
        public static uint Add(uint hash, string value)
        {
            value ??= string.Empty;
            hash = Add(hash, value.Length);
            foreach (var c in value)
            {
                hash = Add(hash, (uint)c);
            }

            return hash;
        }

        public static string Format(uint hash) => hash.ToString("x8");
    }
}
