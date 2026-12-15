#if UNITY_EDITOR
using System.Collections;
using Game.Zombies;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Game.Tests.PlayMode
{
    public sealed class ModularZombiePlayTests
    {
        [UnityTest]
        public IEnumerator LiveCutsInterruptAttackAndExpireAsOneFragment()
        {
            ModularZombie prefab = null;
            foreach (var guid in AssetDatabase.FindAssets("Infected_Cinder t:Prefab"))
            {
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid));
                if (asset && asset.TryGetComponent(out prefab)) break;
            }
            if (Game.Core.GameInfo.IsDedicatedServer) Assert.Ignore("The active build target is the dedicated server, which draws no zombies.");
            if (!prefab) Assert.Ignore("Generate the local modular character library first.");
            var body = Object.Instantiate(prefab, new Vector3(3, 0, 7), Quaternion.Euler(0, 60, 0));
            var animator = body.GetComponent<Animator>();
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            try
            {
                yield return null;
                body.SetMotion(true);
                Assert.That(body.Sever(ZombiePart.UpperArmR), Is.True);
                Assert.That(body.Sever(ZombiePart.HandR), Is.False);
                var pieces = Object.FindObjectsByType<DetachedZombiePart>(FindObjectsSortMode.None);
                Assert.That(pieces.Length, Is.EqualTo(1));
                var piece = pieces[0];
                var mesh = piece.GetComponent<MeshFilter>().sharedMesh;
                Assert.That(mesh.bounds.size.magnitude, Is.InRange(.3f, 1.3f));
                var start = piece.transform.position;
                Assert.That(Vector3.Distance(start, body.transform.position), Is.InRange(.5f, 2f));
                Assert.That(body.TryAttack(false), Is.True);
                Assert.That(body.CurrentClip, Is.EqualTo("Zombie_Standing_LeftOnly"));
                yield return new WaitForSeconds(.3f);
                Assert.That(piece.transform.position.y, Is.LessThan(start.y));
                Assert.That(animator.GetCurrentAnimatorStateInfo(0).IsName(body.CurrentClip));
                body.Sever(ZombiePart.ThighL, false);
                Assert.That(body.CurrentClip, Is.EqualTo("Zombie_DropToCrawl"));
                Assert.That(body.TryAttack(true), Is.False);
                yield return new WaitForSeconds(1.6f);
                Assert.That(body.CurrentClip, Is.EqualTo("Zombie_Crawl_LeftOnly"));
                Assert.That(animator.GetCurrentAnimatorStateInfo(0).IsName(body.CurrentClip));
                body.Sever(ZombiePart.HandL, false);
                Assert.IsFalse(body.TryCombo(ZombieCombo.Clutch));
                Assert.That(body.TryAttack(false));
                Assert.That(body.CurrentClip, Is.EqualTo("Zombie_Crawl_Bite"));
                body.Die();
                Assert.That(body.CurrentClip, Is.EqualTo("Zombie_Crawl_Death"));
                body.Restore(body.Appearance, LimbLoss.None);
                Assert.That(body.CurrentClip, Is.EqualTo("Zombie_Idle_01"));
                body.gameObject.SetActive(false);
                body.Restore(0x55555AD, LimbLoss.ShinR | LimbLoss.ForearmL, isMoving: true);
                body.gameObject.SetActive(true);
                yield return null;
                yield return null;
                Assert.That(body.CurrentClip, Is.EqualTo("Zombie_Crawl_RightOnly"));
                Assert.That(animator.GetCurrentAnimatorStateInfo(0).IsName(body.CurrentClip));
                yield return new WaitForSeconds(2.6f);
                Assert.That(!piece && !mesh, "Expired fragments release both the object and its generated mesh.");
                body.SetMotion(true, true);
                Assert.That(body.CurrentClip, Is.EqualTo("Zombie_Crawl_RightOnly_Burst"));
                Assert.IsFalse(body.TryPivot(true, 90, true));
                Assert.IsTrue(body.TryPivot(false, 45, true));
                yield return new WaitForSeconds(1.65f);
                Assert.That(Quaternion.Angle(body.transform.rotation, Quaternion.Euler(0, 105, 0)), Is.LessThan(.05f));
                body.Restore(body.Appearance, LimbLoss.None);
                body.SetAlternate(true);
                Assert.IsTrue(body.TryPivot(true, 90, true));
                Assert.That(body.CurrentClip, Is.EqualTo("Zombie_Pivot_Left90_B"));
                Assert.IsFalse(body.TryAttack(true));
                yield return new WaitForSeconds(1.65f);
                Assert.That(Quaternion.Angle(body.transform.rotation, Quaternion.Euler(0, 15, 0)), Is.LessThan(.05f));
                Assert.That(body.CurrentClip, Is.EqualTo("Zombie_Idle_01_B"));
                Assert.IsTrue(body.TryAttack(true));
                Assert.That(body.CurrentClip, Is.EqualTo("Zombie_Attack_HookLeft"));
                yield return new WaitForSeconds(1.55f);
                Assert.IsTrue(body.TryAttack(true));
                Assert.That(body.CurrentClip, Is.EqualTo("Zombie_Attack_RakeLeft"));
                body.Restore(body.Appearance, LimbLoss.None);
                Assert.IsTrue(body.TryCombo(ZombieCombo.Frenzy));
                Assert.That(body.CurrentClip, Is.EqualTo("Zombie_Attack_Frenzy"));
                yield return new WaitForSeconds(.3f);
                Assert.That(animator.GetCurrentAnimatorStateInfo(0).IsName(body.CurrentClip));

                // The server lets it walk after a second, the longest take lasts 1.8 s: it must not slide along in it.
                body.Restore(body.Appearance, LimbLoss.None);
                Assert.IsTrue(body.ConfirmedAttack(true, 5, .4f));
                var attack = body.CurrentClip;
                body.SetMotion(true, true);
                Assert.That(body.CurrentClip, Is.EqualTo(attack), "the windup is never cut");
                yield return new WaitForSeconds(.5f);
                Assert.That(body.CurrentClip, Is.EqualTo(attack), "nothing moves it");
                body.SetMotion(true, true);
                Assert.That(body.CurrentClip, Is.Not.EqualTo(attack));
                Assert.IsFalse(body.IsBusy);
            }
            finally { Object.Destroy(body.gameObject); }
        }
    }
}
#endif
