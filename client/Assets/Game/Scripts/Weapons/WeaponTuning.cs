using System;
using System.Collections.Generic;
using System.Linq;
using Game.Contracts.Content;
using Game.Net.Combat;
using Object = UnityEngine.Object;

namespace Game.Weapons
{
    /// <summary>One change an admin asks for: which weapon (its place in the catalog), which number, and the new value.</summary>
    public readonly struct WeaponChange
    {
        public readonly int Weapon;
        public readonly byte Number;
        public readonly int Value;

        public WeaponChange(int weapon, byte number, int value) => (Weapon, Number, Value) = (weapon, number, value);
    }

    /// <summary>
    /// The numbers that matter for balancing (ADR 045), for the admin's page and the game server. Nothing here touches the
    /// numbers in play: every question is asked of a copy, which is thrown away.
    /// </summary>
    public static class WeaponTuning
    {
        // The keys go over the wire. A new number gets a new key; one that is taken away leaves its key unused.
        public const byte Damage = 1, Rate = 2, Magazine = 3, Reload = 4, ReloadEmpty = 5, ReloadRound = 6, ReloadStart = 7, Recoil = 8, RecoilAiming = 9,
            SpreadHip = 10, SpreadAiming = 11, SpreadWalking = 12, FullDamageTo = 13, FarDamage = 14, FarFrom = 15, LongestRange = 16, GoodRange = 17,
            Penetration = 18, Noise = 19, Pellets = 20, BulletSpeed = 21, BeforeHit = 22, AfterHit = 23, Reach = 24;

        private const string FarHint = "The damage falls evenly between the two distances.";

        /// <summary>
        /// In the order of the page, which is also the order they are set in: a number that another one pushes away comes after it
        /// (the good range after the longest range, where the damage is lowest after where it is full).
        /// </summary>
        public static readonly IReadOnlyList<WeaponNumber> All = new[]
        {
            Field(Damage, nameof(WeaponDefinitionDto.damageCentiHp), 100, 20000, 100, _ => true, w => w.DamageCentiHp, (w, v) => w.DamageCentiHp = v,
                "On the body, without a vest."),
            Field(Pellets, nameof(WeaponDefinitionDto.pelletCount), 2, WeaponDefinition.MaxPellets, 1, w => IsGun(w) && w.PelletCount > 1 && !w.Projectile,
                w => w.PelletCount, WeaponEdits.SetPellets),
            Field(Rate, nameof(WeaponDefinitionDto.rpm), 30, 1200, 10, _ => true, w => w.Rpm, (w, v) => w.Rpm = v,
                "600 = 10 in a second."),
            Field(Magazine, nameof(WeaponDefinitionDto.magazineSize), 1, 150, 1, IsGun, w => w.MagazineSize, (w, v) => w.MagazineSize = v,
                "If you make it smaller, rounds that no longer fit are lost from guns players already have."),
            Field(Reload, nameof(WeaponDefinitionDto.reloadTacticalMs), 500, 8000, 100, HasMagazines, w => w.ReloadTacticalMs, (w, v) => w.ReloadTacticalMs = v,
                "With rounds left in the gun."),
            Field(ReloadEmpty, nameof(WeaponDefinitionDto.reloadEmptyMs), 500, 8000, 100, HasMagazines, w => w.ReloadEmptyMs, (w, v) => w.ReloadEmptyMs = v),
            Field(ReloadStart, nameof(WeaponDefinitionDto.reloadStartMs), 0, 3000, 50, IsRoundByRound, w => w.ReloadStartMs, (w, v) => w.ReloadStartMs = v),
            Field(ReloadRound, nameof(WeaponDefinitionDto.reloadPerRoundMs), 100, 3000, 50, IsRoundByRound, w => w.ReloadPerRoundMs, (w, v) => w.ReloadPerRoundMs = v),
            Own(Recoil, "Recoil", 1, " %", 0, MostRecoilPercent, 5, w => IsGun(w) && RunningWeapons.TryGetRecoilOfBuild(w.Id, out _, out _), RecoilPercent, SetRecoil,
                "100 % = as the game was built."),
            Field(RecoilAiming, nameof(WeaponDefinitionDto.adsRecoilPermille), 0, 1500, 50, IsGun, w => w.AdsRecoilPermille, (w, v) => w.AdsRecoilPermille = v,
                "Of the recoil from the hip."),
            Field(SpreadHip, nameof(WeaponDefinitionDto.spreadHipMillideg), 0, 10000, 100, IsGun, w => w.SpreadHipMillideg, (w, v) => w.SpreadHipMillideg = v,
                "0 = exactly to the crosshair. 1 degree = up to 17 cm beside it at 10 m."),
            Field(SpreadAiming, nameof(WeaponDefinitionDto.spreadAdsMillideg), 0, 10000, 100, IsGun, w => w.SpreadAdsMillideg, (w, v) => w.SpreadAdsMillideg = v),
            Field(SpreadWalking, nameof(WeaponDefinitionDto.spreadMovingMillidegPerMps), 0, 3000, 50, IsGun, w => w.SpreadMovingMillidegPerMps,
                (w, v) => w.SpreadMovingMillidegPerMps = v, "Running is 4.5 m per second."),
            Own(FullDamageTo, "Full damage up to", 100, " m", 100, 30000, 100, HasTwoDistances, w => w.Falloff[0].DistanceCm,
                (w, v) => WeaponEdits.SetFalloff(w, v, w.Falloff[1].MultiplierPermille, w.Falloff[1].DistanceCm), FarHint),
            Own(FarDamage, "Then it falls to", 10, " %", 100, 1000, 50, HasTwoDistances, w => w.Falloff[1].MultiplierPermille,
                (w, v) => WeaponEdits.SetFalloff(w, w.Falloff[0].DistanceCm, v, w.Falloff[1].DistanceCm), FarHint),
            Own(FarFrom, "This lowest damage begins at", 100, " m", 200, 50000, 100, HasTwoDistances, w => w.Falloff[1].DistanceCm,
                (w, v) => WeaponEdits.SetFalloff(w, w.Falloff[0].DistanceCm, w.Falloff[1].MultiplierPermille, v), FarHint),
            Field(LongestRange, nameof(WeaponDefinitionDto.maxRangeCm), 500, 30000, 500, IsGun, w => w.MaxRangeCm, WeaponEdits.SetMaxRange,
                "Beyond this a bullet does nothing."),
            Field(GoodRange, nameof(WeaponDefinitionDto.effectiveRangeCm), 500, 30000, 100, IsGun, w => w.EffectiveRangeCm,
                (w, v) => w.EffectiveRangeCm = Math.Min(v, w.MaxRangeCm), "Only a check: up to here one magazine must be enough to kill."),
            Field(Penetration, nameof(WeaponDefinitionDto.armorPenetrationPermille), 0, 1000, 50, _ => true, w => w.ArmorPenetrationPermille,
                (w, v) => w.ArmorPenetrationPermille = v, "100 % = a vest does not help."),
            Field(Noise, nameof(WeaponDefinitionDto.noiseRadiusCm), 0, 50000, 500, _ => true, w => w.NoiseRadiusCm, (w, v) => w.NoiseRadiusCm = v,
                "An ordinary zombie hears it at up to 40 % of this, some kinds at 60 %."),
            Field(BulletSpeed, nameof(WeaponDefinitionDto.muzzleVelocityCmPerS), 5000, 150000, 1000, w => IsGun(w) && w.Projectile, w => w.MuzzleVelocityCmPerS,
                (w, v) => w.MuzzleVelocityCmPerS = v, "A bullet flies for at most 1 second."),
            Field(BeforeHit, nameof(WeaponDefinitionDto.windupMs), 0, 2000, 50, w => w.IsMelee, w => w.WindupMs, (w, v) => w.WindupMs = v,
                "From the click until the weapon comes down."),
            Field(AfterHit, nameof(WeaponDefinitionDto.recoveryMs), 0, 3000, 50, w => w.IsMelee, w => w.RecoveryMs, (w, v) => w.RecoveryMs = v,
                "The next swing can start after this."),
            Field(Reach, nameof(WeaponDefinitionDto.reachCm), 50, 400, 10, w => w.IsMelee, w => w.ReachCm, WeaponEdits.SetReach, "From the eyes."),
        };

        private const int MostRecoilPercent = 300;

        private static bool IsGun(WeaponDefinition weapon) => !weapon.IsMelee;

        private static bool HasMagazines(WeaponDefinition weapon) => IsGun(weapon) && !weapon.PerShellReload;

        private static bool IsRoundByRound(WeaponDefinition weapon) => IsGun(weapon) && weapon.PerShellReload;

        private static bool HasTwoDistances(WeaponDefinition weapon) => IsGun(weapon) && WeaponEdits.HasSimpleFalloff(weapon);

        /// <summary>With the words of the list of differences (<see cref="ContentDifferences"/>), so a number has one name everywhere.</summary>
        private static WeaponNumber Field(byte key, string field, int min, int max, int step, WeaponNumber.Filter isOn, WeaponNumber.Reader get,
            WeaponNumber.Writer set, string hint = "") => new WeaponNumber(key, ContentDifferences.OfWeapon(field), min, max, step, isOn, get, set, hint);

        /// <summary>One that is only a part of a field, or several.</summary>
        private static WeaponNumber Own(byte key, string name, int per, string unit, int min, int max, int step, WeaponNumber.Filter isOn,
            WeaponNumber.Reader get, WeaponNumber.Writer set, string hint) => new WeaponNumber(key, (name, per, unit), min, max, step, isOn, get, set, hint);

        private static int RecoilPercent(WeaponDefinition weapon)
        {
            RunningWeapons.TryGetRecoilOfBuild(weapon.Id, out var start, out _);
            var now = weapon.RecoilPattern ?? Array.Empty<RecoilKick>();
            var percent = WeaponEdits.RecoilPercent(start, now, MostRecoilPercent);
            return percent >= 0 ? percent : WeaponEdits.AboutPercent(start, now); // published from the editor with other kicks
        }

        private static void SetRecoil(WeaponDefinition weapon, int percent)
        {
            RunningWeapons.TryGetRecoilOfBuild(weapon.Id, out var start, out var loopStart);
            if ((weapon.RecoilPattern?.Length ?? 0) != start.Length)
            {
                weapon.RecoilLoopStart = loopStart; // it is a place in the pattern
            }

            weapon.RecoilPattern = WeaponEdits.ScaleRecoil(start, percent);
        }

        // ------------------------------------------------------------------ the list

        public static WeaponNumber Find(byte key)
        {
            foreach (var number in All)
            {
                if (number.Key == key)
                {
                    return number;
                }
            }

            return null;
        }

        /// <summary>The numbers this weapon has, in the order of the page.</summary>
        public static List<WeaponNumber> On(WeaponDefinition weapon) => All.Where(n => n.IsOn(weapon)).ToList();

        // ------------------------------------------------------------------ changing a copy

        /// <summary>Puts all changes into a copy of the catalog. The rules of the game are not asked here (<see cref="WeaponPublishing"/>).</summary>
        /// <returns>False = one of them is not possible; <paramref name="problems"/> says which, and the copy is of no use.</returns>
        public static bool Apply(WeaponCatalog copy, IReadOnlyList<WeaponChange> changes, List<string> problems)
        {
            var before = problems.Count;
            foreach (var change in changes)
            {
                var weapon = At(copy, change.Weapon);
                if (weapon == null)
                {
                    problems.Add("There is no such weapon.");
                    continue;
                }

                var number = Find(change.Number);
                if (number == null || !number.IsOn(weapon))
                {
                    problems.Add($"{WeaponWords.Name(weapon)} does not have such a number.");
                }
                else if ((change.Value < number.Min || change.Value > number.Max) && change.Value != number.Get(weapon))
                {
                    problems.Add($"{WeaponWords.Name(weapon)}: {number.NameOn(weapon)} must be {number.Bare(number.Min)} to {number.Show(number.Max)}.");
                }
            }

            if (problems.Count > before)
            {
                return false;
            }

            foreach (var index in changes.Select(c => c.Weapon).Distinct())
            {
                Put(copy.Weapons[index], index, changes);
            }

            // One number can push another one away, and the same one can be asked for twice.
            foreach (var change in changes)
            {
                var (weapon, number) = (copy.Weapons[change.Weapon], Find(change.Number));
                if (number.Get(weapon) != change.Value)
                {
                    problems.Add($"{WeaponWords.Name(weapon)}: {number.NameOn(weapon)} cannot be {number.Show(change.Value)} together with the other numbers.");
                }
            }

            return problems.Count == before;
        }

        private static WeaponDefinition At(WeaponCatalog catalog, int index) =>
            catalog != null && catalog.Weapons != null && index >= 0 && index < catalog.Weapons.Length ? catalog.Weapons[index] : null;

        /// <summary>In the order of <see cref="All"/>, so the order they were typed in does not matter.</summary>
        private static void Put(WeaponDefinition weapon, int index, IReadOnlyList<WeaponChange> changes)
        {
            foreach (var number in All)
            {
                foreach (var change in changes)
                {
                    // One that is the same already stays untouched: setting it could tidy up what belongs to it.
                    if (change.Weapon == index && change.Number == number.Key && number.IsOn(weapon) && number.Get(weapon) != change.Value)
                    {
                        number.Set(weapon, change.Value);
                    }
                }
            }
        }

        // ------------------------------------------------------------------ what the page shows

        /// <summary>The number as it would be with the changes so far. The whole page asks when something changed, not in every frame.</summary>
        public static int Value(int weapon, IReadOnlyList<WeaponChange> changes, WeaponNumber number) =>
            Ask(weapon, changes, (_, copy) => number.IsOn(copy) ? number.Get(copy) : 0);

        /// <summary>Shots and time to kill with the changes so far.</summary>
        public static WeaponSummary Summary(int weapon, IReadOnlyList<WeaponChange> changes) => Ask(weapon, changes, WeaponSummary.Of);

        /// <summary>How far the number can go with the changes so far.</summary>
        public static (int Min, int Max) Room(int weapon, IReadOnlyList<WeaponChange> changes, WeaponNumber number) =>
            Ask(weapon, changes, (catalog, copy) => Room(catalog, copy, number));

        /// <summary>
        /// How far this number can go while all others stay: inside the limits of the list, only as far as the rules of the game
        /// allow (time to kill, one magazine is enough, ...). It tries values out, for a shotgun with real pellets: ask for one
        /// number when somebody wants to change it, never in every frame.
        /// </summary>
        public static (int Min, int Max) Room(WeaponCatalog catalog, WeaponDefinition weapon, WeaponNumber number)
        {
            if (!number.IsOn(weapon))
            {
                return (0, 0);
            }

            var now = number.Get(weapon);
            if (!Works(catalog, weapon, number, now))
            {
                return (number.Min, number.Max); // something else is wrong, and this number may be what puts it right
            }

            return (now > number.Min ? Edge(catalog, weapon, number, now, number.Min) : now, now < number.Max ? Edge(catalog, weapon, number, now, number.Max) : now);
        }

        /// <summary>The last value that works on the way to the limit, in steps of the buttons.</summary>
        private static int Edge(WeaponCatalog catalog, WeaponDefinition weapon, WeaponNumber number, int now, int limit)
        {
            if (Works(catalog, weapon, number, limit))
            {
                return limit;
            }

            var step = limit > now ? number.Step : -number.Step;
            var (good, bad) = (0, Math.Abs(limit - now) / number.Step + 1);
            while (bad - good > 1)
            {
                var middle = (good + bad) / 2;
                if (Works(catalog, weapon, number, now + middle * step))
                {
                    good = middle;
                }
                else
                {
                    bad = middle;
                }
            }

            return now + good * step;
        }

        private static bool Works(WeaponCatalog catalog, WeaponDefinition weapon, WeaponNumber number, int value)
        {
            var copy = Object.Instantiate(weapon);
            try
            {
                if (number.Get(copy) != value)
                {
                    number.Set(copy, value);
                }

                if (number.Get(copy) != value || copy.Validate(catalog.BakeRules(), catalog.FindAmmo(copy.AmmoId)).Count > 0)
                {
                    return false;
                }

                var parts = AttachmentCatalog.Load();
                return parts == null || parts.ProblemsOn(catalog, copy).Count == 0;
            }
            finally
            {
                Object.DestroyImmediate(copy);
            }
        }

        private static T Ask<T>(int index, IReadOnlyList<WeaponChange> changes, Func<WeaponCatalog, WeaponDefinition, T> question)
        {
            var weapon = At(WeaponCatalog.Active, index);
            if (weapon == null)
            {
                return default;
            }

            var copy = Object.Instantiate(weapon);
            try
            {
                Put(copy, index, changes);
                return question(WeaponCatalog.Active, copy);
            }
            finally
            {
                Object.DestroyImmediate(copy);
            }
        }
    }
}
