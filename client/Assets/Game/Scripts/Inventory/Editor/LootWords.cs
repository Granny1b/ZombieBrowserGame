using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Game.DevTools.Editor;
using Game.Inventory.Match;
using Game.Inventory.Server;
using Game.Net;
using UnityEngine;

namespace Game.Inventory.Editor
{
    /// <summary>The Loot Editor's words and colours: the owner never sees an id or a tier number.</summary>
    public static class LootWords
    {
        /// <summary>The kinds of area: level 1 to 4 (the code's zone tier). The owner reads "area", never "level".</summary>
        public static readonly string[] Levels = { "Countryside", "Village", "Town", "Military" };

        public static string Level(int level) =>
            level >= 1 && level <= Levels.Length ? Levels[level - 1] : $"{level} (does not exist)";

        /// <summary>loot.police_station -> Police station.</summary>
        public static string Table(string tableId)
        {
            var name = tableId ?? string.Empty;
            if (name.StartsWith(LootTableDefinition.IdPrefix, StringComparison.Ordinal))
            {
                name = name.Substring(LootTableDefinition.IdPrefix.Length);
            }

            name = name.Replace('_', ' ').Replace('.', ' ').Trim();
            return name.Length > 0 ? char.ToUpperInvariant(name[0]) + name.Substring(1) : "(no name)";
        }

        /// <summary>What a row of a table gives.</summary>
        public static string Row(string id, ItemCatalogDefinition items)
        {
            if (IsTable(id))
            {
                return "Something from: " + Table(id);
            }

            var item = items != null ? items.Items.FirstOrDefault(i => i != null && i.Id == id) : null;
            return item != null ? Item(item) : $"{id} (does not exist any more)";
        }

        public static string Item(ItemDefinition item) => string.IsNullOrEmpty(item.DisplayName) ? item.Id : item.DisplayName;

        public static string Map(string mapId) => mapId switch
        {
            LocalMapGenerator.AlderVale => "Alder Vale",
            LootLayout.GreyBox => "Grey box (test map)",
            _ => mapId,
        };

        /// <summary>One thing that came out of a roll.</summary>
        public static string Found(in ItemSpec found, ItemDefinition item, ItemSettings rules)
        {
            var text = Item(item);
            if (found.Quantity > 1)
            {
                text += $" x{found.Quantity}";
            }

            if (rules.MagazineSize > 0)
            {
                text += found.LoadedRounds > 0 ? $" ({found.LoadedRounds} rounds in it)" : " (empty)";
            }

            return rules.MaxDurability > 0 ? text + $" ({100 * found.Durability / rules.MaxDurability} % condition)" : text;
        }

        /// <summary>A problem of <see cref="LootCatalog.Validate"/> with names instead of ids and row numbers.</summary>
        public static string Plain(string problem, IReadOnlyList<LootTableDefinition> tables, ItemCatalogDefinition items)
        {
            problem = Regex.Replace(problem, @"(loot\.[\w.]*\w) row (\d+)", m =>
            {
                var table = tables.FirstOrDefault(t => t.Id == m.Groups[1].Value);
                var row = int.Parse(m.Groups[2].Value) - 1;
                return table != null && row < table.Rows.Length
                    ? $"{Table(table.Id)}, line \"{Row(table.Rows[row].Id, items)}\""
                    : m.Value;
            });
            problem = Regex.Replace(problem, @"\btier ([1-4])\b", m => "area " + Level(int.Parse(m.Groups[1].Value)));
            return Regex.Replace(problem, @"loot\.[\w.]*\w", m => Table(m.Value));
        }

        /// <summary>Always the same colour for the same table.</summary>
        public static Color Colour(string tableId) =>
            Color.HSVToRGB(StableHash.Add(StableHash.Begin(), tableId) % 360u / 360f, 0.65f, 1f);

        public static bool IsTable(string id) => id != null && id.StartsWith(LootTableDefinition.IdPrefix, StringComparison.Ordinal);
    }
}
