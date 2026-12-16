using System;
using System.Collections.Generic;
using Game.Inventory.Server;
using Game.Net;
using UnityEngine;

namespace Game.Inventory.Match
{
    /// <summary>
    /// The loot of one kind of place (ADR 007 I7). Server only: this type and its assets are not in client builds, so a
    /// player cannot read the odds out of the game files.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Items/Loot Table", fileName = "loot.new")]
    public sealed class LootTableDefinition : ScriptableObject
    {
        [Serializable]
        public sealed class Row
        {
            [Tooltip("An item, or another loot.* table to pick one row from.")]
            public string Id = string.Empty;

            [Tooltip("Weight in tier 1 to 4. 0 = never.")]
            public Vector4Int Weights;

            public int MinAmount = 1;
            public int MaxAmount = 1;

            [Range(0, 1000), Tooltip("Guns: how full the magazine is, permille.")]
            public int MinFillPermille;

            [Range(0, 1000)]
            public int MaxFillPermille;

            [Range(0, 1000), Tooltip("Items that wear: the condition, permille.")]
            public int MinConditionPermille = 1000;

            [Range(0, 1000)]
            public int MaxConditionPermille = 1000;
        }

        /// <summary>One number per zone tier.</summary>
        [Serializable]
        public struct Vector4Int
        {
            public int Tier1, Tier2, Tier3, Tier4;

            public Vector4Int(int tier1, int tier2, int tier3, int tier4)
            {
                Tier1 = tier1;
                Tier2 = tier2;
                Tier3 = tier3;
                Tier4 = tier4;
            }

            public int[] ToArray() => new[] { Tier1, Tier2, Tier3, Tier4 };
        }

        public const string IdPrefix = "loot.";

        public string Id = "loot.new";
        public int MinRolls = 1;
        public int MaxRolls = 3;

        [Tooltip("Weight of finding nothing in a roll, per tier.")]
        public Vector4Int EmptyWeights;

        public Row[] Rows = Array.Empty<Row>();

        public LootTableSettings Bake()
        {
            var rows = new LootRow[Rows.Length];
            for (var i = 0; i < rows.Length; i++)
            {
                var row = Rows[i];
                var isTable = row.Id != null && row.Id.StartsWith(IdPrefix, StringComparison.Ordinal);
                rows[i] = new LootRow
                {
                    ItemId = isTable ? string.Empty : row.Id, TableId = isTable ? row.Id : string.Empty,
                    Weights = row.Weights.ToArray(), MinAmount = row.MinAmount, MaxAmount = row.MaxAmount,
                    MinFillPermille = row.MinFillPermille, MaxFillPermille = row.MaxFillPermille,
                    MinConditionPermille = row.MinConditionPermille, MaxConditionPermille = row.MaxConditionPermille,
                };
            }

            return new LootTableSettings
            {
                Id = Id, MinRolls = MinRolls, MaxRolls = MaxRolls, EmptyWeights = EmptyWeights.ToArray(), Rows = rows,
            };
        }

        public static LootTableSettings[] Bake(IReadOnlyList<LootTableDefinition> tables)
        {
            var baked = new LootTableSettings[tables.Count];
            for (var i = 0; i < baked.Length; i++)
            {
                baked[i] = tables[i].Bake();
            }

            return baked;
        }
    }
}
