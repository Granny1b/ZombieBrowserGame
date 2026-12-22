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
        /// <summary>What the plan says for a lone body at this distance.</summary>
        private static ZombieDraw How(float metres, bool full = true) => new ZombieDraw
        {
            Distance = metres, FullMotion = full && metres < 25f, Shadow = metres < 20f, Pose = metres >= 25f || !full, Detail = metres < 25f ? 0 : 2,
        };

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
                view.Place(ghost, How(40));
                var copies = root.GetComponentsInChildren<MeshRenderer>().Where(c => c.enabled).ToArray();
                Assert.That(copies.Length, Is.EqualTo(skins.Length));
                Assert.That(skins.All(s => !s.enabled));
                Bounds All(System.Collections.Generic.IEnumerable<Bounds> parts) => parts.Aggregate((a, b) => { a.Encapsulate(b); return a; });
                var body = All(copies.Select(c => c.bounds));
                Assert.That(body.size.y, Is.InRange(1.5f, 2.1f), "standing, at its real size");
                Assert.That(body.min.y, Is.EqualTo(0f).Within(0.12f));
                Assert.That(new Vector2(body.center.x - 2f, body.center.z - 3f).magnitude, Is.LessThan(0.35f));

                view.Place(ghost, How(5));
                Assert.That(skins.All(s => s.enabled) && copies.All(c => !c.enabled), "near again: skinned");
                view.Place(ghost, How(5, false));
                Assert.That(skins.All(s => !s.enabled) && copies.All(c => c.enabled), "near, but one too many: baked");
                view.Place(ghost, How(5));
                view.Happened(ghost, new ZombieEvent { Kind = ZombieEventKind.Death });
                for (var t = 0f; t < 5f; t += Time.deltaTime)
                {
                    view.Place(ghost, How(5));
                    yield return null;
                }

                Assert.That(root.GetComponentInChildren<Animator>().enabled, Is.False);
                copies = root.GetComponentsInChildren<MeshRenderer>().Where(c => c.enabled).ToArray();
                Assert.That(copies.Length, Is.EqualTo(ZombieAnatomy.Count - 1));
                Assert.That(All(copies.Select(c => c.bounds)).size.y, Is.LessThan(0.9f), "lying down");
                view.Hide();
                view.Show(ghost);
                view.Place(ghost, How(40));
                copies = root.GetComponentsInChildren<MeshRenderer>().Where(c => c.enabled).ToArray();
                Assert.That(All(copies.Select(c => c.bounds)).size.y, Is.GreaterThan(1.4f), "a reused body stands up at once, also far away");
                view.Place(ghost, How(5));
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

        /// <summary>
        /// A baked body whose Animator only moves when it takes a pose has the same pose as one that is animated every frame,
        /// through walking, an attack, a cut and a fall, and moves on without a jump when it is skinned again (ADR 026).
        /// </summary>
        [UnityTest]
        public IEnumerator ABodyThatRestsBetweenItsPoses_KeepsTimeWithOneThatDoesNot()
        {
            GameObject prefab = null;
            foreach (var guid in AssetDatabase.FindAssets("Infected_Cinder t:Prefab"))
            {
                prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid));
            }

            if (GameInfo.IsDedicatedServer) Assert.Ignore("The active build target is the dedicated server, which draws no zombies.");
            if (!prefab) Assert.Ignore("The local modular character library is not in this checkout.");
            var live = Object.Instantiate(prefab).GetComponent<ModularZombie>();
            var rests = Object.Instantiate(prefab, new Vector3(3f, 0f, 0f), Quaternion.identity).GetComponent<ModularZombie>();
            var both = new[] { live, rests };
            var bones = both.Select(b => b.GetComponentsInChildren<SkinnedMeshRenderer>(true)[0].bones).ToArray();
            var animator = rests.GetComponent<Animator>();
            float Apart()
            {
                var most = 0f;
                for (var i = 0; i < bones[0].Length; i++) most = Mathf.Max(most, Quaternion.Angle(bones[0][i].localRotation, bones[1][i].localRotation));
                return most;
            }

            IEnumerator Run(string what, float seconds, float posesPerSecond)
            {
                var next = 0f;
                for (var t = 0f; t < seconds; t += Time.deltaTime)
                {
                    yield return null;
                    if (t < next) continue;
                    next += 1f / posesPerSecond;
                    rests.Rebake();
                    if (t > 0.3f) Assert.That(Apart(), Is.LessThan(12f), $"{what} after {t:0.00} s: {rests.CurrentClip}");
                }
            }

            Time.captureFramerate = 60; // the two are one frame apart where the test looks: keep that short
            try
            {
                foreach (var body in both)
                {
                    body.GetComponent<Animator>().cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    body.Restore(ZombieAnatomy.Preset(ZombieStyle.Cinder), LimbLoss.None, isMoving: true);
                }

                yield return null;
                rests.SetFrozen(true);
                Assert.That(animator.enabled, Is.False);
                var held = bones[1].Select(b => b.localRotation).ToArray();
                for (var i = 0; i < 10; i++) yield return null;
                Assert.That(bones[1].Select(b => b.localRotation), Is.EqualTo(held), "nothing moves between two poses");
                yield return Run("walking", 1.2f, 10f);
                foreach (var body in both) body.ConfirmedAttack(true, 1, 1f);
                yield return Run("attacking", 1f, 7f);
                foreach (var body in both) body.Sever(ZombiePart.ThighL, false);
                yield return Run("falling", 0.6f, 10f);
                for (var i = 0; i < 30; i++) yield return null; // out of view: no poses at all
                foreach (var body in both) body.SetMotion(true, true);
                for (var i = 0; i < 90; i++) yield return null;
                yield return Run("seen again", 0.5f, 15f);
                Assert.That(rests.CurrentClip, Is.EqualTo(live.CurrentClip));
                rests.SetFrozen(false);
                Assert.That(animator.enabled, Is.True);
                Assert.That(Apart(), Is.LessThan(12f), "skinned again, at once");
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                for (var i = 0; i < 5; i++) yield return null;
                Assert.That(Apart(), Is.LessThan(12f), "and it runs on by itself");
                foreach (var body in both) body.Die();
                rests.SetFrozen(true);
                yield return new WaitForSeconds(3f);
                rests.Rebake();
                Assert.That(rests.Settled && live.Settled);
                Assert.That(Apart(), Is.LessThan(2f), "both lie the same way");
            }
            finally
            {
                Time.captureFramerate = 0;
                foreach (var body in both) Object.Destroy(body.gameObject);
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

                view.Place(ghost, How(5));
                Assert.That(body.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(r => r.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.Off));
                view.Place(ghost, How(30));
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
