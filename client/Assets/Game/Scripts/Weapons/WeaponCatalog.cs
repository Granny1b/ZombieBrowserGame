using System;
using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Weapons
{
    /// <summary>
    /// Every weapon and ammo definition the game knows, plus the combat rules, the dev starter kit and the publish
    /// manifest (ADR 005 W13, W14). The bootstrap references it; the weapon content hash (<see cref="ComputeHash"/>) and
    /// the starter kit's hash (<see cref="StarterKitDefinition.ComputeHash"/>) are logged in the <c>[Defs]</c> line next
    /// to the character settings hash, so a client built with other weapon values or another spawn loadout than the
    /// server shows up. A weapon's index in <see cref="Weapons"/> is what the wire will carry (equipped weapon,
    /// kill events; round 2): append new weapons, never reorder.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Weapons/Weapon Catalog", fileName = "WeaponCatalog")]
    public sealed class WeaponCatalog : ScriptableObject
    {
        public WeaponDefinition[] Weapons = Array.Empty<WeaponDefinition>();
        public AmmoDefinition[] Ammo = Array.Empty<AmmoDefinition>();
        public CombatRulesDefinition Rules;
        public StarterKitDefinition StarterKit;
        public ContentManifest Manifest;

        /// <summary>
        /// The catalog the running game uses (set by the netcode bootstrap in its Awake, before any player spawns; null
        /// without one). Netcode-free code (the HUD in Game.UI: weapon names, max health) reads it here.
        /// </summary>
        public static WeaponCatalog Active { get; private set; }

        public static void SetActive(WeaponCatalog catalog) => Active = catalog;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetActive() => Active = null;

        /// <summary>The display name of the weapon at wire index <paramref name="index"/>, else its id, else null.</summary>
        public string DisplayNameAt(int index)
        {
            var weapons = Weapons;
            if (weapons == null || index < 0 || index >= weapons.Length || weapons[index] == null)
            {
                return null;
            }

            var weapon = weapons[index];
            return !string.IsNullOrEmpty(weapon.DisplayName) ? weapon.DisplayName : weapon.Id;
        }

        public CombatRulesSettings BakeRules() => CombatRulesDefinition.BakeOrDefault(Rules);

        public WeaponDefinition FindWeapon(string id)
        {
            foreach (var weapon in Weapons ?? Array.Empty<WeaponDefinition>())
            {
                if (weapon != null && weapon.Id == id)
                {
                    return weapon;
                }
            }

            return null;
        }

        /// <summary>The catalog index of <paramref name="id"/> (the wire's weapon index), or -1.</summary>
        public int IndexOf(string id)
        {
            var weapons = Weapons ?? Array.Empty<WeaponDefinition>();
            for (var i = 0; i < weapons.Length; i++)
            {
                if (weapons[i] != null && weapons[i].Id == id)
                {
                    return i;
                }
            }

            return -1;
        }

        public AmmoDefinition FindAmmo(string id)
        {
            foreach (var ammo in Ammo ?? Array.Empty<AmmoDefinition>())
            {
                if (ammo != null && ammo.Id == id)
                {
                    return ammo;
                }
            }

            return null;
        }

        /// <summary>The weapon's simulation values with this catalog's rules and its ammo.</summary>
        public WeaponSettings Bake(WeaponDefinition weapon) => weapon.Bake(BakeRules(), FindAmmo(weapon.AmmoId));

        /// <summary>Every problem of the catalog and its definitions, prefixed with the definition's id (empty when fine).</summary>
        public List<string> Validate()
        {
            var problems = new List<string>();
            var rules = BakeRules();
            if (Rules == null)
            {
                problems.Add("No combat rules: the ADR defaults are used.");
            }
            else
            {
                foreach (var problem in Rules.Validate())
                {
                    problems.Add("rules: " + problem);
                }
            }

            var weapons = Weapons ?? Array.Empty<WeaponDefinition>();
            if (weapons.Length > byte.MaxValue)
            {
                problems.Add($"{weapons.Length} weapons: the wire's weapon index is a byte (at most 255).");
            }

            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var weapon in weapons)
            {
                if (weapon == null)
                {
                    problems.Add("An empty weapon entry.");
                    continue;
                }

                if (!ids.Add(weapon.Id))
                {
                    problems.Add($"{weapon.Id}: listed twice.");
                }

                foreach (var problem in weapon.Validate(rules, FindAmmo(weapon.AmmoId)))
                {
                    problems.Add($"{weapon.Id}: {problem}");
                }
            }

            ids.Clear();
            foreach (var ammo in Ammo ?? Array.Empty<AmmoDefinition>())
            {
                if (ammo == null)
                {
                    problems.Add("An empty ammo entry.");
                    continue;
                }

                if (!ids.Add(ammo.Id))
                {
                    problems.Add($"{ammo.Id}: listed twice.");
                }

                foreach (var problem in ammo.Validate())
                {
                    problems.Add($"{ammo.Id}: {problem}");
                }
            }

            if (StarterKit != null)
            {
                foreach (var problem in StarterKit.Validate(this))
                {
                    problems.Add("starter kit: " + problem);
                }
            }

            return problems;
        }

        /// <summary>
        /// The weapon content hash (ADR 005 W14): weapons and ammo sorted by id (ordinal), each by its own hash, then
        /// the combat rules (they change baked values: the semi cap, default region multipliers). Presentation ids,
        /// the starter kit (hashed on its own, <see cref="Describe"/>) and the manifest are not part of it: this is the
        /// hash a published version stores.
        /// </summary>
        public uint ComputeHash() => ComputeHash(Weapons, Ammo, BakeRules());

        public static uint ComputeHash(IReadOnlyList<WeaponDefinition> weapons, IReadOnlyList<AmmoDefinition> ammo,
            in CombatRulesSettings rules)
        {
            var h = StableHash.Begin();
            var sortedWeapons = new List<WeaponDefinition>();
            foreach (var weapon in weapons ?? Array.Empty<WeaponDefinition>())
            {
                if (weapon != null)
                {
                    sortedWeapons.Add(weapon);
                }
            }

            sortedWeapons.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            h = StableHash.Add(h, sortedWeapons.Count);
            foreach (var weapon in sortedWeapons)
            {
                h = StableHash.Add(h, weapon.ComputeHash());
            }

            var sortedAmmo = new List<AmmoDefinition>();
            foreach (var a in ammo ?? Array.Empty<AmmoDefinition>())
            {
                if (a != null)
                {
                    sortedAmmo.Add(a);
                }
            }

            sortedAmmo.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            h = StableHash.Add(h, sortedAmmo.Count);
            foreach (var a in sortedAmmo)
            {
                h = StableHash.Add(h, a.ComputeHash());
            }

            return StableHash.Add(h, CombatRulesDefinition.ComputeHash(rules));
        }

        /// <summary>The published version this catalog is, or 0 when it was never published or changed since ("dirty").</summary>
        public long PublishedVersion =>
            Manifest != null && Manifest.VersionId > 0 && Manifest.ContentHash == StableHash.Format(ComputeHash())
                ? Manifest.VersionId
                : 0;

        /// <summary>
        /// The weapon content hash and the starter kit hash of <paramref name="catalog"/>, or "none" without one (for the
        /// <c>[Defs]</c> line: both are shared prediction input, so server and client must print the same).
        /// </summary>
        public static string Describe(WeaponCatalog catalog)
        {
            if (catalog == null)
            {
                return "weapons none (no catalog on the bootstrap)";
            }

            var version = catalog.PublishedVersion;
            return $"weapons {StableHash.Format(catalog.ComputeHash())} ('{catalog.name}', " +
                   $"{(catalog.Weapons ?? Array.Empty<WeaponDefinition>()).Length} weapons, " +
                   $"{(catalog.Ammo ?? Array.Empty<AmmoDefinition>()).Length} ammo, " +
                   (version > 0 ? $"version {version})" : "version 0 dirty)") +
                   (catalog.StarterKit != null
                       ? $", kit {StableHash.Format(catalog.StarterKit.ComputeHash())}"
                       : ", kit none (players spawn unarmed)");
        }
    }
}
