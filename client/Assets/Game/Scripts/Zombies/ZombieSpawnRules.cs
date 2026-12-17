using UnityEngine;

namespace Game.Zombies
{
    /// <summary>Server: which type of zombie appears at a place. Pure.</summary>
    public static class ZombieSpawnRules
    {
        /// <summary>The highest tier a map's zone has.</summary>
        public const int MaxTier = 5;

        /// <summary>
        /// One of the types that fit the tier, by weight: an index in <paramref name="definitions"/>, 0 when none fits.
        /// </summary>
        /// <param name="random01">0 (inclusive) to 1 (exclusive).</param>
        public static int Pick(ZombieDefinition[] definitions, int tier, float random01)
        {
            var total = 0;
            for (var i = 0; i < definitions.Length; i++)
            {
                total += Weight(definitions[i], tier);
            }

            var left = Mathf.Min((int)(random01 * total), total - 1);
            for (var i = 0; i < definitions.Length; i++)
            {
                var weight = Weight(definitions[i], tier);
                if (left < weight)
                {
                    return total > 0 ? i : 0;
                }

                left -= weight;
            }

            return 0;
        }

        private static int Weight(ZombieDefinition definition, int tier) =>
            definition != null && tier >= definition.SpawnMinTier && tier <= definition.SpawnMaxTier
                ? Mathf.Max(0, definition.SpawnWeight)
                : 0;
    }
}
