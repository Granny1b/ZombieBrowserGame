using System;
using System.Collections.Generic;
using System.Linq;
using Game.Net.Combat;
using Game.Weapons;
using UnityEngine;
using Mount = Game.Weapons.AttachmentVisualDefinition.Mount;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>The places for parts on a weapon (ADR 031, ADR 040): which it has, what fits there, and where each is on the model.</summary>
    public static class WeaponPlaces
    {
        public static readonly AttachmentSlotFlags[] All =
        {
            AttachmentSlotFlags.Optic, AttachmentSlotFlags.Muzzle, AttachmentSlotFlags.Grip, AttachmentSlotFlags.Magazine, AttachmentSlotFlags.Stock,
        };

        public static string Name(AttachmentSlotFlags place) => place switch
        {
            AttachmentSlotFlags.Optic => "Sight",
            AttachmentSlotFlags.Muzzle => "End of the barrel",
            AttachmentSlotFlags.Grip => "Grip under the barrel",
            AttachmentSlotFlags.Magazine => "Magazine",
            AttachmentSlotFlags.Stock => "Stock",
            _ => place.ToString(),
        };

        public static bool Has(WeaponDefinition weapon, AttachmentSlotFlags place) => (weapon.AttachmentSlots & place) != 0;

        public static void Set(WeaponDefinition weapon, AttachmentSlotFlags place, bool has) =>
            weapon.AttachmentSlots = has ? weapon.AttachmentSlots | place : weapon.AttachmentSlots & ~place;

        /// <summary>Parts for this place that are made for the weapon, whether it has the place or not.</summary>
        public static List<AttachmentDefinition> Fitting(AttachmentCatalog catalog, WeaponDefinition weapon, AttachmentSlotFlags place)
        {
            var had = weapon.AttachmentSlots;
            weapon.AttachmentSlots |= place;
            try
            {
                return catalog.Attachments.Where(p => p != null && p.Slot == place && p.Fits(weapon)).ToList();
            }
            finally
            {
                weapon.AttachmentSlots = had;
            }
        }

        public static int IndexOf(AttachmentVisualDefinition visuals, string modelId, AttachmentSlotFlags place) =>
            Array.FindIndex(visuals.Mounts, m => m.WeaponModelId == modelId && m.Slot == place);

        /// <summary>Gives the model a spot for the place when it has none, near where one expects it. The owner then moves it.</summary>
        public static bool AddSpot(AttachmentVisualDefinition visuals, string modelId, AttachmentSlotFlags place, in WeaponVisualDefinition.Entry look)
        {
            if (IndexOf(visuals, modelId, place) >= 0)
            {
                return false;
            }

            visuals.Mounts = visuals.Mounts.Append(new Mount { WeaponModelId = modelId, Slot = place, Position = Guess(place, look) }).ToArray();
            return true;
        }

        /// <summary>From the numbers every weapon model has: its hands and the end of its barrel.</summary>
        public static Vector3 Guess(AttachmentSlotFlags place, in WeaponVisualDefinition.Entry look)
        {
            float barrel = look.MuzzlePosition.y, end = look.MuzzlePosition.z, hand = look.GripPosition.z;
            var front = look.HasSupportHand && look.SupportHandPosition.z > hand + 0.1f ? look.SupportHandPosition.z : Mathf.Lerp(hand, end, 0.6f);
            return place switch
            {
                AttachmentSlotFlags.Optic => new Vector3(0f, barrel + 0.04f, hand + 0.08f),
                AttachmentSlotFlags.Muzzle => look.MuzzlePosition,
                AttachmentSlotFlags.Grip => new Vector3(0f, barrel - 0.03f, front),
                AttachmentSlotFlags.Magazine => new Vector3(0f, barrel - 0.05f, Mathf.Lerp(hand, front, 0.4f)),
                _ => new Vector3(0f, barrel - 0.03f, hand - 0.02f),
            };
        }
    }

    /// <summary>One number of what a part changes, in percent as players read it.</summary>
    public sealed class PartField
    {
        public delegate ref int Value(ref AttachmentEffects effects);

        public readonly string Name, Unit, Help;
        public readonly float Min, Max;
        private readonly float _per;
        private readonly Value _value;

        private PartField(string name, string help, Value value, string unit = "%", float per = 10f, float min = -99f, float max = AttachmentDefinition.MaxChange / 10f) =>
            (Name, Help, _value, Unit, _per, Min, Max) = (name, help, value, unit, per, min, max);

        /// <summary>Every number of <see cref="AttachmentEffects"/>; a test counts them.</summary>
        public static readonly IReadOnlyList<PartField> All = new[]
        {
            new PartField("Recoil", "-15 = jumps up 15 % less.", (ref AttachmentEffects e) => ref e.Recoil),
            new PartField("Spread", "From the hip, while aiming and while walking.", (ref AttachmentEffects e) => ref e.Spread),
            new PartField("More spread with every shot", null, (ref AttachmentEffects e) => ref e.Bloom),
            new PartField("Noise", "How far zombies hear a shot. -70 = 70 % less far.", (ref AttachmentEffects e) => ref e.Noise),
            new PartField("Damage", null, (ref AttachmentEffects e) => ref e.Damage),
            new PartField("Speed of the bullet", "Only for weapons whose bullet flies.", (ref AttachmentEffects e) => ref e.Velocity),
            new PartField("Time to draw and put away", "5 = 5 % slower.", (ref AttachmentEffects e) => ref e.Handling),
            new PartField("Time to reload", "15 = 15 % slower.", (ref AttachmentEffects e) => ref e.Reload),
            new PartField("Magazine", "More or fewer than the weapon has.", (ref AttachmentEffects e) => ref e.MagazineRounds, "rounds", 1f, -250f, 250f),
        };

        public float Get(AttachmentDefinition part) => _value(ref part.Effects) / _per;

        public void Set(AttachmentDefinition part, float value)
        {
            if (!float.IsNaN(value))
            {
                _value(ref part.Effects) = Mathf.RoundToInt(Mathf.Clamp(value, Min, Max) * _per);
            }
        }
    }
}
