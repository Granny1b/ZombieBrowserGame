using System;
using System.Text;

namespace Game.Inventory
{
    /// <summary>
    /// The parts on one weapon (ADR 034): a part number for each of the five places, 0 = nothing there. The places are in the
    /// order of <c>AttachmentSlotFlags</c>: optic, muzzle, grip, magazine, stock. Five bytes, also in the weapon step's loadout
    /// and on the wire, where they travel as the packed number.
    /// </summary>
    public readonly struct WeaponParts : IEquatable<WeaponParts>
    {
        public const int Places = 5;
        public const int MaxNumber = byte.MaxValue;

        private const ulong Used = (1UL << 8 * Places) - 1;

        /// <summary>Place n in byte n.</summary>
        public readonly ulong Packed;

        public WeaponParts(ulong packed) => Packed = packed & Used;

        public bool IsEmpty => Packed == 0;

        /// <summary>The part number there (<see cref="ItemSettings.PartNumber"/>), 0 = none.</summary>
        public int this[int place] => (int)(Packed >> 8 * place & 0xff);

        public WeaponParts With(int place, int number)
        {
            if (place < 0 || place >= Places || number < 0 || number > MaxNumber)
            {
                throw new ArgumentOutOfRangeException(nameof(place), $"place {place}, part {number}");
            }

            return new WeaponParts(Packed & ~(0xffUL << 8 * place) | (ulong)number << 8 * place);
        }

        public bool Equals(WeaponParts other) => Packed == other.Packed;

        public override bool Equals(object obj) => obj is WeaponParts other && Equals(other);

        public override int GetHashCode() => Packed.GetHashCode();

        public override string ToString()
        {
            var text = new StringBuilder();
            for (var place = 0; place < Places; place++)
            {
                text.Append(place > 0 ? "," : string.Empty).Append(this[place]);
            }

            return text.ToString();
        }
    }
}
