using System;

namespace Game.Weapons
{
    /// <summary>
    /// What a weapon does to a player without a vest who is near, in two numbers: hits on the body until it kills, and the time
    /// they take. From <see cref="WeaponNumbers"/>, as the summary of the Weapon Creator.
    /// </summary>
    public readonly struct WeaponSummary
    {
        /// <summary>0 = it never kills.</summary>
        public readonly int Shots;

        /// <summary>From the first shot to the last one. Below 0 = one magazine is not enough.</summary>
        public readonly int Ms;

        public readonly int DistanceCm;

        private WeaponSummary(int shots, int ms, int distanceCm) => (Shots, Ms, DistanceCm) = (shots, ms, distanceCm);

        public static WeaponSummary Of(WeaponCatalog catalog, WeaponDefinition weapon)
        {
            var numbers = new WeaponNumbers(catalog, weapon);
            var distance = Math.Min(numbers.TypicalDistanceCm, weapon.MaxRangeCm);
            return new WeaponSummary(Math.Max(0, numbers.ShotsToKill(distance)), numbers.TimeToKillMs(distance), distance);
        }

        public override string ToString() => Shots <= 0 ? "It never kills."
            : $"{Shots} {(Shots == 1 ? "hit" : "hits")} on the body to kill at {WeaponWords.Metres(DistanceCm)}, " +
              (Ms < 0 ? "more than one magazine." : $"in {WeaponWords.Seconds(Ms)}.");
    }
}
