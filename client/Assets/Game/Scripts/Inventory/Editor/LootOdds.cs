using System;
using System.Collections.Generic;
using System.Linq;
using Game.Inventory.Server;

namespace Game.Inventory.Editor
{
    /// <summary>
    /// What comes out of a loot table, calculated instead of rolled (Loot Editor). The tables must be valid
    /// (<see cref="LootCatalog.Validate"/>). A test compares the result with what <see cref="LootCatalog.Roll"/> gives.
    /// </summary>
    public static class LootOdds
    {
        public struct Chance
        {
            public string ItemId;

            /// <summary>Chance that a full spot has at least one, 0..1.</summary>
            public double PerVisit;

            /// <summary>Average number in a full spot, stacks counted by what is in them.</summary>
            public double Average;
        }

        /// <param name="tier">1..4.</param>
        /// <param name="empty">Chance that the spot has nothing at all.</param>
        public static List<Chance> Of(IReadOnlyList<LootTableSettings> tables, string table, int tier, out double empty)
        {
            var byId = tables.ToDictionary(t => t.Id, StringComparer.Ordinal);
            var root = byId[table];
            var found = new Dictionary<string, (double Chance, double Amount)>(StringComparer.Ordinal);
            Add(byId, root, tier - 1, 1.0, found);
            var rolls = (root.MinRolls + root.MaxRolls) / 2.0;
            empty = 1.0 - AtLeastOne(root, found.Values.Sum(f => f.Chance));
            return found
                .Select(f => new Chance { ItemId = f.Key, PerVisit = AtLeastOne(root, f.Value.Chance), Average = f.Value.Amount * rolls })
                .OrderByDescending(c => c.PerVisit).ThenBy(c => c.ItemId, StringComparer.Ordinal)
                .ToList();
        }

        private static void Add(Dictionary<string, LootTableSettings> byId, LootTableSettings table, int tier, double chance,
            Dictionary<string, (double Chance, double Amount)> found)
        {
            var total = table.EmptyWeights[tier] + table.Rows.Sum(r => (double)r.Weights[tier]);
            if (total <= 0)
            {
                return;
            }

            foreach (var row in table.Rows.Where(r => r.Weights[tier] > 0))
            {
                var mine = chance * row.Weights[tier] / total;
                if (!string.IsNullOrEmpty(row.TableId))
                {
                    Add(byId, byId[row.TableId], tier, mine, found);
                    continue;
                }

                found.TryGetValue(row.ItemId, out var sum);
                found[row.ItemId] = (sum.Chance + mine, sum.Amount + mine * (row.MinAmount + row.MaxAmount) / 2.0);
            }
        }

        // Every number of rolls from min to max is equally likely.
        private static double AtLeastOne(LootTableSettings root, double perRoll)
        {
            var none = 0.0;
            for (var rolls = root.MinRolls; rolls <= root.MaxRolls; rolls++)
            {
                none += Math.Pow(Math.Max(0.0, 1.0 - perRoll), rolls);
            }

            return 1.0 - none / (root.MaxRolls - root.MinRolls + 1);
        }
    }
}
