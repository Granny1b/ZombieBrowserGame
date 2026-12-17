using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Core;
using Game.Net.Combat;
using Game.Player;
using Game.Weapons;
using UnityEditor;
using UnityEngine;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// The sounds of one weapon for the Weapon Creator (ADR 012 E7): what it uses now, use another weapon's, or its own files.
    /// Which sound is heard is decided by <see cref="PlayerAudio.SoundId"/>, as in the game. Own files are copies in the
    /// git-ignored <see cref="LocalSoundSetup.OwnFolder"/>: the files are what lasts, the sound set is made from them.
    /// Errors are exceptions with a message that can be shown to the owner as it is.
    /// </summary>
    public static class WeaponSounds
    {
        /// <summary>Something a weapon does that makes a sound.</summary>
        public sealed class SoundEvent
        {
            /// <summary>The last part of the sound's id; what the methods here take.</summary>
            public readonly string Suffix;
            public readonly string Name;
            public readonly string Help;

            /// <summary>A weapon without this sound is fine.</summary>
            public readonly bool Optional;

            internal SoundEvent(string suffix, string name, string help, bool optional = false) =>
                (Suffix, Name, Help, Optional) = (suffix, name, help, optional);
        }

        /// <summary>What is heard for one event.</summary>
        public readonly struct InUse
        {
            /// <summary>The id of the sound, for <see cref="SetVolume"/>; a borrowed one is shared with the other weapon. Can be null.</summary>
            public readonly string Id;

            /// <summary>Null when nothing is heard.</summary>
            public readonly SoundSet.Sound Sound;

            /// <summary>The owner chose files for this weapon and event (<see cref="RemoveOwn"/> takes them away).</summary>
            public readonly bool OwnFiles;

            /// <summary>The name of the weapon the sound is borrowed from; null when it is this weapon's own or there is none.</summary>
            public readonly string BorrowedFrom;

            internal InUse(string id, SoundSet.Sound sound, bool ownFiles, string borrowedFrom) =>
                (Id, Sound, OwnFiles, BorrowedFrom) = (id, sound, ownFiles, borrowedFrom);
        }

        public const string NotReady = "The game's sounds are not on this PC yet. Run Tools > Setup > Add Sounds To Local Registry first.";

        private static readonly SoundEvent TakenInHands = new SoundEvent("equip", "Taken in the hands", "You switch to the weapon.");

        private static readonly SoundEvent[] Gun =
        {
            new SoundEvent("fire", "Shot", "Every shot, for you and for players near you."),
            new SoundEvent("far", "Shot heard from far away", "What other players hear from 80 metres. Between 35 and 80 metres it mixes with the near shot."),
            new SoundEvent("dryfire", "Click when empty", "You pull the trigger and the magazine is empty."),
            new SoundEvent("reload", "Reload", "The whole reload in one sound. It starts together with the reload."),
            new SoundEvent("rack", "Slide or charging handle (empty reload)", "Only when the magazine was empty, at about two thirds of the reload. Only you hear it.", optional: true),
            new SoundEvent("shell", "One shell goes in", "Once for every shell you load."),
            new SoundEvent("cycle", "Pump or bolt between shots", "About 0.3 seconds after every shot.", optional: true),
            TakenInHands,
        };

        private static readonly SoundEvent[] Melee =
        {
            new SoundEvent("fire", "Swing", "Every swing."),
            new SoundEvent("contact", "Hits a body", "The swing hits a player or a zombie."),
            new SoundEvent("wall", "Hits a wall", "The swing hits a wall, a tree or a car."),
            TakenInHands,
        };

        /// <summary>The sound set exists on this PC. Without it only <see cref="BorrowFrom"/> works.</summary>
        public static bool Ready => LocalSoundSetup.LoadSet() != null;

        /// <summary>A volume was changed and is not in the file yet.</summary>
        public static bool IsUnsaved
        {
            get
            {
                var set = LocalSoundSetup.LoadSet();
                return set != null && EditorUtility.IsDirty(set);
            }
        }

        /// <summary>The events to show for a weapon: those that apply, and any other that still has own files, so they can be removed.</summary>
        public static IReadOnlyList<SoundEvent> Events(WeaponDefinition weapon) =>
            (weapon.IsMelee ? Melee : Gun).Where(e => Applies(weapon, e.Suffix) || OwnFiles(weapon, e.Suffix).Count > 0).ToList();

        /// <summary>Whether a weapon that works like this one makes that sound.</summary>
        public static bool Applies(WeaponDefinition weapon, string suffix)
        {
            if (weapon.IsMelee)
            {
                return Melee.Any(e => e.Suffix == suffix);
            }

            return suffix switch
            {
                "reload" => !weapon.PerShellReload,
                "rack" => !weapon.PerShellReload,
                "shell" => weapon.PerShellReload,
                "cycle" => !weapon.FireModes.Has(FireMode.Auto),
                _ => Gun.Any(e => e.Suffix == suffix),
            };
        }

        public static InUse Current(WeaponDefinition weapon, string suffix)
        {
            var id = PlayerAudio.SoundId(weapon, suffix, Has, FindWeapon);
            var sound = Find(id);
            var heard = sound != null && sound.Clips.Any(c => c != null);
            var borrowed = heard && id != PlayerAudio.OwnSoundId(weapon, suffix);
            return new InUse(id, heard ? sound : null, OwnFiles(weapon, suffix).Count > 0, borrowed ? WeaponName(id) : null);
        }

        /// <summary>Guns borrow from guns, melee weapons from melee weapons.</summary>
        public static bool CanBorrow(WeaponDefinition weapon, WeaponDefinition donor) =>
            weapon != null && donor != null && weapon != donor && weapon.IsMelee == donor.IsMelee;

        /// <summary>
        /// The weapon sounds like <paramref name="donor"/> from now on (with Undo). An event for which the weapon has its own
        /// sound keeps that one (<see cref="InUse.BorrowedFrom"/> is null there): a starter weapon, or files the owner chose.
        /// </summary>
        public static void BorrowFrom(WeaponDefinition weapon, WeaponDefinition donor)
        {
            if (!CanBorrow(weapon, donor))
            {
                throw new ArgumentException("A gun can only use the sounds of another gun, and a melee weapon those of another melee weapon.");
            }

            if (LeadsTo(donor, weapon))
            {
                throw new ArgumentException($"{donor.DisplayName} uses the sounds of {weapon.DisplayName}. Choose another weapon.");
            }

            Undo.RecordObject(weapon, "Use Sounds Of " + donor.DisplayName);
            weapon.FireSoundId = Effective(donor, "fire", donor.FireSoundId);
            weapon.DryFireSoundId = weapon.IsMelee ? string.Empty : Effective(donor, "dryfire", donor.DryFireSoundId);
            weapon.ReloadSoundId = weapon.IsMelee ? string.Empty : Effective(donor, "reload", donor.ReloadSoundId);
            EditorUtility.SetDirty(weapon);
        }

        /// <summary>The donor, or one it borrows from in turn, borrows from this weapon: they would wait for each other's sounds.</summary>
        private static bool LeadsTo(WeaponDefinition donor, WeaponDefinition weapon)
        {
            for (var steps = 0; donor != null && steps < 8; steps++)
            {
                var next = string.IsNullOrEmpty(donor.FireSoundId) ? null : LocalSoundSetup.WeaponIdOf(donor.FireSoundId);
                if (next == null || next == donor.Id)
                {
                    return false;
                }

                if (next == weapon.Id)
                {
                    return true;
                }

                donor = FindWeapon(next);
            }

            return false;
        }

        // On a PC without the sounds nothing can be looked up: then what the donor's asset says.
        private static string Effective(WeaponDefinition donor, string suffix, string named)
        {
            var id = PlayerAudio.SoundId(donor, suffix, Has, FindWeapon);
            return Has(id) || string.IsNullOrEmpty(named) ? id : named;
        }

        /// <summary>
        /// Gives the weapon its own sound for an event: copies of <paramref name="sourcePaths"/> (files of the project or from
        /// anywhere on the PC, which stay as they are; one is picked at random each time) in place of the own files it had. The
        /// old ones go to the recycle bin; there is no Undo, so the window asks first when there are any.
        /// </summary>
        public static void SetOwn(WeaponDefinition weapon, string suffix, IReadOnlyList<string> sourcePaths)
        {
            RequireSet();
            if (sourcePaths == null || sourcePaths.Count == 0)
            {
                throw new ArgumentException("Choose at least one sound file.");
            }

            foreach (var source in sourcePaths)
            {
                if (!File.Exists(source))
                {
                    throw new FileNotFoundException($"There is no file {source}.");
                }

                if (!LocalSoundSetup.IsSoundFile(source))
                {
                    throw new ArgumentException($"{Path.GetFileName(source)} is not a sound the game can use. Use wav, ogg, mp3 or aif.");
                }
            }

            var id = PlayerAudio.OwnSoundId(weapon, suffix);
            var old = OwnFiles(weapon, suffix);
            var targets = OwnPaths(id, sourcePaths, old);
            LocalAssetRegistrySetup.EnsureFolder(LocalSoundSetup.OwnFolder);

            // First the new ones, then the old ones go: a file that cannot be used changes nothing.
            var made = new List<string>();
            try
            {
                for (var i = 0; i < targets.Count; i++)
                {
                    File.Copy(sourcePaths[i], targets[i]);
                    made.Add(targets[i]);
                    File.SetAttributes(targets[i], FileAttributes.Normal);
                    AssetDatabase.ImportAsset(targets[i], ImportAssetOptions.ForceSynchronousImport);
                    if (AssetDatabase.LoadAssetAtPath<AudioClip>(targets[i]) == null)
                    {
                        throw new InvalidOperationException($"Unity cannot read {Path.GetFileName(sourcePaths[i])} as a sound.");
                    }
                }
            }
            catch
            {
                foreach (var path in made)
                {
                    AssetDatabase.DeleteAsset(path);
                }

                throw;
            }

            Trash(old);
            LocalSoundSetup.Refresh(id, weapon.IsMelee);
        }

        /// <summary>
        /// Takes the own files of an event away (to the recycle bin): the weapon then sounds as before them. Only files in
        /// <see cref="LocalSoundSetup.OwnFolder"/>. No Undo, so the window asks first.
        /// </summary>
        public static void RemoveOwn(WeaponDefinition weapon, string suffix)
        {
            RequireSet();
            Trash(OwnFiles(weapon, suffix));
            LocalSoundSetup.Refresh(PlayerAudio.OwnSoundId(weapon, suffix), weapon.IsMelee);
        }

        /// <summary>The files the owner chose for this weapon and event, empty when none.</summary>
        public static IReadOnlyList<string> OwnFiles(WeaponDefinition weapon, string suffix)
        {
            var id = PlayerAudio.OwnSoundId(weapon, suffix);
            return LocalSoundSetup.Files(LocalSoundSetup.OwnFolder).Where(f => LocalSoundSetup.IdOf(Path.GetFileNameWithoutExtension(f)) == id).ToList();
        }

        /// <summary>
        /// Where the copies go: <c>&lt;sound id&gt;_NN</c>, with numbers the <paramref name="old"/> files do not have. Throws for
        /// a place that git would see (bought sounds must never get there).
        /// </summary>
        public static IReadOnlyList<string> OwnPaths(string soundId, IEnumerable<string> sources, IEnumerable<string> old)
        {
            var taken = new HashSet<string>(old.Select(f => Path.GetFileNameWithoutExtension(f)), StringComparer.OrdinalIgnoreCase);
            var paths = new List<string>();
            var number = 0;
            foreach (var source in sources)
            {
                string name;
                do
                {
                    name = $"{soundId}_{++number:00}";
                }
                while (taken.Contains(name));

                var path = $"{LocalSoundSetup.OwnFolder}/{name}{Path.GetExtension(source).ToLowerInvariant()}";
                if (name.IndexOfAny(new[] { '/', '\\' }) >= 0 || !LocalAssetBuildRules.IsPaidAsset(path))
                {
                    throw new InvalidOperationException($"{path} is not in the folder for sounds that stay on this PC.");
                }

                paths.Add(path);
            }

            return paths;
        }

        /// <summary>0..1; 0 when there is no such sound. <paramref name="soundId"/> is <see cref="InUse.Id"/>.</summary>
        public static float GetVolume(string soundId) => Find(soundId)?.Volume ?? 0f;

        /// <summary>With Undo. A borrowed sound changes for every weapon that uses it.</summary>
        public static void SetVolume(string soundId, float volume)
        {
            var set = RequireSet();
            var sound = Find(soundId);
            if (sound == null)
            {
                throw new ArgumentException("There is no sound to make louder or softer.");
            }

            Undo.RecordObject(set, "Sound Volume");
            sound.Volume = Mathf.Clamp01(volume);
            EditorUtility.SetDirty(set);
        }

        private static SoundSet RequireSet()
        {
            var set = LocalSoundSetup.LoadSet();
            return set != null ? set : throw new InvalidOperationException(NotReady);
        }

        private static bool Has(string id) => Find(id) != null;

        // Not SoundSet.Find: an Undo can replace the sounds behind its lookup.
        private static SoundSet.Sound Find(string id)
        {
            var set = LocalSoundSetup.LoadSet();
            return set != null && !string.IsNullOrEmpty(id) ? set.Sounds.Find(s => s.Id == id) : null;
        }

        private static string WeaponName(string soundId)
        {
            var id = LocalSoundSetup.WeaponIdOf(soundId);
            var weapon = id != null ? FindWeapon(id) : null;
            return weapon != null ? weapon.DisplayName : "another weapon";
        }

        private static WeaponDefinition FindWeapon(string id)
        {
            var catalog = AssetDatabase.LoadAssetAtPath<WeaponCatalog>(StarterWeaponsGenerator.CatalogPath);
            return catalog != null ? catalog.FindWeapon(id) : null;
        }

        private static void Trash(IEnumerable<string> ownFiles)
        {
            foreach (var file in ownFiles)
            {
                if (!AssetDatabase.MoveAssetToTrash(file))
                {
                    throw new InvalidOperationException($"Could not remove {file}. Is it open in another program?");
                }
            }
        }
    }
}
