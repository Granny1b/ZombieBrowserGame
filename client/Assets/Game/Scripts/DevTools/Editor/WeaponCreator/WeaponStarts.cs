using System;
using System.Collections.Generic;
using System.Linq;
using Game.Net.Combat;
using Game.Weapons;
using Object = UnityEngine.Object;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>
    /// A fitting set of numbers to start a new weapon with: a weapon of the game, and for the kinds the game does not have yet
    /// the changes that make one. They are only a beginning; from then on the numbers are the weapon's own.
    /// </summary>
    public sealed class WeaponStart
    {
        public string Name, Help;
        public WeaponClass Class;

        /// <summary>The weapon it is copied from: numbers, and the look and sounds until it gets others.</summary>
        public string SourceId;

        /// <summary>Weight in the backpack, 0 = as the source.</summary>
        public int Grams;

        /// <summary>Null = the source as it is.</summary>
        public Action<WeaponDefinition> Adapt;
    }

    public static class WeaponStarts
    {
        private const string Pistol = "weapon.pistol_light", HeavyPistol = "weapon.pistol_heavy", Pump = "weapon.shotgun_pump", Carbine = "weapon.ar_carbine",
            Battle = "weapon.ar_battle", Bolt = "weapon.sniper_bolt", Axe = "weapon.melee_fireaxe";

        public static readonly IReadOnlyList<WeaponStart> All = new[]
        {
            new WeaponStart { Class = WeaponClass.Pistol, SourceId = Pistol, Name = "Light pistol", Help = "Many weak shots, easy to control." },
            new WeaponStart { Class = WeaponClass.Pistol, SourceId = HeavyPistol, Name = "Heavy pistol", Help = "Few strong shots that jump up." },
            new WeaponStart
            {
                Class = WeaponClass.Pistol, SourceId = Pistol, Name = "Machine pistol", Help = "Fires as long as the button is held. For close by.", Grams = 1300,
                Adapt = w =>
                {
                    Fires(w, FireMode.Auto, 900, 1400, FireMode.Semi);
                    (w.MagazineSize, w.ReloadTacticalMs, w.ReloadEmptyMs) = (20, 1700, 2200);
                    Reaches(w, 1000, 3500, 500, 2000);
                    w.RecoilPattern = WeaponEdits.ScaleRecoil(w.RecoilPattern, 60);
                },
            },
            new WeaponStart { Class = WeaponClass.Shotgun, SourceId = Pump, Name = "Pump shotgun", Help = "One strong shot, then a pause. Reloads round by round." },
            new WeaponStart
            {
                Class = WeaponClass.Shotgun, SourceId = Pump, Name = "Double barrel", Help = "Two very strong shots at once, then a reload.", Grams = 3000,
                Adapt = w =>
                {
                    Fires(w, FireMode.Semi, 180, 1300);
                    Magazine(w, 2, 2200, 2600);
                    w.EffectiveRangeCm = 900; // beyond that its two shots do not kill
                },
            },
            new WeaponStart
            {
                Class = WeaponClass.Shotgun, SourceId = Pump, Name = "Quick shotgun", Help = "Weaker shots, but fast. Reloads a whole magazine.", Grams = 3800,
                Adapt = w =>
                {
                    Fires(w, FireMode.Semi, 160, 800);
                    Magazine(w, 8, 2800, 3400);
                },
            },
            new WeaponStart { Class = WeaponClass.AssaultRifle, SourceId = Carbine, Name = "Assault rifle", Help = "Good at everything: fast, steady, far enough." },
            new WeaponStart { Class = WeaponClass.AssaultRifle, SourceId = Battle, Name = "Battle rifle", Help = "Slower and stronger, goes through vests, jumps more." },
            new WeaponStart
            {
                Class = WeaponClass.AssaultRifle, SourceId = Carbine, Name = "Submachine gun", Help = "Very fast and light, weak beyond 30 m. Pistol ammo.", Grams = 2600,
                Adapt = w =>
                {
                    Fires(w, FireMode.Auto, 800, 1500, FireMode.Semi);
                    Magazine(w, 30, 1800, 2400);
                    Reaches(w, 1500, 5000, 500, 3000);
                    (w.AmmoId, w.ArmorPenetrationPermille, w.NoiseRadiusCm, w.EquipMs, w.HolsterMs) = ("ammo.9mm", 100, 6500, 600, 450);
                    w.RecoilPattern = WeaponEdits.ScaleRecoil(w.RecoilPattern, 75);
                },
            },
            new WeaponStart
            {
                Class = WeaponClass.AssaultRifle, SourceId = Battle, Name = "Machine gun", Help = "A huge magazine. Heavy, slow to draw and to reload.", Grams = 8000,
                Adapt = w =>
                {
                    Fires(w, FireMode.Auto, 600, 2200);
                    Magazine(w, 100, 5500, 6000);
                    (w.AmmoId, w.EquipMs, w.HolsterMs) = ("ammo.556", 1300, 900);
                },
            },
            new WeaponStart { Class = WeaponClass.Sniper, SourceId = Bolt, Name = "Bolt-action rifle", Help = "One very strong shot, far away, then a pause." },
            new WeaponStart
            {
                Class = WeaponClass.Sniper, SourceId = Bolt, Name = "Self-loading rifle", Help = "Weaker than the bolt action, but the next shot comes at once.", Grams = 4800,
                Adapt = w =>
                {
                    Fires(w, FireMode.Semi, 120, 4500);
                    Magazine(w, 10, 2600, 3200);
                    w.RecoilPattern = WeaponEdits.ScaleRecoil(w.RecoilPattern, 55);
                },
            },
            new WeaponStart { Class = WeaponClass.Melee, SourceId = Axe, Name = "Heavy: axe, hammer", Help = "Strong and slow, held with two hands." },
            new WeaponStart
            {
                Class = WeaponClass.Melee, SourceId = Axe, Name = "Quick: bat, machete", Help = "Weaker, but the next swing comes soon.", Grams = 1000,
                Adapt = w =>
                {
                    (w.DamageCentiHp, w.WindupMs, w.ActiveMs, w.RecoveryMs, w.Rpm) = (3000, 170, 130, 230, 110);
                    WeaponEdits.SetReach(w, 170);
                },
            },
        };

        public static IEnumerable<WeaponStart> For(WeaponClass type) => All.Where(s => s.Class == type);

        /// <summary>The weapon a start copies, or null when the game does not have it any more.</summary>
        public static WeaponDefinition Source(WeaponCatalog catalog, WeaponStart start) => catalog.FindWeapon(start.SourceId);

        /// <summary>Gives a copy of the source the numbers of the start. Ammo the game does not have is not taken.</summary>
        public static void Apply(WeaponCatalog catalog, WeaponStart start, WeaponDefinition copy)
        {
            var ammo = copy.AmmoId;
            start.Adapt?.Invoke(copy);
            if (!copy.IsMelee && catalog.FindAmmo(copy.AmmoId) == null)
            {
                copy.AmmoId = ammo;
            }
        }

        /// <summary>What a start gives, in one line, without making anything.</summary>
        public static string Summary(WeaponCatalog catalog, WeaponStart start)
        {
            var source = Source(catalog, start);
            if (source == null)
            {
                return string.Empty;
            }

            var copy = Object.Instantiate(source);
            try
            {
                Apply(catalog, start, copy);
                return Summary(catalog, copy);
            }
            finally
            {
                Object.DestroyImmediate(copy);
            }
        }

        public static string Summary(WeaponCatalog catalog, WeaponDefinition weapon)
        {
            var numbers = new WeaponNumbers(catalog, weapon);
            var shots = numbers.ShotsToKill(numbers.TypicalDistanceCm);
            var kill = shots == WeaponNumbers.Never ? "never kills" : $"{shots} {(weapon.IsMelee ? "swings" : "shots")} to kill";
            return weapon.IsMelee
                ? $"{kill}, {numbers.ShotsPerSecond:0.#} swings per second"
                : $"{kill} at {WeaponWords.Metres(numbers.TypicalDistanceCm)}, {numbers.ShotsPerSecond:0.#} shots per second, {weapon.MagazineSize} rounds";
        }

        private static void Fires(WeaponDefinition w, FireMode first, int rpm, int damageCentiHp, params FireMode[] also)
        {
            w.FireModes = CombatUnits.ToFlag(first);
            w.DefaultFireMode = first;
            (w.Rpm, w.DamageCentiHp) = (rpm, damageCentiHp);
            foreach (var mode in also)
            {
                WeaponEdits.SetMode(w, mode, true);
            }
        }

        private static void Magazine(WeaponDefinition w, int rounds, int reloadMs, int emptyMs)
        {
            WeaponEdits.SetPerRound(w, false);
            (w.MagazineSize, w.ReloadTacticalMs, w.ReloadEmptyMs) = (rounds, reloadMs, emptyMs);
        }

        private static void Reaches(WeaponDefinition w, int fullToCm, int weakAtCm, int permille, int goodCm)
        {
            WeaponEdits.SetFalloff(w, fullToCm, permille, weakAtCm);
            w.EffectiveRangeCm = goodCm;
        }
    }
}
