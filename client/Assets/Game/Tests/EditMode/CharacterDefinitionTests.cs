using Game.Net;
using Game.Player;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// The character definitions (ADR 003 step S3): the defaults are the Phase 1 values, the committed assets bake to
    /// what the simulation and hit validation used before, and the settings hash sees every change.
    /// </summary>
    public sealed class CharacterDefinitionTests
    {
        private const string Folder = "Assets/Game/Content/Characters";

        [TearDown]
        public void RestoreLayout() => HitboxLayout.SetActive(null);

        [Test]
        public void MotorDefaults_AreThePhase1Values()
        {
            var d = PlayerMotorSettings.Default;
            Assert.That(d.WalkSpeed, Is.EqualTo(4.5f));
            Assert.That(d.SprintSpeed, Is.EqualTo(7f));
            Assert.That(d.JumpSpeed, Is.EqualTo(5.5f));
            Assert.That(d.Gravity, Is.EqualTo(-20f));
            Assert.That(d.MaxFallSpeed, Is.EqualTo(40f));
            Assert.That(d.GroundStickSpeed, Is.EqualTo(2f));
            Assert.That(d.PushRadius, Is.EqualTo(0.9f));
            Assert.That(d.MaxPushSpeed, Is.EqualTo(1.2f));
        }

        [Test]
        public void HitboxDefaults_AreThePhase1Values()
        {
            var layout = HitboxLayoutSettings.Default;
            Assert.That(layout.EyeHeight(Posture.Stand), Is.EqualTo(1.6f));
            var capsules = layout.Capsules(Posture.Stand);
            Assert.That(capsules.Count, Is.EqualTo(3));
            AssertCapsule(capsules[0], HitboxRegion.Head, 1.52f, 1.80f, 0.13f);
            AssertCapsule(capsules[1], HitboxRegion.Torso, 0.90f, 1.52f, 0.25f);
            AssertCapsule(capsules[2], HitboxRegion.Legs, 0.00f, 0.90f, 0.20f);
            Assert.That(layout.Capsules(Posture.Prone), Is.SameAs(capsules), "prone is reserved and falls back to stand");
        }

        private static void AssertCapsule(HitCapsule c, HitboxRegion region, float bottom, float top, float radius)
        {
            Assert.That(c.Region, Is.EqualTo(region));
            Assert.That(c.Bottom, Is.EqualTo(bottom));
            Assert.That(c.Top, Is.EqualTo(top));
            Assert.That(c.Radius, Is.EqualTo(radius));
        }

        [Test]
        public void CommittedMovementAsset_BakesToTheDefaults()
        {
            var movement = AssetDatabase.LoadAssetAtPath<CharacterMovementDefinition>(Folder + "/PlayerMovement.asset");
            Assert.That(movement, Is.Not.Null, "regenerate with Tools > Setup > Create Grey-Box Scene");
            Assert.That(movement.Validate(), Is.Empty);
            Assert.That(movement.Bake(), Is.EqualTo(PlayerMotorSettings.Default),
                "a tuning change is fine, but then update this test and expect corrections in old builds");
            Assert.That(movement.StandCapsule, Is.EqualTo(CharacterMovementDefinition.DefaultStandCapsule));
            Assert.That(movement.Controller, Is.EqualTo(CharacterMovementDefinition.DefaultController));
            Assert.That(CharacterSettingsHash.Movement(movement), Is.EqualTo(CharacterSettingsHash.Movement(null)));
        }

        [Test]
        public void CommittedHitboxAsset_BakesToTheDefaults()
        {
            var hitboxes = AssetDatabase.LoadAssetAtPath<HitboxLayoutDefinition>(Folder + "/PlayerHitboxes.asset");
            Assert.That(hitboxes, Is.Not.Null, "regenerate with Tools > Setup > Create Grey-Box Scene");
            Assert.That(hitboxes.Validate(), Is.Empty);
            Assert.That(hitboxes.Bake().ComputeHash(), Is.EqualTo(HitboxLayoutSettings.Default.ComputeHash()));
        }

        [Test]
        public void CommittedCameraAsset_HasTheDefaults()
        {
            var camera = AssetDatabase.LoadAssetAtPath<ThirdPersonCameraDefinition>(Folder + "/PlayerCamera.asset");
            Assert.That(camera, Is.Not.Null, "regenerate with Tools > Setup > Create Grey-Box Scene");
            Assert.That(camera.Settings, Is.EqualTo(ThirdPersonCameraSettings.Default));
            Assert.That(camera.Validate(), Is.Empty);
        }

        [Test]
        public void CommittedAnimationAsset_HasTheDefaults_AndThePlayerPrefabUsesIt()
        {
            var animation = AssetDatabase.LoadAssetAtPath<CharacterAnimationDefinition>(Folder + "/PlayerAnimation.asset");
            Assert.That(animation, Is.Not.Null, "regenerate with Tools > Setup > Create Grey-Box Scene");
            Assert.That(animation.Settings, Is.EqualTo(CharacterAnimationSettings.Default));
            Assert.That(animation.Validate(), Is.Empty);

            // The generator wires the asset, so regenerating the prefab keeps tuned values.
            var player = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Prefabs/Net/NetPlayer.prefab");
            Assert.That(player, Is.Not.Null, "regenerate with Tools > Setup > Create Grey-Box Scene");
            var driver = player.GetComponentInChildren<PlayerAnimationDriver>(true);
            Assert.That(driver, Is.Not.Null);
            var so = new SerializedObject(driver);
            Assert.That(so.FindProperty("_definition").objectReferenceValue, Is.SameAs(animation),
                "NetPlayer.prefab is stale: regenerate with Tools > Setup > Create Grey-Box Scene");
        }

        [Test]
        public void AnimationValidate_ReportsBrokenValues()
        {
            var animation = ScriptableObject.CreateInstance<CharacterAnimationDefinition>();
            try
            {
                Assert.That(animation.Validate(), Is.Empty);
                animation.Settings.MoveSmoothTime = -1f;
                animation.Settings.JumpDetectSpeed = 0f;
                animation.Settings.RemoteFallingSpeed = 4f;
                var problems = animation.Validate();
                Assert.That(problems, Has.Some.Contains("Move smooth time"));
                Assert.That(problems, Has.Some.Contains("Jump detect speed"));
                Assert.That(problems, Has.Some.Contains("Remote falling speed"));
            }
            finally
            {
                Object.DestroyImmediate(animation);
            }
        }

        [Test]
        public void Hash_ChangesWithAnyValue_AndIsStable()
        {
            var movement = ScriptableObject.CreateInstance<CharacterMovementDefinition>();
            var hitboxes = ScriptableObject.CreateInstance<HitboxLayoutDefinition>();
            try
            {
                var original = CharacterSettingsHash.Compute(movement, hitboxes);
                Assert.That(CharacterSettingsHash.Compute(movement, hitboxes), Is.EqualTo(original));
                Assert.That(original, Is.EqualTo(CharacterSettingsHash.Compute(null, null)), "defaults = no assets");

                movement.Motor.MaxPushSpeed += 0.1f;
                var pushChanged = CharacterSettingsHash.Compute(movement, hitboxes);
                Assert.That(pushChanged, Is.Not.EqualTo(original));

                movement.Motor.MaxPushSpeed -= 0.1f;
                hitboxes.Stand.Head.Radius = 0.14f;
                Assert.That(CharacterSettingsHash.Compute(movement, hitboxes), Is.Not.EqualTo(original));
            }
            finally
            {
                Object.DestroyImmediate(movement);
                Object.DestroyImmediate(hitboxes);
            }
        }

        [Test]
        public void ActiveLayout_IsWhatRaycastsUse()
        {
            var hitboxes = ScriptableObject.CreateInstance<HitboxLayoutDefinition>();
            try
            {
                // A head 10 cm taller: a ray at 1.85 m misses the default layout and hits the new one.
                hitboxes.Stand.Head.Top = 1.9f;
                hitboxes.Stand.EyeHeight = 1.7f;
                var origin = new Vector3(0f, 1.85f, -10f);
                Assert.That(HitboxLayout.Raycast(Vector3.zero, origin, Vector3.forward, 50f, out _, out _), Is.False);

                HitboxLayout.SetActive(hitboxes.Bake());
                Assert.That(HitboxLayout.Raycast(Vector3.zero, origin, Vector3.forward, 50f, out var region, out _), Is.True);
                Assert.That(region, Is.EqualTo(HitboxRegion.Head));
                Assert.That(HitboxLayout.EyeHeight, Is.EqualTo(1.7f));

                HitboxLayout.SetActive(null);
                Assert.That(HitboxLayout.EyeHeight, Is.EqualTo(1.6f));
            }
            finally
            {
                Object.DestroyImmediate(hitboxes);
            }
        }

        [Test]
        public void MovementDefinition_AppliesItsCapsuleToTheController()
        {
            var movement = ScriptableObject.CreateInstance<CharacterMovementDefinition>();
            var go = new GameObject("controller test");
            try
            {
                var controller = go.AddComponent<CharacterController>();
                movement.ApplyTo(controller, Posture.Stand);
                Assert.That(controller.height, Is.EqualTo(1.8f));
                Assert.That(controller.radius, Is.EqualTo(0.35f));
                Assert.That(controller.center, Is.EqualTo(new Vector3(0f, 0.9f, 0f)));
                Assert.That(controller.stepOffset, Is.EqualTo(0.35f));
                Assert.That(controller.slopeLimit, Is.EqualTo(45f));
                Assert.That(controller.skinWidth, Is.EqualTo(0.04f));
                Assert.That(controller.minMoveDistance, Is.EqualTo(0f));
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(movement);
            }
        }

        [Test]
        public void Apply_WithoutDefinition_UsesTheDefaults_AndDifferencesSeeStaleValues()
        {
            var movement = ScriptableObject.CreateInstance<CharacterMovementDefinition>();
            var go = new GameObject("controller test");
            try
            {
                // A controller saved with other values (a stale prefab) gets the definition's at start-up.
                var controller = go.AddComponent<CharacterController>();
                controller.radius = 0.5f;
                controller.stepOffset = 0.2f;
                Assert.That(CharacterMovementDefinition.Differences(null, controller, Posture.Stand), Is.Not.Empty);

                CharacterMovementDefinition.Apply(null, controller, Posture.Stand);
                Assert.That(controller.radius, Is.EqualTo(0.35f));
                Assert.That(controller.stepOffset, Is.EqualTo(0.35f));
                Assert.That(CharacterMovementDefinition.Differences(null, controller, Posture.Stand), Is.Empty);
                Assert.That(CharacterMovementDefinition.Differences(movement, controller, Posture.Stand), Is.Empty);

                movement.StandCapsule.Radius = 0.4f;
                movement.Controller.StepOffset = 0.5f;
                var differences = CharacterMovementDefinition.Differences(movement, controller, Posture.Stand);
                Assert.That(differences, Has.Some.StartsWith("radius"));
                Assert.That(differences, Has.Some.StartsWith("step offset"));

                CharacterMovementDefinition.Apply(movement, controller, Posture.Stand);
                Assert.That(controller.radius, Is.EqualTo(0.4f));
                Assert.That(controller.stepOffset, Is.EqualTo(0.5f));
                Assert.That(CharacterMovementDefinition.Differences(movement, controller, Posture.Stand), Is.Empty);
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(movement);
            }
        }

        [Test]
        public void CommittedPlayerPrefab_MatchesTheMovementAsset()
        {
            // The player applies the asset at start-up anyway, but the placeholder body is sized when the prefab is
            // generated: a capsule or controller change needs Tools > Setup > Create Grey-Box Scene.
            var movement = AssetDatabase.LoadAssetAtPath<CharacterMovementDefinition>(Folder + "/PlayerMovement.asset");
            var player = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Prefabs/Net/NetPlayer.prefab");
            Assert.That(movement, Is.Not.Null, "regenerate with Tools > Setup > Create Grey-Box Scene");
            Assert.That(player, Is.Not.Null, "regenerate with Tools > Setup > Create Grey-Box Scene");
            var controller = player.GetComponent<CharacterController>();
            Assert.That(controller, Is.Not.Null);
            Assert.That(CharacterMovementDefinition.Differences(movement, controller, Posture.Stand), Is.Empty,
                "NetPlayer.prefab is stale: regenerate with Tools > Setup > Create Grey-Box Scene");
        }

        [Test]
        public void CameraValidate_ReportsBrokenValues()
        {
            var camera = ScriptableObject.CreateInstance<ThirdPersonCameraDefinition>();
            try
            {
                Assert.That(camera.Validate(), Is.Empty);
                camera.Settings.CollisionRadius = 0f;
                camera.Settings.MinDistance = -1f;
                var problems = camera.Validate();
                Assert.That(problems, Has.Some.Contains("Collision radius"));
                Assert.That(problems, Has.Some.Contains("Min distance"));

                camera.Settings = ThirdPersonCameraSettings.Default;
                camera.Settings.MinDistance = 2f; // beyond the aim distance (1.6 m)
                Assert.That(camera.Validate(), Has.Some.Contains("beyond the camera distance"));

                camera.Settings = ThirdPersonCameraSettings.Default;
                camera.Settings.AimFieldOfView = 70f;
                camera.Settings.AimDistance = 5f;
                camera.Settings.MinPitch = 80f;
                problems = camera.Validate();
                Assert.That(problems, Has.Some.Contains("Aim field of view is wider"));
                Assert.That(problems, Has.Some.Contains("Aim distance"));
                Assert.That(problems, Has.Some.Contains("Pitch limits"));
            }
            finally
            {
                Object.DestroyImmediate(camera);
            }
        }

        [Test]
        public void Validate_ReportsBrokenValues()
        {
            var movement = ScriptableObject.CreateInstance<CharacterMovementDefinition>();
            var hitboxes = ScriptableObject.CreateInstance<HitboxLayoutDefinition>();
            try
            {
                Assert.That(movement.Validate(), Is.Empty);
                Assert.That(hitboxes.Validate(), Is.Empty);
                movement.Motor.Gravity = 5f;
                movement.StandCapsule.Height = 0.5f;
                hitboxes.Crouch.Torso.Radius = 0f;
                var problems = movement.Validate();
                Assert.That(problems, Has.Some.Contains("Gravity"));
                Assert.That(problems, Has.Some.Contains("Stand capsule"));
                Assert.That(hitboxes.Validate(), Is.Not.Empty);
            }
            finally
            {
                Object.DestroyImmediate(movement);
                Object.DestroyImmediate(hitboxes);
            }
        }
    }
}
