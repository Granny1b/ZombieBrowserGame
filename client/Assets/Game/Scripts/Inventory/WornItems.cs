using Game.Net;
using Game.Player;
using UnityEngine;

namespace Game.Inventory
{
    /// <summary>
    /// What everybody may know about somebody's helmet, vest and backpack, in four bytes (ADR 028): the catalog index of each
    /// (255 = nothing worn) and whether helmet and vest are worn out. Never how worn they are, nor what is in the backpack.
    /// </summary>
    public static class WornItems
    {
        /// <summary>Raise it when the four bytes change (<see cref="SharedContent"/> part <c>worn</c>).</summary>
        public const uint WireVersion = 1u;

        /// <summary>The server has not said it yet: that is not the same as wearing nothing.</summary>
        public const uint Unknown = uint.MaxValue;

        private const int Nothing = 255;
        private const uint HelmetBroken = 1u << 24, VestBroken = 1u << 25;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Share() => SharedContent.Set("worn", WireVersion);

        /// <summary>From the three equipment slots; an empty one is an empty item.</summary>
        public static uint Pack(in ItemInstance helmet, in ItemInstance vest, in ItemInstance backpack, ItemCatalog catalog) =>
            Index(helmet) | Index(vest) << 8 | Index(backpack) << 16 |
            (WornOut(helmet, catalog) ? HelmetBroken : 0u) | (WornOut(vest, catalog) ? VestBroken : 0u);

        /// <summary>False when the server has not said it yet.</summary>
        public static bool TryUnpack(uint packed, ItemCatalog catalog, out WornLook look)
        {
            look = default;
            if (packed == Unknown || catalog == null)
            {
                return false;
            }

            look = new WornLook
            {
                Helmet = Id(packed, catalog), Vest = Id(packed >> 8, catalog), Pack = Id(packed >> 16, catalog),
                HelmetBroken = (packed & HelmetBroken) != 0u, VestBroken = (packed & VestBroken) != 0u,
            };
            return true;
        }

        private static uint Index(in ItemInstance item) => item.IsEmpty || item.Item >= Nothing ? Nothing : (uint)item.Item;

        private static bool WornOut(in ItemInstance item, ItemCatalog catalog) =>
            !item.IsEmpty && catalog[item.Item].MaxDurability > 0 && item.Durability <= 0;

        private static string Id(uint index, ItemCatalog catalog)
        {
            var item = (int)(index & 255u);
            return item != Nothing && catalog.IsItem(item) ? catalog[item].Id : null;
        }
    }
}
