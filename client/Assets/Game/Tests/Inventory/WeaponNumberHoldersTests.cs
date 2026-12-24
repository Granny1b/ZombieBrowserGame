using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Game.Net.Combat;
using Game.Weapons;
using NUnit.Framework;

namespace Game.Inventory.Tests
{
    /// <summary>
    /// ADR 040: weapon numbers change when a published version is put in use, so whoever keeps them must notice. The play test
    /// OneSetOfNumbersTests looks at the running game, but a test run has no screen; this one looks at the code and also sees
    /// the screens. A new field here is not wrong: say below how it follows <see cref="WeaponCatalog.Active"/>.
    /// </summary>
    public sealed class WeaponNumberHoldersTests
    {
        private static readonly Type[] Numbers =
        {
            typeof(WeaponCatalog), typeof(WeaponDefinition), typeof(AmmoDefinition), typeof(CombatRulesDefinition), typeof(StarterKitDefinition),
            typeof(WeaponSettings), typeof(CombatRulesSettings), typeof(WeaponSlotLoadout), typeof(WeaponLoadout),
            typeof(ItemContent), typeof(ItemCatalog),
        };

        private const string Source = "this is where the numbers come from";
        private const string Compares = "keeps the catalog beside it and compares before every use";
        private const string Body = "belongs to one body; bodies are gone before the numbers change";
        private const string Game = "made new when the server starts";
        private const string Moment = "one shot, message or use; it ends with the game";

        private static readonly Dictionary<string, string> Known = new Dictionary<string, string>
        {
            ["RunningWeapons._build"] = Source,
            ["RunningWeapons._moreChecks"] = Source,
            ["FishNetBootstrap._weapons"] = Source,
            ["AmmoReserve.Ammo"] = "part of the starter kit, which is copied with the weapons",
            ["FishNetBootstrap._bakedFor"] = Compares,
            ["FishNetBootstrap._baked"] = Compares,
            ["PlayerAudio._weaponsOf"] = Compares,
            ["GameHud._maxHealthFor"] = Compares,
            ["SurvivalHud._content"] = Compares,
            ["AdminPanel._shownCatalog"] = Compares,
            ["UseLines._content"] = "made new by SurvivalHud, which compares",
            ["BotLooter._content"] = "made new by BotAim, which compares at every spawn",
            ["ScopeHud._weapons"] = "asks every time",
            ["GroundViews._source"] = "asks every time",
            ["InventoryServer._content"] = Game,
            ["CharacterWeapons._content"] = Game,
            ["LootSpots._content"] = Game,
            ["LootCatalog._items"] = Game,
            ["InventoryWorld.Catalog"] = Game,
            ["DamageService._rules"] = "set by FishNetBootstrap when the server starts",
            ["FishNetPredictedMotor._loadout"] = Body,
            ["FishNetPredictedMotor._firedLoadout"] = Body,
            ["OwnerLoadoutHistory._base"] = Body,
            ["SlotChange.Entry"] = Moment,
            ["ShooterSnapshot.Weapon"] = Moment,
            ["ProjectileLaunch.Weapon"] = Moment,
            ["ShownShot.Weapon"] = Moment,
            ["WeaponNumbers._settings"] = "made for one answer; the admin's page keeps only the answer (WeaponSummary)",
            ["WeaponNumbers._rules"] = "made for one answer; the admin's page keeps only the answer (WeaponSummary)",
            ["WeaponProblem.Weapon"] = "a message; the admin's page keeps only its text",
        };

        [Test]
        public void EverybodyWhoKeepsWeaponNumbers_IsKnown()
        {
            var found = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var type in from a in AppDomain.CurrentDomain.GetAssemblies()
                     let name = a.GetName().Name
                     where name.StartsWith("Game.", StringComparison.Ordinal) && !name.Contains("Test") && !name.EndsWith(".Editor", StringComparison.Ordinal)
                           && name != "Game.DevTools.AnimationReview" && name != "Game.FiringRange" // editor only
                     from t in a.GetTypes()
                     where !Numbers.Contains(t) && !t.IsDefined(typeof(CompilerGeneratedAttribute), false)
                     select t)
            {
                foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (Holds(field.FieldType))
                    {
                        found.Add($"{type.Name}.{field.Name.Replace("<", string.Empty).Replace(">k__BackingField", string.Empty)}");
                    }
                }
            }

            Assert.That(string.Join("\n", found.Except(Known.Keys)), Is.Empty, "keeps weapon numbers: how does it follow another version? (ADR 040)");
            Assert.That(string.Join("\n", Known.Keys.Except(found)), Is.Empty, "is gone: take it off the list");
        }

        private static bool Holds(Type type) =>
            Numbers.Contains(type)
            || type.IsArray && Holds(type.GetElementType())
            || type.IsGenericType && type.GetGenericArguments().Any(Holds);
    }
}
