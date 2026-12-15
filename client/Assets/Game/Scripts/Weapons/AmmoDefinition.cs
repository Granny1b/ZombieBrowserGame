using System.Collections.Generic;
using Game.Net;
using UnityEngine;

namespace Game.Weapons
{
    /// <summary>
    /// An ammunition type (ADR 005 "WeaponDefinition fields"): multipliers only, damage stays on the weapon (one tuning
    /// surface). Ids live in the item id space (<c>ammo.*</c>). Shared content: hashed into the weapon content hash
    /// (presentation ids excluded).
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Weapons/Ammo", fileName = "ammo.new")]
    public sealed class AmmoDefinition : ScriptableObject
    {
        public const string IdPrefix = "ammo.";

        [Tooltip("Item id (ammo.*), stable forever: inventories and the API refer to it.")]
        public string Id = "ammo.new";

        public string DisplayName = "New ammo";

        [Tooltip("Damage multiplier, permille (1000 = the weapon's damage).")]
        public int DamagePermille = 1000;

        [Tooltip("Multiplier on the weapon's armor penetration, permille (1000 = unchanged).")]
        public int PenetrationPermille = 1000;

        [Tooltip("Pellets per shot for pellet weapons; 0 = the weapon's pellet count.")]
        public int PelletCountOverride;

        [Tooltip("Muzzle velocity multiplier for projectile weapons, permille.")]
        public int VelocityPermille = 1000;

        [Tooltip("Presentation: asset id of the round's model (not hashed).")]
        public string ModelId = string.Empty;

        public List<string> Validate()
        {
            var problems = new List<string>();
            if (!WeaponDefinition.IsItemId(Id, IdPrefix))
            {
                problems.Add($"Id '{Id}' must start with '{IdPrefix}' and use lower-case letters, digits, '_' and '.' only.");
            }

            if (string.IsNullOrWhiteSpace(DisplayName))
            {
                problems.Add("Display name is empty.");
            }

            if (DamagePermille < 1 || DamagePermille > 5000)
            {
                problems.Add($"Damage multiplier {DamagePermille} permille must be 1..5000.");
            }

            if (PenetrationPermille < 0 || PenetrationPermille > 5000)
            {
                problems.Add($"Penetration multiplier {PenetrationPermille} permille must be 0..5000.");
            }

            if (PelletCountOverride < 0 || PelletCountOverride > WeaponDefinition.MaxPellets)
            {
                problems.Add($"Pellet count override {PelletCountOverride} must be 0..{WeaponDefinition.MaxPellets}.");
            }

            if (VelocityPermille < 1 || VelocityPermille > 5000)
            {
                problems.Add($"Velocity multiplier {VelocityPermille} permille must be 1..5000.");
            }

            return problems;
        }

        /// <summary>Stable hash of the gameplay values (id included, presentation excluded).</summary>
        public uint ComputeHash()
        {
            var h = StableHash.Begin();
            h = StableHash.Add(h, Id);
            h = StableHash.Add(h, DamagePermille);
            h = StableHash.Add(h, PenetrationPermille);
            h = StableHash.Add(h, PelletCountOverride);
            return StableHash.Add(h, VelocityPermille);
        }
    }
}
