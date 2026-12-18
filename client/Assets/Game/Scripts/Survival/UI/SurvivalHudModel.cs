using System.Collections.Generic;
using Game.Inventory;
using Game.Net;
using Game.UI;
using UnityEngine;

namespace Game.Survival.UI
{
    /// <summary>What a quick key uses (ADR 023 D13): 5 a bandage, 6 a medkit, 7 food, 8 a drink.</summary>
    public enum QuickKind
    {
        None = -1,
        Bandage = 0,
        Medkit = 1,
        Food = 2,
        Drink = 3,
    }

    /// <summary>The quick keys without a screen: which item a key means, the first stack of it, the counts. Pure.</summary>
    public static class QuickUse
    {
        public const int Keys = 4;

        /// <summary>The bandage by its id; every other medical item that can be used goes on the medkit's key.</summary>
        public const string BandageId = "med.bandage";

        /// <summary>The key's kind of an item, <see cref="QuickKind.None"/> for what a use does nothing with.</summary>
        public static QuickKind KindOf(ItemSettings settings)
        {
            if (!InventoryActions.CanUse(settings))
            {
                return QuickKind.None;
            }

            switch (settings.Category)
            {
                case ItemCategory.Medical: return settings.Id == BandageId ? QuickKind.Bandage : QuickKind.Medkit;
                case ItemCategory.Food: return QuickKind.Food;
                case ItemCategory.Drink: return QuickKind.Drink;
                default: return QuickKind.None;
            }
        }

        /// <summary>The kind of every item of the catalog, by catalog index.</summary>
        public static QuickKind[] KindsOf(ItemCatalog catalog)
        {
            var kinds = new QuickKind[catalog.Count];
            for (var i = 0; i < kinds.Length; i++)
            {
                kinds[i] = KindOf(catalog[i]);
            }

            return kinds;
        }

        /// <summary>The first stack of that kind in the backpack, by slot; -1 when there is none.</summary>
        public static int FirstStack(IReadOnlyList<ItemView> backpack, QuickKind[] kinds, QuickKind kind)
        {
            for (var i = 0; backpack != null && i < backpack.Count; i++)
            {
                var item = backpack[i];
                if (!item.IsEmpty && item.Item >= 0 && item.Item < kinds.Length && kinds[item.Item] == kind)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>How many of each kind the backpack holds, into <paramref name="counts"/> (<see cref="Keys"/> long).</summary>
        public static void Count(IReadOnlyList<ItemView> backpack, QuickKind[] kinds, int[] counts)
        {
            for (var k = 0; k < counts.Length; k++)
            {
                counts[k] = 0;
            }

            for (var i = 0; backpack != null && i < backpack.Count; i++)
            {
                var item = backpack[i];
                if (!item.IsEmpty && item.Item >= 0 && item.Item < kinds.Length && kinds[item.Item] != QuickKind.None)
                {
                    counts[(int)kinds[item.Item]] += item.Quantity;
                }
            }
        }
    }

    /// <summary>What a use does to the use bar.</summary>
    public enum UseChange
    {
        None,
        Started,
        Finished,
        Cancelled,
    }

    /// <summary>
    /// The use bar's clock (ADR 023 S7). The server says when a use started (its tick) and how long it takes; the bar is
    /// placed once from the client's network clock when that is heard and then runs on the frame's time, like the mission
    /// bar. Pure: no allocation.
    /// </summary>
    public sealed class UseTimer
    {
        /// <summary>A use that ends this close to its end, in ticks, has finished; earlier, it was cancelled.</summary>
        public const int FinishMarginTicks = 6;

        private uint _start;
        private int _ticks;
        private float _heardAtTicks;
        private float _heardAt;

        /// <summary>The catalog index of the item in use, -1 for none.</summary>
        public int Item { get; private set; } = -1;

        public bool IsRunning => Item >= 0;

        /// <summary>
        /// Takes the newest status. <paramref name="hasClock"/> false (no connection) starts the bar at nothing.
        /// A new use while one ran (the server's word) is <see cref="UseChange.Started"/> too.
        /// </summary>
        public UseChange Follow(in SurvivalStatus status, bool hasClock, uint clockTick, float now)
        {
            if (!status.IsUsing)
            {
                if (Item < 0)
                {
                    return UseChange.None;
                }

                var finished = ElapsedTicks(now) >= _ticks - FinishMarginTicks;
                Item = -1;
                return finished ? UseChange.Finished : UseChange.Cancelled;
            }

            if (status.UseItem == Item && status.UseStartTick == _start && status.UseTicks == _ticks)
            {
                return UseChange.None;
            }

            Item = status.UseItem;
            _start = status.UseStartTick;
            _ticks = Mathf.Max(1, (int)status.UseTicks);
            var gone = hasClock ? unchecked((int)(clockTick - status.UseStartTick)) : 0;
            _heardAtTicks = Mathf.Clamp(gone, 0, _ticks);
            _heardAt = now;
            return UseChange.Started;
        }

        /// <summary>0 to 1 of the use; 0 when none runs.</summary>
        public float Progress(float now) => Item < 0 ? 0f : Mathf.Clamp01(ElapsedTicks(now) / _ticks);

        /// <summary>Forgets the use without a word (the player died or left).</summary>
        public void Reset() => Item = -1;

        private float ElapsedTicks(float now) =>
            _heardAtTicks + Mathf.Max(0f, now - _heardAt) * NetworkTimings.ServerTickRate;
    }

    /// <summary>The words and sound ids of the survival HUD (ADR 023 S7).</summary>
    public static class SurvivalWords
    {
        public const string Bleeding = FieldKitView.BleedingWord;
        public const string Food = "FOOD";
        public const string Water = "WATER";

        /// <summary>The key of each kind, in <see cref="QuickKind"/> order.</summary>
        public static readonly string[] KeyNames = { "5", "6", "7", "8" };

        /// <summary>Shown in a key without a picture of the item.</summary>
        public static readonly string[] ShortNames = { "BANDAGE", "MEDKIT", "FOOD", "DRINK" };

        /// <summary>Said when the key finds nothing in the backpack.</summary>
        public static readonly string[] NoneLeft =
        {
            "No bandage in the backpack", "No medkit in the backpack", "No food in the backpack", "Nothing to drink in the backpack",
        };

        public static string Doing(QuickKind kind) => kind switch
        {
            QuickKind.Bandage => "Bandaging...",
            QuickKind.Medkit => "Treating wounds...",
            QuickKind.Food => "Eating...",
            QuickKind.Drink => "Drinking...",
            _ => "Using...",
        };

        /// <summary>The use bar's line, e.g. "Bandage   Bandaging...". Made once per item (<see cref="UseLines"/>).</summary>
        public static string UseLine(string name, QuickKind kind) => name + "   " + Doing(kind);
    }

    /// <summary>The use bar's line per catalog item, made the first time it is needed.</summary>
    public sealed class UseLines
    {
        private readonly string[] _lines;
        private readonly ItemContent _content;
        private readonly QuickKind[] _kinds;

        public UseLines(ItemContent content, QuickKind[] kinds)
        {
            _content = content;
            _kinds = kinds;
            _lines = new string[kinds.Length];
        }

        public string Of(int item)
        {
            if (item < 0 || item >= _lines.Length)
            {
                return SurvivalWords.Doing(QuickKind.None);
            }

            return _lines[item] ??= SurvivalWords.UseLine(_content.NameOf(item), _kinds[item]);
        }
    }

    /// <summary>The sound ids of a use (ADR 023 S7), played in the own ears when it starts. Ids only: the clips are local.</summary>
    public static class SurvivalSounds
    {
        public const string Bandage = "sfx.player.bandage";
        public const string Medkit = "sfx.player.medkit";
        public const string Eat = "sfx.player.eat";
        public const string Drink = "sfx.player.drink";

        public static readonly string[] All = { Bandage, Medkit, Eat, Drink };

        /// <summary>Null for a kind without a sound.</summary>
        public static string Of(QuickKind kind) => kind == QuickKind.None ? null : All[(int)kind];
    }
}
