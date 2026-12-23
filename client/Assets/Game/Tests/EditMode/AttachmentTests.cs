using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
using Game.Net.Combat;
using Game.Player;
using Game.UI;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>Attachments and the scope (ADR 031): what a part changes, where it fits, the content, and the way into the scope.</summary>
    public sealed class AttachmentTests
    {
        private const float Dt = 1f / 60f;
        private static readonly ThirdPersonCameraSettings S = ThirdPersonCameraSettings.Default;
        private readonly List<Object> _created = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            _created.ForEach(Object.DestroyImmediate);
            _created.Clear();
        }

        private T Create<T>() where T : ScriptableObject
        {
            var made = ScriptableObject.CreateInstance<T>();
            _created.Add(made);
            return made;
        }

        private AttachmentDefinition Starter(string id)
        {
            var part = Create<AttachmentDefinition>();
            StarterAttachmentsGenerator.Fill(part, id);
            return part;
        }

        private WeaponDefinition Weapon(string id, AttachmentSlotFlags slots)
        {
            var weapon = Create<WeaponDefinition>();
            StarterWeaponsGenerator.FillWeapon(weapon, id);
            weapon.AttachmentSlots = slots;
            return weapon;
        }

        // ------------------------------------------------------------------ effects

        [Test]
        public void NoEffects_ChangeNothing()
        {
            var plain = WeaponSettings.TestRifle;
            Assert.AreEqual(JsonUtility.ToJson(new Box { S = plain }), JsonUtility.ToJson(new Box { S = AttachmentMath.Apply(plain, default) }));
        }

        [System.Serializable]
        private sealed class Box
        {
            public WeaponSettings S;
        }

        [Test]
        public void Effects_ChangeTheirValues_AndNeverTheDefinitionsArrays()
        {
            var plain = WeaponSettings.TestRifle;
            var first = plain.RecoilPattern[0].PitchMillideg;
            var fitted = AttachmentMath.Apply(plain, new AttachmentEffects { Recoil = -200, Noise = -700, Damage = -80, Reload = 150, MagazineRounds = 10 });

            Assert.AreEqual(360, fitted.RecoilPattern[0].PitchMillideg);
            Assert.AreEqual(-120, fitted.RecoilPattern[2].YawMillideg);
            Assert.AreEqual(first, plain.RecoilPattern[0].PitchMillideg, "the pattern belongs to the definition");
            Assert.AreEqual(3300, fitted.NoiseRadiusCm);
            Assert.AreEqual(1748, fitted.DamageCentiHp);
            Assert.AreEqual(76, fitted.ReloadTacticalTicks);
            Assert.AreEqual(40, fitted.MagazineSize);
            Assert.AreEqual(plain.SpreadHipMillideg, fitted.SpreadHipMillideg);
        }

        [Test]
        public void Parts_AddUpInAnyOrder_AndNeverReachZero()
        {
            var parts = StarterAttachmentsGenerator.Ids.Select(id => Starter(id).Effects).ToList();
            var there = AttachmentMath.Sum(parts);
            parts.Reverse();
            Assert.AreEqual(JsonUtility.ToJson(there), JsonUtility.ToJson(AttachmentMath.Sum(parts)));

            var silly = AttachmentMath.Apply(WeaponSettings.TestRifle, new AttachmentEffects { Recoil = -5000, Handling = -5000, Reload = 90000, MagazineRounds = -500 });
            Assert.AreEqual(45, silly.RecoilPattern[0].PitchMillideg);
            Assert.GreaterOrEqual(silly.EquipTicks, 1);
            Assert.AreEqual(CombatUnits.MaxPhaseTicks, silly.ReloadTacticalTicks);
            Assert.AreEqual(1, silly.MagazineSize);
        }

        [Test]
        public void Melee_TakesNoParts()
        {
            var axe = Weapon("weapon.melee_fireaxe", (AttachmentSlotFlags)31);
            Assert.IsFalse(StarterAttachmentsGenerator.Ids.Any(id => Starter(id).Fits(axe)));
            var settings = new WeaponSettings { Class = WeaponClass.Melee, DamageCentiHp = 100 };
            Assert.AreEqual(100, AttachmentMath.Apply(settings, new AttachmentEffects { Damage = 500 }).DamageCentiHp);
        }

        // ------------------------------------------------------------------ fitting and content

        [Test]
        public void APart_FitsTheKindsItIsMadeFor_WhereTheWeaponHasThePlace()
        {
            var scope = Starter("attachment.scope_long");
            Assert.IsTrue(scope.Fits(Weapon("weapon.sniper_bolt", AttachmentSlotFlags.Optic)));
            Assert.IsFalse(scope.Fits(Weapon("weapon.sniper_bolt", AttachmentSlotFlags.Muzzle)), "no place for it");
            Assert.IsFalse(scope.Fits(Weapon("weapon.pistol_light", AttachmentSlotFlags.Optic)), "another kind");
            scope.WeaponIds = new[] { "weapon.other" };
            Assert.IsFalse(scope.Fits(Weapon("weapon.sniper_bolt", AttachmentSlotFlags.Optic)), "another weapon");
        }

        [Test]
        public void Validate_NamesWhatIsWrong()
        {
            var part = Starter("attachment.silencer");
            Assert.IsEmpty(part.Validate());
            part.Id = "silencer";
            part.Slot = AttachmentSlotFlags.Muzzle | AttachmentSlotFlags.Optic;
            part.Zooms = new[] { 4f, 2f };
            part.Effects.Damage = -1000;
            Assert.AreEqual(5, part.Validate().Count, string.Join("\n", part.Validate()));
        }

        [Test]
        public void TheContent_IsValid_OnEveryWeaponWithEveryPlace()
        {
            var attachments = AttachmentCatalog.Load();
            Assert.IsNotNull(attachments);
            var weapons = Create<WeaponCatalog>();
            var real = AssetDatabase.LoadAssetAtPath<WeaponCatalog>(StarterWeaponsGenerator.CatalogPath);
            weapons.Ammo = real.Ammo;
            weapons.Rules = real.Rules;
            weapons.Weapons = StarterWeaponsGenerator.WeaponIds.Select(id => Weapon(id, (AttachmentSlotFlags)31)).ToArray();
            Assert.IsEmpty(attachments.Validate(weapons), string.Join("\n", attachments.Validate(weapons)));
            CollectionAssert.AreEqual(StarterAttachmentsGenerator.Ids, attachments.Attachments.Take(StarterAttachmentsGenerator.Ids.Length).Select(a => a.Id),
                "the order is for good");
        }

        // ------------------------------------------------------------------ models

        [Test]
        public void APart_SitsOnItsPlace_ByItsFootItsBackOrItsTop()
        {
            var part = new Bounds(new Vector3(0f, 1f, 2f), new Vector3(0.2f, 0.4f, 0.6f));
            Assert.AreEqual(new Vector3(0f, 0.8f, 2f), AttachmentVisualDefinition.Origin(AttachmentSlotFlags.Optic, part));
            Assert.AreEqual(new Vector3(0f, 1f, 1.7f), AttachmentVisualDefinition.Origin(AttachmentSlotFlags.Muzzle, part));
            Assert.AreEqual(new Vector3(0f, 1.2f, 2f), AttachmentVisualDefinition.Origin(AttachmentSlotFlags.Grip, part));
            Assert.AreEqual(new Vector3(0f, 1.2f, 2f), AttachmentVisualDefinition.Origin(AttachmentSlotFlags.Magazine, part));
            Assert.AreEqual(new Vector3(0f, 1f, 2.3f), AttachmentVisualDefinition.Origin(AttachmentSlotFlags.Stock, part));
        }

        [Test]
        public void AFittedPart_IsAChildAtItsPlace_AndOneWithoutAPlaceOrAModelIsNotShown()
        {
            var scope = Starter("attachment.scope_long");
            var silencer = Starter("attachment.silencer");
            var brake = Starter("attachment.brake");
            var visuals = Create<AttachmentVisualDefinition>();
            visuals.Mounts = new[]
            {
                new AttachmentVisualDefinition.Mount { WeaponModelId = "weapon.x", Slot = AttachmentSlotFlags.Optic, Position = new Vector3(0f, 0.1f, 0.2f), Scale = 0.5f },
                new AttachmentVisualDefinition.Mount { WeaponModelId = "weapon.x", Slot = AttachmentSlotFlags.Muzzle },
            };
            var model = new GameObject("model", typeof(MeshRenderer));
            var root = new GameObject("weapon").transform;
            _created.Add(model);
            _created.Add(root.gameObject);
            var registry = Create<Game.Core.AssetRegistry>();
            registry.Set(new Game.Core.AssetRegistry.Entry { Id = "test.scope", Prefab = model, Scale = 1f });
            scope.ModelId = "test.scope";
            brake.ModelId = "test.no_such_model";
            silencer.Slot = AttachmentSlotFlags.Grip; // no place on this weapon
            silencer.ModelId = "test.scope";

            root.gameObject.layer = 5;
            Assert.AreEqual(1, AttachmentLooks.Fit(root, "weapon.x", new[] { scope, silencer, brake }, visuals, registry).Length);
            Assert.AreEqual(5, root.GetChild(0).gameObject.layer);
            Assert.AreEqual(1, root.childCount);
            Assert.AreEqual(new Vector3(0f, 0.1f, 0.2f), root.GetChild(0).localPosition);
            Assert.AreEqual(0.5f, root.GetChild(0).localScale.x);
            Assert.IsEmpty(AttachmentLooks.Fit(root, "weapon.y", new[] { scope }, visuals, registry), "another weapon");
        }

        [Test]
        public void EveryGun_HasAPlaceForEveryPartMadeForIt()
        {
            var catalog = AttachmentCatalog.Load();
            foreach (var id in StarterWeaponsGenerator.WeaponIds)
            {
                var weapon = Weapon(id, (AttachmentSlotFlags)31);
                foreach (var part in catalog.Attachments.Where(a => a.Fits(weapon)))
                {
                    Assert.IsTrue(catalog.Visuals.TryFindMount(weapon.ModelId, part.Slot, out _), $"{part.Id} on {id}");
                }
            }
        }

        [Test]
        public void TheSniper_ComesWithAScope_AndNoOtherKindDoes()
        {
            var attachments = AttachmentCatalog.Load();
            var weapons = AssetDatabase.LoadAssetAtPath<WeaponCatalog>(StarterWeaponsGenerator.CatalogPath);
            for (var i = 0; i < weapons.Weapons.Length; i++)
            {
                var zooms = ScopeHud.ZoomsAt(attachments, weapons, i);
                Assert.AreEqual(weapons.Weapons[i].Class == WeaponClass.Sniper, zooms != null, weapons.Weapons[i].Id);
            }

            Assert.IsNull(ScopeHud.ZoomsAt(attachments, weapons, -1));
            Assert.IsNull(ScopeHud.ZoomsAt(null, weapons, 0));
        }

        // ------------------------------------------------------------------ the way into the scope

        private static CameraRigInput Look(bool aiming, float zoom) => new CameraRigInput { EyeHeight = 1.6f, Aiming = aiming, ScopeZoom = zoom };

        private static CameraRigPose Run(ref CameraRigState state, in CameraRigInput input, float seconds)
        {
            var pose = default(CameraRigPose);
            for (var t = 0f; t < seconds; t += Dt)
            {
                pose = CameraRigMath.Step(ref state, S, input, null, Dt);
            }

            return pose;
        }

        [Test]
        public void Aiming_RaisesTheWeaponFirst_ThenLooksThroughTheScopeFromTheEye()
        {
            var state = default(CameraRigState);
            CameraRigMath.Step(ref state, S, Look(false, 4f), null, Dt);
            var pose = Run(ref state, Look(true, 4f), S.AimBlendTime * 0.6f);
            Assert.AreEqual(0f, pose.Scope, "still raising it");
            Assert.IsFalse(pose.HideCharacter);

            pose = Run(ref state, Look(true, 4f), 1f);
            Assert.AreEqual(1f, pose.Scope);
            Assert.AreEqual(0f, Vector3.Distance(pose.Position, pose.Pivot), 1e-4f);
            Assert.IsTrue(pose.HideCharacter);
            Assert.AreEqual(0.25f, pose.SensitivityScale, 1e-3f, "the mouse turns the picture as fast as without it");
            Assert.AreEqual(16.4f, pose.FieldOfView, 0.1f);
        }

        [Test]
        public void LettingGo_LeavesTheScopeAtOnce_AndTheShoulderFollowsFromTheAim()
        {
            var state = default(CameraRigState);
            Run(ref state, Look(true, 4f), 1f);
            var pose = CameraRigMath.Step(ref state, S, Look(false, 4f), null, Dt);
            Assert.AreEqual(0f, pose.Scope);
            Assert.Less(pose.FieldOfView, S.FieldOfView);
            Assert.GreaterOrEqual(pose.FieldOfView, S.AimFieldOfView);
            Assert.AreEqual(CameraRigMath.Distance(S, state.AimBlend), Vector3.Distance(pose.Position, pose.Shoulder), 1e-3f);
        }

        [Test]
        public void WithoutAScope_AimingStaysAsItWas()
        {
            var state = default(CameraRigState);
            foreach (var none in new[] { 0f, 1f, float.NaN })
            {
                var pose = Run(ref state, Look(true, none), 1f);
                Assert.AreEqual(0f, pose.Scope);
                Assert.AreEqual(S.AimFieldOfView, pose.FieldOfView, 1e-3f);
            }
        }

        [Test]
        public void ChangingTheMagnification_GlidesAndStaysInTheScope()
        {
            var state = default(CameraRigState);
            Run(ref state, Look(true, 4f), 1f);
            var pose = CameraRigMath.Step(ref state, S, Look(true, 8f), null, Dt);
            Assert.That(1f / pose.SensitivityScale, Is.InRange(4.1f, 7.9f));
            Assert.AreEqual(1f, pose.Scope);
            Assert.AreEqual(8f, 1f / Run(ref state, Look(true, 8f), 0.5f).SensitivityScale, 0.02f);
        }

        // ------------------------------------------------------------------ the picture

        [Test]
        public void TheLens_IsClearInTheMiddle_AndBlackOutside()
        {
            Assert.AreEqual(0f, ScopePicture.Darkness(0f, 512));
            Assert.AreEqual(0f, ScopePicture.Darkness(0.75f, 512));
            Assert.AreEqual(1f, ScopePicture.Darkness(1f, 512));
            Assert.AreEqual("4x", ScopePicture.ZoomText(4f));
            Assert.AreEqual("2.5x", ScopePicture.ZoomText(2.5f));
        }

        [Test]
        public void ThePart_BuildsAndUpdates_WithoutAPlayer()
        {
            var hud = new GameObject("HUD", typeof(RectTransform), typeof(Canvas));
            _created.Add(hud);
            var list = new HudPartList(new System.Func<IHudPart>[] { () => new ScopeHud(AttachmentCatalog.Load(), () => null) },
                HudPartList.Layer("Under", (RectTransform)hud.transform), HudPartList.Layer("Over", (RectTransform)hud.transform), null, _ => null);
            list.Update(new HudFrame(null, null, false, false, 0f));
            Assert.AreEqual(1, list.Count, "it was switched off");
            Assert.IsFalse(hud.transform.Find("Under/ScopeHud/Scope").gameObject.activeSelf);
            list.Dispose();
        }
    }
}
