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

        /// <summary>Far bodies and corpses are drawn as plain meshes in the same place and pose as the skinned body.</summary>
        [UnityTest]
        public IEnumerator FarBodiesAndCorpses_AreBakedMeshes_WhereTheSkinnedBodyWas()
        {
            GameObject prefab = null;
            foreach (var guid in AssetDatabase.FindAssets("Infected_Cinder t:Prefab"))
            {
                prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid));
            }

            if (GameInfo.IsDedicatedServer) Assert.Ignore("The active build target is the dedicated server, which draws no zombies.");
            if (!prefab) Assert.Ignore("The local modular character library is not in this checkout.");
            var catalog = ZombieCatalog.Active;
            catalog.RegisterHitShapes();
            var root = new GameObject("views").transform;
            var view = ModularZombieView.TryBuild(catalog, new AssetRegistry.Entry { Id = "test", Prefab = prefab, Scale = 1f }, root);
            var crowd = new ZombieCrowd();
            try
            {
                var key = new ZombieKey { Tick = 10, Feet = PoseQuantization.ToGrid(new Vector3(2f, 0f, 3f)), Yaw = 40 };
                var message = new ZombieMessage { Tick = 10 };
                message.Enters.Add(new ZombieEnter { Index = 4, Loss = LimbLoss.HandL, Outfit = ZombieAnatomy.Preset((ZombieStyle)1), From = key, To = key });
                crowd.Apply(message);
                crowd.Advance(new ViewTime(10, 0f));
                crowd.TryGet(4, out var ghost);
                view.Show(ghost);
                root.GetComponentInChildren<Animator>().cullingMode = AnimatorCullingMode.AlwaysAnimate;
                yield return null;
                yield return null;
                var skins = root.GetComponentsInChildren<SkinnedMeshRenderer>().Where(s => s.enabled).ToArray();
                Assert.That(skins.Length, Is.EqualTo(ZombieAnatomy.Count - 1));
                view.Place(ghost, 40f, true);
                var copies = root.GetComponentsInChildren<MeshRenderer>().Where(c => c.enabled).ToArray();
                Assert.That(copies.Length, Is.EqualTo(skins.Length));
                Assert.That(skins.All(s => !s.enabled));
                Bounds All(System.Collections.Generic.IEnumerable<Bounds> parts) => parts.Aggregate((a, b) => { a.Encapsulate(b); return a; });
                var body = All(copies.Select(c => c.bounds));
                Assert.That(body.size.y, Is.InRange(1.5f, 2.1f), "standing, at its real size");
                Assert.That(body.min.y, Is.EqualTo(0f).Within(0.12f));
                Assert.That(new Vector2(body.center.x - 2f, body.center.z - 3f).magnitude, Is.LessThan(0.35f));

                view.Place(ghost, 5f, true);
                Assert.That(skins.All(s => s.enabled) && copies.All(c => !c.enabled), "near again: skinned");
                view.Place(ghost, 5f, false);
                Assert.That(skins.All(s => !s.enabled) && copies.All(c => c.enabled), "near, but one too many: baked");
                view.Place(ghost, 5f, true);
                view.Happened(ghost, new ZombieEvent { Kind = ZombieEventKind.Death });
                for (var t = 0f; t < 5f; t += Time.deltaTime)
                {
                    view.Place(ghost, 5f, true);
                    yield return null;
                }

                Assert.That(root.GetComponentInChildren<Animator>().enabled, Is.False);
                copies = root.GetComponentsInChildren<MeshRenderer>().Where(c => c.enabled).ToArray();
                Assert.That(copies.Length, Is.EqualTo(ZombieAnatomy.Count - 1));
                Assert.That(All(copies.Select(c => c.bounds)).size.y, Is.LessThan(0.9f), "lying down");
                view.Hide();
                view.Show(ghost);
                view.Place(ghost, 40f, true);
                copies = root.GetComponentsInChildren<MeshRenderer>().Where(c => c.enabled).ToArray();
                Assert.That(All(copies.Select(c => c.bounds)).size.y, Is.GreaterThan(1.4f), "a reused body stands up at once, also far away");
                view.Place(ghost, 5f, true);
                yield return null;
                yield return null;
                Assert.That(root.GetComponentsInChildren<SkinnedMeshRenderer>().Count(s => s.enabled), Is.EqualTo(ZombieAnatomy.Count - 1));
                Assert.That(root.GetComponentInChildren<ModularZombie>().CurrentClip, Does.StartWith("Zombie_Idle"));
            }
            finally
            {
                view.Destroy();
                Object.Destroy(root.gameObject);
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

                view.Place(ghost, 5f, true);
                Assert.That(body.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(r => r.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.Off));
                view.Place(ghost, 30f, true);
                Assert.That(body.GetComponentsInChildren<SkinnedMeshRenderer>(true).All(r => r.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.Off));

                view.Happened(ghost, new ZombieEvent { Kind = ZombieEventKind.Attack, Data = 128 });
                Assert.That(body.IsBusy, Is.True);
                var first = body.CurrentClip;
                view.Happened(ghost, new ZombieEvent { Kind = ZombieEventKind.Attack, Data = 128 | 4 });
                Assert.That(body.CurrentClip, Is.Not.EqualTo(first), "an attack the server started always shows");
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
