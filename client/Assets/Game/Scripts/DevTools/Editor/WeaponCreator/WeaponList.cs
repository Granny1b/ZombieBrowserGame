using System;
using System.Collections.Generic;
using System.Linq;
using Game.Weapons;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>Which weapons the list on the left shows, and in which order.</summary>
    public static class WeaponList
    {
        public enum Order
        {
            Type,
            Name,
            Strongest,
            Fastest,
            Newest,
        }

        public static readonly Order[] Orders = { Order.Type, Order.Name, Order.Strongest, Order.Fastest, Order.Newest };

        public static string Say(Order order) => order switch
        {
            Order.Type => "by type",
            Order.Name => "by name",
            Order.Strongest => "strongest shot first",
            Order.Fastest => "fastest kill first",
            _ => "newest first",
        };

        /// <summary>Every word of the search is in the name, the type or the ammo.</summary>
        public static bool Matches(WeaponCatalog catalog, WeaponDefinition weapon, string search)
        {
            var ammo = weapon.IsMelee ? null : catalog.FindAmmo(weapon.AmmoId);
            var text = $"{WeaponWords.Name(weapon)} {WeaponWords.Type(weapon.Class)} {(ammo != null ? AmmoCreation.Name(ammo) : string.Empty)}";
            return (search ?? string.Empty).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .All(word => text.IndexOf(word, StringComparison.CurrentCultureIgnoreCase) >= 0);
        }

        public static List<WeaponDefinition> Show(WeaponCatalog catalog, string search, Order order)
        {
            var weapons = catalog.Weapons.Where(w => w != null && Matches(catalog, w, search));
            return (order switch
            {
                Order.Name => weapons.OrderBy(WeaponWords.Name, StringComparer.CurrentCultureIgnoreCase),
                Order.Strongest => weapons.OrderByDescending(w => Numbers(w).Damage(Numbers(w).TypicalDistanceCm)),
                Order.Fastest => weapons.OrderBy(w => Kill(w)),
                Order.Newest => weapons.OrderByDescending(w => Array.IndexOf(catalog.Weapons, w)),
                _ => weapons.OrderBy(w => Array.IndexOf(WeaponWords.Types, w.Class)),
            }).ToList();

            WeaponNumbers Numbers(WeaponDefinition weapon) => new WeaponNumbers(catalog, weapon);

            int Kill(WeaponDefinition weapon)
            {
                var numbers = Numbers(weapon);
                var ms = numbers.TimeToKillMs(numbers.TypicalDistanceCm);
                return ms == WeaponNumbers.Never ? int.MaxValue : ms;
            }
        }
    }
}
