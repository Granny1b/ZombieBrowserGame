using Game.Inventory;
using Game.Player;
using Game.Weapons;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>
    /// The one place that asks how much the sight on a weapon magnifies, a fitted one or the one it comes with (ADR 038). It looks
    /// it up every time and keeps nothing: the catalogs can be others after a server started or a client joined (ADR 040).
    /// </summary>
    public static class SightZoom
    {
        /// <summary>The most the sight magnifies, 0 without one. <paramref name="weapon"/> is the place in the catalog in use.</summary>
        public static float Of(int weapon, ulong parts)
        {
            var content = ItemContent.Active;
            return Of(WeaponCatalog.Active, content != null ? content.Parts : AttachmentCatalog.Load(), weapon, parts);
        }

        public static float Of(WeaponCatalog weapons, AttachmentCatalog attachments, int weapon, ulong parts)
        {
            var list = weapons != null ? weapons.Weapons : null;
            if (list == null || attachments == null || weapon < 0 || weapon >= list.Length || list[weapon] == null)
            {
                return 0f;
            }

            var sight = AttachmentLooks.PartAt(attachments, list[weapon], parts, 0);
            var most = 0f;
            if (sight != null && sight.Zooms != null)
            {
                foreach (var zoom in sight.Zooms)
                {
                    most = Mathf.Max(most, zoom);
                }
            }

            return most;
        }
    }
}
