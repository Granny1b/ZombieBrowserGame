#if UNITY_EDITOR
using System.Collections;
using System.Linq;
using Game.Core;
using Game.Net;
using Game.Zombies;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Game.Tests.PlayMode
{
    public sealed class ZombieViewPlayTests
    {
        [UnityTest]
        public IEnumerator Debris_IsCapped_AndLandsOnTheLevelUnderIt()
        {
            var table = new GameObject("table", typeof(BoxCollider)) { layer = GameLayers.Level };
            table.transform.position = new Vector3(300f, 0.5f, 300f); // top at 1 m
            table.transform.localScale = new Vector3(6f, 1f, 6f);
            Physics.SyncTransforms();
            var landed = 0;
            void Count(Vector3 _) => landed++;
            DetachedZombiePart.Landed += Count;
            try
            {
                for (var i = 0; i < 30; i++)
                {
                    var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    var mesh = Object.Instantiate(cube.GetComponent<MeshFilter>().sharedMesh);
                    Object.Destroy(cube);
                    var piece = new GameObject("piece").AddComponent<DetachedZombiePart>();
                    piece.transform.position = new Vector3(300f, 2.5f, 300f);
                    piece.Begin(mesh, 0f, new Vector3(0.5f, 0.4f, 0f), new Vector3(100f, 0f, 50f), 5f);
                }

                yield return null;
                var pieces = Object.FindObjectsByType<DetachedZombiePart>(FindObjectsSortMode.None);
                Assert.That(pieces.Length, Is.EqualTo(DetachedZombiePart.MaxAlive));
                yield return new WaitForSeconds(1.5f);
                Assert.That(landed, Is.EqualTo(DetachedZombiePart.MaxAlive));
                Assert.That(pieces.Min(p => p.transform.position.y), Is.GreaterThan(1.2f), "on the table, not on the floor line at 0");
                foreach (var piece in pieces) Object.Destroy(piece.gameObject);
                yield return null;
                Assert.That(DetachedZombiePart.AliveCount, Is.EqualTo(0));
            }
            finally
            {
                DetachedZombiePart.Landed -= Count;
                Object.Destroy(table);
            }
        }

        /// <summary>The licensed body follows the crowd: limbs, crawling, death and reuse without a second body.</summary>
        [UnityTest]
        public IEnumerator TheModularBody_FollowsTheCrowd_AndIsReused()
        {
            GameObject prefab = null;
            foreach (var guid in AssetDatabase.FindAssets("Infected_Cinder t:Prefab"))
            {
                prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid));
            }

            if (Game.Core.GameInfo.IsDedicatedServer) Assert.Ignore("The active build target is the dedicated server, which draws no zombies.");
            if (!prefab) Assert.Ignore("The local modular character library is not in this checkout.");
            var catalog = ZombieCatalog.Active;
            catalog.RegisterHitShapes();
            var root = new GameObject("views").transform;
            var view = ModularZombieView.TryBuild(catalog, new AssetRegistry.Entry { Id = "test", Prefab = prefab, Scale = 1f }, root);
            Assert.That(view, Is.Not.Null);
            var crowd = new ZombieCrowd();
            try
            {
                var key = new ZombieKey { Tick = 10, Feet = PoseQuantization.ToGrid(new Vector3(2f, 0f, 3f)) };
                var message = new ZombieMessage { Tick = 10 };
                message.Enters.Add(new ZombieEnter { Index = 4, Loss = LimbLoss.HandL, From = key, To = key });
                crowd.Apply(message);
                crowd.Advance(new ViewTime(10, 0f));
                Assert.That(crowd.TryGet(4, out var ghost));
                view.Show(ghost);
                var body = root.GetComponentInChildren<ModularZombie>();
                var animator = body.GetComponent<Animator>();
                yield return null;
                yield return null;
                Assert.That(body.Loss, Is.EqualTo(LimbLoss.HandL));
                Assert.That(body.transform.position, Is.EqualTo(new Vector3(2f, 0f, 3f)));
                Assert.That(animator.cullingMode, Is.EqualTo(AnimatorCullingMode.CullUpdateTransforms));
                Assert.That(DetachedZombiePart.AliveCount, Is.EqualTo(0), "no debris for what happened before");

                view.Place(ghost, 5f);
                Assert.That(body.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(r => r.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.Off));
                view.Place(ghost, 30f);
                Assert.That(body.GetComponentsInChildren<SkinnedMeshRenderer>(true).All(r => r.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.Off));

                view.Happened(ghost, new ZombieEvent { Kind = ZombieEventKind.Attack, Data = 128 });
                Assert.That(body.IsBusy, Is.True);
                view.Happened(ghost, new ZombieEvent { Kind = ZombieEventKind.Sever, Part = ZombiePart.ThighR });
                Assert.That(body.NeedsCrawl, Is.True);
                Assert.That(DetachedZombiePart.AliveCount, Is.EqualTo(1), "the whole leg is one piece");
                view.Happened(ghost, new ZombieEvent { Kind = ZombieEventKind.Death });
                Assert.That(body.IsDead, Is.True);
                view.Hide();
                view.Show(ghost);
                yield return null;
                yield return null;
                Assert.That(body.IsDead, Is.False, "reused as a fresh one");
                Assert.That(body.Loss, Is.EqualTo(LimbLoss.HandL));
                Assert.That(body.CurrentClip, Does.StartWith("Zombie_Idle"));
            }
            finally
            {
                view.Destroy();
                Object.Destroy(root.gameObject);
                foreach (var piece in Object.FindObjectsByType<DetachedZombiePart>(FindObjectsSortMode.None)) Object.Destroy(piece.gameObject);
            }
        }
    }
}
#endif
