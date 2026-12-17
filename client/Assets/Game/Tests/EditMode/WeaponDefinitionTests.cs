using System;
using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
using Game.Net;
using Game.Net.Combat;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// The weapon content (ADR 005 round 1): the committed starter assets are the ADR values (W20 table, fast TTK) and
    /// valid, the TTK maths on them gives the table's shots to kill, every <see cref="WeaponDefinition.Validate"/> rule
    /// fires, and the hashes see gameplay changes but not presentation changes or list order.
    /// </summary>
    public sealed class WeaponDefinitionTests
    {
        private readonly List<Object> _created = new List<Object>();

        [TearDown]
        public void DestroyCreated()
        {
            foreach (var o in _created)
            {
                Object.DestroyImmediate(o);
            }

            _created.Clear();
        }

        private T Create<T>() where T : ScriptableObject
        {
            var o = ScriptableObject.CreateInstance<T>();
            _created.Add(o);
            return o;
        }

        private WeaponDefinition Starter(string id)
        {
            var w = Create<WeaponDefinition>();
            StarterWeaponsGenerator.FillWeapon(w, id);
            return w;
        }

        private AmmoDefinition Ammo(string id)
        {
            var a = Create<AmmoDefinition>();
            a.Id = id;
            a.DisplayName = id;
            return a;
        }

        private static WeaponCatalog Committed()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<WeaponCatalog>(StarterWeaponsGenerator.CatalogPath);
            Assert.That(catalog, Is.Not.Null, $"{StarterWeaponsGenerator.CatalogPath} is missing: run Tools > Setup > Create Starter Weapons");
            return catalog;
        }

        // ------------------------------------------------------------------ committed assets

        [Test]
        public void CommittedCatalog_ListsTheStarterContentInOrder_AndIsValid()
        {
            var catalog = Committed();
            Assert.That(catalog.Weapons.Select(w => w.Id), Is.EqualTo(StarterWeaponsGenerator.WeaponIds), "catalog order is the wire index");
            Assert.That(catalog.Ammo.Select(a => a.Id), Is.EquivalentTo(StarterWeaponsGenerator.AmmoIds));
            Assert.That(catalog.Rules, Is.Not.Null);
            Assert.That(catalog.StarterKit, Is.Not.Null);
            Assert.That(catalog.Manifest, Is.Not.Null);
            Assert.That(catalog.Validate(), Is.Empty);
            Assert.That(catalog.PublishedVersion, Is.EqualTo(0L), "never published: version 0 (dirty)");
        }

        [Test]
        public void CommittedWeapons_AreTheAdrStarterValues()
        {
            var catalog = Committed();
            foreach (var id in StarterWeaponsGenerator.WeaponIds)
            {
                var asset = catalog.FindWeapon(id);
                var fresh = Starter(id);
                Assert.That(JsonUtility.ToJson(asset), Is.EqualTo(JsonUtility.ToJson(fresh)), id);
                Assert.That(asset.ComputeHash(), Is.EqualTo(fresh.ComputeHash()), id);
            }

            Assert.That(catalog.Rules.ComputeHash(), Is.EqualTo(CombatRulesDefinition.ComputeHash(CombatRulesSettings.Default)));
            foreach (var ammo in catalog.Ammo)
            {
                Assert.That(ammo.DamagePermille, Is.EqualTo(1000), ammo.Id);
                Assert.That(ammo.PenetrationPermille, Is.EqualTo(1000), ammo.Id);
                Assert.That(ammo.PelletCountOverride, Is.EqualTo(0), ammo.Id);
                Assert.That(ammo.VelocityPermille, Is.EqualTo(1000), ammo.Id);
            }
        }

        [TestCase("weapon.pistol_light", 400, 2500, 2000, 15)]
        [TestCase("weapon.pistol_heavy", 200, 4000, 2000, 7)]
        [TestCase("weapon.shotgun_pump", 70, 1200, 1250, 6)]
        [TestCase("weapon.ar_carbine", 700, 1900, 2000, 30)]
        [TestCase("weapon.ar_battle", 500, 3000, 2000, 30)]
        [TestCase("weapon.sniper_bolt", 45, 8500, 2500, 5)]
        [TestCase("weapon.melee_fireaxe", 80, 4500, 1500, 0)]
        public void StarterValues_MatchTheW20Table(string id, int rpm, int damage, int head, int magazine)
        {
            var w = Starter(id);
            Assert.That(w.Rpm, Is.EqualTo(rpm));
            Assert.That(w.DamageCentiHp, Is.EqualTo(damage));
            Assert.That(w.HeadMultiplierPermille, Is.EqualTo(head));
            Assert.That(w.MagazineSize, Is.EqualTo(magazine));
        }

        /// <summary>
        /// The W20 table's shots to kill at 10 / 30 / 80 m, and the TTK the 30 Hz simulation actually gives (the table's
        /// (shots - 1) x 60 / RPM rounded up to ticks; -1 = not within a magazine).
        /// </summary>
        [TestCase("weapon.pistol_light", new[] { 4, 5, 7 }, new[] { 467, 600, 900 })]
        [TestCase("weapon.pistol_heavy", new[] { 3, 3, 4 }, new[] { 600, 600, 900 })]
        [TestCase("weapon.shotgun_pump", new[] { 2, 14, 154 }, new[] { 867, -1, -1 })]
        [TestCase("weapon.ar_carbine", new[] { 6, 6, 7 }, new[] { 433, 433, 533 })]
        [TestCase("weapon.ar_battle", new[] { 4, 4, 4 }, new[] { 367, 367, 367 })]
        [TestCase("weapon.sniper_bolt", new[] { 2, 2, 2 }, new[] { 1333, 1333, 1333 })]
        public void CommittedWeapons_TorsoShotsAndTtk_MatchTheTable(string id, int[] shots, int[] ttkMs)
        {
            var catalog = Committed();
            var rules = catalog.BakeRules();
            var s = catalog.Bake(catalog.FindWeapon(id));
            var distances = new[] { 1000, 3000, 8000 };
            for (var i = 0; i < distances.Length; i++)
            {
                var fraction = s.PelletCount > 1 ? rules.PelletHitPermille(distances[i]) : 1000;
                Assert.That(TtkModel.ShotsToKill(s, rules.MaxHealthCentiHp, HitboxRegion.Torso, distances[i], fraction),
                    Is.EqualTo(shots[i]), $"{id} shots at {distances[i] / 100} m");
                Assert.That(TtkModel.MinTtkMs(s, rules.MaxHealthCentiHp, HitboxRegion.Torso, distances[i], fraction),
                    Is.EqualTo(ttkMs[i]), $"{id} TTK at {distances[i] / 100} m");
            }
        }

        [Test]
        public void CommittedWeapons_HeadshotsAndMelee_MatchTheTable()
        {
            var catalog = Committed();
            var health = catalog.BakeRules().MaxHealthCentiHp;
            foreach (var weapon in catalog.Weapons)
            {
                var s = catalog.Bake(weapon);
                Assert.That(s.HeadshotsKill, Is.True, weapon.Id);
                Assert.That(TtkModel.ShotsToKill(s, health, HitboxRegion.Head, 0), Is.EqualTo(1), $"{weapon.Id}: a headshot always kills");
                if (s.PelletCount == 1)
                {
                    Assert.That(TtkModel.ShotsToKill(s, health, HitboxRegion.Torso, 1000), Is.GreaterThan(1), weapon.Id);
                }
            }

            var axe = catalog.Bake(catalog.FindWeapon("weapon.melee_fireaxe"));
            Assert.That(TtkModel.ShotsToKill(axe, health, HitboxRegion.Torso, 100), Is.EqualTo(3));
            Assert.That(axe.WindupTicks, Is.EqualTo(8));
            Assert.That(axe.ActiveTicks, Is.EqualTo(5));
            Assert.That(axe.RecoveryTicks, Is.EqualTo(11));
            Assert.That(TtkModel.TtkMs(axe, FireMode.Semi, health, HitboxRegion.Torso, 100), Is.EqualTo(1600),
                "3 swings: a swing takes 8 + 5 + 11 = 24 ticks (longer than 1800 / 80 = 22.5), so the third starts at tick 48");
        }

        [Test]
        public void Bake_ConvertsMillisecondsToTicks_AndAppliesRulesAndAmmo()
        {
            var w = Starter("weapon.ar_carbine");
            var ammo = Ammo("ammo.556");
            var s = w.Bake(CombatRulesSettings.Default, ammo);
            Assert.That(s.ReloadTacticalTicks, Is.EqualTo(66));
            Assert.That(s.ReloadEmptyTicks, Is.EqualTo(84));
            Assert.That(s.EquipTicks, Is.EqualTo(24));
            Assert.That(s.HolsterTicks, Is.EqualTo(18));
            Assert.That(s.BurstCooldownTicks, Is.EqualTo(8));
            Assert.That(s.SemiRpm, Is.EqualTo(600), "semi capped by the rules");
            Assert.That(s.TorsoPermille, Is.EqualTo(1000));
            Assert.That(s.LegsPermille, Is.EqualTo(700));

            w.LegsOverridePermille = 800;
            ammo.DamagePermille = 1100;
            ammo.PenetrationPermille = 2000;
            var rules = CombatRulesSettings.Default;
            rules.SemiRpmCap = 300;
            s = w.Bake(rules, ammo);
            Assert.That(s.LegsPermille, Is.EqualTo(800));
            Assert.That(s.AmmoDamagePermille, Is.EqualTo(1100));
            Assert.That(s.ArmorPenetrationPermille, Is.EqualTo(600));
            Assert.That(s.SemiRpm, Is.EqualTo(300));

            var shotgun = Starter("weapon.shotgun_pump");
            var buck = Ammo("ammo.12g");
            buck.PelletCountOverride = 12;
            Assert.That(shotgun.Bake(CombatRulesSettings.Default, buck).PelletCount, Is.EqualTo(12));
            var sniper = Starter("weapon.sniper_bolt");
            var round = Ammo("ammo.762");
            round.VelocityPermille = 900;
            Assert.That(sniper.Bake(CombatRulesSettings.Default, round).MuzzleVelocityCmPerS, Is.EqualTo(40500));
            Assert.That(sniper.Bake(CombatRulesSettings.Default, round).MaxFlightTicks, Is.EqualTo(30));
        }

        // ------------------------------------------------------------------ validation

        [Test]
        public void Validate_EveryStarterWeapon_IsValidWithItsAmmo()
        {
            foreach (var id in StarterWeaponsGenerator.WeaponIds)
            {
                var w = Starter(id);
                var ammo = string.IsNullOrEmpty(w.AmmoId) ? null : Ammo(w.AmmoId);
                Assert.That(w.Validate(CombatRulesSettings.Default, ammo), Is.Empty, id);
            }
        }

        private List<string> Problems(string id, Action<WeaponDefinition> edit)
        {
            var w = Starter(id);
            edit(w);
            return w.Validate(CombatRulesSettings.Default, string.IsNullOrEmpty(w.AmmoId) ? null : Ammo(w.AmmoId));
        }

        private void AssertProblem(string id, Action<WeaponDefinition> edit, string expected)
        {
            var problems = Problems(id, edit);
            Assert.That(problems.Any(p => p.Contains(expected)), Is.True,
                $"expected a problem containing '{expected}', got: {string.Join(" | ", problems)}");
        }

        [Test]
        public void Validate_IdsAndSlots()
        {
            AssertProblem("weapon.ar_carbine", w => w.Id = "ar_carbine", "Id 'ar_carbine'");
            AssertProblem("weapon.ar_carbine", w => w.Id = "weapon.AR", "Id 'weapon.AR'");
            AssertProblem("weapon.ar_carbine", w => w.Id = "weapon.", "Id 'weapon.'");
            AssertProblem("weapon.ar_carbine", w => w.AmmoId = "556", "must be an ammo.* id");
            AssertProblem("weapon.ar_carbine", w => w.CompatibleAmmoIds = new[] { "bad" }, "Compatible ammo id 'bad'");
            AssertProblem("weapon.ar_carbine", w => w.Slot = WeaponSlot.Melee, "Only melee weapons go in the Melee slot");
            AssertProblem("weapon.melee_fireaxe", w => w.Slot = WeaponSlot.Primary, "belongs in the Melee slot");
            AssertProblem("weapon.melee_fireaxe", w => w.MagazineSize = 5, "Melee: no ammo id");
            AssertProblem("weapon.melee_fireaxe", w => w.FireModes = FireModeFlags.Auto, "Melee: fire modes");
            AssertProblem("weapon.melee_fireaxe", w => w.Projectile = true, "cannot fire projectiles");
            AssertProblem("weapon.ar_carbine", w => w.DisplayName = " ", "Display name is empty");

            var carbine = Starter("weapon.ar_carbine");
            Assert.That(carbine.Validate(CombatRulesSettings.Default, null).Any(p => p.Contains("not in the catalog")), Is.True);
            Assert.That(carbine.Validate(CombatRulesSettings.Default, Ammo("ammo.762")).Any(p => p.Contains("not in the catalog")), Is.True);
        }

        [Test]
        public void Validate_FireRules()
        {
            AssertProblem("weapon.ar_carbine", w => w.Rpm = 1801, "RPM 1801 must be 1..1800");
            AssertProblem("weapon.ar_carbine", w => w.Rpm = 0, "RPM 0 must be");
            AssertProblem("weapon.pistol_light", w => w.Rpm = 700, "above the semi cap 600");
            AssertProblem("weapon.ar_carbine", w => w.FireModes = FireModeFlags.None, "Fire modes: at least one");
            AssertProblem("weapon.ar_carbine", w => w.FireModes = FireModeFlags.Semi, "Default fire mode Auto");
            AssertProblem("weapon.ar_carbine", w => w.BurstCount = 4, "Burst count 4 must be 2..3");
            AssertProblem("weapon.ar_carbine", w => w.BurstCount = 1, "Burst count 1");
            AssertProblem("weapon.ar_carbine", w => w.BurstCooldownMs = 9000, "Burst cooldown");
            Assert.That(Problems("weapon.ar_battle", w => w.BurstCount = 9), Is.Empty, "burst values only matter with Burst");
        }

        [Test]
        public void Validate_WireLimits()
        {
            AssertProblem("weapon.ar_carbine", w => w.MagazineSize = 256, "Magazine 256 must be 1..255");
            AssertProblem("weapon.ar_carbine", w => w.ReloadTacticalMs = CombatUnits.MaxPhaseMs + 1, "Tactical reload");
            AssertProblem("weapon.ar_carbine", w => w.ReloadEmptyMs = CombatUnits.MaxPhaseMs + 1, "Empty reload");
            AssertProblem("weapon.ar_carbine", w => w.EquipMs = CombatUnits.MaxPhaseMs + 1, "Equip");
            AssertProblem("weapon.ar_carbine", w => w.HolsterMs = -1, "Holster");
            AssertProblem("weapon.shotgun_pump", w => w.ReloadPerRoundMs = CombatUnits.MaxPhaseMs + 1, "Reload per round");
            AssertProblem("weapon.melee_fireaxe", w => w.WindupMs = CombatUnits.MaxPhaseMs + 1, "Windup");
            AssertProblem("weapon.melee_fireaxe", w => w.ActiveMs = 0, "Active");
            AssertProblem("weapon.sniper_bolt", w => w.MaxFlightMs = 1001, "Max flight");
            AssertProblem("weapon.ar_carbine", w => w.PelletCount = WeaponDefinition.MaxPellets + 1, "Pellet count");
            Assert.That(Problems("weapon.ar_carbine", w => w.ReloadTacticalMs = CombatUnits.MaxPhaseMs), Is.Empty,
                "8516 ms is 255 ticks, the largest phase the byte carries");
            Assert.That(CombatUnits.MsToTicks(CombatUnits.MaxPhaseMs), Is.EqualTo(255));
            Assert.That(CombatUnits.MsToTicks(CombatUnits.MaxPhaseMs + 1), Is.EqualTo(256));
        }

        [Test]
        public void Validate_DamageSpreadAndRecoil()
        {
            AssertProblem("weapon.ar_carbine",
                w => w.Falloff = new[] { new FalloffKey(5000, 1000), new FalloffKey(3000, 700) }, "sorted");
            AssertProblem("weapon.ar_carbine",
                w => w.Falloff = new[] { new FalloffKey(3000, 1000), new FalloffKey(3000, 700) }, "sorted");
            AssertProblem("weapon.ar_carbine",
                w => w.Falloff = new[] { new FalloffKey(3000, 1000), new FalloffKey(10000, 0) }, "(0, 1000]");
            AssertProblem("weapon.ar_carbine",
                w => w.Falloff = new[] { new FalloffKey(3000, 1001) }, "(0, 1000]");
            AssertProblem("weapon.ar_carbine", w => w.EffectiveRangeCm = 40000, "Effective range");
            AssertProblem("weapon.ar_carbine", w => w.ArmorPenetrationPermille = 1001, "Armor penetration");
            AssertProblem("weapon.shotgun_pump", w => w.PelletPattern = w.PelletPattern.Take(8).ToArray(), "Pellet pattern has 8 entries for 9 pellets");
            AssertProblem("weapon.shotgun_pump", w => w.PelletPattern[1] = new PelletOffset(800, 800), "outside the cone");
            AssertProblem("weapon.shotgun_pump", w => w.PelletJitterPermille = 1001, "Pellet jitter");
            AssertProblem("weapon.ar_carbine", w => w.RecoilLoopStart = 10, "Recoil loop start 10");
            AssertProblem("weapon.ar_carbine", w => w.RecoilPattern[0] = new RecoilKick(20001, 0), "larger than 20 degrees");
            AssertProblem("weapon.ar_carbine", w => w.SpreadHipMillideg = -1, "Hip spread");
            AssertProblem("weapon.ar_carbine", w => w.RecoveryPerSecond = 30 * 255 + 1, "Recovery per second");
            AssertProblem("weapon.sniper_bolt", w => w.MuzzleVelocityCmPerS = 0, "Muzzle velocity");
            AssertProblem("weapon.sniper_bolt", w => w.ZeroDistanceCm = 40000, "Zero distance");
        }

        [Test]
        public void Validate_DesignRules()
        {
            // TTK floor: 6 shots at 1800 RPM are 5 ticks = 167 ms.
            AssertProblem("weapon.ar_carbine", w => w.Rpm = 1800, "below the floor of 300 ms");
            // Shots to kill within the magazine up to the effective range (7 shots at 60 m).
            AssertProblem("weapon.ar_carbine", w => w.MagazineSize = 6, "more than the magazine of 6");
            Assert.That(Problems("weapon.ar_carbine", w => w.MagazineSize = 7), Is.Empty);
            // A pellet weapon uses the assumed pellet-hit fractions: 15 m works with 6 shells, 30 m would need 14.
            AssertProblem("weapon.shotgun_pump", w => w.EffectiveRangeCm = 3000, "more than the magazine of 6");
            // Without the rule that every headshot kills, a one-shot headshot is only for snipers unless allowed.
            var strong = Starter("weapon.ar_battle");
            strong.DamageCentiHp = 5000;
            strong.Rpm = 100;
            var mild = CombatRulesSettings.Default;
            mild.HeadshotsKill = false;
            Assert.That(strong.Validate(mild, Ammo("ammo.762")).Any(p => p.Contains("headshot kills in one shot")), Is.True);
            strong.AllowOneShotHeadshot = true;
            Assert.That(strong.Validate(mild, Ammo("ammo.762")), Is.Empty);
            Assert.That(Problems("weapon.sniper_bolt", w => { }), Is.Empty, "the sniper may one-shot a head");
            // The floor comes from the rules.
            var w2 = Starter("weapon.ar_battle");
            var rules = CombatRulesSettings.Default;
            rules.TtkFloorMs = 400;
            Assert.That(w2.Validate(rules, Ammo("ammo.762")).Any(p => p.Contains("367 ms, below the floor of 400 ms")), Is.True);
        }

        [Test]
        public void Validate_ProjectileWeapons_GetTheTtkFloorToo()
        {
            // Review content-4: the floor is the instant-hit torso TTK at 10 m for every gun, projectile ones included.
            AssertProblem("weapon.sniper_bolt", w => w.DamageCentiHp = 10000, "Torso TTK at 10 m is 0 ms, below the floor");
            AssertProblem("weapon.sniper_bolt", w => { w.Rpm = 600; w.DamageCentiHp = 5000; }, "below the floor of 300 ms");
            Assert.That(Problems("weapon.sniper_bolt", w => { }), Is.Empty, "the starter sniper: 2 torso shots, 1333 ms");
        }

        [Test]
        public void Validate_GunsNeedRecovery_MeleeDoesNot()
        {
            // Review wire-1: without recovery a gun's spray index never returns to 0 (every reconcile keeps the timer block).
            AssertProblem("weapon.ar_carbine", w => w.RecoveryPerSecond = 0, "Recovery per second 0 must be 1..");
            AssertProblem("weapon.sniper_bolt", w => w.RecoveryPerSecond = 0, "Recovery per second 0 must be 1..");
            Assert.That(Problems("weapon.melee_fireaxe", w => w.RecoveryPerSecond = 0), Is.Empty, "the axe never counts a spray index");
        }

        [Test]
        public void Validate_HolsterPlusEquip_CoversOneShotInterval()
        {
            // Review auth-1: switching away and back re-equips at rest; it must not beat the slowest mode's rate.
            AssertProblem("weapon.shotgun_pump", w => { w.EquipMs = 200; w.HolsterMs = 200; },
                "Holster + equip is 12 ticks, shorter than one shot interval (26 ticks)");
            AssertProblem("weapon.sniper_bolt", w => { w.EquipMs = 500; w.HolsterMs = 500; }, "shorter than one shot interval (40 ticks)");
            Assert.That(Problems("weapon.shotgun_pump", w => { w.EquipMs = 500; w.HolsterMs = 400; }), Is.Empty, "27 >= 26 ticks");
            // A burst cooldown counts too: 0 + 1 ticks against the carbine's 8-tick cooldown.
            AssertProblem("weapon.ar_carbine", w => { w.EquipMs = 0; w.HolsterMs = 0; }, "(8 ticks)");
            var s = Starter("weapon.pistol_light").Bake(CombatRulesSettings.Default, Ammo("ammo.9mm"));
            Assert.That(WeaponDefinition.SlowestShotIntervalTicks(s), Is.EqualTo(FireTiming.ShotTick(1, s.SemiRpm)));
        }

        [Test]
        public void Validate_AmmoPelletOverride_IsCheckedAgainstThePatternAndTheHeadshotRule()
        {
            // Review content-5: the pattern is checked against the baked pellet count (the ammo's override)...
            var shotgun = Starter("weapon.shotgun_pump");
            var slug = Ammo("ammo.12g");
            slug.PelletCountOverride = 6;
            Assert.That(shotgun.BakedPelletCount(slug), Is.EqualTo(6));
            var problems = shotgun.Validate(CombatRulesSettings.Default, slug);
            Assert.That(problems.Any(p => p.Contains("Pellet pattern has 9 entries, but ammo 'ammo.12g' fires 6 pellets")), Is.True,
                string.Join(" | ", problems));
            slug.PelletCountOverride = 9;
            Assert.That(shotgun.Validate(CombatRulesSettings.Default, slug), Is.Empty, "an override equal to the pattern is fine");

            // ...and a single-bullet gun whose ammo adds pellets is judged on the whole shot for one-shot headshots.
            var battle = Starter("weapon.ar_battle");
            var buck = Ammo("ammo.762");
            buck.PelletCountOverride = 2;
            var rules = CombatRulesSettings.Default;
            Assert.That(battle.Validate(rules, buck).Any(p => p.Contains("headshot")), Is.False, "every headshot kills: nothing to judge");
            rules.HeadshotsKill = false;
            problems = battle.Validate(rules, buck);
            Assert.That(problems.Any(p => p.Contains("headshot kills in one shot")), Is.True, string.Join(" | ", problems));
            Assert.That(battle.Validate(CombatRulesSettings.Default, Ammo("ammo.762")), Is.Empty);
        }

        [Test]
        public void Validate_AmmoRulesKitAndCatalog()
        {
            var ammo = Ammo("ammo.9mm");
            Assert.That(ammo.Validate(), Is.Empty);
            ammo.Id = "9mm";
            ammo.DamagePermille = 0;
            ammo.PelletCountOverride = 99;
            var problems = ammo.Validate();
            Assert.That(problems.Count, Is.EqualTo(3), string.Join(" | ", problems));

            var rules = Create<CombatRulesDefinition>();
            Assert.That(rules.Validate(), Is.Empty);
            rules.SemiRpmCap = 2000;
            rules.PelletHitFractions = new[] { new FalloffKey(1000, 1000), new FalloffKey(500, 500) };
            Assert.That(rules.Validate().Count, Is.EqualTo(2));

            var carbine = Starter("weapon.ar_carbine");
            var axe = Starter("weapon.melee_fireaxe");
            var a556 = Ammo("ammo.556");
            var catalog = Create<WeaponCatalog>();
            catalog.Weapons = new[] { carbine, axe };
            catalog.Ammo = new[] { a556 };
            catalog.Rules = Create<CombatRulesDefinition>();
            Assert.That(catalog.Validate(), Is.Empty);

            var kit = Create<StarterKitDefinition>();
            kit.Primary = carbine;
            kit.Melee = axe;
            kit.Reserves = new[] { new StarterKitDefinition.AmmoReserve { Ammo = a556, Rounds = 90 } };
            catalog.StarterKit = kit;
            Assert.That(catalog.Validate(), Is.Empty);
            Assert.That(kit.ReserveOf("ammo.556"), Is.EqualTo(90));
            kit.Sidearm = carbine; // wrong slot
            kit.StartSlot = WeaponSlot.Secondary; // empty
            Assert.That(kit.Validate(catalog).Count, Is.EqualTo(2));

            catalog.StarterKit = null;
            catalog.Weapons = new[] { carbine, carbine };
            Assert.That(catalog.Validate().Any(p => p.Contains("listed twice")), Is.True);
            Assert.That(catalog.IndexOf("weapon.ar_carbine"), Is.EqualTo(0));
            Assert.That(catalog.IndexOf("weapon.none"), Is.EqualTo(-1));
        }

        // ------------------------------------------------------------------ hashes

        [Test]
        public void Hash_SeesGameplayFields_NotPresentation()
        {
            var w = Starter("weapon.ar_carbine");
            var hash = w.ComputeHash();
            Assert.That(Starter("weapon.ar_carbine").ComputeHash(), Is.EqualTo(hash), "stable");

            w.DisplayName = "Renamed";
            w.ModelId = "other";
            w.IconId = "other";
            w.FireSoundId = "other";
            w.TracerFxId = "other";
            Assert.That(w.ComputeHash(), Is.EqualTo(hash), "presentation and display name are not hashed");

            var edits = new Action<WeaponDefinition>[]
            {
                x => x.Rpm++, x => x.DamageCentiHp++, x => x.MagazineSize++, x => x.ReloadEmptyMs++, x => x.SpreadHipMillideg++,
                x => x.RecoilPattern[3] = new RecoilKick(451, 0), x => x.Falloff[1] = new FalloffKey(10000, 701),
                x => x.AmmoId = "ammo.762", x => x.Id = "weapon.other", x => x.AllowOneShotHeadshot = true,
                x => x.AttachmentSlots = AttachmentSlotFlags.Optic, x => x.NoiseRadiusCm++,
            };
            foreach (var edit in edits)
            {
                var changed = Starter("weapon.ar_carbine");
                edit(changed);
                Assert.That(changed.ComputeHash(), Is.Not.EqualTo(hash));
            }
        }

        [Test]
        public void CatalogHash_IgnoresOrder_SeesRulesAndAmmo()
        {
            var a = Starter("weapon.ar_carbine");
            var b = Starter("weapon.pistol_light");
            var ammo1 = Ammo("ammo.556");
            var ammo2 = Ammo("ammo.9mm");
            var rules = CombatRulesSettings.Default;
            var hash = WeaponCatalog.ComputeHash(new[] { a, b }, new[] { ammo1, ammo2 }, rules);
            Assert.That(WeaponCatalog.ComputeHash(new[] { b, a }, new[] { ammo2, ammo1 }, rules), Is.EqualTo(hash));

            rules.SemiRpmCap = 500;
            Assert.That(WeaponCatalog.ComputeHash(new[] { a, b }, new[] { ammo1, ammo2 }, rules), Is.Not.EqualTo(hash));
            ammo1.DamagePermille = 1100;
            Assert.That(WeaponCatalog.ComputeHash(new[] { a, b }, new[] { ammo1, ammo2 }, CombatRulesSettings.Default),
                Is.Not.EqualTo(hash));
            ammo1.DamagePermille = 1000;
            ammo1.ModelId = "presentation";
            Assert.That(WeaponCatalog.ComputeHash(new[] { a, b }, new[] { ammo1, ammo2 }, CombatRulesSettings.Default),
                Is.EqualTo(hash));
        }

        [Test]
        public void StarterKitHash_SeesEveryValueTheSpawnLoadoutDependsOn_ButNotListOrder()
        {
            // Review det-1 / DT2: the owner builds its spawn loadout from its own kit asset, so two different kits must
            // give different [Defs] lines (a slot's weapon, the start slot, a reserve).
            StarterKitDefinition Kit()
            {
                var k = Create<StarterKitDefinition>();
                k.Primary = Starter("weapon.ar_carbine");
                k.Secondary = Starter("weapon.shotgun_pump");
                k.Sidearm = Starter("weapon.pistol_light");
                k.Melee = Starter("weapon.melee_fireaxe");
                k.StartSlot = WeaponSlot.Primary;
                k.Reserves = new[]
                {
                    new StarterKitDefinition.AmmoReserve { Ammo = Ammo("ammo.556"), Rounds = 120 },
                    new StarterKitDefinition.AmmoReserve { Ammo = Ammo("ammo.12g"), Rounds = 24 },
                };
                return k;
            }

            var hash = Kit().ComputeHash();
            Assert.That(Kit().ComputeHash(), Is.EqualTo(hash), "two kit assets with the same values");

            var reordered = Kit();
            reordered.Reserves = new[] { reordered.Reserves[1], reordered.Reserves[0] };
            Assert.That(reordered.ComputeHash(), Is.EqualTo(hash), "reserve list order does not matter");

            var other = Kit();
            other.Primary = Starter("weapon.ar_battle");
            Assert.That(other.ComputeHash(), Is.Not.EqualTo(hash), "another primary weapon");
            other = Kit();
            other.StartSlot = WeaponSlot.Sidearm;
            Assert.That(other.ComputeHash(), Is.Not.EqualTo(hash), "another start slot");
            other = Kit();
            other.Reserves[0].Rounds = 60;
            Assert.That(other.ComputeHash(), Is.Not.EqualTo(hash), "another reserve");
            other = Kit();
            other.Secondary = null;
            Assert.That(other.ComputeHash(), Is.Not.EqualTo(hash), "an empty slot");

            // The two halves of the [Defs] line are independent: the kit is not in the published content hash.
            var catalog = Create<WeaponCatalog>();
            catalog.Weapons = new[] { Starter("weapon.ar_carbine") };
            catalog.Ammo = new[] { Ammo("ammo.556") };
            var contentHash = catalog.ComputeHash();
            catalog.StarterKit = Kit();
            Assert.That(catalog.ComputeHash(), Is.EqualTo(contentHash));
            var line = WeaponCatalog.Describe(catalog);
            catalog.StarterKit = other;
            Assert.That(WeaponCatalog.Describe(catalog), Is.Not.EqualTo(line), "a kit change shows in the [Defs] line");
            catalog.StarterKit = null;
            Assert.That(WeaponCatalog.Describe(catalog), Does.EndWith("kit none (players spawn unarmed)"));
        }

                [Test]
        public void Describe_NamesTheHashAndDirtyVersion()
        {
            Assert.That(WeaponCatalog.Describe(null), Does.StartWith("weapons none"));
            var catalog = Committed();
            var text = WeaponCatalog.Describe(catalog);
            Assert.That(text, Does.StartWith("weapons " + StableHash.Format(catalog.ComputeHash())));
            Assert.That(text, Does.Contain("7 weapons, 5 ammo, version 0 dirty"));
            Assert.That(text, Does.EndWith(", kit " + StableHash.Format(catalog.StarterKit.ComputeHash())),
                "the starter kit is shared prediction input: its hash is in the [Defs] line too (review det-1)");

            var manifest = Create<ContentManifest>();
            var copy = Create<WeaponCatalog>();
            copy.Weapons = catalog.Weapons;
            copy.Ammo = catalog.Ammo;
            copy.Rules = catalog.Rules;
            copy.Manifest = manifest;
            manifest.VersionId = 12;
            manifest.ContentHash = StableHash.Format(copy.ComputeHash());
            Assert.That(copy.PublishedVersion, Is.EqualTo(12L));
            manifest.ContentHash = "00000000";
            Assert.That(copy.PublishedVersion, Is.EqualTo(0L), "changed since the publish: dirty");
        }
    }
}
