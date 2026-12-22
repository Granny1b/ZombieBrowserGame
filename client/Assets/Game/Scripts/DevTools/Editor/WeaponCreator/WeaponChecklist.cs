using System;
using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
using Game.Inventory.Editor;
using Game.Weapons;
using UnityEditor;
using UnityEngine;
using Entry = Game.Weapons.WeaponVisualDefinition.Entry;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>What a weapon still needs until players can use it, as a list the owner can work through.</summary>
    public static class WeaponChecklist
    {
        public enum State
        {
            Done,
            Missing,

            /// <summary>Works as it is, and could be better.</summary>
            CanStay,
        }

        public readonly struct Step
        {
            public readonly string Name, Text;
            public readonly State State;

            /// <summary>The page where it is done; null = the button "Try it".</summary>
            public readonly WeaponCreatorWindow.Tab? Page;

            public Step(string name, State state, string text, WeaponCreatorWindow.Tab? page) => (Name, State, Text, Page) = (name, state, text, page);
        }

        /// <summary>What is known about a weapon. <see cref="Look"/> collects it.</summary>
        public struct Facts
        {
            public int Problems;
            public bool HasOwnModel, HasIcon, IsMelee, KnowsSounds, WasTried;

            /// <summary>The weapon it looks like while it has no model of its own.</summary>
            public string LooksLike;

            /// <summary>The weapon whose hands it still has on a model of its own, null when they were fitted or moved.</summary>
            public string HandsOf;

            /// <summary>The names of the sounds it does not have.</summary>
            public string[] MissingSounds;

            public bool HasOwnSounds;
            public int LootLists;

            /// <summary>Its ammo when nobody can find that, else null.</summary>
            public string AmmoNobodyFinds;
        }

        public static List<Step> Steps(in Facts f)
        {
            var steps = new List<Step>
            {
                f.Problems == 0
                    ? new Step("Numbers", State.Done, "The game accepts all numbers.", WeaponCreatorWindow.Tab.DamageAndFire)
                    : new Step("Numbers", State.Missing, f.Problems == 1 ? "One thing is wrong. It is written in red at the top." : $"{f.Problems} things are wrong. They are written in red at the top.",
                        WeaponCreatorWindow.Tab.DamageAndFire),
                f.HasOwnModel
                    ? new Step("Model", State.Done, "It has a model of its own.", WeaponCreatorWindow.Tab.Model)
                    : new Step("Model", State.CanStay, $"It looks like {f.LooksLike ?? "another weapon"}. Choose a model to tell them apart.", WeaponCreatorWindow.Tab.Model),
            };

            if (f.HasOwnModel)
            {
                steps.Add(f.HandsOf == null
                    ? new Step("Hands", State.Done, "The hands were put on this model.", WeaponCreatorWindow.Tab.Model)
                    : new Step("Hands", State.Missing, $"The hands are still where {f.HandsOf} has them. Press \"Fit the hands\" there.", WeaponCreatorWindow.Tab.Model));
            }

            steps.Add(f.HasIcon
                ? new Step("Picture", State.Done, "It has a picture for the backpack.", WeaponCreatorWindow.Tab.Model)
                : new Step("Picture", State.Missing, "It has no picture for the backpack on this computer.", WeaponCreatorWindow.Tab.Model));

            if (!f.KnowsSounds)
            {
                steps.Add(new Step("Sounds", State.CanStay, WeaponSounds.NotReady, WeaponCreatorWindow.Tab.Sounds));
            }
            else if (f.MissingSounds != null && f.MissingSounds.Length > 0)
            {
                steps.Add(new Step("Sounds", State.Missing, "Silent: " + string.Join(", ", f.MissingSounds) + ".", WeaponCreatorWindow.Tab.Sounds));
            }
            else
            {
                steps.Add(f.HasOwnSounds
                    ? new Step("Sounds", State.Done, "It can be heard, with sounds of its own.", WeaponCreatorWindow.Tab.Sounds)
                    : new Step("Sounds", State.CanStay, "It sounds like another weapon. Your own sounds go here.", WeaponCreatorWindow.Tab.Sounds));
            }

            steps.Add(f.LootLists > 0
                ? new Step("Finding it", State.Done, f.LootLists == 1 ? "It is in one loot list." : $"It is in {f.LootLists} loot lists.", WeaponCreatorWindow.Tab.WhereToFindIt)
                : new Step("Finding it", State.Missing, "It is in no loot list, so nobody can find one.", WeaponCreatorWindow.Tab.WhereToFindIt));
            if (!f.IsMelee && f.AmmoNobodyFinds != null)
            {
                steps.Add(new Step("Finding ammo", State.Missing, $"Nobody can find {f.AmmoNobodyFinds}. Put it in a loot list with \"Kinds of ammo...\".", WeaponCreatorWindow.Tab.Handling));
            }

            steps.Add(f.WasTried
                ? new Step("Trying it", State.Done, "You had it in your hands in the game.", null)
                : new Step("Trying it", State.Missing, "Nobody shot with it yet.", null));
            return steps;
        }

        /// <param name="problems">How many things the checks found on this weapon.</param>
        public static Facts Look(WeaponCatalog catalog, WeaponDefinition weapon, int problems)
        {
            var facts = new Facts
            {
                Problems = problems,
                IsMelee = weapon.IsMelee,
                HasOwnModel = WeaponModelSetup.HasOwnModel(weapon) || WeaponVisualsGenerator.IsStarter(weapon.Id),
                HasIcon = LocalHudSetup.HasIcon(weapon.IconId),
                KnowsSounds = WeaponSounds.Ready,
                MissingSounds = Array.Empty<string>(),
                WasTried = WasTried(weapon.Id),
            };
            facts.LooksLike = facts.HasOwnModel ? null
                : catalog.Weapons.Where(w => w != null && w != weapon && w.ModelId == weapon.ModelId).Select(WeaponWords.Name).FirstOrDefault();
            if (WeaponModelSetup.TryFindOwn(weapon, out var entry))
            {
                facts.HandsOf = HandsOf(catalog, WeaponVisualsGenerator.Ensure(), entry);
            }

            if (facts.KnowsSounds)
            {
                var sounds = WeaponSounds.Events(weapon);
                facts.MissingSounds = sounds.Where(s => !s.Optional && WeaponSounds.Current(weapon, s.Suffix).Sound == null).Select(s => s.Name.ToLowerInvariant()).ToArray();
                facts.HasOwnSounds = WeaponVisualsGenerator.IsStarter(weapon.Id) || sounds.Any(s => WeaponSounds.Current(weapon, s.Suffix).OwnFiles);
            }

            var tables = ItemContentGenerator.FindTables();
            facts.LootLists = tables.Count(t => t.Rows.Any(r => r.Id == weapon.Id));
            var ammo = weapon.IsMelee ? null : catalog.FindAmmo(weapon.AmmoId);
            if (ammo != null && !tables.Any(t => t.Rows.Any(r => r.Id == ammo.Id)))
            {
                facts.AmmoNobodyFinds = AmmoCreation.Name(ammo);
            }

            return facts;
        }

        /// <summary>
        /// The weapon that has the same hands to the last digit, or null. A new model starts with the hands of an example; after
        /// fitting or moving them they are its own.
        /// </summary>
        public static string HandsOf(WeaponCatalog catalog, WeaponVisualDefinition visuals, Entry entry)
        {
            foreach (var other in visuals.Entries)
            {
                if (other.ModelId != entry.ModelId && !string.IsNullOrEmpty(other.PrefabName) && other.GripPosition == entry.GripPosition &&
                    other.GripEuler == entry.GripEuler && JsonUtility.ToJson(other.GripShape) == JsonUtility.ToJson(entry.GripShape))
                {
                    var weapon = catalog.Weapons.FirstOrDefault(w => w != null && w.ModelId == other.ModelId) ?? catalog.FindWeapon(other.ModelId);
                    return weapon != null ? WeaponWords.Name(weapon) : "another weapon";
                }
            }

            return null;
        }

        // Kept for this computer only (UserSettings): it is about the owner, not about the weapon.
        private static string TriedKey(string weaponId) => "ZombieGrandZ.Tried." + weaponId;

        public static bool WasTried(string weaponId) => !string.IsNullOrEmpty(EditorUserSettings.GetConfigValue(TriedKey(weaponId)));

        public static void SetTried(string weaponId, bool tried) => EditorUserSettings.SetConfigValue(TriedKey(weaponId), tried ? "1" : string.Empty);
    }
}
