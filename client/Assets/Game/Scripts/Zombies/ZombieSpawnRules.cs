using Game.Net;
using UnityEngine;

namespace Game.Zombies
{
    /// <summary>Server: which type of zombie appears at a place. Pure.</summary>
    public static class ZombieSpawnRules
    {
        /// <summary>The highest tier a map's zone has.</summary>
        public const int MaxTier = 5;

        /// <summary>The corner of the grid cells a client is sent zombies from, metres.</summary>
        private const float ViewM = 120f;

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

        /// <summary>
        /// Whether somebody standing at <paramref name="feet"/> could see a zombie appear at <paramref name="at"/>: near enough for
        /// a client to be sent it, also through the scope (ADR 038), and nothing solid between the eyes and its chest or head (ADR 025).
        /// </summary>
        public static bool InView(Vector3 feet, Vector3 at, int solid, in ScopeSight sight = default)
        {
            if ((at - feet).sqrMagnitude > ViewM * ViewM && !sight.Sees(at))
            {
                return false;
            }

            var eye = feet + Vector3.up * 1.7f;
            return !Physics.Linecast(eye, at + Vector3.up * 1.7f, solid, QueryTriggerInteraction.Ignore) ||
                   !Physics.Linecast(eye, at + Vector3.up, solid, QueryTriggerInteraction.Ignore);
        }

        /// <summary>The part of the zombies at a place of this tier that are this type, 0 to 1 (for the inspector).</summary>
        public static float Share(ZombieDefinition[] definitions, ZombieDefinition definition, int tier)
        {
            var total = 0;
            foreach (var other in definitions)
            {
                total += Weight(other, tier);
            }

            return total > 0 ? Weight(definition, tier) / (float)total : definitions.Length > 0 && definitions[0] == definition ? 1f : 0f;
        }

        private static int Weight(ZombieDefinition definition, int tier) =>
            definition != null && tier >= definition.SpawnMinTier && tier <= definition.SpawnMaxTier
                ? Mathf.Max(0, definition.SpawnWeight)
                : 0;
    }
}
