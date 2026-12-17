using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Game.DevTools.Editor;
using Game.Inventory.Match;
using Game.Inventory.Server;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Inventory.Editor
{
    /// <summary>
    /// What the Loot Editor does to a loot table. A level is 1 to 4; an entry is 0 for "nothing" and the row number + 1 for a
    /// row, as in <see cref="LootShares"/>. Undo and saving are the window's.
    /// </summary>
    public static class LootTableEdits
    {
        /// <summary>What a new row gets in the level that is open.</summary>
        public const float NewRowPercent = 5f;

        // ------------------------------------------------------------------ names

        /// <summary>"Police station" -> loot.police_station. Empty when the name has no letter or digit.</summary>
        public static string IdOf(string name)
        {
            name = (name ?? string.Empty).Trim().ToLowerInvariant();
            if (name.StartsWith(LootTableDefinition.IdPrefix, StringComparison.Ordinal))
            {
                name = name.Substring(LootTableDefinition.IdPrefix.Length);
            }

            var id = new StringBuilder();
            foreach (var c in name.Normalize(NormalizationForm.FormD)) // takes the dots off letters like the Swedish ones
            {
                if (c >= 'a' && c <= 'z' || c >= '0' && c <= '9')
                {
                    id.Append(c);
                }
                else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && id.Length > 0 && id[id.Length - 1] != '_')
                {
                    id.Append('_');
                }
            }

            var result = id.ToString().TrimEnd('_');
            return result.Length > 0 ? LootTableDefinition.IdPrefix + result : string.Empty;
        }

        /// <summary>Why an id cannot be used for a new table, or null.</summary>
        public static string ProblemWithId(string id, IEnumerable<string> taken)
        {
            if (string.IsNullOrEmpty(id) || !LootWords.IsTable(id))
            {
                return "Type a name with letters or numbers.";
            }

            return taken.Contains(id) ? $"There is already a list with the name {LootWords.Table(id)}." : null;
        }

        /// <summary>The first free "name 2", "name 3", ...</summary>
        public static string FreeName(string name, int from, ICollection<string> taken)
        {
            while (taken.Contains($"{name} {from}"))
            {
                from++;
            }

            return $"{name} {from}";
        }

        // ------------------------------------------------------------------ shares

        /// <summary>The weights of one level: "nothing" first, then the rows.</summary>
        public static int[] Weights(LootTableDefinition table, int level) =>
            table.Rows.Select(r => r.Weights).Prepend(table.EmptyWeights).Select(w => w.ToArray()[level - 1]).ToArray();

        /// <summary>Writes one level and leaves the others as they are.</summary>
        public static void SetWeights(LootTableDefinition table, int level, IReadOnlyList<int> weights)
        {
            table.EmptyWeights = With(table.EmptyWeights, level, weights[LootShares.Nothing]);
            for (var i = 0; i < table.Rows.Length; i++)
            {
                table.Rows[i].Weights = With(table.Rows[i].Weights, level, weights[i + 1]);
            }
        }

        public static float Percent(LootTableDefinition table, int level, int entry)
        {
            var weights = Weights(table, level);
            return weights.Any(w => w > 0) ? LootShares.Percent(weights, entry) : entry == LootShares.Nothing ? 100f : 0f;
        }

        public static void SetPercent(LootTableDefinition table, int level, int entry, float percent) =>
            SetWeights(table, level, LootShares.Set(Weights(table, level), entry, LootShares.FromPercent(percent)));

        public static void CopyLevelToAll(LootTableDefinition table, int level)
        {
            var weights = Weights(table, level);
            for (var other = 1; other <= LootCatalog.TierCount; other++)
            {
                SetWeights(table, other, weights);
            }
        }

        private static LootTableDefinition.Vector4Int With(LootTableDefinition.Vector4Int weights, int level, int weight)
        {
            var all = weights.ToArray();
            all[level - 1] = weight;
            return new LootTableDefinition.Vector4Int(all[0], all[1], all[2], all[3]);
        }

        // ------------------------------------------------------------------ rows

        /// <summary>Adds a row at the end, with a small share in one level.</summary>
        /// <param name="item">The rules of the item, null for another table.</param>
        public static void AddRow(LootTableDefinition table, string id, ItemSettings item, int level)
        {
            var row = new LootTableDefinition.Row { Id = id };
            if (item != null)
            {
                (row.MinAmount, row.MaxAmount) = item.Category == ItemCategory.Ammo ? (10, 30) : (1, 1);
                row.MaxFillPermille = item.MagazineSize > 0 ? 1000 : 0;
                row.MinConditionPermille = item.MaxDurability > 0 ? 300 : 1000;
            }

            table.Rows = table.Rows.Append(row).ToArray();
            SetPercent(table, level, table.Rows.Length, NewRowPercent);
        }

        /// <summary>Takes a row out. Its share becomes "nothing".</summary>
        public static void RemoveRow(LootTableDefinition table, int row)
        {
            for (var level = 1; level <= LootCatalog.TierCount; level++)
            {
                if (Weights(table, level)[row + 1] > 0)
                {
                    SetPercent(table, level, row + 1, 0f);
                }
            }

            table.Rows = table.Rows.Where((_, i) => i != row).ToArray();
        }

        /// <summary>True when a row of one table may point to the other: not in a circle and not too deep.</summary>
        public static bool CanLink(IReadOnlyList<LootTableDefinition> tables, string from, string to)
        {
            var known = new HashSet<string>(tables.Select(t => t.Id));
            var links = tables.Select(t => new LootTableSettings
            {
                Id = t.Id,
                Rows = t.Rows.Select(r => r.Id).Append(t.Id == from ? to : null).Where(known.Contains)
                    .Select(id => new LootRow { TableId = id }).ToArray(),
            }).ToArray();
            return LootCatalog.Validate(new ItemCatalog(Array.Empty<ItemSettings>()), links).Count == 0;
        }

        // ------------------------------------------------------------------ tables

        /// <summary>Who needs this table, in words for "you cannot delete it, because ...". Empty = nobody.</summary>
        public static List<string> UsersOf(string tableId, IEnumerable<LootTableDefinition> tables, IEnumerable<LootSpot> spots,
            IEnumerable<LootLayout> layouts)
        {
            var users = new List<string>();
            var here = spots.Count(s => s.TableId == tableId);
            if (here > 0)
            {
                users.Add(here == 1 ? "1 spot on the open map uses it" : $"{here} spots on the open map use it");
            }

            users.AddRange(layouts.Where(l => l.Spots.Any(s => s.TableId == tableId))
                .Select(l => $"the saved spots of {LootWords.Map(l.name)} use it (if you changed them just now, click \"Save the map\" first)"));
            users.AddRange(tables.Where(t => t.Id != tableId && t.Rows.Any(r => r.Id == tableId))
                .Select(t => $"{LootWords.Table(t.Id)} has a line that takes something from it"));
            return users;
        }

        /// <summary>Makes the asset of a new table: a copy, or one where everything is still "nothing".</summary>
        public static LootTableDefinition Create(string id, LootTableDefinition copyOf = null)
        {
            var table = copyOf != null ? Object.Instantiate(copyOf) : ScriptableObject.CreateInstance<LootTableDefinition>();
            table.Id = table.name = id;
            if (copyOf == null)
            {
                const int nothing = LootShares.Whole;
                table.EmptyWeights = new LootTableDefinition.Vector4Int(nothing, nothing, nothing, nothing);
            }

            AssetDatabase.CreateAsset(table, AssetDatabase.GenerateUniqueAssetPath($"{ItemContentGenerator.TableFolder}/{id}.asset"));
            AssetDatabase.SaveAssetIfDirty(table);
            return table;
        }
    }
}
