using System;
using System.Collections.Generic;

namespace Game.Inventory.Server
{
    /// <summary>One row of a loot table: an item, or another table to pick from.</summary>
    public sealed class LootRow
    {
        /// <summary>What drops. Empty when <see cref="TableId"/> is set.</summary>
        public string ItemId = string.Empty;

        /// <summary>
        /// Pick one row of this table instead ("any pistol ammo"). One pick: the other table's number of rolls is not used,
        /// and amount, fill and condition come from the row it picks.
        /// </summary>
        public string TableId = string.Empty;

        /// <summary>Weight per tier, tier 1 first. 0 = never in that tier.</summary>
        public int[] Weights = new int[LootCatalog.TierCount];

        public int MinAmount = 1;
        public int MaxAmount = 1;

        /// <summary>Weapons: how full the magazine is, permille.</summary>
        public int MinFillPermille;

        public int MaxFillPermille;

        /// <summary>Items that wear out: the condition they are found in, permille.</summary>
        public int MinConditionPermille = 1000;

        public int MaxConditionPermille = 1000;
    }

    /// <summary>
    /// The loot of one kind of place (ADR 007 I7), engine-free: what a <c>LootTableDefinition</c> asset is baked into.
    /// </summary>
    public sealed class LootTableSettings
    {
        public string Id = string.Empty;
        public int MinRolls = 1;
        public int MaxRolls = 1;

        /// <summary>Weight of finding nothing in a roll, per tier.</summary>
        public int[] EmptyWeights = new int[LootCatalog.TierCount];

        public LootRow[] Rows = Array.Empty<LootRow>();
    }

    /// <summary>Every loot table of one content version, checked and ready to roll. Server only.</summary>
    public sealed class LootCatalog
    {
        /// <summary>Zone tiers: 1 = countryside, 4 = military base.</summary>
        public const int TierCount = 4;

        public const int MaxRollsLimit = 100;
        public const int MaxWeight = 1000000;
        public const int MaxAmountLimit = 10000;

        /// <summary>Longest chain of tables, the rolled one included.</summary>
        public const int MaxDepth = 4;

        private sealed class Row
        {
            public int Item;
            public Table Table;
            public LootRow Settings;
        }

        private sealed class Table
        {
            public LootTableSettings Settings;
            public Row[] Rows;
            public readonly long[] Totals = new long[TierCount];
        }

        private readonly ItemCatalog _items;
        private readonly Dictionary<string, Table> _tables = new Dictionary<string, Table>(StringComparer.Ordinal);

        /// <exception cref="ArgumentException">The tables have problems (<see cref="Validate"/>).</exception>
        public LootCatalog(ItemCatalog items, IReadOnlyList<LootTableSettings> tables)
        {
            _items = items ?? throw new ArgumentNullException(nameof(items));
            var problems = Validate(items, tables);
            if (problems.Count > 0)
            {
                throw new ArgumentException("Invalid loot tables:\n" + string.Join("\n", problems), nameof(tables));
            }

            foreach (var settings in tables)
            {
                _tables.Add(settings.Id, new Table { Settings = settings });
            }

            foreach (var table in _tables.Values)
            {
                table.Rows = Array.ConvertAll(table.Settings.Rows, row => new Row
                {
                    Settings = row,
                    Item = items.IndexOf(row.ItemId),
                    Table = string.IsNullOrEmpty(row.TableId) ? null : _tables[row.TableId],
                });
                for (var tier = 0; tier < TierCount; tier++)
                {
                    table.Totals[tier] = Total(table.Settings, tier);
                }
            }
        }

        public bool Contains(string table) => table != null && _tables.ContainsKey(table);

        /// <summary>
        /// Rolls a table. The same content, tier and seed always give the same result, on every platform
        /// (<see cref="LootSeed"/>).
        /// </summary>
        /// <param name="tier">1..<see cref="TierCount"/>.</param>
        public List<ItemSpec> Roll(string table, int tier, ulong seed)
        {
            if (!Contains(table))
            {
                throw new ArgumentException($"No loot table '{table}'.", nameof(table));
            }

            if (tier < 1 || tier > TierCount)
            {
                throw new ArgumentOutOfRangeException(nameof(tier), tier, $"1..{TierCount}");
            }

            var loot = new List<ItemSpec>();
            var random = new LootRandom(seed);
            var root = _tables[table];
            var rolls = random.Range(root.Settings.MinRolls, root.Settings.MaxRolls);
            for (var i = 0; i < rolls; i++)
            {
                if (TryPick(root, tier - 1, ref random, out var spec))
                {
                    loot.Add(spec);
                }
            }

            return loot;
        }

        private bool TryPick(Table table, int tier, ref LootRandom random, out ItemSpec spec)
        {
            while (true)
            {
                spec = default;
                var total = table.Totals[tier];
                if (total == 0)
                {
                    return false;
                }

                var pick = random.Below(total) - table.Settings.EmptyWeights[tier];
                if (pick < 0)
                {
                    return false;
                }

                var i = 0;
                while (pick >= table.Rows[i].Settings.Weights[tier])
                {
                    pick -= table.Rows[i].Settings.Weights[tier];
                    i++;
                }

                var row = table.Rows[i];
                if (row.Table == null)
                {
                    spec = Fill(row, ref random);
                    return true;
                }

                table = row.Table;
            }
        }

        private ItemSpec Fill(Row row, ref LootRandom random)
        {
            var settings = row.Settings;
            var item = _items[row.Item];
            var amount = random.Range(settings.MinAmount, settings.MaxAmount);
            var rounds = Share(item.MagazineSize, settings.MinFillPermille, settings.MaxFillPermille, ref random);
            var durability = Share(item.MaxDurability, settings.MinConditionPermille, settings.MaxConditionPermille, ref random);
            return new ItemSpec(row.Item, amount, rounds, durability);
        }

        /// <summary>
        /// A whole number between two shares of <paramref name="full"/>, each equally likely. Picking the permille and
        /// rounding down instead would make a full 5-round magazine a 1 in 1000 find.
        /// </summary>
        private static int Share(int full, int minPermille, int maxPermille, ref LootRandom random) =>
            random.Range((int)((long)full * minPermille / 1000), (int)((long)full * maxPermille / 1000));

        private static long Total(LootTableSettings table, int tier)
        {
            long total = table.EmptyWeights[tier];
            foreach (var row in table.Rows)
            {
                total += row.Weights[tier];
            }

            return total;
        }

        // ------------------------------------------------------------------ validation

        /// <summary>Every problem, in plain words (empty = fine). Also what the Loot Table Editor shows.</summary>
        public static List<string> Validate(ItemCatalog items, IReadOnlyList<LootTableSettings> tables)
        {
            var problems = new List<string>();
            var byId = new Dictionary<string, LootTableSettings>(StringComparer.Ordinal);
            for (var i = 0; i < tables.Count; i++)
            {
                var table = tables[i];
                if (table == null || string.IsNullOrEmpty(table.Id))
                {
                    problems.Add($"Loot table {i} is missing or has no id.");
                }
                else if (byId.ContainsKey(table.Id))
                {
                    problems.Add($"{table.Id} is listed twice.");
                }
                else
                {
                    byId.Add(table.Id, table);
                }
            }

            foreach (var table in byId.Values)
            {
                ValidateTable(items, table, byId, problems);
            }

            // Only worth following once every table is well-formed.
            if (problems.Count == 0)
            {
                foreach (var table in byId.Values)
                {
                    var depth = Depth(table, byId, 1);
                    if (depth > MaxDepth)
                    {
                        problems.Add($"{table.Id}: tables point to each other in a circle or more than {MaxDepth} deep.");
                    }
                }
            }

            return problems;
        }

        private static int Depth(LootTableSettings table, Dictionary<string, LootTableSettings> byId, int depth)
        {
            var deepest = depth;
            if (depth > MaxDepth)
            {
                return depth;
            }

            foreach (var row in table.Rows)
            {
                if (!string.IsNullOrEmpty(row.TableId))
                {
                    deepest = Math.Max(deepest, Depth(byId[row.TableId], byId, depth + 1));
                }
            }

            return deepest;
        }

        private static void ValidateTable(ItemCatalog items, LootTableSettings table,
            Dictionary<string, LootTableSettings> byId, List<string> problems)
        {
            if (table.MinRolls < 0 || table.MinRolls > table.MaxRolls || table.MaxRolls > MaxRollsLimit)
            {
                problems.Add($"{table.Id}: rolls {table.MinRolls}..{table.MaxRolls} must be ordered and within 0..{MaxRollsLimit}.");
            }

            if (!AreWeights(table.EmptyWeights))
            {
                problems.Add($"{table.Id}: needs {TierCount} empty weights of 0..{MaxWeight}.");
            }

            if (table.Rows == null)
            {
                problems.Add($"{table.Id}: has no rows.");
                return;
            }

            for (var i = 0; i < table.Rows.Length; i++)
            {
                var row = table.Rows[i];
                var name = $"{table.Id} row {i + 1}";
                if (row == null)
                {
                    problems.Add($"{name} is missing.");
                    continue;
                }

                if (!AreWeights(row.Weights))
                {
                    problems.Add($"{name}: needs {TierCount} weights of 0..{MaxWeight}.");
                }

                var isTable = !string.IsNullOrEmpty(row.TableId);
                if (isTable == !string.IsNullOrEmpty(row.ItemId))
                {
                    problems.Add($"{name}: needs either an item or a table.");
                }
                else if (isTable)
                {
                    ValidateLink(name, row, byId, problems);
                }
                else
                {
                    ValidateItem(items, name, row, problems);
                }
            }
        }

        private static void ValidateLink(string name, LootRow row, Dictionary<string, LootTableSettings> byId,
            List<string> problems)
        {
            if (!byId.TryGetValue(row.TableId, out var other))
            {
                problems.Add($"{name}: there is no table '{row.TableId}'.");
                return;
            }

            if (other.Rows == null || !AreWeights(other.EmptyWeights) || !AreWeights(row.Weights) ||
                !Array.TrueForAll(other.Rows, r => r != null && AreWeights(r.Weights)))
            {
                return; // reported on its own
            }

            for (var tier = 0; tier < TierCount; tier++)
            {
                if (row.Weights[tier] > 0 && Total(other, tier) == 0)
                {
                    problems.Add($"{name}: can be picked in tier {tier + 1}, but {row.TableId} has nothing there.");
                }
            }
        }

        private static void ValidateItem(ItemCatalog items, string name, LootRow row, List<string> problems)
        {
            var index = items.IndexOf(row.ItemId);
            if (index < 0)
            {
                problems.Add($"{name}: there is no item '{row.ItemId}'.");
                return;
            }

            if (row.MinAmount < 1 || row.MinAmount > row.MaxAmount || row.MaxAmount > MaxAmountLimit)
            {
                problems.Add($"{name}: amount {row.MinAmount}..{row.MaxAmount} must be ordered and within 1..{MaxAmountLimit}.");
            }

            if (!IsPermilleRange(row.MinFillPermille, row.MaxFillPermille) ||
                !IsPermilleRange(row.MinConditionPermille, row.MaxConditionPermille))
            {
                problems.Add($"{name}: fill and condition must be ordered and within 0..1000.");
            }

            if (row.MaxFillPermille > 0 && items[index].MagazineSize == 0)
            {
                problems.Add($"{name}: {row.ItemId} holds no rounds, so it cannot be found loaded.");
            }
        }

        private static bool IsPermilleRange(int min, int max) => min >= 0 && min <= max && max <= 1000;

        private static bool AreWeights(int[] weights) =>
            weights != null && weights.Length == TierCount && Array.TrueForAll(weights, w => w >= 0 && w <= MaxWeight);
    }
}
