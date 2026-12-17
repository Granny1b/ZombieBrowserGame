using System;
using System.Collections.Generic;
using Game.Core;
using Game.Zombies;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    public sealed class ZombieSoundBankTests
    {
        /// <summary>The sounds are made from bought packs: they exist only in the local registry.</summary>
        private static ZombieSoundBank LoadBank()
        {
            var bank = AssetRegistry.Resolve(ModularZombieView.SoundBankId, null)?.Data as ZombieSoundBank;
            if (!bank) Assert.Ignore("No local zombie sounds on this machine (Tools > Setup > Add Sounds To Local Registry).");
            return bank;
        }

        [Test]
        public void EveryFamilyHasUniquePreloadedMonoTakes()
        {
            var bank = LoadBank();
            var unique = new HashSet<AudioClip>();
            var groups = bank.sheet.groups;
            Assert.AreEqual(Enum.GetValues(typeof(ZombieSound)).Length, groups.Length);
            for (int i = 0; i < groups.Length; i++)
            {
                var group = groups[i];
                Assert.AreEqual(((ZombieSound)i).ToString(), group.name);
                Assert.AreEqual(group.count, group.clips.Length);
                Assert.GreaterOrEqual(group.count, 3);
                foreach (var clip in group.clips)
                {
                    Assert.IsTrue(clip && unique.Add(clip), group.name);
                    Assert.AreEqual(1, clip.channels);
                    Assert.AreEqual(44100, clip.frequency);
                    Assert.IsTrue(clip.preloadAudioData);
                }
            }
        }

        [Test]
        public void CuesAreOrderedAndNeverImplyContactOnAnAttack()
        {
            var bank = LoadBank();
            Assert.GreaterOrEqual(bank.sheet.tracks.Length, 156);
            foreach (var track in bank.sheet.tracks)
            {
                Assert.AreSame(track, bank.Find(Animator.StringToHash(track.name)));
                Assert.Greater(track.seconds, 0);
                Assert.IsNotEmpty(track.cues);
                float last = 0;
                foreach (var cue in track.cues)
                {
                    Assert.That(cue.at, Is.InRange(last, 1f), track.name);
                    Assert.That(cue.gain, Is.InRange(.01f, 1f));
                    Assert.IsTrue(Enum.IsDefined(typeof(ZombieSound), cue.sound));
                    if (cue.sound == ZombieSound.Impact)
                        Assert.IsTrue(track.name.Contains("_Hit_") || track.name.Contains("Stagger"), track.name);
                    if (track.name.Contains("_Crawl"))
                        Assert.IsFalse(cue.sound == ZombieSound.Step || cue.sound == ZombieSound.Run);
                    last = cue.at;
                }
            }
        }
    }
}
