using System.Collections.Generic;
using Game.Core;
using Game.Net.Combat;
using Game.Weapons;
using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// Puts the models of attachments on a weapon's model (ADR 031). Without the owner's art, or without a place for the part on
    /// this model, nothing is shown: how the weapon shoots never depends on it.
    /// </summary>
    public static class AttachmentLooks
    {
        /// <summary>The parts <paramref name="weapon"/> comes with, on <paramref name="root"/>. Returns what draws them.</summary>
        public static Renderer[] FitStandards(Transform root, WeaponDefinition weapon, AssetRegistry registry)
        {
            var catalog = AttachmentCatalog.Load();
            return catalog != null ? Fit(root, weapon.ModelId, catalog.StandardsOf(weapon), catalog.Visuals, registry) : System.Array.Empty<Renderer>();
        }

        /// <summary>What sits on <paramref name="weapon"/> with <paramref name="parts"/> fitted (ADR 034): in each place the fitted part, else the one it comes with.</summary>
        public static Renderer[] Fit(Transform root, WeaponDefinition weapon, ulong parts, AssetRegistry registry)
        {
            var catalog = AttachmentCatalog.Load();
            return catalog != null ? Fit(root, weapon.ModelId, PartsOn(catalog, weapon, parts), catalog.Visuals, registry) : System.Array.Empty<Renderer>();
        }

        private static IEnumerable<AttachmentDefinition> PartsOn(AttachmentCatalog catalog, WeaponDefinition weapon, ulong parts)
        {
            for (var place = 0; place < FittedParts.Places; place++)
            {
                var part = PartAt(catalog, weapon, parts, place);
                if (part != null)
                {
                    yield return part;
                }
            }
        }

        /// <summary>The part in a place of <paramref name="weapon"/>: the fitted one, else the one it comes with; null for none.</summary>
        public static AttachmentDefinition PartAt(AttachmentCatalog catalog, WeaponDefinition weapon, ulong parts, int place)
        {
            var number = FittedParts.At(parts, place);
            return number > 0 && number <= catalog.Attachments.Length ? catalog.Attachments[number - 1]
                : catalog.StandardOf(weapon, (AttachmentSlotFlags)(1 << place));
        }

        /// <summary>The model of the part in <paramref name="slot"/> that <see cref="Fit(Transform, WeaponDefinition, ulong, AssetRegistry)"/> put on; null for none.</summary>
        public static Transform Find(Transform root, WeaponDefinition weapon, ulong parts, AttachmentSlotFlags slot)
        {
            var catalog = AttachmentCatalog.Load();
            for (var place = 0; catalog != null && place < FittedParts.Places; place++)
            {
                if (1 << place == (int)slot && PartAt(catalog, weapon, parts, place) is AttachmentDefinition part)
                {
                    return root.Find(part.Id);
                }
            }

            return null;
        }

        /// <summary>How long the hands take with the parts on it: a larger magazine takes longer.</summary>
        public static WeaponAnimTimings TimingsOf(WeaponDefinition weapon, ulong parts)
        {
            var timings = WeaponAnimTimings.Of(weapon);
            var catalog = parts != 0UL ? AttachmentCatalog.Load() : null;
            if (catalog == null)
            {
                return timings;
            }

            var effects = default(AttachmentEffects);
            for (var place = 0; place < FittedParts.Places; place++)
            {
                effects += catalog.EffectsOn(weapon, PartAt(catalog, weapon, parts, place));
            }

            float hands = 1f + effects.Handling / 1000f, reload = 1f + effects.Reload / 1000f;
            timings.Equip *= hands;
            timings.Holster *= hands;
            timings.ReloadTactical *= reload;
            timings.ReloadEmpty *= reload;
            timings.ReloadStart *= reload;
            timings.ReloadPerRound *= reload;
            timings.ReloadEnd *= reload;
            return timings;
        }

        /// <param name="root">The weapon's model; the parts become its children, named by their id.</param>
        public static Renderer[] Fit(Transform root, string weaponModelId, IEnumerable<AttachmentDefinition> parts,
            AttachmentVisualDefinition visuals, AssetRegistry registry)
        {
            var shown = new List<Renderer>();
            foreach (var part in parts)
            {
                if (visuals == null || !visuals.TryFindMount(weaponModelId, part.Slot, out var mount))
                {
                    continue;
                }

                var asset = AssetRegistry.Resolve(part.ModelId, registry);
                if (asset == null || asset.Prefab == null)
                {
                    continue;
                }

                var model = Object.Instantiate(asset.Prefab, root, false).transform;
                model.name = part.Id;
                model.localPosition = mount.Position;
                model.localRotation = Quaternion.identity;
                model.localScale = Vector3.one * (mount.Scale > 0f ? mount.Scale : 1f);
                foreach (var t in model.GetComponentsInChildren<Transform>(true))
                {
                    t.gameObject.layer = root.gameObject.layer;
                }

                shown.AddRange(model.GetComponentsInChildren<Renderer>(true));
            }

            return shown.ToArray();
        }
    }
}
