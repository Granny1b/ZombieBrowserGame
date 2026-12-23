using System;
using System.Collections.Generic;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Weapons
{
    /// <summary>
    /// How attachments look (ADR 031): which model of the owner's packs each one is, by name as in <c>WeaponVisuals.asset</c>, and
    /// where on each weapon's model its places are. The copies made on the owner's PC all have their origin where they are
    /// mounted (<see cref="Origin"/>), so one place on a weapon suits every part that goes there.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Weapons/Attachment Visuals", fileName = "AttachmentVisuals")]
    public sealed class AttachmentVisualDefinition : ScriptableObject
    {
        [Serializable]
        public struct Model
        {
            [Tooltip("The attachment's model id.")]
            public string ModelId;

            public string PrefabName;
            public string PackName;

            [Tooltip("Turns the pack's model so that it points along +Z with its top up.")]
            public Vector3 Euler;

            [Tooltip("Size; 0 = as in the pack.")]
            public float Scale;
        }

        [Serializable]
        public struct Mount
        {
            [Tooltip("The weapon's model id.")]
            public string WeaponModelId;

            public AttachmentSlotFlags Slot;

            [Tooltip("In the weapon model's space, metres.")]
            public Vector3 Position;

            [Tooltip("Size of every part here; 0 = 1.")]
            public float Scale;
        }

        public Model[] Models = Array.Empty<Model>();
        public Mount[] Mounts = Array.Empty<Mount>();

        public bool TryFindMount(string weaponModelId, AttachmentSlotFlags slot, out Mount mount)
        {
            foreach (var candidate in Mounts)
            {
                if (candidate.Slot == slot && candidate.WeaponModelId == weaponModelId)
                {
                    mount = candidate;
                    return true;
                }
            }

            mount = default;
            return false;
        }

        /// <summary>
        /// The point of a part that sits on the weapon: the foot of a sight, the back end of a silencer, the top of a grip or
        /// magazine, the front of a stock.
        /// </summary>
        public static Vector3 Origin(AttachmentSlotFlags slot, Bounds part) => slot switch
        {
            AttachmentSlotFlags.Optic => new Vector3(part.center.x, part.min.y, part.center.z),
            AttachmentSlotFlags.Muzzle => new Vector3(part.center.x, part.center.y, part.min.z),
            AttachmentSlotFlags.Stock => new Vector3(part.center.x, part.center.y, part.max.z),
            _ => new Vector3(part.center.x, part.max.y, part.center.z),
        };

        public List<string> Validate(AttachmentCatalog attachments)
        {
            var problems = new List<string>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var model in Models)
            {
                if (!ids.Add(model.ModelId))
                {
                    problems.Add($"{model.ModelId}: two models.");
                }

                if (string.IsNullOrEmpty(model.PrefabName) || model.Scale < 0f)
                {
                    problems.Add($"{model.ModelId}: no model, or a size below 0.");
                }
            }

            foreach (var part in attachments.Attachments)
            {
                if (part != null && !ids.Contains(part.ModelId))
                {
                    problems.Add($"{part.Id}: no model named.");
                }
            }

            var places = new HashSet<(string, AttachmentSlotFlags)>();
            foreach (var mount in Mounts)
            {
                if (!places.Add((mount.WeaponModelId, mount.Slot)) || mount.Position.magnitude > 1.5f || mount.Scale < 0f)
                {
                    problems.Add($"{mount.WeaponModelId}: the place {mount.Slot} is there twice, or far from the weapon.");
                }
            }

            return problems;
        }
    }
}
