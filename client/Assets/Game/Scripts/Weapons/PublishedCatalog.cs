using System;
using System.Collections.Generic;
using System.Linq;
using Game.Contracts.Content;
using Game.Net;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Weapons
{
    /// <summary>
    /// The catalog of a published version (ADR 040): a copy of the build's catalog with the numbers of the version in it. The
    /// build's own definitions are never written to: in the editor they are the owner's files.
    /// </summary>
    public static class PublishedCatalog
    {
        /// <summary>
        /// Null when the version cannot be played with this build; <paramref name="problems"/> says why. Server and client
        /// decide it with the same code and the same data, so they decide the same.
        /// </summary>
        /// <param name="moreChecks">What other content makes of these weapons (items); null = nothing else to ask.</param>
        public static WeaponCatalog TryMake(WeaponCatalog build, ContentSnapshotResponse snapshot, List<string> problems,
            Func<WeaponCatalog, IEnumerable<string>> moreChecks = null)
        {
            var before = problems.Count;
            if (build == null || snapshot?.version == null || snapshot.version.id <= 0 || snapshot.rules == null || snapshot.weapons == null || snapshot.ammo == null)
            {
                problems.Add("There is no complete version.");
                return null;
            }

            if (snapshot.schemaVersion != ContentSchema.Version)
            {
                problems.Add($"It has layout {snapshot.schemaVersion}, this build knows {ContentSchema.Version}.");
                return null;
            }

            CompareIds("weapon", Ids(build.Weapons, w => w.Id), Array.ConvertAll(snapshot.weapons, w => w?.id), problems);
            CompareIds("ammo", Ids(build.Ammo, a => a.Id), Array.ConvertAll(snapshot.ammo, a => a?.id), problems);
            for (var i = 0; problems.Count == before && i < snapshot.weapons.Length; i++)
            {
                problems.AddRange(WhatNeedsABuild(build.Weapons[i], snapshot.weapons[i]).Select(what => $"{snapshot.weapons[i].id}: {what} is not that of this build."));
            }

            if (problems.Count > before)
            {
                return null;
            }

            var copy = Copy(build);
            Fill(copy, snapshot, problems);
            var hash = StableHash.Format(copy.ComputeHash());
            if (hash != snapshot.version.contentHash)
            {
                problems.Add($"Its numbers make {hash}, but {snapshot.version.contentHash} was published: this build knows other numbers.");
            }

            problems.AddRange(copy.Validate());
            var parts = AttachmentCatalog.Load();
            if (parts != null)
            {
                problems.AddRange(parts.Validate(copy)); // a part may not make a weapon faster than it fires
            }

            if (moreChecks != null && problems.Count == before)
            {
                problems.AddRange(moreChecks(copy));
            }

            if (problems.Count == before)
            {
                return copy;
            }

            Drop(copy);
            return null;
        }

        /// <summary>What of a weapon cannot come with a published version, because items, models and parts of the build belong to it.</summary>
        public static IEnumerable<string> WhatNeedsABuild(WeaponDefinition build, WeaponDefinitionDto published)
        {
            if (WeaponContentMapper.ToWire(build.Class) != published.weaponClass)
            {
                yield return "the type";
            }

            if (WeaponContentMapper.ToWire(build.Slot) != published.slot)
            {
                yield return "the place where it is carried";
            }

            if (!WeaponContentMapper.ToWire(build.AttachmentSlots).SequenceEqual(published.attachmentSlots ?? Array.Empty<string>()))
            {
                yield return "the list of places for parts";
            }
        }

        /// <summary>The place in the list is a number on the wire and ids are in saved characters, so both lists must be equal.</summary>
        public static void CompareIds(string kind, IReadOnlyList<string> build, IReadOnlyList<string> published, List<string> problems)
        {
            foreach (var id in build.Where(id => !published.Contains(id)))
            {
                problems.Add($"{kind} {id} is missing in it.");
            }

            foreach (var id in published.Where(id => !build.Contains(id)))
            {
                problems.Add($"{kind} {id ?? "(empty)"} is not in this build.");
            }

            if (build.All(published.Contains) && published.All(build.Contains) && !build.SequenceEqual(published))
            {
                problems.Add($"The {kind} list has another order.");
            }
        }

        /// <summary>A catalog of its own with everything that can hold a number: weapons, ammo, rules, and the kit that points at them.</summary>
        public static WeaponCatalog Copy(WeaponCatalog source)
        {
            var copy = Clone(source);
            copy.Weapons = Array.ConvertAll(source.Weapons ?? Array.Empty<WeaponDefinition>(), Clone);
            copy.Ammo = Array.ConvertAll(source.Ammo ?? Array.Empty<AmmoDefinition>(), Clone);
            copy.Rules = source.Rules != null ? Clone(source.Rules) : ScriptableObject.CreateInstance<CombatRulesDefinition>();
            copy.Manifest = ScriptableObject.CreateInstance<ContentManifest>();
            if (source.StarterKit != null)
            {
                // The kit is baked from the definitions it points at, so it must not point at the build's.
                var kit = copy.StarterKit = Clone(source.StarterKit);
                kit.Primary = Same(kit.Primary);
                kit.Secondary = Same(kit.Secondary);
                kit.Sidearm = Same(kit.Sidearm);
                kit.Melee = Same(kit.Melee);
                kit.Reserves = Array.ConvertAll(kit.Reserves ?? Array.Empty<StarterKitDefinition.AmmoReserve>(), r =>
                {
                    r.Ammo = r.Ammo != null ? copy.FindAmmo(r.Ammo.Id) : null;
                    return r;
                });
            }

            return copy;

            WeaponDefinition Same(WeaponDefinition weapon) => weapon != null ? copy.FindWeapon(weapon.Id) : null;
        }

        /// <summary>Everything <see cref="Copy"/> made.</summary>
        public static void Drop(WeaponCatalog copy)
        {
            foreach (var part in copy.Weapons.Cast<Object>().Concat(copy.Ammo).Append(copy.Rules).Append(copy.StarterKit).Append(copy.Manifest).Append(copy))
            {
                if (part != null)
                {
                    Object.DestroyImmediate(part);
                }
            }
        }

        private static void Fill(WeaponCatalog copy, ContentSnapshotResponse snapshot, List<string> problems)
        {
            for (var i = 0; i < copy.Weapons.Length; i++)
            {
                ApplyNumbers(snapshot.weapons[i], copy.Weapons[i], problems);
            }

            for (var i = 0; i < copy.Ammo.Length; i++)
            {
                ApplyNumbers(snapshot.ammo[i], copy.Ammo[i]);
            }

            WeaponContentMapper.Apply(snapshot.rules, copy.Rules, problems);
            copy.Manifest.VersionId = snapshot.version.id;
            copy.Manifest.ContentHash = snapshot.version.contentHash;
            copy.Manifest.PublishedAt = snapshot.version.publishedAt ?? string.Empty;
        }

        /// <summary>
        /// The numbers of a published weapon. Its name, type, place, models and sounds stay as they are: the items carry the same
        /// ones, and nothing new could be shown.
        /// </summary>
        public static void ApplyNumbers(WeaponDefinitionDto dto, WeaponDefinition weapon, List<string> problems)
        {
            var old = Clone(weapon);
            WeaponContentMapper.Apply(dto, weapon, problems);
            weapon.DisplayName = old.DisplayName;
            weapon.Class = old.Class;
            weapon.Slot = old.Slot;
            weapon.AttachmentSlots = old.AttachmentSlots;
            weapon.ModelId = old.ModelId;
            weapon.IconId = old.IconId;
            weapon.FireSoundId = old.FireSoundId;
            weapon.DryFireSoundId = old.DryFireSoundId;
            weapon.ReloadSoundId = old.ReloadSoundId;
            weapon.MuzzleFlashFxId = old.MuzzleFlashFxId;
            weapon.TracerFxId = old.TracerFxId;
            weapon.ImpactFxId = old.ImpactFxId;
            Object.DestroyImmediate(old);
        }

        public static void ApplyNumbers(AmmoDefinitionDto dto, AmmoDefinition ammo)
        {
            var (name, model) = (ammo.DisplayName, ammo.ModelId);
            WeaponContentMapper.Apply(dto, ammo);
            (ammo.DisplayName, ammo.ModelId) = (name, model);
        }

        private static string[] Ids<T>(T[] list, Func<T, string> id)
            where T : Object => Array.ConvertAll(list ?? Array.Empty<T>(), entry => entry != null ? id(entry) : null);

        private static T Clone<T>(T source)
            where T : Object
        {
            if (source == null)
            {
                return null;
            }

            var copy = Object.Instantiate(source);
            copy.name = source.name;
            return copy;
        }
    }
}
