using Game.Inventory;

namespace Game.Survival.Tests
{
    /// <summary>The ADR's items (D7 to D10) as the rules see them. The committed assets are the owner's: never read them here.</summary>
    internal static class SurvivalItems
    {
        public const int MaxHealth = 10000;

        public static ItemSettings Bandage => new ItemSettings
        {
            Id = "med.bandage", Category = ItemCategory.Medical, MaxStack = 5, Usable = true, UseTicks = 90, HealCentiHp = 500,
            StopsBleeding = true,
        };

        public static ItemSettings Medkit => new ItemSettings
        {
            Id = "med.medkit", Category = ItemCategory.Medical, MaxStack = 3, Usable = true, UseTicks = 180, HealCentiHp = 4000,
            StopsBleeding = true,
        };

        public static ItemSettings Beans => new ItemSettings
        {
            Id = "food.beans", Category = ItemCategory.Food, MaxStack = 4, Usable = true, UseTicks = 60, FoodPermille = 350,
        };

        public static ItemSettings Water => new ItemSettings
        {
            Id = "drink.water", Category = ItemCategory.Drink, MaxStack = 4, Usable = true, UseTicks = 60, WaterPermille = 400,
        };

        /// <summary>Always the same number, so a chance is exact.</summary>
        public sealed class FixedChance : IChance
        {
            public int Value;
            public int Rolls;

            public FixedChance(int value) => Value = value;

            public int NextPermille()
            {
                Rolls++;
                return Value;
            }
        }
    }
}
