using System;

namespace Game.Contracts.Content
{
    /// <summary>
    /// An ammunition type as published (ADR 005 W14): multipliers only, damage stays on the weapon. Integer units, so
    /// the values round-trip exactly through every serializer.
    /// </summary>
    [Serializable]
    public class AmmoDefinitionDto
    {
        /// <summary>Item id, <c>ammo.*</c>.</summary>
        public string id;

        /// <summary>Name shown to players.</summary>
        public string displayName;

        /// <summary>Damage multiplier, permille.</summary>
        public int damagePermille;

        /// <summary>Armor penetration multiplier, permille.</summary>
        public int penetrationPermille;

        /// <summary>Pellets per shot for pellet weapons; 0 = the weapon's count.</summary>
        public int pelletCountOverride;

        /// <summary>Muzzle velocity multiplier, permille.</summary>
        public int velocityPermille;

        /// <summary>Presentation: asset id of the round's model.</summary>
        public string modelId;
    }
}
