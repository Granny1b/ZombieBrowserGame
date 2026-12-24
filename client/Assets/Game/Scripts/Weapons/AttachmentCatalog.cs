using System;
using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Weapons
{
    /// <summary>
    /// Every attachment (ADR 031), and what a kind of weapon comes with. An attachment's place in the list will be its number
    /// on the wire: append only.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Weapons/Attachment Catalog", fileName = ResourcePath)]
    public sealed class AttachmentCatalog : ScriptableObject
    {
        public const string ResourcePath = "AttachmentCatalog";

        /// <summary>A part that belongs to every weapon of a kind until the player fits another one in its place.</summary>
        [Serializable]
        public struct Standard
        {
            public WeaponClass Class;
            public AttachmentDefinition Part;
        }

        public AttachmentDefinition[] Attachments = Array.Empty<AttachmentDefinition>();

        [Tooltip("What a kind of weapon comes with. Its effects do not count: they are in the weapon's own numbers.")]
        public Standard[] Standards = Array.Empty<Standard>();

        [Tooltip("Their models, and where they sit on the weapons.")]
        public AttachmentVisualDefinition Visuals;

        public static AttachmentCatalog Load() => Resources.Load<AttachmentCatalog>(ResourcePath);

        public AttachmentDefinition Find(string id) => Array.Find(Attachments, a => a != null && a.Id == id);

        /// <summary>The part a weapon comes with in <paramref name="slot"/>, null for none.</summary>
        public AttachmentDefinition StandardOf(WeaponDefinition weapon, AttachmentSlotFlags slot)
        {
            if (weapon != null)
            {
                foreach (var standard in Standards)
                {
                    if (standard.Class == weapon.Class && standard.Part != null && standard.Part.Slot == slot)
                    {
                        return standard.Part;
                    }
                }
            }

            return null;
        }

        /// <summary>Every part a weapon comes with.</summary>
        public IEnumerable<AttachmentDefinition> StandardsOf(WeaponDefinition weapon)
        {
            foreach (var standard in Standards)
            {
                if (weapon != null && standard.Class == weapon.Class && standard.Part != null)
                {
                    yield return standard.Part;
                }
            }
        }

        /// <summary>
        /// What a fitted part changes on this weapon (ADR 034). The one it comes with changes nothing, also when a found one is
        /// fitted in its place: its effects are in the weapon's own numbers.
        /// </summary>
        public AttachmentEffects EffectsOn(WeaponDefinition weapon, AttachmentDefinition part) =>
            part == null || StandardOf(weapon, part.Slot) == part ? default : part.Effects;

        /// <param name="weapons">Also checks every part on every weapon it fits; null = the parts alone.</param>
        public List<string> Validate(WeaponCatalog weapons)
        {
            var problems = new List<string>();
            if (Attachments.Length >= byte.MaxValue)
            {
                problems.Add($"{Attachments.Length} attachments: a byte names one on the wire, and 0 is none (at most 254).");
            }

            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var part in Attachments)
            {
                if (part == null)
                {
                    problems.Add("An empty entry.");
                    continue;
                }

                if (!ids.Add(part.Id))
                {
                    problems.Add($"{part.Id}: listed twice.");
                }

                foreach (var problem in part.Validate())
                {
                    problems.Add($"{part.Id}: {problem}");
                }

                foreach (var weapon in weapons != null ? weapons.Weapons : Array.Empty<WeaponDefinition>())
                {
                    if (part.Fits(weapon))
                    {
                        CheckOn(weapon, weapons.Bake(weapon), part, problems);
                    }
                }
            }

            foreach (var standard in Standards)
            {
                if (standard.Part == null || Array.IndexOf(Attachments, standard.Part) < 0)
                {
                    problems.Add($"The standard part of {standard.Class} is not in the list.");
                }
            }

            if (Visuals != null)
            {
                problems.AddRange(Visuals.Validate(this));
            }

            return problems;
        }

        /// <summary>What the parts that fit on this weapon would break on it. The weapon may be a copy that is not in the list.</summary>
        public List<string> ProblemsOn(WeaponCatalog weapons, WeaponDefinition weapon)
        {
            var problems = new List<string>();
            var plain = weapons.Bake(weapon);
            foreach (var part in Attachments)
            {
                if (part != null && part.Fits(weapon))
                {
                    CheckOn(weapon, plain, part, problems);
                }
            }

            return problems;
        }

        private static void CheckOn(WeaponDefinition weapon, in WeaponSettings plain, AttachmentDefinition part, List<string> problems)
        {
            // The weapon's own rule (WeaponDefinition.Validate): putting it away and drawing it must not beat its fire rate.
            var fitted = AttachmentMath.Apply(plain, part.Effects);
            if (fitted.HolsterTicks + fitted.EquipTicks < WeaponDefinition.SlowestShotIntervalTicks(fitted))
            {
                problems.Add($"{part.Id} on {weapon.Id}: switching away and back would fire faster than the rate.");
            }
        }

        public uint ComputeHash()
        {
            var h = StableHash.Add(StableHash.Begin(), Attachments.Length);
            foreach (var part in Attachments)
            {
                h = StableHash.Add(h, part != null ? part.ComputeHash() : 0u);
            }

            // The part a weapon comes with has no effect on it (ADR 031 A7), so both sides must agree on which that is.
            foreach (var standard in Standards)
            {
                h = StableHash.Add(StableHash.Add(h, (int)standard.Class), standard.Part != null ? standard.Part.Id : string.Empty);
            }

            return h;
        }
    }
}
