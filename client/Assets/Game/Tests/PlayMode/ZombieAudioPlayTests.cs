#if UNITY_EDITOR
using System.Collections;
using System.Collections.Generic;
using Game.Zombies;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Game.Tests.PlayMode
{
    public sealed class ZombieAudioPlayTests
    {
        [UnityTest]
        public IEnumerator LiveContactsMatchTheActionAndRestoresStayQuiet()
        {
            var prefab = ZombieViewPlayTests.LocalBody("Infected_Triage");
            if (Game.Core.GameInfo.IsDedicatedServer) Assert.Ignore("The active build target is the dedicated server, which plays no sound.");
            if (!prefab) Assert.Ignore("Local modular prefab library missing.");
            var bank = Game.Core.AssetRegistry.Resolve(ModularZombieView.SoundBankId, null)?.Data as ZombieSoundBank;
            if (!bank) Assert.Ignore("No local zombie sounds on this machine (Tools > Setup > Add Sounds To Local Registry).");
            var actor = Object.Instantiate(prefab);
            try
            {
                var animator = actor.GetComponent<Animator>();
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                var body = actor.GetComponent<ModularZombie>();
                if (!actor.TryGetComponent<ZombieAudio>(out var audio)) audio = actor.AddComponent<ZombieAudio>();
                audio.bank = bank;
                var events = new List<ZombieSound>();
                audio.Played += events.Add;
                yield return null;
                audio.PlayAlert();
                CollectionAssert.AreEqual(new[] { ZombieSound.Alert }, events);
                Assert.IsTrue(body.TryCombo(ZombieCombo.Frenzy));
                yield return new WaitWhile(() => body.IsBusy, System.TimeSpan.FromSeconds(5), () => Assert.Fail("Frenzy timeout"));
                Assert.AreEqual(3, events.FindAll(s => s == ZombieSound.Swing).Count);
                CollectionAssert.DoesNotContain(events, ZombieSound.Impact);
                audio.PlayImpact();
                CollectionAssert.Contains(events, ZombieSound.Impact);

                events.Clear();
                Assert.IsTrue(body.Sever(ZombiePart.UpperArmR, false));
                Assert.IsFalse(body.Sever(ZombiePart.HandR, false));
                Assert.IsTrue(body.TryAttack(false));
                yield return new WaitWhile(() => body.IsBusy, System.TimeSpan.FromSeconds(5), () => Assert.Fail("Swipe timeout"));
                Assert.AreEqual(1, events.FindAll(s => s == ZombieSound.Sever).Count);
                Assert.AreEqual(1, events.FindAll(s => s == ZombieSound.Swing).Count);
                events.Clear();
                body.SetMotion(true);
                Assert.IsTrue(body.Sever(ZombiePart.ShinL, false));
                yield return new WaitWhile(() => body.IsBusy, System.TimeSpan.FromSeconds(5), () => Assert.Fail("Drop timeout"));
                yield return new WaitForSeconds(2.15f);
                CollectionAssert.Contains(events, ZombieSound.Fall);
                CollectionAssert.Contains(events, ZombieSound.Palm);
                CollectionAssert.Contains(events, ZombieSound.Drag);
                CollectionAssert.DoesNotContain(events, ZombieSound.Step);

                body.Sever(ZombiePart.HandL, false);
                Assert.IsTrue(body.TryAttack(true));
                yield return new WaitWhile(() => body.IsBusy, System.TimeSpan.FromSeconds(5), () => Assert.Fail("Bite timeout"));
                CollectionAssert.Contains(events, ZombieSound.Bite);
                events.Clear();
                body.Sever(ZombiePart.Head, false);
                audio.PlayPain();
                yield return new WaitForSeconds(1.7f);
                CollectionAssert.AreEqual(new[] { ZombieSound.Sever, ZombieSound.Drag, ZombieSound.Fall }, events);
                events.Clear();
                body.Restore(0, LimbLoss.None, true);
                yield return new WaitForSeconds(.3f);
                body.ApplySnapshot(1, 0, LimbLoss.HandL, true, false, false);
                yield return new WaitForSeconds(.25f);
                Assert.IsEmpty(events);
                body.Restore(0, LimbLoss.None);
                Assert.IsTrue(body.TryAttackVariant(true, 0, audio.bank.Find(Animator.StringToHash("Zombie_Attack_Left")).seconds * .78f));
                yield return new WaitForSeconds(.23f);
                CollectionAssert.DoesNotContain(events, ZombieSound.Swing);
                body.Restore(0, LimbLoss.None);
                events.Clear();
                Assert.IsTrue(body.TryPivot(false, 180));
                yield return new WaitWhile(() => body.IsBusy, System.TimeSpan.FromSeconds(5), () => Assert.Fail("Pivot timeout"));
                Assert.AreEqual(4, events.FindAll(s => s == ZombieSound.Step).Count);
                body.SetMotion(true);
                events.Clear();
                yield return new WaitForSeconds(2.6f);
                Assert.GreaterOrEqual(events.FindAll(s => s == ZombieSound.Step).Count, 3);
                body.Die();
                yield return new WaitForSeconds(1.7f);
                Assert.AreEqual(1, events.FindAll(s => s == ZombieSound.Death).Count);
                Assert.AreEqual(1, events.FindAll(s => s == ZombieSound.Fall).Count);
                actor.SetActive(false);
                Assert.IsEmpty(actor.GetComponentsInChildren<AudioSource>(true), "the voices belong to GameAudio");
            }
            finally { Object.Destroy(actor); }
        }

        /// <summary>A zombie behind the player's back takes no poses at all and is still heard (ADR 026).</summary>
        [UnityTest]
        public IEnumerator ABodyThatNobodySees_IsHeardOnTime()
        {
            var prefab = ZombieViewPlayTests.LocalBody("Infected_Triage");
            if (Game.Core.GameInfo.IsDedicatedServer) Assert.Ignore("The active build target is the dedicated server, which plays no sound.");
            if (!prefab) Assert.Ignore("Local modular prefab library missing.");
            var bank = Game.Core.AssetRegistry.Resolve(ModularZombieView.SoundBankId, null)?.Data as ZombieSoundBank;
            if (!bank) Assert.Ignore("No local zombie sounds on this machine (Tools > Setup > Add Sounds To Local Registry).");
            var actor = Object.Instantiate(prefab);
            try
            {
                var body = actor.GetComponent<ModularZombie>();
                if (!actor.TryGetComponent<ZombieAudio>(out var audio)) audio = actor.AddComponent<ZombieAudio>();
                audio.bank = bank;
                var events = new List<ZombieSound>();
                audio.Played += events.Add;
                yield return null;
                body.SetFrozen(true);
                Assert.IsFalse(actor.GetComponent<Animator>().enabled);
                body.SetMotion(true);
                yield return new WaitForSeconds(2.6f);
                Assert.GreaterOrEqual(events.FindAll(s => s == ZombieSound.Step).Count, 3);
                events.Clear();
                Assert.IsTrue(body.TryCombo(ZombieCombo.Frenzy));
                yield return new WaitWhile(() => body.IsBusy, System.TimeSpan.FromSeconds(5), () => Assert.Fail("Frenzy timeout"));
                Assert.AreEqual(3, events.FindAll(s => s == ZombieSound.Swing).Count);
                events.Clear();
                body.Die();
                yield return new WaitForSeconds(1.7f);
                Assert.AreEqual(1, events.FindAll(s => s == ZombieSound.Death).Count);
                Assert.AreEqual(1, events.FindAll(s => s == ZombieSound.Fall).Count);
            }
            finally { Object.Destroy(actor); }
        }
    }
}
#endif

