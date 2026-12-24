using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Net.Combat
{
    /// <summary>
    /// What one attachment changes on the weapon it sits on (ADR 031). Every number is a change in permille (-150 = 15 % less),
    /// so <c>default</c> changes nothing and the parts of a weapon can be added up in any order.
    /// </summary>
    [Serializable]
    public struct AttachmentEffects
    {
        [Tooltip("Kick per shot, permille (-150 = 15 % less).")]
        public int Recoil;

        [Tooltip("Spread from the hip, aiming and moving, permille.")]
        public int Spread;

        [Tooltip("Spread added by each shot, permille.")]
        public int Bloom;

        [Tooltip("How far the shot is heard, permille.")]
        public int Noise;

        [Tooltip("Damage, permille.")]
        public int Damage;

        [Tooltip("Speed of a flying bullet, permille.")]
        public int Velocity;

        [Tooltip("Time to draw and to put away, permille.")]
        public int Handling;

        [Tooltip("Time to reload, permille.")]
        public int Reload;

        [Tooltip("Rounds more in the magazine.")]
        public int MagazineRounds;

        [Tooltip("No muzzle flash, and the quiet shot sound.")]
        public bool Silenced;

        public static AttachmentEffects operator +(AttachmentEffects a, AttachmentEffects b) => new AttachmentEffects
        {
            Recoil = a.Recoil + b.Recoil,
            Spread = a.Spread + b.Spread,
            Bloom = a.Bloom + b.Bloom,
            Noise = a.Noise + b.Noise,
            Damage = a.Damage + b.Damage,
            Velocity = a.Velocity + b.Velocity,
            Handling = a.Handling + b.Handling,
            Reload = a.Reload + b.Reload,
            MagazineRounds = a.MagazineRounds + b.MagazineRounds,
            Silenced = a.Silenced || b.Silenced,
        };
    }

    /// <summary>
    /// A weapon with its attachments: integers only, so the server and the shooter's prediction get the same values. Done once
    /// when the loadout changes, never per tick.
    /// </summary>
    public static class AttachmentMath
    {
        /// <summary>However many parts there are, nothing falls below this share of the weapon's own value.</summary>
        public const int MinPermille = 100;

        public static AttachmentEffects Sum(IReadOnlyList<AttachmentEffects> parts)
        {
            var sum = default(AttachmentEffects);
            for (var i = 0; parts != null && i < parts.Count; i++)
            {
                sum += parts[i];
            }

            return sum;
        }

        /// <summary><paramref name="weapon"/> with <paramref name="e"/>. Its arrays are never written to: they belong to the definition.</summary>
        public static WeaponSettings Apply(WeaponSettings weapon, in AttachmentEffects e)
        {
            if (weapon.IsMelee)
            {
                return weapon;
            }

            weapon.RecoilPattern = Scale(weapon.RecoilPattern, e.Recoil);
            weapon.SpreadHipMillideg = Scale(weapon.SpreadHipMillideg, e.Spread);
            weapon.SpreadAdsMillideg = Scale(weapon.SpreadAdsMillideg, e.Spread);
            weapon.SpreadMovingMillidegPerMps = Scale(weapon.SpreadMovingMillidegPerMps, e.Spread);
            weapon.BloomPerShotMillideg = Scale(weapon.BloomPerShotMillideg, e.Bloom);
            weapon.NoiseRadiusCm = Scale(weapon.NoiseRadiusCm, e.Noise);
            weapon.DamageCentiHp = Scale(weapon.DamageCentiHp, e.Damage);
            weapon.MuzzleVelocityCmPerS = Scale(weapon.MuzzleVelocityCmPerS, e.Velocity);
            weapon.EquipTicks = Ticks(weapon.EquipTicks, e.Handling);
            weapon.HolsterTicks = Ticks(weapon.HolsterTicks, e.Handling);
            weapon.ReloadTacticalTicks = Ticks(weapon.ReloadTacticalTicks, e.Reload);
            weapon.ReloadEmptyTicks = Ticks(weapon.ReloadEmptyTicks, e.Reload);
            weapon.ReloadStartTicks = Ticks(weapon.ReloadStartTicks, e.Reload);
            weapon.ReloadPerRoundTicks = Ticks(weapon.ReloadPerRoundTicks, e.Reload);
            weapon.ReloadEndTicks = Ticks(weapon.ReloadEndTicks, e.Reload);
            weapon.MagazineSize = Math.Max(1, Math.Min(byte.MaxValue, weapon.MagazineSize + e.MagazineRounds));
            weapon.Silenced |= e.Silenced;
            return weapon;
        }

        private static int Scale(int value, int change) =>
            change == 0 ? value : (int)CombatUnits.MulPermille(value, Math.Max(MinPermille, 1000 + change));

        /// <summary>A phase that takes time still takes at least a tick, and fits the byte it is counted in.</summary>
        private static int Ticks(int ticks, int change) =>
            ticks <= 0 ? ticks : Math.Max(1, Math.Min(CombatUnits.MaxPhaseTicks, Scale(ticks, change)));

        private static RecoilKick[] Scale(RecoilKick[] pattern, int change)
        {
            if (change == 0 || pattern == null)
            {
                return pattern;
            }

            var scaled = new RecoilKick[pattern.Length];
            for (var i = 0; i < scaled.Length; i++)
            {
                scaled[i] = new RecoilKick(Scale(pattern[i].PitchMillideg, change), Scale(pattern[i].YawMillideg, change));
            }

            return scaled;
        }
    }
}
