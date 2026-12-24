using System.Collections.Generic;
using System.Linq;
using Game.Inventory;
using Game.Net;
using Game.Net.Combat;
using Game.Weapons;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>What the Weapon Creator compares weapons against.</summary>
    public static class HitTargets
    {
        /// <summary>
        /// The body bare and with every vest of the game, then the head. While the rule is on that every hit on the head kills, a
        /// helmet changes nothing for a player (<see cref="DamageModel.HitCentiHp"/>), so the head is there once and says so.
        /// </summary>
        public static List<HitTarget> All(IEnumerable<ItemDefinition> items, bool headshotsKill)
        {
            var worn = items.Where(i => i != null && i.ArmorPermille > 0).OrderBy(i => i.ArmorPermille).ToList();
            var all = new List<HitTarget> { HitTarget.Body };
            all.AddRange(worn.Where(i => i.Category == ItemCategory.Armor)
                .Select(i => new HitTarget(HitboxRegion.Torso, i.ArmorPermille, $"Body, with {i.DisplayName} (stops {i.ArmorPermille / 10f:0.#} %)")));
            all.Add(new HitTarget(HitboxRegion.Legs, 0, "Legs"));
            if (headshotsKill)
            {
                all.Add(new HitTarget(HitboxRegion.Head, 0, "Head, with or without a helmet"));
                return all;
            }

            all.Add(new HitTarget(HitboxRegion.Head, 0, "Head, without a helmet"));
            all.AddRange(worn.Where(i => i.Category == ItemCategory.Helmet)
                .Select(i => new HitTarget(HitboxRegion.Head, i.ArmorPermille, $"Head, with {i.DisplayName} (stops {i.ArmorPermille / 10f:0.#} %)")));
            return all;
        }
    }
}
