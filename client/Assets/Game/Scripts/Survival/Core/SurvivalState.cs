using System;

namespace Game.Survival
{
    /// <summary>
    /// One character's needs on the server (ADR 023 S2): food and water, bleeding and who caused it, the use in progress and
    /// the countdowns of the slow effects. Only <see cref="SurvivalRules"/> and <see cref="UseRules"/> change it. Start one
    /// with <see cref="NewLife"/> or <see cref="Saved"/>: a default one is starving.
    /// </summary>
    public struct SurvivalState
    {
        /// <summary>Per mille, 0 (empty) to <see cref="SurvivalSettings.Full"/>.</summary>
        public int Food;

        public int Water;

        public bool Bleeding;

        /// <summary>The entity that caused the bleeding (a player's object or a zombie): the killer when it bleeds out.</summary>
        public int BleedAttackerId;

        /// <summary>Its client id, or the kill feed's id for a zombie (<c>KillFeed.ZombieClientId</c>).</summary>
        public int BleedAttackerClientId;

        // The slow effects. A clock counts up and is spent when it reaches its interval.
        public int FoodClock;
        public int WaterClock;
        public int StarveClock;
        public int RegenClock;
        public int BleedClock;

        // 0 = no use, else catalog index + 1, so that a default state uses nothing.
        private int _useItem;

        /// <summary>Catalog index of the item being used, -1 = none.</summary>
        public int UseItem
        {
            get => _useItem - 1;
            set => _useItem = value < 0 ? 0 : value + 1;
        }

        public bool IsUsing => _useItem > 0;

        /// <summary>The server tick the use started on.</summary>
        public uint UseStartTick;

        /// <summary>The server tick on which it is done.</summary>
        public uint UseEndTick;

        /// <summary>The item instance being used, as the inventory names it.</summary>
        public Guid UseItemId;

        /// <summary>Its handle on the client's screen, for the answer and the log.</summary>
        public uint UseHandle;

        /// <summary>How long the use takes, ticks (0 when none).</summary>
        public int UseTicks => IsUsing ? (int)(UseEndTick - UseStartTick) : 0;

        public bool IsStarving => Food <= 0;

        public bool IsThirsty => Water <= 0;

        /// <summary>D1: full food and water, not bleeding, nothing in use.</summary>
        public static SurvivalState NewLife => Saved(SurvivalSettings.Full, SurvivalSettings.Full, false);

        /// <summary>As saved with the character (D14). Food and water outside 0 to full are put back inside.</summary>
        public static SurvivalState Saved(int food, int water, bool bleeding) => new SurvivalState
        {
            Food = Clamp(food), Water = Clamp(water), Bleeding = bleeding, BleedAttackerId = -1, BleedAttackerClientId = -1,
        };

        internal static int Clamp(int permille) =>
            permille < 0 ? 0 : permille > SurvivalSettings.Full ? SurvivalSettings.Full : permille;

        internal void EndUse()
        {
            _useItem = 0;
            UseStartTick = UseEndTick = 0u;
            UseItemId = Guid.Empty;
            UseHandle = 0u;
        }
    }
}
