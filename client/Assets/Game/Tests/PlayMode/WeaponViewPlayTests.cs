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
