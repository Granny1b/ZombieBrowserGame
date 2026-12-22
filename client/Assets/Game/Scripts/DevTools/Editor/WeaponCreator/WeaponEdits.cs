using System;
using System.Collections.Generic;
using System.Linq;
using Game.Net.Combat;
using Game.Weapons;
using UnityEditor;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>
    /// Changes that touch more than one value of a weapon, so that a change the owner makes never leaves a weapon the checks
    /// refuse for a reason he did not choose. Undo and saving are the window's.
    /// </summary>
    public static class WeaponEdits
    {
        /// <summary>Between guns only: a melee weapon has no magazine, ammo or recoil to keep.</summary>
        public static bool CanBecome(WeaponDefinition weapon, WeaponClass type) => weapon.IsMelee == (type == WeaponClass.Melee);

        public static void SetType(WeaponDefinition weapon, WeaponClass type)
        {
            if (!CanBecome(weapon, type))
            {
                throw new ArgumentException("A gun cannot become a melee weapon, nor the other way round.");
            }

            weapon.Class = type;
            weapon.Slot = SlotOf(type);
        }

        /// <summary>Where a weapon of this type is carried when nobody says otherwise.</summary>
        public static WeaponSlot SlotOf(WeaponClass type) => type switch
        {
            WeaponClass.Pistol => WeaponSlot.Sidearm,
            WeaponClass.Melee => WeaponSlot.Melee,
            _ => WeaponSlot.Primary,
        };

        // ------------------------------------------------------------------ fire

        /// <summary>Switches a way to fire on or off. The last one stays.</summary>
        public static void SetMode(WeaponDefinition weapon, FireMode mode, bool on)
        {
            var modes = on ? weapon.FireModes | CombatUnits.ToFlag(mode) : weapon.FireModes & ~CombatUnits.ToFlag(mode);
            if (modes == FireModeFlags.None)
            {
                return;
            }

            weapon.FireModes = modes;
            if (!modes.Has(weapon.DefaultFireMode))
            {
                weapon.DefaultFireMode = Modes(weapon).Last();
            }
        }

        /// <summary>The way it fires at first; one it did not have until now is switched on.</summary>
        public static void StartWith(WeaponDefinition weapon, FireMode mode)
        {
            weapon.FireModes |= CombatUnits.ToFlag(mode);
            weapon.DefaultFireMode = mode;
        }

        public static List<FireMode> Modes(WeaponDefinition weapon) =>
            new[] { FireMode.Semi, FireMode.Burst, FireMode.Auto }.Where(m => weapon.FireModes.Has(m)).ToList();

        /// <summary>One pellet in the middle and the others in a ring, as the pump shotgun has; one pellet needs no pattern.</summary>
        public static void SetPellets(WeaponDefinition weapon, int count)
        {
            weapon.PelletCount = Math.Max(1, Math.Min(count, WeaponDefinition.MaxPellets));
            weapon.PelletPattern = weapon.PelletCount == 1
                ? Array.Empty<PelletOffset>()
                : Enumerable.Range(0, weapon.PelletCount).Select(i => Pellet(i, weapon.PelletCount - 1)).ToArray();
        }

        private static PelletOffset Pellet(int index, int ring)
        {
            if (index == 0)
            {
                return new PelletOffset(0, 0);
            }

            var angle = 2.0 * Math.PI * (index - 1) / ring;
            return new PelletOffset((int)Math.Round(700.0 * Math.Cos(angle)), (int)Math.Round(700.0 * Math.Sin(angle)));
        }

        // ------------------------------------------------------------------ distance

        /// <summary>Full damage up to one distance, then less until a second one: what the simple fields can show.</summary>
        public static bool HasSimpleFalloff(WeaponDefinition weapon) =>
            weapon.Falloff != null && weapon.Falloff.Length == 2 && weapon.Falloff[0].MultiplierPermille == 1000;

        /// <summary>The second distance moves away when the first one reaches it.</summary>
        public static void SetFalloff(WeaponDefinition weapon, int fullToCm, int permille, int atCm)
        {
            fullToCm = Math.Max(0, fullToCm);
            permille = Math.Max(1, Math.Min(permille, 1000));
            weapon.Falloff = new[] { new FalloffKey(fullToCm, 1000), new FalloffKey(Math.Max(atCm, fullToCm + 100), permille) };
        }

        /// <summary>Adds a line after the last one, a little further away.</summary>
        public static void AddFalloff(WeaponDefinition weapon)
        {
            var keys = weapon.Falloff ?? Array.Empty<FalloffKey>();
            weapon.Falloff = keys.Append(keys.Length == 0
                ? new FalloffKey(1000, 1000)
                : new FalloffKey(keys[keys.Length - 1].DistanceCm + 1000, keys[keys.Length - 1].MultiplierPermille)).ToArray();
        }

        public static void RemoveFalloff(WeaponDefinition weapon, int index) =>
            weapon.Falloff = weapon.Falloff.Where((_, i) => i != index).ToArray();

        /// <summary>The good range and the distance a flying bullet is set to are never beyond the longest range.</summary>
        public static void SetMaxRange(WeaponDefinition weapon, int cm)
        {
            weapon.MaxRangeCm = Math.Max(100, Math.Min(cm, 100000));
            weapon.EffectiveRangeCm = Math.Min(weapon.EffectiveRangeCm, weapon.MaxRangeCm);
            weapon.ZeroDistanceCm = Math.Min(weapon.ZeroDistanceCm, weapon.MaxRangeCm);
        }

        /// <summary>A bullet that flies needs a speed. A new one goes straight to the crosshair, as the sniper rifle's does.</summary>
        public static void SetProjectile(WeaponDefinition weapon, bool flies)
        {
            weapon.Projectile = flies;
            if (flies && weapon.MuzzleVelocityCmPerS < 1000)
            {
                weapon.MuzzleVelocityCmPerS = 45000;
                weapon.GravityPermille = 0;
                weapon.MaxFlightMs = WeaponDefinition.MaxFlightMsLimit;
            }
        }

        /// <summary>A melee weapon's reach is also its range.</summary>
        public static void SetReach(WeaponDefinition weapon, int cm)
        {
            weapon.ReachCm = Math.Max(10, Math.Min(cm, 1000));
            weapon.MaxRangeCm = weapon.EffectiveRangeCm = weapon.ReachCm;
        }

        // ------------------------------------------------------------------ ammo

        /// <summary>
        /// New players start with some rounds for the guns they start with (the starter kit, which the window does not show). These
        /// become the new ammo too, unless another of these guns still uses the old one or there are rounds of the new one already.
        /// </summary>
        public static void SetAmmo(WeaponCatalog catalog, WeaponDefinition weapon, AmmoDefinition ammo)
        {
            var old = weapon.AmmoId;
            weapon.AmmoId = ammo.Id;
            var kit = catalog.StarterKit;
            if (kit == null || kit.Reserves == null || old == ammo.Id)
            {
                return;
            }

            var guns = new[] { kit.Primary, kit.Secondary, kit.Sidearm };
            if (!guns.Contains(weapon) || guns.Any(g => g != null && g.AmmoId == old) || kit.Reserves.Any(r => r.Ammo == ammo))
            {
                return;
            }

            Undo.RecordObject(kit, "Change Ammo");
            for (var i = 0; i < kit.Reserves.Length; i++)
            {
                if (kit.Reserves[i].Ammo != null && kit.Reserves[i].Ammo.Id == old)
                {
                    kit.Reserves[i].Ammo = ammo;
                }
            }

            EditorUtility.SetDirty(kit);
        }

        // ------------------------------------------------------------------ reload

        /// <summary>Gives the way of reloading that was off until now times to start from, when it has none.</summary>
        public static void SetPerRound(WeaponDefinition weapon, bool perRound)
        {
            weapon.PerShellReload = perRound;
            if (perRound && weapon.ReloadPerRoundMs == 0)
            {
                (weapon.ReloadStartMs, weapon.ReloadPerRoundMs, weapon.ReloadEndMs) = (400, 550, 500);
            }
            else if (!perRound && weapon.ReloadTacticalMs == 0)
            {
                (weapon.ReloadTacticalMs, weapon.ReloadEmptyMs) = (2200, 2800);
            }
        }

        /// <summary>From an empty magazine to a full one.</summary>
        public static int FullReloadMs(WeaponDefinition weapon) => weapon.PerShellReload
            ? weapon.ReloadStartMs + weapon.ReloadPerRoundMs * weapon.MagazineSize + weapon.ReloadEndMs
            : weapon.ReloadEmptyMs;

        // ------------------------------------------------------------------ recoil

        /// <summary>The whole pattern, stronger or weaker. 100 % = as it is.</summary>
        public static RecoilKick[] ScaleRecoil(IReadOnlyList<RecoilKick> pattern, int percent) =>
            pattern.Select(k => new RecoilKick(Scale(k.PitchMillideg, percent), Scale(k.YawMillideg, percent))).ToArray();

        private static int Scale(int millideg, int percent) =>
            Math.Max(-20000, Math.Min(20000, (int)Math.Round(millideg * (double)percent / 100.0, MidpointRounding.AwayFromZero)));

        /// <summary>
        /// How strong <paramref name="now"/> is in percent of <paramref name="start"/>, or -1 when it is another pattern (then
        /// it is the new 100 %).
        /// </summary>
        public static int RecoilPercent(IReadOnlyList<RecoilKick> start, IReadOnlyList<RecoilKick> now, int most)
        {
            long Size(IEnumerable<RecoilKick> pattern) => pattern.Sum(k => (long)Math.Abs(k.PitchMillideg) + Math.Abs(k.YawMillideg));

            var whole = Size(start);
            if (start.Count != now.Count || whole == 0)
            {
                return -1;
            }

            // Rounding and the limit of 20 degrees can move the sum a little.
            var about = (int)Math.Round(100.0 * Size(now) / whole);
            return Enumerable.Range(0, most + 1).OrderBy(p => Math.Abs(p - about))
                .Where(p => ScaleRecoil(start, p).SequenceEqual(now)).DefaultIfEmpty(-1).First();
        }
    }
}
