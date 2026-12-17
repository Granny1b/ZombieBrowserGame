using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.DevTools.Editor;
using Game.Net.Combat;
using Game.Player;
using Game.Weapons;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Tests.EditMode
{
    /// <summary>Which sound a weapon makes (ADR 012 E7), and how the sound set is made from the files on the owner's PC.</summary>
    public sealed class WeaponSoundTests
    {
        private static readonly string[] Suffixes = { "fire", "far", "dryfire", "reload", "rack", "shell", "cycle", "equip", "contact", "wall" };

        private readonly List<Object> _made = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            _made.ForEach(Object.DestroyImmediate);
            _made.Clear();
        }

        // ------------------------------------------------------------------ the rule

        [Test]
        public void TheStarterWeapons_UseTheirOwnIds_WithAndWithoutSounds()
        {
            foreach (var id in StarterWeaponsGenerator.WeaponIds)
            {
                var weapon = Starter(id);
                foreach (var suffix in Suffixes)
                {
                    var expected = suffix == "shell" && id != "weapon.shotgun_pump" ? null : $"sfx.{id}.{suffix}";
                    Assert.That(PlayerAudio.SoundId(weapon, suffix, _ => true), Is.EqualTo(expected));
                    Assert.That(PlayerAudio.SoundId(weapon, suffix, _ => false), Is.EqualTo(expected));
                }
            }
        }

        [Test]
        public void TheStarterWeapons_WorkTheSlideWhenTheyAlwaysDid()
        {
            Assert.That(PlayerAudio.RackAt(Starter("weapon.pistol_light").ReloadEmptyMs), Is.EqualTo(1.38f));
            Assert.That(PlayerAudio.RackAt(Starter("weapon.ar_carbine").ReloadEmptyMs), Is.EqualTo(1.93f));
            Assert.That(PlayerAudio.RackAt(Starter("weapon.ar_battle").ReloadEmptyMs), Is.EqualTo(2.07f));
        }

        [Test]
        public void ItsOwnSoundWins_ThenTheNamedOne_ThenTheOtherWeapons()
        {
            var weapon = Copy("weapon.ar_carbine", "weapon.ar_new");
            weapon.ReloadSoundId = "sfx.weapon.sniper_bolt.reload";

            Assert.That(Id(weapon, "fire", "sfx.weapon.ar_new.fire", "sfx.weapon.ar_carbine.fire"), Is.EqualTo("sfx.weapon.ar_new.fire"));
            Assert.That(Id(weapon, "fire", "sfx.weapon.ar_carbine.fire"), Is.EqualTo("sfx.weapon.ar_carbine.fire"));
            Assert.That(Id(weapon, "reload", "sfx.weapon.sniper_bolt.reload", "sfx.weapon.ar_carbine.reload"), Is.EqualTo("sfx.weapon.sniper_bolt.reload"));
            Assert.That(Id(weapon, "reload", "sfx.weapon.ar_carbine.reload"), Is.EqualTo("sfx.weapon.ar_carbine.reload"), "the named one does not exist");
            foreach (var suffix in new[] { "far", "rack", "equip" })
            {
                Assert.That(Id(weapon, suffix, "sfx.weapon.ar_carbine." + suffix), Is.EqualTo("sfx.weapon.ar_carbine." + suffix));
                Assert.That(Id(weapon, suffix), Is.EqualTo("sfx.weapon.ar_new." + suffix), "nothing there: its own id, which is silent");
            }

            weapon.FireSoundId = string.Empty;
            Assert.That(Id(weapon, "far", "sfx.weapon.ar_carbine.far"), Is.EqualTo("sfx.weapon.ar_new.far"));
        }

        [Test]
        public void ShellsAreOnlyHeard_WhenLoadedRoundByRound()
        {
            var weapon = Copy("weapon.shotgun_pump", "weapon.shotgun_new");
            Assert.That(Id(weapon, "shell", "sfx.weapon.shotgun_pump.shell"), Is.EqualTo("sfx.weapon.shotgun_pump.shell"));
            weapon.PerShellReload = false;
            Assert.That(Id(weapon, "shell", "sfx.weapon.shotgun_pump.shell", "sfx.weapon.shotgun_new.shell"), Is.Null);
        }

        [Test]
        public void AnAutomaticWeapon_DoesNotBorrowThePump()
        {
            var weapon = Copy("weapon.shotgun_pump", "weapon.shotgun_new");
            Assert.That(Id(weapon, "cycle", "sfx.weapon.shotgun_pump.cycle"), Is.EqualTo("sfx.weapon.shotgun_pump.cycle"));
            weapon.FireModes = FireModeFlags.Semi | FireModeFlags.Auto;
            Assert.That(Id(weapon, "cycle", "sfx.weapon.shotgun_pump.cycle"), Is.EqualTo("sfx.weapon.shotgun_new.cycle"));
            Assert.That(WeaponSounds.Applies(weapon, "cycle"), Is.False);
        }

        [Test]
        public void AWeaponThatBorrowsFromABorrower_HearsWhatThatOneHears()
        {
            var carbine = Starter("weapon.ar_carbine");
            var first = Copy("weapon.ar_carbine", "weapon.first");
            var second = Copy("weapon.ar_carbine", "weapon.second");
            second.FireSoundId = "sfx.weapon.first.fire";
            WeaponDefinition Find(string id) => new[] { carbine, first, second }.FirstOrDefault(w => w.Id == id);
            string Of(string suffix, params string[] there) => PlayerAudio.SoundId(second, suffix, i => there.Contains(i), Find);

            var sounds = new[] { "fire", "far", "equip", "rack" }.Select(s => "sfx.weapon.ar_carbine." + s).ToArray();
            Assert.That(Of("fire", sounds.Append("sfx.weapon.first.fire").ToArray()), Is.EqualTo("sfx.weapon.first.fire"));
            foreach (var suffix in new[] { "fire", "far", "equip", "rack" })
            {
                Assert.That(Of(suffix, sounds), Is.EqualTo("sfx.weapon.ar_carbine." + suffix));
            }

            first.FireSoundId = "sfx.weapon.second.fire";
            Assert.That(Of("far", sounds), Is.EqualTo("sfx.weapon.second.far"), "a circle ends, and is silent");
            foreach (var odd in new[] { "sfx.fire", ".fire", "fire" })
            {
                second.FireSoundId = odd;
                Assert.That(Of("far", sounds), Is.EqualTo("sfx.weapon.second.far"));
            }
        }

        // ------------------------------------------------------------------ the editor

        [Test]
        public void EachWeaponShows_OnlyTheEventsItHas()
        {
            string[] Of(string id) => Suffixes.Where(s => WeaponSounds.Applies(Starter(id), s)).ToArray();
            Assert.That(Of("weapon.ar_carbine"), Is.EquivalentTo(new[] { "fire", "far", "dryfire", "reload", "rack", "equip" }));
            Assert.That(Of("weapon.shotgun_pump"), Is.EquivalentTo(new[] { "fire", "far", "dryfire", "shell", "cycle", "equip" }));
            Assert.That(Of("weapon.melee_fireaxe"), Is.EquivalentTo(new[] { "fire", "contact", "wall", "equip" }));
        }

        [Test]
        public void Borrowing_WritesTheThreeIds_AndFollowsABorrowingWeapon()
        {
            var donor = Copy("weapon.ar_carbine", "weapon.test_donor");
            var weapon = Copy("weapon.pistol_light", "weapon.test_new");
            WeaponSounds.BorrowFrom(weapon, donor);
            Assert.That(weapon.FireSoundId, Is.EqualTo("sfx.weapon.ar_carbine.fire"));
            Assert.That(weapon.DryFireSoundId, Is.EqualTo("sfx.weapon.ar_carbine.dryfire"));
            Assert.That(weapon.ReloadSoundId, Is.EqualTo("sfx.weapon.ar_carbine.reload"));

            var axe = Starter("weapon.melee_fireaxe");
            var machete = Copy("weapon.melee_fireaxe", "weapon.test_machete");
            WeaponSounds.BorrowFrom(machete, axe);
            Assert.That(machete.FireSoundId, Is.EqualTo("sfx.weapon.melee_fireaxe.fire"));
            Assert.That(machete.ReloadSoundId, Is.Empty);
            Assert.Throws<ArgumentException>(() => WeaponSounds.BorrowFrom(weapon, axe));
            Assert.Throws<ArgumentException>(() => WeaponSounds.BorrowFrom(weapon, weapon));

            donor.FireSoundId = PlayerAudio.OwnSoundId(weapon, "fire");
            Assert.Throws<ArgumentException>(() => WeaponSounds.BorrowFrom(weapon, donor), "that one borrows from this one");
        }

        [Test]
        public void OwnFiles_GetFreeNumbers_InTheFolderGitIgnores()
        {
            var paths = WeaponSounds.OwnPaths("sfx.weapon.ar_new.fire", new[] { "C:/Music/Bang 1.WAV", "Assets/b.ogg" },
                new[] { LocalSoundSetup.OwnFolder + "/sfx.weapon.ar_new.fire_01.mp3" });
            Assert.That(paths, Is.EqualTo(new[]
            {
                LocalSoundSetup.OwnFolder + "/sfx.weapon.ar_new.fire_02.wav",
                LocalSoundSetup.OwnFolder + "/sfx.weapon.ar_new.fire_03.ogg",
            }));
            Assert.That(paths.All(LocalAssetBuildRules.IsPaidAsset), Is.True);
            Assert.Throws<InvalidOperationException>(() => WeaponSounds.OwnPaths("sfx.weapon.../../../Game/x.fire", new[] { "a.wav" }, new string[0]));
        }

        [Test]
        public void ThePreview_NeverThrows()
        {
            Assert.DoesNotThrow(() => SoundPreview.Play(null));
            Assert.DoesNotThrow(() => SoundPreview.Stop());
        }

        // ------------------------------------------------------------------ the sound set

        [Test]
        public void TheOwnersFiles_ReplaceAllMadeOnesOfThatSound()
        {
            var files = LocalSoundSetup.FilesById(
                new[] { "Made/sfx.weapon.a.fire_02.wav", "Made/sfx.weapon.a.fire_01.wav", "Made/sfx.weapon.a.far_01.wav" },
                new[] { "Own/sfx.weapon.a.fire_01.ogg", "Own/sfx.weapon.b_2.fire_01.wav" });
            Assert.That(files.Keys, Is.EqualTo(new[] { "sfx.weapon.a.far", "sfx.weapon.a.fire", "sfx.weapon.b_2.fire" }));
            Assert.That(files["sfx.weapon.a.fire"], Is.EqualTo(new[] { "Own/sfx.weapon.a.fire_01.ogg" }));

            files = LocalSoundSetup.FilesById(new[] { "Made/sfx.weapon.a.fire_02.wav", "Made/sfx.weapon.a.fire_01.wav" }, new string[0]);
            Assert.That(files["sfx.weapon.a.fire"], Is.EqualTo(new[] { "Made/sfx.weapon.a.fire_01.wav", "Made/sfx.weapon.a.fire_02.wav" }));
        }

        [Test]
        public void MakingTheSetAnew_KeepsTunedValues_AndDropsWhatHasNoFiles()
        {
            var set = Make<SoundSet>();
            set.Sounds.Add(new SoundSet.Sound { Id = "sfx.weapon.a.fire", Volume = 0.21f, Far = 77f, Clips = new AudioClip[3] });
            set.Sounds.Add(new SoundSet.Sound { Id = "sfx.weapon.a.rack", Volume = 0.3f, Delay = 1.38f });
            set.Sounds.Add(new SoundSet.Sound { Id = "sfx.weapon.gone.fire" });
            Assert.That(set.Find("sfx.weapon.machete.fire"), Is.Null);

            var clip = AudioClip.Create("clip", 8, 1, 8000, false);
            _made.Add(clip);
            var clips = new Dictionary<string, AudioClip[]>
            {
                ["sfx.weapon.machete.fire"] = new[] { clip },
                ["sfx.weapon.a.rack"] = new[] { clip },
                ["sfx.weapon.a.fire"] = new[] { clip },
                ["sfx.zombie.idle"] = new[] { clip },
            };
            LocalSoundSetup.Merge(set, clips, id => id.Contains("machete"));

            Assert.That(set.Sounds.Select(s => s.Id), Is.EqualTo(new[] { "sfx.weapon.a.fire", "sfx.weapon.a.rack", "sfx.weapon.machete.fire" }));
            Assert.That(set.Find("sfx.weapon.a.fire").Volume, Is.EqualTo(0.21f));
            Assert.That(set.Find("sfx.weapon.a.fire").Far, Is.EqualTo(77f));
            Assert.That(set.Find("sfx.weapon.a.fire").Clips, Is.EqualTo(new[] { clip }));
            Assert.That(set.Find("sfx.weapon.a.rack").Volume, Is.EqualTo(0.3f));
            Assert.That(set.Find("sfx.weapon.a.rack").Delay, Is.Zero, "the moment comes from the weapon's reload time");
            Assert.That(set.Find("sfx.weapon.machete.fire").Far, Is.LessThan(30f), "a swing, not a shot");
        }

        [Test]
        public void AnOldSet_LosesTheDelayOfTheSlide_AndNoOther()
        {
            var set = Make<SoundSet>();
            set.Sounds.Add(new SoundSet.Sound { Id = "sfx.weapon.a.rack", Delay = 1.93f });
            set.Sounds.Add(new SoundSet.Sound { Id = "sfx.weapon.a.shell", Delay = 0.15f });
            Assert.That(LocalSoundSetup.DropOldDelays(set), Is.True);
            Assert.That(set.Sounds.Select(s => s.Delay), Is.EqualTo(new[] { 0f, 0.15f }));
            Assert.That(LocalSoundSetup.DropOldDelays(set), Is.False);
        }

        [Test]
        public void ASwingIsQuiet_WhateverTheWeaponIsCalled()
        {
            Assert.That(LocalSoundSetup.Defaults("sfx.weapon.machete.fire", true).Far, Is.EqualTo(18f));
            Assert.That(LocalSoundSetup.Defaults("sfx.weapon.machete.fire", true).Travels, Is.False);
            Assert.That(LocalSoundSetup.Defaults("sfx.weapon.ar_new.fire", false).Far, Is.EqualTo(130f));
            Assert.That(LocalSoundSetup.Defaults("sfx.weapon.shotgun_pump.shell", false).Delay, Is.EqualTo(0.15f));
        }

        // ------------------------------------------------------------------ helpers

        private static string Id(WeaponDefinition weapon, string suffix, params string[] there) =>
            PlayerAudio.SoundId(weapon, suffix, id => there.Contains(id));

        private WeaponDefinition Starter(string id)
        {
            var weapon = Make<WeaponDefinition>();
            StarterWeaponsGenerator.FillWeapon(weapon, id);
            return weapon;
        }

        /// <summary>What the Weapon Creator makes: everything of the source, its sound ids too, but an id of its own.</summary>
        private WeaponDefinition Copy(string source, string id)
        {
            var weapon = Starter(source);
            weapon.Id = id;
            return weapon;
        }

        private T Make<T>() where T : ScriptableObject
        {
            var made = ScriptableObject.CreateInstance<T>();
            _made.Add(made);
            return made;
        }
    }
}
