using System;
using System.Globalization;

namespace Game.Weapons
{
    /// <summary>
    /// One number of a weapon that an admin may change in the game (ADR 045), as a whole number in the unit it is stored in. The
    /// list is <see cref="WeaponTuning.All"/>.
    /// </summary>
    public sealed class WeaponNumber
    {
        // Types of their own, not Func: WeaponNumberHoldersTests takes a field with a weapon in its type for kept numbers.
        internal delegate bool Filter(WeaponDefinition weapon);

        internal delegate int Reader(WeaponDefinition weapon);

        internal delegate void Writer(WeaponDefinition weapon, int value);

        private readonly Filter _isOn;
        private readonly Reader _get;
        private readonly Writer _set;

        /// <summary>Goes over the wire: never give it to another number.</summary>
        public readonly byte Key;

        public readonly string Name;

        /// <summary>Behind the number, with its space: " s", " %", or nothing.</summary>
        public readonly string Unit;

        /// <summary>What an admin should know before changing it, or empty.</summary>
        public readonly string Hint;

        /// <summary>Stored value / Per = what people read.</summary>
        public readonly int Per;

        /// <summary>One press of + or -, in the stored unit.</summary>
        public readonly int Step;

        /// <summary>
        /// The widest that makes sense for any weapon, tighter than <see cref="WeaponDefinition.Validate"/>. What works for one
        /// weapon with its other numbers is <see cref="WeaponTuning.Room(WeaponCatalog, WeaponDefinition, WeaponNumber)"/>.
        /// </summary>
        public readonly int Min, Max;

        internal WeaponNumber(byte key, (string Name, int Per, string Unit) words, int min, int max, int step, Filter isOn, Reader get, Writer set, string hint)
        {
            (Key, Name, Per, Unit, Hint) = (key, words.Name, words.Per, words.Unit, hint);
            (Min, Max, Step) = (min, max, step);
            (_isOn, _get, _set) = (isOn, get, set);
        }

        /// <summary>Does this weapon have the number at all?</summary>
        public bool IsOn(WeaponDefinition weapon) => _isOn(weapon);

        public int Get(WeaponDefinition weapon) => _get(weapon);

        /// <summary>Only on a copy (<see cref="PublishedCatalog.Copy"/>). Numbers that hang on this one follow (<see cref="WeaponEdits"/>).</summary>
        public void Set(WeaponDefinition weapon, int value) => _set(weapon, value);

        /// <summary>The name on this weapon: an axe has no shots, and a shotgun's damage is that of one pellet.</summary>
        public string NameOn(WeaponDefinition weapon) => Key switch
        {
            WeaponTuning.Rate when weapon.IsMelee => "Most swings per minute",
            WeaponTuning.Damage when weapon.PelletCount > 1 => "Damage of each pellet",
            _ => Name,
        };

        /// <summary>As people read it, with the unit.</summary>
        public string Show(int value) => Bare(value) + Unit;

        /// <summary>As it stands in a text field, without the unit.</summary>
        public string Bare(int value) => (value / (double)Per).ToString("0.###", CultureInfo.InvariantCulture);

        /// <summary>What somebody typed, with a point or a comma. The limits are not checked here.</summary>
        public bool TryRead(string text, out int value)
        {
            value = 0;
            if (!double.TryParse((text ?? string.Empty).Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var typed)
                || !(Math.Abs(typed) <= 1000000)) // also when it is not a number
            {
                return false;
            }

            value = (int)Math.Round(typed * Per, MidpointRounding.AwayFromZero);
            return true;
        }
    }
}
