using System;
using System.Collections.Generic;
using System.Linq;

namespace Game.Inventory.Editor
{
    /// <summary>
    /// Loot weights as percentages (Loot Editor). A list of weights is one zone level of one table: entry 0 is "nothing", the
    /// others are the rows. An edited list always adds up to <see cref="Whole"/>, so a weight is then hundredths of a percent.
    /// </summary>
    public static class LootShares
    {
        /// <summary>100 %.</summary>
        public const int Whole = 10000;

        public const int Nothing = 0;

        public static float Percent(IReadOnlyList<int> weights, int index)
        {
            var total = weights.Sum(w => (long)w);
            return total > 0 ? (float)(weights[index] * 100.0 / total) : 0f;
        }

        public static int FromPercent(float percent) =>
            float.IsNaN(percent) ? 0 : (int)Math.Round(Math.Min(100.0, Math.Max(0.0, percent)) * Whole / 100.0);

        /// <summary>The same shares, adding up to <see cref="Whole"/>. What could drop before still can.</summary>
        public static int[] Normalize(IReadOnlyList<int> weights) => Scale(weights, Whole);

        /// <summary>
        /// Gives one entry <paramref name="share"/> (0..<see cref="Whole"/>). A row takes from "nothing" and gives back to it;
        /// when "nothing" is used up, the other rows shrink, keeping their proportions. A new share for "nothing" scales the rows.
        /// </summary>
        public static int[] Set(IReadOnlyList<int> weights, int index, int share)
        {
            share = Math.Min(Whole, Math.Max(0, share));
            var result = Normalize(weights);
            if (index == Nothing)
            {
                var rows = Scale(result.Skip(1).ToArray(), Whole - share);
                rows.CopyTo(result, 1);
                result[Nothing] = Whole - rows.Sum();
                return result;
            }

            var others = result.Where((_, i) => i != index && i != Nothing).ToArray();
            var left = Whole - share;
            if (others.Sum() > left)
            {
                others = Scale(others, left);
            }

            var next = 0;
            for (var i = 1; i < result.Length; i++)
            {
                result[i] = i == index ? share : others[next++];
            }

            result[Nothing] = left - others.Sum();
            return result;
        }

        /// <summary>Scales to a total by the largest remainder. A weight above 0 stays above 0 as long as there is room.</summary>
        private static int[] Scale(IReadOnlyList<int> weights, int total)
        {
            var result = new int[weights.Count];
            var sum = weights.Sum(w => (long)w);
            if (sum <= 0 || total <= 0)
            {
                return result;
            }

            var rest = new double[weights.Count];
            for (var i = 0; i < result.Length; i++)
            {
                var exact = (double)weights[i] * total / sum;
                result[i] = (int)exact;
                rest[i] = exact - result[i];
            }

            var order = Enumerable.Range(0, result.Length).Where(i => weights[i] > 0).ToArray();
            foreach (var i in order.OrderByDescending(i => rest[i]).ThenBy(i => i).Take(total - result.Sum()))
            {
                result[i]++;
            }

            foreach (var i in order.Where(i => result[i] == 0))
            {
                var biggest = Array.IndexOf(result, result.Max());
                if (result[biggest] < 2)
                {
                    break;
                }

                result[biggest]--;
                result[i] = 1;
            }

            return result;
        }
    }
}
