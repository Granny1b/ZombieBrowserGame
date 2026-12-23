using System.Collections.Generic;
using Game.Core;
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
