using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Core;
using Game.Weapons;
using Game.Zombies;
using UnityEditor;
using UnityEngine;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Puts the owner's sounds in the git-ignored local registry: the <see cref="SoundSet"/> of the game
    /// (<see cref="GameAudio.SetId"/>) and the zombies' bank. The clips are made from bought packs by
    /// <c>tools/audio/build_sounds.py</c> and lie in <see cref="SourceFolder"/> as <c>&lt;id&gt;_NN.wav</c>; they never enter git
    /// and the server build leaves them out like the rest of the local registry. Clips the owner chose for a weapon
    /// (<see cref="WeaponSounds"/>) lie in <see cref="OwnFolder"/> under the same kind of name and take the place of all clips
    /// of that id. Run it again after making the sounds anew: values tuned in the inspector are kept, only new ids get the
    /// values below.
    /// </summary>
    public static class LocalSoundSetup
    {
        public const string SourceFolder = "Assets/ThirdParty/GrandZ/Sound";

        /// <summary>The owner's own clips. The sound script never writes here.</summary>
        public const string OwnFolder = SourceFolder + "/Own";

        public const string SoundFolder = LocalAssetRegistrySetup.LocalFolder + "/Sound";
        public const string SetPath = SoundFolder + "/GameSounds.asset";
        public const string ZombieBankPath = SoundFolder + "/InfectedBank.asset";

        /// <summary>The bank of the sound designer: only its cue sheet (when each animation makes which sound) is used.</summary>
        public const string ZombieSheetPath = SourceFolder + "/InfectedBank.asset";

        private const string ZombiePrefix = "sfx.zombie.";
        private const string WeaponPrefix = "sfx.weapon.";
        private const string Tag = "[Local sounds]";
        private static readonly Regex Numbered = new Regex(@"^(?<id>.+)_\d+$");
        private static readonly string[] Extensions = { ".wav", ".ogg", ".mp3", ".aif", ".aiff" };

        [MenuItem("Tools/Setup/Add Sounds To Local Registry", priority = 7)]
        public static void CreateFromMenu() => EditorTaskRunner.Run("Add Sounds", Create);

        /// <summary>Batch-mode entry point.</summary>
        public static void CreateFromCommandLine() => EditorTaskRunner.Run("Add Sounds", Create);

        private static void Create()
        {
            LocalAssetBuildRules.RestoreAfterServerBuild();
            LocalAssetRegistrySetup.EnsureFolder(LocalAssetRegistrySetup.ResourcesFolder);
            LocalAssetRegistrySetup.EnsureFolder(SoundFolder);
            var registry = AssetDatabase.LoadAssetAtPath<AssetRegistry>(LocalAssetRegistrySetup.RegistryPath);
            if (registry == null)
            {
                registry = ScriptableObject.CreateInstance<AssetRegistry>();
                AssetDatabase.CreateAsset(registry, LocalAssetRegistrySetup.RegistryPath);
            }

            if (!AddTo(registry))
            {
                throw new InvalidOperationException($"No sounds in {SourceFolder}: run tools/audio/build_sounds.py first.");
            }
        }

        /// <summary>Adds or refreshes the sounds; false (and the game stays silent) when they are not on this PC.</summary>
        internal static bool AddTo(AssetRegistry registry)
        {
            var clips = Clips();
            if (clips.Count == 0)
            {
                Debug.LogWarning($"{Tag} no sounds in {SourceFolder}.");
                return false;
            }

            LocalAssetRegistrySetup.EnsureFolder(SoundFolder);

            var set = LoadOrCreate<SoundSet>(SetPath);
            Merge(set, clips, IsMeleeSound);
            Undo.ClearUndo(set); // older steps name places in a list that is another one now
            EditorUtility.SetDirty(set);
            registry.Set(new AssetRegistry.Entry { Id = GameAudio.SetId, Data = set, Scale = 1f });

            var bank = ZombieBank(clips);
            if (bank != null)
            {
                registry.Set(new AssetRegistry.Entry { Id = ModularZombieView.SoundBankId, Data = bank, Scale = 1f });
            }

            EditorUtility.SetDirty(registry);
            AssetDatabase.SaveAssets();
            AssetRegistry.ResetLocalOverrideCache();
            Debug.Log($"{Tag} {set.Sounds.Count} sounds with {set.Sounds.Sum(s => s.Clips.Length)} clips in {SetPath}; zombies: " +
                      (bank != null ? $"{bank.sheet.groups.Sum(g => g.clips.Length)} clips, {bank.sheet.tracks.Length} animations" : "no cue sheet") +
                      ". All of it is git-ignored.");
            return true;
        }

        private static T LoadOrCreate<T>(string path) where T : ScriptableObject
        {
            var asset = AssetDatabase.LoadAssetAtPath<T>(path);
            if (asset == null)
            {
                asset = ScriptableObject.CreateInstance<T>();
                AssetDatabase.CreateAsset(asset, path);
            }

            return asset;
        }

        /// <summary>The sound set of this PC, or null when the sounds were never added here.</summary>
        internal static SoundSet LoadSet()
        {
            var set = AssetDatabase.LoadAssetAtPath<SoundSet>(SetPath);
            if (set != null && DropOldDelays(set))
            {
                EditorUtility.SetDirty(set);
                AssetDatabase.SaveAssetIfDirty(set);
            }

            return set;
        }

        /// <summary>
        /// Sets from before ADR 012 start the slide sound late; <see cref="Game.Player.PlayerAudio.RackAt"/> follows each weapon's reload
        /// instead. True when there was something to change.
        /// </summary>
        public static bool DropOldDelays(SoundSet set)
        {
            var old = set.Sounds.FindAll(s => s.Delay > 0f && s.Id.StartsWith(WeaponPrefix, StringComparison.Ordinal) &&
                                              s.Id.EndsWith(".rack", StringComparison.Ordinal));
            old.ForEach(s => s.Delay = 0f);
            return old.Count > 0;
        }

        /// <summary>
        /// Takes over the clips: known ids keep the values tuned by the owner, new ones get <see cref="Defaults"/>, ids without
        /// clips go. The zombies' sounds have a bank of their own.
        /// </summary>
        public static void Merge(SoundSet set, IReadOnlyDictionary<string, AudioClip[]> clips, Func<string, bool> isMelee)
        {
            foreach (var pair in clips.Where(p => !p.Key.StartsWith(ZombiePrefix, StringComparison.Ordinal)))
            {
                Put(set, pair.Key, pair.Value, isMelee(pair.Key));
            }

            set.Sounds.RemoveAll(s => !clips.ContainsKey(s.Id));
            DropOldDelays(set);
            Sorted(set);
        }

        /// <summary>The same for one sound, after its files changed: from the owner's clips, else the made ones, else it goes.</summary>
        internal static void Refresh(string id, bool melee)
        {
            var set = LoadSet();
            if (FilesById(Files(SourceFolder), Files(OwnFolder)).TryGetValue(id, out var files))
            {
                files.ForEach(Import);
                Put(set, id, Load(files), melee);
            }
            else
            {
                set.Sounds.RemoveAll(s => s.Id == id);
            }

            Sorted(set);
            Undo.ClearUndo(set); // as in AddTo
            EditorUtility.SetDirty(set);
            AssetDatabase.SaveAssetIfDirty(set);
        }

        private static void Put(SoundSet set, string id, AudioClip[] clips, bool melee)
        {
            var sound = set.Sounds.Find(s => s.Id == id);
            if (sound == null)
            {
                set.Sounds.Add(sound = Defaults(id, melee));
            }

            sound.Clips = clips;
        }

        private static void Sorted(SoundSet set)
        {
            set.Sounds.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            set.Changed();
        }

        private static SortedDictionary<string, AudioClip[]> Clips()
        {
            var found = new SortedDictionary<string, AudioClip[]>(StringComparer.Ordinal);
            var files = FilesById(Files(SourceFolder), Files(OwnFolder));
            if (files.Count == 0)
            {
                return found;
            }

            AssetDatabase.Refresh();
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (var file in files.Values.SelectMany(f => f))
                {
                    Import(file);
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }

            foreach (var pair in files)
            {
                found.Add(pair.Key, Load(pair.Value));
            }

            return found;
        }

        private static AudioClip[] Load(IEnumerable<string> files) =>
            files.Select(f => AssetDatabase.LoadAssetAtPath<AudioClip>(f)).Where(c => c != null).ToArray();

        /// <summary>The sound files in a folder, not in the folders below it.</summary>
        internal static List<string> Files(string folder) =>
            Directory.Exists(folder)
                ? Directory.GetFiles(folder).Where(IsSoundFile).Select(f => f.Replace('\\', '/')).ToList()
                : new List<string>();

        public static bool IsSoundFile(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

        /// <summary>The files of each sound id. An id with a file of the owner's has only those, never a mix with the made ones.</summary>
        public static SortedDictionary<string, List<string>> FilesById(IEnumerable<string> made, IEnumerable<string> own)
        {
            var found = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var files in new[] { made, own })
            {
                foreach (var group in files.GroupBy(f => IdOf(Path.GetFileNameWithoutExtension(f))))
                {
                    found[group.Key] = group.OrderBy(f => f, StringComparer.Ordinal).ToList();
                }
            }

            return found;
        }

        internal static string IdOf(string fileName) => Numbered.Match(fileName) is { Success: true } match ? match.Groups["id"].Value : fileName;

        /// <summary>The weapon a sound belongs to (weapon.ar_carbine for sfx.weapon.ar_carbine.fire), or null.</summary>
        internal static string WeaponIdOf(string soundId) =>
            soundId.StartsWith(WeaponPrefix, StringComparison.Ordinal) ? soundId.Substring(4, soundId.LastIndexOf('.') - 4) : null;

        private static bool IsMeleeSound(string soundId)
        {
            var id = WeaponIdOf(soundId);
            var catalog = id != null ? AssetDatabase.LoadAssetAtPath<WeaponCatalog>(StarterWeaponsGenerator.CatalogPath) : null;
            var weapon = catalog != null ? catalog.FindWeapon(id) : null;
            return weapon != null && weapon.IsMelee;
        }

        // Ready in memory, so a shot starts in its frame. Small: Vorbis on desktop, AAC in browsers.
        private static void Import(string path)
        {
            if (!(AssetImporter.GetAtPath(path) is AudioImporter importer))
            {
                return;
            }

            var settings = importer.defaultSampleSettings;
            if (importer.forceToMono && settings.loadType == AudioClipLoadType.DecompressOnLoad && settings.compressionFormat == AudioCompressionFormat.Vorbis &&
                settings.preloadAudioData && Mathf.Approximately(settings.quality, 0.7f))
            {
                return;
            }

            importer.forceToMono = true;
            var serialized = new SerializedObject(importer); // keep the levels the sound script made
            var normalize = serialized.FindProperty("m_Normalize");
            if (normalize != null)
            {
                normalize.boolValue = false;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }

            settings.loadType = AudioClipLoadType.DecompressOnLoad;
            settings.compressionFormat = AudioCompressionFormat.Vorbis;
            settings.quality = 0.7f;
            settings.preloadAudioData = true;
            importer.defaultSampleSettings = settings;
            importer.SaveAndReimport();
        }

        /// <summary>The first mix. The clips already have their levels to each other; the guns leave room for what is on top.</summary>
        public static SoundSet.Sound Defaults(string id, bool melee)
        {
            var sound = new SoundSet.Sound { Id = id, Volume = 0.9f };
            var last = id.Substring(id.LastIndexOf('.') + 1);
            if (id.StartsWith(WeaponPrefix, StringComparison.Ordinal))
            {
                switch (last)
                {
                    case "fire" when melee:
                        Set(sound, 0.9f, 0.06f, 1.5f, 18f, 3, 6);
                        break;
                    case "fire":
                        Set(sound, 0.62f, 0.035f, 5f, 130f, 5, 9);
                        sound.Duck = 0.45f;
                        sound.Travels = true;
                        break;
                    case "far":
                        Set(sound, 0.9f, 0.05f, 60f, 420f, 6, 5);
                        sound.Travels = true;
                        break;
                    case "contact":
                        Set(sound, 1f, 0.06f, 3f, 35f, 3, 8);
                        sound.Duck = 0.3f;
                        break;
                    case "wall":
                        Set(sound, 0.8f, 0.06f, 3f, 35f, 3, 7);
                        break;
                    default: // dry fire, reload, rack, shell, cycle, equip
                        Set(sound, 0.95f, 0.025f, 1.5f, 22f, 3, 7);
                        break;
                }

                sound.Delay = last == "shell" ? 0.15f : 0f; // the hand has to get to the gate first
                return sound;
            }

            switch (id)
            {
                case "sfx.impact.flesh": Set(sound, 0.9f, 0.08f, 5f, 60f, 4, 7); break;
                case "sfx.impact.head": Set(sound, 1f, 0.05f, 7f, 70f, 2, 8); break;
                case "sfx.impact.sever": Set(sound, 1f, 0.06f, 5f, 50f, 3, 7); break;
                case "sfx.impact.world": Set(sound, 0.75f, 0.1f, 3f, 45f, 5, 4); break;
                case "sfx.hit.body": Set(sound, 0.8f, 0.04f, 1f, 10f, 3, 8); break;
                case "sfx.hit.head": Set(sound, 0.9f, 0.02f, 1f, 10f, 2, 9); break;
                case "sfx.hit.kill": Set(sound, 0.95f, 0.02f, 1f, 10f, 2, 9); break;
                case "sfx.hit.helmet": Set(sound, 0.9f, 0.05f, 6f, 60f, 3, 7); break; // at the zombie, like a head impact
                case "sfx.hit.blocked": Set(sound, 0.85f, 0.03f, 1f, 10f, 2, 9); break; // the shooter's own
                case "sfx.glass.break": Set(sound, 0.95f, 0.04f, 4f, 60f, 3, 6); break; // a shop window (ADR 024), heard far
                case "sfx.player.hurt": Set(sound, 0.8f, 0.04f, 1f, 20f, 1, 9); break;
                case "sfx.player.death": Set(sound, 0.9f, 0.02f, 1f, 20f, 1, 10); break;
                case "sfx.player.step": Set(sound, 0.9f, 0.08f, 2f, 26f, 6, 2); break;
                case "sfx.player.step_hard": Set(sound, 0.9f, 0.08f, 2f, 30f, 6, 2); break;
                case "sfx.player.jump": Set(sound, 0.8f, 0.06f, 2f, 18f, 2, 3); break;
                case "sfx.player.land": Set(sound, 0.95f, 0.06f, 2f, 28f, 2, 4); break;
                case "sfx.loot.thud": Set(sound, 0.8f, 0.07f, 2f, 28f, 3, 5); break;

                // Using an item (ADR 023 S7): only in the own ears, one at a time, stopped when the use is cancelled.
                case "sfx.player.bandage":
                case "sfx.player.medkit":
                case "sfx.player.eat":
                case "sfx.player.drink":
                    Set(sound, 0.85f, 0.04f, 1f, 12f, 1, 6);
                    break;
                default: Set(sound, 0.9f, 0.04f, 1.5f, 15f, 3, 6); break; // loot in the own hands
            }

            return sound;
        }

        private static void Set(SoundSet.Sound sound, float volume, float pitch, float near, float far, int voices, int priority) =>
            (sound.Volume, sound.PitchSpread, sound.Near, sound.Far, sound.Voices, sound.Priority) = (volume, pitch, near, far, voices, priority);

        private static ZombieSoundBank ZombieBank(IReadOnlyDictionary<string, AudioClip[]> clips)
        {
            var sheet = AssetDatabase.LoadAssetAtPath<ZombieSoundBank>(ZombieSheetPath);
            if (sheet == null || sheet.sheet?.tracks == null || sheet.sheet.tracks.Length == 0)
            {
                Debug.LogWarning($"{Tag} {ZombieSheetPath} is missing: the zombies stay silent.");
                return null;
            }

            var bank = LoadOrCreate<ZombieSoundBank>(ZombieBankPath);
            var families = (ZombieSound[])Enum.GetValues(typeof(ZombieSound));
            bank.sheet = new ZombieSoundBank.Sheet
            {
                tracks = sheet.sheet.tracks,
                groups = families.Select(family =>
                {
                    var id = ZombiePrefix + family.ToString().ToLowerInvariant();
                    if (!clips.TryGetValue(id, out var own))
                    {
                        Debug.LogWarning($"{Tag} no {id}_NN.wav: that family is silent.");
                        own = Array.Empty<AudioClip>();
                    }

                    return new ZombieSoundBank.Family { name = family.ToString(), count = own.Length, clips = own };
                }).ToArray(),
            };
            EditorUtility.SetDirty(bank);
            return bank;
        }
    }
}
