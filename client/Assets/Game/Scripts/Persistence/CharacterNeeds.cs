using Game.Contracts.GameServer;

namespace Game.Persistence
{
    /// <summary>
    /// Food, water and bleeding of a character as they are saved with it (ADR 023 S8, D14). Food and water are per mille,
    /// 0 (empty) to <see cref="Full"/>. The survival feature owns them while a body lives; this is only what goes to the API
    /// and comes back from it.
    /// </summary>
    public readonly struct CharacterNeeds
    {
        /// <summary>Full food or water, the same number as the API's.</summary>
        public const int Full = GameServerRules.FullNeeds;

        public readonly int Food;
        public readonly int Water;
        public readonly bool Bleeding;

        /// <summary>Food and water outside 0 to <see cref="Full"/> are put back inside.</summary>
        public CharacterNeeds(int food, int water, bool bleeding)
        {
            Food = Clamp(food);
            Water = Clamp(water);
            Bleeding = bleeding;
        }

        /// <summary>How a new life starts (ADR 023 D1): full food and water, not bleeding.</summary>
        public static CharacterNeeds NewLife => new CharacterNeeds(Full, Full, false);

        public override string ToString() => $"food {Food}, water {Water}{(Bleeding ? ", bleeding" : string.Empty)}";

        private static int Clamp(int value) => value < 0 ? 0 : value > Full ? Full : value;
    }
}
