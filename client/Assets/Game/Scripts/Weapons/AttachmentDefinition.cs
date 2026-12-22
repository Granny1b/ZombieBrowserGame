using System;
using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Weapons
{
    /// <summary>
    /// One attachment (ADR 031): where it goes, on which weapons, what it changes, and for a scope how much it magnifies.
    /// Models are named by asset id, as everywhere.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Weapons/Attachment", fileName = "attachment.new")]
    public sealed class AttachmentDefinition : ScriptableObject
    {
        public const string IdPrefix = "attachment.";
        public const float MaxZoom = 12f;
        public const int MaxChange = 1000;

        [Tooltip("attachment.<name>, for good: saved weapons refer to it.")]
        public string Id = string.Empty;

        public string DisplayName = string.Empty;

        [Tooltip("The one place it goes.")]
        public AttachmentSlotFlags Slot = AttachmentSlotFlags.Optic;

        [Tooltip("Kinds of weapon it fits; empty = every kind.")]
        public WeaponClass[] Classes = Array.Empty<WeaponClass>();

        [Tooltip("Only these weapons (ids); empty = every weapon of the kinds above.")]
        public string[] WeaponIds = Array.Empty<string>();

        public AttachmentEffects Effects;

        [Header("Presentation (not hashed)")]
        [Tooltip("Magnifications one looks through while aiming, smallest first; the mouse wheel changes between them. " +
                 "Empty = one aims over the shoulder as usual.")]
        public float[] Zooms = Array.Empty<float>();

        public string ModelId = string.Empty;
        public string IconId = string.Empty;

        /// <summary>The weapon has the place, and this part is made for it.</summary>
        public bool Fits(WeaponDefinition weapon) =>
            weapon != null && !weapon.IsMelee && (weapon.AttachmentSlots & Slot) != 0 && MadeFor(weapon);

        private bool MadeFor(WeaponDefinition weapon) =>
            (Classes == null || Classes.Length == 0 || Array.IndexOf(Classes, weapon.Class) >= 0) &&
            (WeaponIds == null || WeaponIds.Length == 0 || Array.IndexOf(WeaponIds, weapon.Id) >= 0);

        public List<string> Validate()
        {
            var problems = new List<string>();
            if (!WeaponDefinition.IsItemId(Id, IdPrefix))
            {
                problems.Add($"Id '{Id}' must be {IdPrefix} and lower-case letters, digits, '_' or '.'.");
            }

            if (string.IsNullOrWhiteSpace(DisplayName))
            {
                problems.Add("No name.");
            }

            var slot = (int)Slot;
            if (slot == 0 || (slot & (slot - 1)) != 0)
            {
                problems.Add("It must go in exactly one place.");
            }

            Change(problems, "Recoil", Effects.Recoil);
            Change(problems, "Spread", Effects.Spread);
            Change(problems, "Bloom", Effects.Bloom);
            Change(problems, "Noise", Effects.Noise);
            Change(problems, "Damage", Effects.Damage);
            Change(problems, "Velocity", Effects.Velocity);
            Change(problems, "Handling", Effects.Handling);
            Change(problems, "Reload", Effects.Reload);

            var previous = 1f;
            foreach (var zoom in Zooms ?? Array.Empty<float>())
            {
                if (!(zoom > previous) || zoom > MaxZoom)
                {
                    problems.Add($"Zooms must grow from above 1 to at most {MaxZoom}.");
                    break;
                }

                previous = zoom;
            }

            if (Zooms != null && Zooms.Length > 0 && Slot != AttachmentSlotFlags.Optic)
            {
                problems.Add("Only a sight can zoom.");
            }

            return problems;
        }

        private static void Change(List<string> problems, string name, int permille)
        {
            if (permille <= -1000 || permille > MaxChange)
            {
                problems.Add($"{name} change {permille} must be above -1000 and at most {MaxChange} permille.");
            }
        }

        /// <summary>The values the server and the client must share.</summary>
        public uint ComputeHash()
        {
            var h = StableHash.Add(StableHash.Add(StableHash.Begin(), Id), (int)Slot);
            h = StableHash.Add(h, Classes?.Length ?? 0);
            foreach (var weaponClass in Classes ?? Array.Empty<WeaponClass>())
            {
                h = StableHash.Add(h, (int)weaponClass);
            }

            h = StableHash.Add(h, WeaponIds?.Length ?? 0);
            foreach (var id in WeaponIds ?? Array.Empty<string>())
            {
                h = StableHash.Add(h, id);
            }

            h = StableHash.Add(h, Effects.Recoil);
            h = StableHash.Add(h, Effects.Spread);
            h = StableHash.Add(h, Effects.Bloom);
            h = StableHash.Add(h, Effects.Noise);
            h = StableHash.Add(h, Effects.Damage);
            h = StableHash.Add(h, Effects.Velocity);
            h = StableHash.Add(h, Effects.Handling);
            h = StableHash.Add(h, Effects.Reload);
            h = StableHash.Add(h, Effects.MagazineRounds);
            return StableHash.Add(h, Effects.Silenced);
        }
    }
}
