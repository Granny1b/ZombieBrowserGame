#if UNITY_EDITOR
using System.Collections;
using Game.Core;
using Game.Net;
using Game.Net.Combat;
using Game.Player;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Game.Tests.PlayMode
{
    /// <summary>
    /// The weapon in the hands on a real body (ADR 005 round 4). With the owner's local art: both palms on every weapon.
    /// Without it, as in a clean clone: the placeholder guns on the capsule, and no warning.
    /// </summary>
    public sealed class WeaponViewPlayTests
    {
        private const string Content = "Assets/Game/Content/";

        private sealed class AfterAnimation : MonoBehaviour
        {
            public System.Action Do;

            private void LateUpdate() => Do?.Invoke();
        }

        /// <summary>On a host another player's weapon has the simulation's clock too, like one's own.</summary>
        public enum Whose { Own, AnothersOnAHost, AnothersOnAClient }

        private GameObject _player;
        private GameObject _camera;
        private RenderTexture _screen;
        private WeaponCatalog _catalog;
        private WeaponCatalog _catalogBefore;

        [SetUp]
        public void SetUp()
        {
            _catalogBefore = WeaponCatalog.Active;
            _catalog = AssetDatabase.LoadAssetAtPath<WeaponCatalog>(Content + "Weapons/WeaponCatalog.asset");
            WeaponCatalog.SetActive(_catalog);
            _camera = new GameObject("Camera", typeof(Camera));
            _camera.transform.SetPositionAndRotation(new Vector3(0f, 1.2f, 4f), Quaternion.Euler(0f, 180f, 0f));
            _screen = new RenderTexture(64, 64, 16); // batch mode has no screen, and unseen arms are not posed
            _camera.GetComponent<Camera>().targetTexture = _screen;
        }

        [TearDown]
        public void TearDown()
        {
            AssetRegistry.ResetLocalOverrideCache();
            WeaponCatalog.SetActive(_catalogBefore);
            Object.Destroy(_player);
            Object.Destroy(_camera);
            Object.Destroy(_screen);
        }

        private PlayerWeaponView Create(AssetRegistry registry, out PlayerAnimationDriver driver)
        {
            _player = new GameObject("Player") { layer = GameLayers.Player };
            _player.SetActive(false);
            driver = _player.AddComponent<PlayerAnimationDriver>();
            var visual = _player.AddComponent<CharacterVisual>();
            var view = _player.AddComponent<PlayerWeaponView>();
            Set(driver, "_definition", AssetDatabase.LoadAssetAtPath<CharacterAnimationDefinition>(Content + "Characters/PlayerAnimation.asset"));
            Set(visual, "_registry", registry);
            Set(visual, "_driver", driver);
            Set(view, "_registry", registry);
            Set(view, "_visuals", AssetDatabase.LoadAssetAtPath<WeaponVisualDefinition>(Content + "Weapons/WeaponVisuals.asset"));
            Set(view, "_visual", visual);
            Set(view, "_driver", driver);
            _player.SetActive(true);
            return view;
        }

        private static void Set(Object target, string field, Object value)
        {
            var so = new SerializedObject(target);
            so.FindProperty(field).objectReferenceValue = value;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void IgnoreOnTheServer()
        {
            if (GameInfo.IsDedicatedServer)
            {
                Assert.Ignore("The active build target is the dedicated server, which draws no weapons.");
            }
        }

        private static WeaponAnimInput Ready(bool aiming) => new WeaponAnimInput { Phase = WeaponPhase.Ready, Aiming = aiming };

        [UnityTest]
        public IEnumerator BothPalms_AreOnEveryWeapon_StandingAimingAndLookingAround()
        {
            IgnoreOnTheServer();
            var registry = AssetDatabase.LoadAssetAtPath<AssetRegistry>(Content + "AssetRegistry.asset");
            var body = AssetRegistry.Resolve(AssetRegistry.PlayerCharacterId, registry);
            if (body == null || body.Prefab == null)
            {
                Assert.Ignore("no local character model on this machine");
            }

            var view = Create(registry, out var driver);
            var visuals = AssetDatabase.LoadAssetAtPath<WeaponVisualDefinition>(Content + "Weapons/WeaponVisuals.asset");
            var late = _player.AddComponent<AfterAnimation>();
            Assert.IsNotNull(view.RightArm, "the character is not a humanoid");
            for (var index = 0; index < _catalog.Weapons.Length; index++)
            {
                foreach (var pitch in new[] { 0f, 40f, -40f })
                {
                    foreach (var aiming in new[] { false, true })
                    {
                        var weapon = index;
                        Vector3 right = default, left = default, support = default;
                        late.Do = () =>
                        {
                            driver.Drive(new CharacterAnimInput { Grounded = true, AimPitch = pitch }, 0.1f);
                            view.Show(new WeaponViewInput { WeaponIndex = weapon, Anim = Ready(aiming), AimPitch = pitch }, 0.1f);
                            right = view.RightArm.PalmPosition; // the Animator writes the arms again next frame
                            left = view.LeftArm.PalmPosition;
                            support = view.SupportPoint;
                        };
                        for (var i = 0; i < 20; i++)
                        {
                            yield return null;
                        }

                        var id = _catalog.Weapons[index].ModelId;
                        var asset = AssetRegistry.Resolve(id, registry);
                        Assert.IsTrue(visuals.TryFind(id, asset != null && asset.Prefab != null ? asset.Prefab.name : string.Empty, out var entry));
                        var at = $"{id}, pitch {pitch}, aiming {aiming}";
                        Assert.Less(Vector3.Distance(right, view.Weapon.TransformPoint(entry.GripPosition)), 0.01f, "right, " + at);
                        if (entry.HasSupportHand)
                        {
                            Assert.Less(Vector3.Distance(left, view.Weapon.TransformPoint(support)), 0.03f, "left, " + at);
                            // Along a long gun the hand may be further back; never beside it.
                            var along = support - entry.SupportHandPosition;
                            Assert.Less(new Vector2(along.x, along.y).magnitude, 0.03f, "beside the fore-end, " + at);
                            Assert.That(along.z, Is.InRange(-0.25f, 0.002f), "along the fore-end, " + at);
                        }

                        Assert.AreEqual(entry.Hold != WeaponHold.TwoHandedMelee, view.TryGetMuzzle(out _), at);
                    }
                }

                Assert.That(() =>
                    {
                        view.Shot();
                        view.Show(new WeaponViewInput { WeaponIndex = view.WeaponIndex, Anim = Ready(false) }, 0.02f);
                    },
                    UnityEngine.TestTools.Constraints.ConstraintExtensions.AllocatingGCMemory(Is.Not));
            }
        }

        [UnityTest]
        public IEnumerator WithoutLocalArt_EveryWeaponIsAPlaceholder_AndNothingIsLogged()
        {
            IgnoreOnTheServer();
            var registry = ScriptableObject.CreateInstance<AssetRegistry>();
            var field = typeof(AssetRegistry).GetField("_localOverride", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            _ = AssetRegistry.LocalOverride;
            field.SetValue(null, null); // as in a clean clone
            var view = Create(registry, out _);
            for (var index = 0; index < _catalog.Weapons.Length; index++)
            {
                for (var i = 0; i < 3; i++)
                {
                    view.Show(new WeaponViewInput { WeaponIndex = index, Anim = Ready(false) }, 0.05f);
                    yield return null;
                }

                Assert.IsNotNull(view.Weapon, _catalog.Weapons[index].Id);
                Assert.Greater(view.Weapon.GetComponentsInChildren<MeshRenderer>().Length, 1);
                Assert.IsNull(view.Weapon.GetComponentInChildren<Collider>());
                view.Shot();
                view.Swing();
            }

            view.Show(new WeaponViewInput { WeaponIndex = -1, Anim = Ready(false) }, 0.05f);
            Assert.IsNull(view.Weapon, "unarmed");
            LogAssert.NoUnexpectedReceived();
            Object.Destroy(registry);
        }

        /// <summary>
        /// Another player's reload, which only a flag tells about, ends or is broken off at any moment: hands and weapon go on
        /// from where they are. Nothing is lost by a hitch, a frame without time, or while nobody looks.
        /// </summary>
        [UnityTest]
        public IEnumerator AReloadThatEndsAtAnyMoment_NeverJumps_AndNothingIsAllocated()
        {
            IgnoreOnTheServer();
            var registry = AssetDatabase.LoadAssetAtPath<AssetRegistry>(Content + "AssetRegistry.asset");
            var body = AssetRegistry.Resolve(AssetRegistry.PlayerCharacterId, registry);
            if (body == null || body.Prefab == null)
            {
                Assert.Ignore("no local character model on this machine");
            }

            const float frame = 1f / 60f;
            var view = Create(registry, out var driver);
            var late = _player.AddComponent<AfterAnimation>();
            var input = new WeaponViewInput { Anim = Ready(false) };
            input.Anim.StageSecondsLeft = -1f;
            var dt = frame;
            var worst = 0f;
            Vector3 right = default, left = default;
            late.Do = () =>
            {
                driver.Drive(new CharacterAnimInput { Grounded = true }, dt);
                view.Show(input, dt);
                Vector3 r = view.RightArm.PalmPosition, l = view.LeftArm.PalmPosition;
                worst = Mathf.Max(worst, Mathf.Max(Vector3.Distance(r, right), Vector3.Distance(l, left)));
                (right, left) = (r, l);
            };

            IEnumerator Run(int frames, WeaponPhase phase)
            {
                input.Anim.Phase = phase;
                for (var i = 0; i < frames; i++)
                {
                    yield return null;
                }
            }

            for (var index = 0; index < _catalog.Weapons.Length; index++)
            {
                input.WeaponIndex = index;
                yield return Run(90, WeaponPhase.Ready);
                if (_catalog.Weapons[index].IsMelee)
                {
                    continue;
                }

                // A shell takes 33 frames: the end falls on every part of one.
                var most = 0f;
                for (var frames = 20; frames < (_catalog.Weapons[index].PerShellReload ? 140 : 60); frames += 5)
                {
                    yield return Run(frames, WeaponPhase.Reloading);
                    worst = 0f;
                    yield return Run(30, WeaponPhase.Ready);
                    most = Mathf.Max(most, worst);
                }

                Debug.Log($"[Reload End] {_catalog.Weapons[index].Id} {most * 1000f:0} mm in a frame");
                Assert.Less(most, 0.09f, $"{_catalog.Weapons[index].Id}: a hand jumps when the reload is over");

                foreach (var odd in new[] { 0f, 0.5f })
                {
                    yield return Run(40, WeaponPhase.Reloading);
                    dt = odd;
                    yield return Run(2, WeaponPhase.Reloading);
                    dt = frame;
                    _camera.transform.Rotate(0f, 180f, 0f);
                    yield return Run(5, WeaponPhase.Reloading);
                    _camera.transform.Rotate(0f, 180f, 0f);
                    yield return Run(40, WeaponPhase.Ready);
                    Assert.Less(Vector3.Distance(right, view.Weapon.position), 0.6f, "the hand is a number and near the weapon");
                    Assert.Less(Vector3.Distance(left, view.Weapon.position), 1f);
                }

                yield return Run(30, WeaponPhase.Reloading);
                Assert.That(() => view.Show(input, frame), UnityEngine.TestTools.Constraints.ConstraintExtensions.AllocatingGCMemory(Is.Not), "reload");
                yield return Run(3, WeaponPhase.Ready);
                Assert.That(() => view.Show(input, frame), UnityEngine.TestTools.Constraints.ConstraintExtensions.AllocatingGCMemory(Is.Not), "open seams");
                input.WeaponIndex = (index + 1) % _catalog.Weapons.Length;
                yield return Run(50, WeaponPhase.Ready);
                Assert.That(() => view.Show(input, frame), UnityEngine.TestTools.Constraints.ConstraintExtensions.AllocatingGCMemory(Is.Not), "weapon change");
            }
        }

        /// <summary>
        /// ADR 046, K7: reloaded from empty the old magazine falls, once, and lies on the ground; with rounds left it stays in the
        /// hand. Without the art the stand-ins do the same.
        /// </summary>
        [UnityTest]
        public IEnumerator TheEmptyMagazine_FallsToTheGround_Once_AndIsGoneAfterAWhile()
        {
            IgnoreOnTheServer();
            var floor = new GameObject("Floor", typeof(BoxCollider)) { layer = GameLayers.Level };
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            floor.transform.localScale = new Vector3(20f, 1f, 20f);
            Physics.SyncTransforms(); // FishNet, in a test before this one, left Unity's own physics steps off
            _camera.tag = "MainCamera"; // they fall only near it
            var view = Create(AssetDatabase.LoadAssetAtPath<AssetRegistry>(Content + "AssetRegistry.asset"), out var driver);
            var visuals = AssetDatabase.LoadAssetAtPath<WeaponVisualDefinition>(Content + "Weapons/WeaponVisuals.asset");
            var late = _player.AddComponent<AfterAnimation>();
            var input = new WeaponViewInput { Anim = Ready(false) };
            late.Do = () =>
            {
                driver.Drive(new CharacterAnimInput { Grounded = true }, 1f / 30f);
                view.Show(input, 1f / 30f);
            };

            IEnumerator Reload(int index, bool empty, bool known)
            {
                input.WeaponIndex = index;
                input.Anim = Ready(false);
                input.Anim.StageSecondsLeft = known ? 0f : -1f;
                for (var i = 0; i < 45; i++)
                {
                    yield return null;
                }

                var weapon = _catalog.Weapons[index];
                (input.Anim.Phase, input.Anim.MagazineEmpty) = (WeaponPhase.Reloading, empty);
                for (var left = (empty ? weapon.ReloadEmptyMs : weapon.ReloadTacticalMs) / 1000f; left > 0f; left -= 1f / 30f)
                {
                    input.Anim.StageSecondsLeft = known ? left : -1f;
                    yield return null;
                }

                input.Anim = Ready(false);
                input.Anim.StageSecondsLeft = known ? 0f : -1f;
                yield return null;
            }

            var before = Time.timeScale;
            var dropping = 0;
            try
            {
                for (var index = 0; index < _catalog.Weapons.Length; index++)
                {
                    var weapon = _catalog.Weapons[index];
                    if (weapon.IsMelee || weapon.PerShellReload)
                    {
                        continue;
                    }

                    Assert.IsTrue(visuals.TryFind(weapon.ModelId, string.Empty, out var entry));
                    Assert.IsTrue(visuals.TryFindFeel(weapon.ModelId, entry.Hold, out var feel));
                    yield return Reload(index, false, true);
                    Assert.AreEqual(0, FallingMagazines.Shown, weapon.Id + ": there were rounds in it");
                    yield return Reload(index, false, false);
                    Assert.AreEqual(0, FallingMagazines.Shown, weapon.Id + ": of another player nobody knows");
                    yield return Reload(index, true, true);
                    Assert.AreEqual(feel.DropsMagazine ? 1 : 0, FallingMagazines.Shown, weapon.Id);
                    if (!feel.DropsMagazine)
                    {
                        continue;
                    }

                    dropping++;
                    yield return new WaitForSeconds(1f);
                    var magazine = GameObject.Find("Magazines on the ground").GetComponentInChildren<MeshRenderer>();
                    Assert.AreEqual(0f, magazine.bounds.min.y, 0.02f, weapon.Id + ": on the floor");
                    Assert.Less(magazine.bounds.size.y, 0.09f, weapon.Id + ": on its side");
                    Assert.Less(new Vector2(magazine.bounds.center.x, magazine.bounds.center.z).magnitude, 1.5f, weapon.Id + ": beside the player");
                    Assert.IsNull(magazine.GetComponent<Collider>());
                    Time.timeScale = 20f;
                    yield return new WaitForSeconds(FallingMagazines.Seconds);
                    Time.timeScale = before;
                    yield return null;
                    Assert.AreEqual(0, FallingMagazines.Shown, weapon.Id + ": gone");
                }

                Assert.Greater(dropping, 0, "none of them drops one");

                // A handful at most, and once they are made a new one costs nothing.
                var part = view.Weapon.GetComponentInChildren<MeshRenderer>();
                var camera = part.bounds.center;
                for (var i = 0; i < FallingMagazines.Most + 2; i++)
                {
                    Assert.IsTrue(FallingMagazines.Drop(part, 0f, camera));
                    yield return null;
                }

                Assert.AreEqual(FallingMagazines.Most, FallingMagazines.Shown);
                Assert.That(() => { FallingMagazines.Drop(part, 0f, camera); }, UnityEngine.TestTools.Constraints.ConstraintExtensions.AllocatingGCMemory(Is.Not));
                Assert.IsFalse(FallingMagazines.Drop(part, 0f, camera + Vector3.right * (FallingMagazines.Near + 1f)), "nobody would see it");
            }
            finally
            {
                Time.timeScale = before;
                Object.Destroy(floor);
                Object.Destroy(GameObject.Find("Magazines on the ground"));
            }
        }

        /// <summary>
        /// ADR 046: before a wall the weapon is folded, a shot has it up at once and begins where it is then, and looking it over
        /// may be left at any moment. Nothing is allocated.
        /// </summary>
        [UnityTest]
        public IEnumerator AWallFoldsTheWeapon_AShotRaisesIt_AndLookingItOverMayEndAnyTime([Values] Whose whose)
        {
            IgnoreOnTheServer();
            var registry = AssetDatabase.LoadAssetAtPath<AssetRegistry>(Content + "AssetRegistry.asset");
            var body = AssetRegistry.Resolve(AssetRegistry.PlayerCharacterId, registry);
            if (body == null || AssetRegistry.Resolve(TransferSet.IdOf(AssetRegistry.PlayerCharacterId), registry) == null)
            {
                Assert.Ignore("no local moves on this machine");
            }

            const float frame = 1f / 60f;
            var view = Create(registry, out var driver);
            _camera.transform.position = new Vector3(3f, 1.2f, 0f);
            _camera.transform.rotation = Quaternion.Euler(0f, -90f, 0f);
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.transform.SetParent(_player.transform); // goes with it
            wall.layer = GameLayers.Level;
            wall.transform.localScale = new Vector3(4f, 6f, 0.2f);
            wall.transform.position = new Vector3(0f, 0f, 1.1f);
            wall.SetActive(false);
            var late = _player.AddComponent<AfterAnimation>();
            var input = new WeaponViewInput { Own = whose == Whose.Own, Anim = Ready(false) };
            input.Anim.StageSecondsLeft = whose == Whose.AnothersOnAClient ? -1f : 0f;
            var worst = 0f;
            Vector3 right = default, left = default;
            late.Do = () =>
            {
                driver.Drive(new CharacterAnimInput { Grounded = true }, frame);
                view.Show(input, frame);
                Vector3 r = view.RightArm.PalmPosition, l = view.LeftArm.PalmPosition;
                worst = Mathf.Max(worst, Mathf.Max(Vector3.Distance(r, right), Vector3.Distance(l, left)));
                (right, left) = (r, l);
            };

            IEnumerator Run(int frames)
            {
                for (var i = 0; i < frames; i++)
                {
                    yield return null;
                }
            }

            for (var index = 0; index < _catalog.Weapons.Length; index++)
            {
                var id = _catalog.Weapons[index].Id;
                input.WeaponIndex = index;
                yield return Run(90);
                Assert.AreEqual(0f, view.Fold, id);
                view.TryGetMuzzle(out var held);

                worst = 0f;
                wall.SetActive(true);
                Physics.SyncTransforms();
                yield return Run(60);
                Assert.Greater(view.Fold, 0.95f, id);
                Assert.Less(worst, 0.05f, $"{id}: a hand jumps when it is folded");
                if (!_catalog.Weapons[index].IsMelee)
                {
                    Assert.IsTrue(view.TryGetFeel(out var feel), id);
                    Assert.Less(view.Weapon.forward.y, -Mathf.Sin((feel.WallPitch - 5f) * Mathf.Deg2Rad), id);
                    view.Shot();
                    yield return Run(1);
                    view.TryGetMuzzle(out var fired);
                    Assert.Less(Vector3.Distance(fired, held), 0.2f, $"{id}: the shot begins where the weapon is going");
                    yield return Run(6);
                    Assert.Less(view.Fold, 0.1f, $"{id}: up at once");
                    yield return Run(20);
                    Assert.Less(view.Fold, 0.01f, $"{id}: and it stays up");
                    yield return Run(120);
                    Assert.Greater(view.Fold, 0.9f, id);
                }

                Assert.That(() => view.Show(input, frame), UnityEngine.TestTools.Constraints.ConstraintExtensions.AllocatingGCMemory(Is.Not), "folded");
                wall.SetActive(false);
                Physics.SyncTransforms();
                yield return Run(60);
                Assert.AreEqual(0f, view.Fold, id);

                var most = 0f;
                foreach (var until in new[] { 10, 12, 15, 18, 20, 22, 34, 46, 58, 70, 82, 94 })
                {
                    worst = 0f;
                    for (var i = 0; i < until; i++)
                    {
                        view.Inspect = i / 100f;
                        yield return null;
                    }

                    view.Inspect = -1f;
                    yield return Run(5);
                    view.Inspect = 0f; // again, before the hands are back
                    yield return Run(20);
                    view.Inspect = -1f;
                    yield return Run(15);
                    most = Mathf.Max(most, worst);
                }

                // Through a strong scope one's own weapon stays up. Another one's does not care who looks at it through one.
                if (index == 0)
                {
                    try
                    {
                        CameraZoom.Set(3f);
                        wall.SetActive(true);
                        Physics.SyncTransforms();
                        yield return Run(60);
                        Assert.AreEqual(whose == Whose.Own ? 0f : 1f, view.Fold, 0.05f, "through a scope");
                    }
                    finally
                    {
                        CameraZoom.Set(1f);
                    }
                }

                // A body that falls lets the fold go little by little: the camera stands back by it.
                if (index == 0)
                {
                    var alive = late.Do;
                    wall.SetActive(true);
                    Physics.SyncTransforms();
                    yield return Run(60);
                    var folded = view.Fold;
                    late.Do = () => view.Fall(_player.transform, 0f, frame);
                    yield return Run(1);
                    Assert.That(view.Fold, Is.InRange(folded - 0.2f, folded - 0.05f), "the camera would jump");
                    yield return Run(20);
                    Assert.AreEqual(0f, view.Fold);
                    wall.SetActive(false);
                    Physics.SyncTransforms();
                    late.Do = alive;
                    yield return Run(60);
                }

                Debug.Log($"[Inspect End] {id} {most * 1000f:0} mm in a frame");
                Assert.Less(most, 0.05f, $"{id}: a hand jumps when it is no longer looked over");
                view.Inspect = 0.5f;
                yield return Run(20);
                Assert.That(() => view.Show(input, frame), UnityEngine.TestTools.Constraints.ConstraintExtensions.AllocatingGCMemory(Is.Not), "looked over");
                view.Inspect = -1f;
            }

        }

        /// <summary>A remote player swaps the gun in the hands with one in its backpack: the old one is not carried any more.</summary>
        [UnityTest]
        public IEnumerator AWeaponThatWentIntoTheBackpack_DoesNotStayOnTheBack()
        {
            IgnoreOnTheServer();
            var view = Create(AssetDatabase.LoadAssetAtPath<AssetRegistry>(Content + "AssetRegistry.asset"), out _);
            var carbine = System.Array.FindIndex(_catalog.Weapons, w => w.Id == "weapon.ar_carbine");
            var sniper = System.Array.FindIndex(_catalog.Weapons, w => w.Id == "weapon.sniper_bolt");
            var pistol = System.Array.FindIndex(_catalog.Weapons, w => w.Id == "weapon.pistol_light");
            var remote = Ready(false);
            remote.StageSecondsLeft = -1f;

            view.Carry(carbine, -1, pistol, -1);
            for (var i = 0; i < 20; i++)
            {
                view.Show(new WeaponViewInput { WeaponIndex = carbine, Anim = remote }, 0.05f);
                yield return null;
            }

            var old = view.Weapon.gameObject;
            view.Carry(sniper, -1, pistol, -1);
            for (var i = 0; i < 60; i++)
            {
                view.Show(new WeaponViewInput { WeaponIndex = sniper, Anim = remote }, 0.05f);
                yield return null;
            }

            Assert.AreEqual(sniper, view.WeaponIndex);
            Assert.IsFalse(old.activeSelf, "it is in the backpack now");

            view.Carry(sniper, -1, pistol, -1);
            var rifle = view.Weapon.gameObject;
            for (var i = 0; i < 60; i++)
            {
                view.Show(new WeaponViewInput { WeaponIndex = pistol, Anim = remote }, 0.05f);
                yield return null;
            }

            Assert.AreEqual(pistol, view.WeaponIndex);
            Assert.IsTrue(rifle.activeSelf, "still carried: it hangs on the body");
        }

        /// <summary>The number of a part in its place, as the loadout and the wire carry it (ADR 034).</summary>
        private static ulong Packed(string part)
        {
            var catalog = AttachmentCatalog.Load();
            var number = System.Array.FindIndex(catalog.Attachments, a => a.Id == part) + 1;
            Assert.Greater(number, 0, part);
            for (var place = 0; ; place++)
            {
                if (1 << place == (int)catalog.Attachments[number - 1].Slot)
                {
                    return (ulong)number << 8 * place;
                }
            }
        }

        private int WeaponNumber(string id) => System.Array.FindIndex(_catalog.Weapons, w => w.Id == id);

        /// <summary>The models of a weapon that are drawn: in the hands or on the body.</summary>
        private int Shown(string modelId)
        {
            var shown = 0;
            foreach (var t in _player.GetComponentsInChildren<Transform>())
            {
                shown += t.name == modelId ? 1 : 0;
            }

            return shown;
        }

        /// <summary>
        /// ADR 034: every part shows on every weapon it goes on, in the player's own hands and in another player's, and a longer
        /// muzzle moves the place where shots begin. With ZGZ_PART_PICTURES set to a folder it also takes a picture of each.
        /// </summary>
        [UnityTest]
        public IEnumerator EveryPart_ShowsOnEveryWeaponItGoesOn([Values(false, true)] bool ofAnother)
        {
            IgnoreOnTheServer();
            var registry = AssetDatabase.LoadAssetAtPath<AssetRegistry>(Content + "AssetRegistry.asset");
            var parts = AttachmentCatalog.Load();
            if (System.Array.Exists(parts.Attachments, a => AssetRegistry.Resolve(a.ModelId, registry)?.Prefab == null))
            {
                Assert.Ignore("no local models of the parts on this machine");
            }

            var view = Create(registry, out var driver);
            var late = _player.AddComponent<AfterAnimation>();
            var input = new WeaponViewInput { Anim = Ready(true) };
            input.Anim.StageSecondsLeft = ofAnother ? -1f : 0f;
            Vector3 muzzle = default;
            var drawn = string.Empty;
            late.Do = () =>
            {
                driver.Drive(new CharacterAnimInput { Grounded = true }, 0.05f);
                view.Show(input, 0.05f);
                view.TryGetMuzzle(out var at);
                muzzle = view.Weapon != null ? view.Weapon.InverseTransformPoint(at) : default;
            };
            var folder = ofAnother ? null : System.Environment.GetEnvironmentVariable("ZGZ_PART_PICTURES");
            var pairs = 0;
            for (var weapon = 0; weapon < _catalog.Weapons.Length; weapon++)
            {
                input.WeaponIndex = weapon;
                input.Parts = 0UL;
                for (var i = 0; i < 45; i++)
                {
                    yield return null;
                }

                var plain = muzzle;
                Picture(folder, view, _catalog.Weapons[weapon].Id);
                foreach (var part in parts.Attachments)
                {
                    if (!part.Fits(_catalog.Weapons[weapon]))
                    {
                        continue;
                    }

                    pairs++;
                    drawn = $"{part.Id} on {_catalog.Weapons[weapon].Id}";
                    input.Parts = Packed(part.Id);
                    for (var i = 0; i < 4; i++)
                    {
                        yield return null;
                    }

                    Assert.AreEqual(input.Parts, view.Parts, drawn + ": at once, the weapon stays in the hands");
                    var model = System.Array.Find(view.Weapon.GetComponentsInChildren<Transform>(), t => t.name == part.Id);
                    Assert.IsNotNull(model, drawn);
                    Assert.IsTrue(System.Array.Exists(model.GetComponentsInChildren<Renderer>(), r => r.enabled && !r.forceRenderingOff), drawn);
                    Assert.AreEqual(1, Shown(_catalog.Weapons[weapon].ModelId), drawn + ": the old model is gone");
                    if (part.Slot == AttachmentSlotFlags.Muzzle)
                    {
                        // A brake sits around the end of some barrels; a silencer always makes them longer.
                        Assert.GreaterOrEqual(muzzle.z, plain.z + (part.Effects.Silenced ? 0.05f : -0.0005f), drawn + ": shots begin at its end");
                    }

                    Picture(folder, view, _catalog.Weapons[weapon].Id + "+" + part.Id);
                }
            }

            Assert.Greater(pairs, 8);
        }

        private void Picture(string folder, PlayerWeaponView view, string name)
        {
            if (string.IsNullOrEmpty(folder) || view.Weapon == null)
            {
                return;
            }

            var texture = new RenderTexture(900, 500, 24);
            var camera = new GameObject("Picture", typeof(Camera)).GetComponent<Camera>();
            var middle = view.Weapon.TransformPoint(new Vector3(0f, 0.03f, 0.25f));
            camera.transform.position = middle + view.Weapon.rotation * new Vector3(0.95f, 0.25f, 0.35f);
            camera.transform.LookAt(middle);
            camera.fieldOfView = 45f;
            camera.nearClipPlane = 0.02f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.55f, 0.6f, 0.65f);
            camera.targetTexture = texture;
            var sun = new GameObject("Sun", typeof(Light)).GetComponent<Light>();
            sun.type = LightType.Directional;
            sun.transform.rotation = Quaternion.Euler(40f, -60f, 0f);
            camera.Render();
            RenderTexture.active = texture;
            var picture = new Texture2D(900, 500, TextureFormat.RGB24, false);
            picture.ReadPixels(new Rect(0, 0, 900, 500), 0, 0);
            picture.Apply();
            RenderTexture.active = null;
            System.IO.Directory.CreateDirectory(folder);
            System.IO.File.WriteAllBytes(System.IO.Path.Combine(folder, name + ".jpg"), picture.EncodeToJPG(88));
            camera.targetTexture = null;
            Object.DestroyImmediate(sun.gameObject);
            Object.DestroyImmediate(camera.gameObject);
            Object.Destroy(picture);
            Object.Destroy(texture);
        }

        /// <summary>
        /// ADR 034: two equal guns with different parts are two models. Fitting a part to the one in the hands changes only that
        /// one, and models nobody carries any more are thrown away.
        /// </summary>
        [UnityTest]
        public IEnumerator TwoEqualGuns_WithDifferentParts_AreTwoModels([Values(false, true)] bool ofAnother)
        {
            IgnoreOnTheServer();
            var view = Create(AssetDatabase.LoadAssetAtPath<AssetRegistry>(Content + "AssetRegistry.asset"), out _);
            var gun = WeaponNumber("weapon.ar_carbine");
            var model = _catalog.Weapons[gun].ModelId;
            var input = new WeaponViewInput { WeaponIndex = gun, Anim = Ready(false) };
            input.Anim.StageSecondsLeft = ofAnother ? -1f : 0f;
            ulong silencer = Packed("attachment.silencer"), dot = Packed("attachment.sight_red_dot");
            ulong first = silencer, second = 0UL;

            IEnumerator Run(int frames)
            {
                for (var i = 0; i < frames; i++)
                {
                    view.Carry(gun, first, gun, second, -1, 0UL, -1, 0UL);
                    view.Show(input, 0.05f);
                    yield return null;
                }
            }

            input.Parts = first;
            yield return Run(30);
            var held = view.Weapon;
            Assert.AreEqual(silencer, view.Parts);

            input.Parts = second; // the other one, from the back
            yield return Run(60);
            Assert.AreNotSame(held, view.Weapon);
            Assert.AreEqual((gun, 0UL), (view.WeaponIndex, view.Parts));

            var place = view.Weapon.position;
            second = input.Parts = dot;
            yield return Run(1);
            Assert.AreEqual(dot, view.Parts, "at once: nobody puts the weapon away to fit a sight");
            Assert.Less(Vector3.Distance(place, view.Weapon.position), 0.05f);

            for (var i = 0; i < 12; i++)
            {
                second = input.Parts = i % 2 == 0 ? dot | silencer : dot;
                yield return Run(3);
            }

            var all = 0;
            foreach (var t in _player.GetComponentsInChildren<Transform>(true))
            {
                all += t.name == model ? 1 : 0;
            }

            Assert.LessOrEqual(all, 4, "the two carried ones, the plain one, and at most the last one taken off");

            first = 0UL; // now both are the same but for the sight
            second = input.Parts = 0UL;
            yield return Run(60);
            Assert.AreEqual(1, Shown(model), "two equal guns share a model, as before");
        }

        /// <summary>
        /// A dead player lets go of the weapon (ADR 034): every one lies flat on the ground beside the body, on the other side when
        /// a wall is in the way, and once it lies nothing moves or allocates. The clean clone's placeholders do the same.
        /// </summary>
        [UnityTest]
        public IEnumerator ADeadPlayersWeapon_LiesFlatOnTheGround_AndThenNothingMoves()
        {
            IgnoreOnTheServer();
            var view = Create(AssetDatabase.LoadAssetAtPath<AssetRegistry>(Content + "AssetRegistry.asset"), out var driver);
            var root = new GameObject("Root").transform;
            root.SetPositionAndRotation(new Vector3(50f, 3f, 50f), Quaternion.Euler(0f, 70f, 0f));
            _camera.transform.SetPositionAndRotation(root.position + new Vector3(0f, 1.5f, 5f), Quaternion.Euler(10f, 180f, 0f));
            _player.transform.SetParent(root, false);
            Block(root, new Vector3(0f, -0.5f, 0f), new Vector3(20f, 1f, 20f));
            GameObject wall = null;
            var share = -1f;
            var weapon = 0;
            var late = _player.AddComponent<AfterAnimation>();
            late.Do = () =>
            {
                driver.Drive(new CharacterAnimInput { Grounded = true }, 0.05f);
                if (share < 0f)
                {
                    view.Show(new WeaponViewInput { WeaponIndex = weapon, Anim = Ready(false) }, 0.05f);
                    return;
                }

                DeathPose.Lie(_player.transform, share, view.SomethingOnTheBack);
                view.Fall(root, share, 0.05f);
            };
            for (var i = 0; i < _catalog.Weapons.Length * 2; i++)
            {
                weapon = i % _catalog.Weapons.Length;
                var walled = i >= _catalog.Weapons.Length;
                if (walled && wall == null)
                {
                    wall = Block(root, new Vector3(0.75f, 1f, 0f), new Vector3(0.5f, 2f, 8f));
                    Physics.SyncTransforms();
                }

                var at = $"{_catalog.Weapons[weapon].Id}, wall {walled}";
                share = -1f;
                _player.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
                for (var frame = 0; frame < 30; frame++)
                {
                    yield return null;
                }

                Assert.IsFalse(view.Fallen, at);
                Assert.IsTrue(view.Weapon.IsChildOf(_player.transform), at);
                for (share = 0f; share < 1f; share += 0.1f)
                {
                    yield return null;
                }

                share = 1f;
                for (var frame = 0; frame < 10; frame++)
                {
                    yield return null;
                }

                Assert.IsTrue(view.Fallen, at);
                Assert.Less(Mathf.Abs(view.Weapon.forward.y), 0.02f, "the barrel lies, " + at);
                Assert.Less(Mathf.Abs(view.Weapon.up.y), 0.02f, "on its side, " + at);
                var low = float.MaxValue;
                foreach (var part in view.Weapon.GetComponentsInChildren<MeshFilter>())
                {
                    foreach (var vertex in part.sharedMesh.vertices)
                    {
                        low = Mathf.Min(low, part.transform.TransformPoint(vertex).y);
                    }
                }

                Assert.That(low - root.position.y, Is.InRange(-0.03f, 0.05f), "on the ground, " + at);
                var beside = root.InverseTransformPoint(view.Weapon.position);
                Assert.That(walled ? -beside.x : beside.x, Is.InRange(0.35f, 1.2f), "beside the body, " + at);

                var (position, rotation) = (view.Weapon.position, view.Weapon.rotation);
                for (var frame = 0; frame < 5; frame++)
                {
                    yield return null;
                }

                Assert.AreEqual(position, view.Weapon.position, at);
                Assert.AreEqual(rotation, view.Weapon.rotation, at);
                Assert.That(() => view.Fall(root, 1f, 0.05f), UnityEngine.TestTools.Constraints.ConstraintExtensions.AllocatingGCMemory(Is.Not), at);
            }

            Object.Destroy(root.gameObject);
        }

        private static GameObject Block(Transform root, Vector3 place, Vector3 size)
        {
            var block = GameObject.CreatePrimitive(PrimitiveType.Cube);
            block.layer = GameLayers.Level;
            block.transform.SetPositionAndRotation(root.TransformPoint(place), root.rotation);
            block.transform.localScale = size;
            block.transform.SetParent(root, true);
            return block;
        }
    }
}
#endif
