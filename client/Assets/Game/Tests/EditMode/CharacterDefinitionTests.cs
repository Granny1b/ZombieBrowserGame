using Game.Net;
using Game.Player;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// The character definitions (ADR 003 step S3): the defaults are the ADR 003 starting values (jump, gravity, push,
    /// stand hitboxes and pitch limits are still the Phase 1 values), the committed assets bake to them, and the settings
    /// hash sees every change.
    /// </summary>
    public sealed class CharacterDefinitionTests
    {
        private const string Folder = "Assets/Game/Content/Characters";

        [TearDown]
        public void RestoreLayout() => HitboxLayout.SetActive(null);

        [Test]
        public void MotorDefaults_AreTheAdr003StartingValues()
        {
            var d = PlayerMotorSettings.Default;
            // Gait, acceleration, sprint and stamina: the ADR 003 starting values (step S7). Run is the Phase 1 walk.
            Assert.That(d.WalkSpeed, Is.EqualTo(2f));
            Assert.That(d.RunSpeed, Is.EqualTo(4.5f));
            Assert.That(d.SprintSpeed, Is.EqualTo(7f));
            Assert.That(d.CrouchSpeed, Is.EqualTo(2.2f));
            Assert.That(d.AimSpeedMultiplier, Is.EqualTo(0.6f));
            Assert.That(d.BackStrafeMultiplier, Is.EqualTo(0.75f));
            Assert.That(d.AccelerationTime, Is.EqualTo(0.12f));
            Assert.That(d.DecelerationTime, Is.EqualTo(0.12f));
            Assert.That(d.SprintMinForward, Is.EqualTo(0.5f));
            Assert.That(d.SprintMaxAngle, Is.EqualTo(45f));
            Assert.That(d.StaminaMax, Is.EqualTo(10000));
            Assert.That(d.SprintDrainPerTick, Is.EqualTo(50));
            Assert.That(d.JumpStaminaCost, Is.EqualTo(1000));
            Assert.That(d.StaminaRegenPerTick, Is.EqualTo(40));
            Assert.That(d.StaminaRegenDelayTicks, Is.EqualTo(30));
            Assert.That(d.SprintRestartStamina, Is.EqualTo(2000));
            Assert.That(d.JumpSpeed, Is.EqualTo(5.5f));
            Assert.That(d.Gravity, Is.EqualTo(-20f));
            Assert.That(d.MaxFallSpeed, Is.EqualTo(40f));
            Assert.That(d.GroundStickSpeed, Is.EqualTo(2f));
            Assert.That(d.PushRadius, Is.EqualTo(0.9f));
            Assert.That(d.MaxPushSpeed, Is.EqualTo(1.2f));
            Assert.That(d.InputRepeatTicks, Is.EqualTo(4), "D8: missing inputs in a row the server fills before it stops the player");

            // The camera's Phase 1 limits, now shared with the server (step S4).
            Assert.That(d.StandPitch, Is.EqualTo(new PitchLimits(-60f, 70f)));
            Assert.That(d.CrouchPitch, Is.EqualTo(new PitchLimits(-60f, 70f)));
            Assert.That(d.Pitch(Posture.Prone), Is.EqualTo(d.StandPitch), "prone is reserved and falls back to stand");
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
        public void CommittedCameraShoulder_FitsTheCommittedParallaxRadius()
        {
            // Review round 4: the server's direction bound only covers a camera ray within ParallaxRadius of the eye.
            var camera = AssetDatabase.LoadAssetAtPath<ThirdPersonCameraDefinition>(Folder + "/PlayerCamera.asset");
            var hitboxes = AssetDatabase.LoadAssetAtPath<HitboxLayoutDefinition>(Folder + "/PlayerHitboxes.asset");
            var visuals = AssetDatabase.LoadAssetAtPath<Game.Weapons.WeaponVisualDefinition>("Assets/Game/Content/Weapons/WeaponVisuals.asset");
            Assert.That(ThirdPersonCameraDefinition.ParallaxProblem(camera.Settings, hitboxes.Shots, visuals.Feels), Is.Null);
            Assert.That(hitboxes.Shots.NearMissMargin, Is.EqualTo(0.1f), "the committed asset has the new field");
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
                animation.Settings.ChestPitchWeight = -0.1f;
                var problems = animation.Validate();
                Assert.That(problems, Has.Some.Contains("Move smooth time"));
                Assert.That(problems, Has.Some.Contains("Jump detect speed"));
                Assert.That(problems, Has.Some.Contains("pitch weights must each lie within 0..1"));

                animation.Settings = CharacterAnimationSettings.Default;
                animation.Settings.SpinePitchWeight = animation.Settings.ChestPitchWeight = animation.Settings.UpperChestPitchWeight = 0.6f;
                Assert.That(animation.Validate(), Has.Some.Contains("add up to"));

                animation.Settings = CharacterAnimationSettings.Default;
                (animation.Settings.HardLandingSpeed, animation.Settings.BrakeSpeed, animation.Settings.SlowSpeed) = (5f, 1f, 0f);
                Assert.That(animation.Validate(), Has.Some.Contains("hard landing").And.Some.Contains("brake speed").And.Some.Contains("slow speed"));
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
                movement.Motor.CrouchPitch.Max = 60f;
                Assert.That(CharacterSettingsHash.Compute(movement, hitboxes), Is.Not.EqualTo(original), "pitch limits are shared");

                movement.Motor.CrouchPitch.Max = 70f;
                Assert.That(CharacterSettingsHash.Compute(movement, hitboxes), Is.EqualTo(original));

                // Gait, acceleration and stamina are simulated on both sides, so they are hashed too.
                movement.Motor.SprintRestartStamina += 1;
                Assert.That(CharacterSettingsHash.Compute(movement, hitboxes), Is.Not.EqualTo(original), "stamina is shared");
                movement.Motor.SprintRestartStamina -= 1;
                movement.Motor.AccelerationTime = 0.2f;
                Assert.That(CharacterSettingsHash.Compute(movement, hitboxes), Is.Not.EqualTo(original), "acceleration is shared");
                movement.Motor.AccelerationTime = PlayerMotorSettings.Default.AccelerationTime;
                movement.Motor.WalkSpeed = 2.5f;
                Assert.That(CharacterSettingsHash.Compute(movement, hitboxes), Is.Not.EqualTo(original), "gaits are shared");
                movement.Motor.WalkSpeed = PlayerMotorSettings.Default.WalkSpeed;
                movement.Motor.InputRepeatTicks = 2;
                Assert.That(CharacterSettingsHash.Compute(movement, hitboxes), Is.Not.EqualTo(original), "the server's lost-input limit is hashed");
                movement.Motor.InputRepeatTicks = PlayerMotorSettings.Default.InputRepeatTicks;
                Assert.That(CharacterSettingsHash.Compute(movement, hitboxes), Is.EqualTo(original));

                // Step S12: every vault value is simulated on both sides.
                var vaultChanges = new System.Action<CharacterMovementDefinition>[]
                {
                    m => m.Motor.Vault.MinForward += 0.01f, m => m.Motor.Vault.ProbeDistance += 0.01f,
                    m => m.Motor.Vault.KneeHeight += 0.01f, m => m.Motor.Vault.ChestHeight += 0.01f,
                    m => m.Motor.Vault.MinHeight += 0.01f, m => m.Motor.Vault.MaxHeight += 0.01f,
                    m => m.Motor.Vault.MaxDepth += 0.01f, m => m.Motor.Vault.LandingOffset += 0.01f,
                    m => m.Motor.Vault.Clearance += 0.01f, m => m.Motor.Vault.DurationTicks += 1,
                    m => m.Motor.Vault.StaminaCost += 1,
                };
                foreach (var change in vaultChanges)
                {
                    change(movement);
                    Assert.That(CharacterSettingsHash.Compute(movement, hitboxes), Is.Not.EqualTo(original), "vault values are shared");
                    movement.Motor.Vault = VaultSettings.Default;
                }

                Assert.That(CharacterSettingsHash.Compute(movement, hitboxes), Is.EqualTo(original));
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
                Assert.That(HitboxLayout.Raycast(default(HitboxPose), origin, Vector3.forward, 50f, out _, out _), Is.False);

                HitboxLayout.SetActive(hitboxes.Bake());
                Assert.That(HitboxLayout.Raycast(default(HitboxPose), origin, Vector3.forward, 50f, out var region, out _), Is.True);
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
                problems = camera.Validate();
                Assert.That(problems, Has.Some.Contains("Aim field of view is wider"));
                Assert.That(problems, Has.Some.Contains("Aim distance"));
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
                movement.Motor.CrouchPitch = new PitchLimits(80f, 10f);
                movement.Motor.StandPitch = new PitchLimits(-95f, 70f);
                hitboxes.Crouch.Torso.Radius = 0f;
                movement.Motor.RunSpeed = 1f; // below walk (2)
                movement.Motor.AimSpeedMultiplier = 1.5f;
                movement.Motor.AccelerationTime = -0.1f;
                movement.Motor.SprintMaxAngle = 90f;
                movement.Motor.StaminaMax = 70000;
                movement.Motor.SprintRestartStamina = 0;
                movement.Motor.StaminaRegenDelayTicks = 300;
                movement.Motor.StaminaRegenPerTick = 0;
                movement.Controller.StepOffset = 1.5f; // above the crouched capsule (1.2)
                movement.Motor.InputRepeatTicks = -1;
                var problems = movement.Validate();
                Assert.That(problems, Has.Some.Contains("Input repeat ticks"));
                Assert.That(problems, Has.Some.Contains("Run speed is below walk speed"));
                Assert.That(problems, Has.Some.Contains("Aim speed multiplier"));
                Assert.That(problems, Has.Some.Contains("Acceleration and deceleration"));
                Assert.That(problems, Has.Some.Contains("Sprint max angle"));
                Assert.That(problems, Has.Some.Contains("Stamina max"));
                Assert.That(problems, Has.Some.Contains("Sprint restart stamina"));
                Assert.That(problems, Has.Some.Contains("regen delay"));
                Assert.That(problems, Has.Some.Contains("regen per tick"));
                Assert.That(problems, Has.Some.Contains("Gravity"));
                Assert.That(problems, Has.Some.Contains("Stand capsule"));
                Assert.That(problems, Has.Some.Contains("Crouch pitch limits"));
                Assert.That(problems, Has.Some.Contains("Stand pitch limits"));
                Assert.That(problems, Has.Some.Contains("Step offset is higher than the crouched capsule"));
                Assert.That(hitboxes.Validate(), Is.Not.Empty);

                // Step S12: the vault values.
                var fresh = ScriptableObject.CreateInstance<CharacterMovementDefinition>();
                try
                {
                    fresh.Motor.Vault.MinForward = 1.5f;
                    fresh.Motor.Vault.ProbeDistance = 0.2f;
                    fresh.Motor.Vault.KneeHeight = 0.6f; // above min height 0.5
                    fresh.Motor.Vault.MaxHeight = 0.4f; // below min height
                    fresh.Motor.Vault.ChestHeight = 2f; // above the standing capsule (1.8)
                    fresh.Motor.Vault.MaxDepth = 0f;
                    fresh.Motor.Vault.Clearance = -0.1f;
                    fresh.Motor.Vault.DurationTicks = 1;
                    fresh.Motor.Vault.StaminaCost = 20000;
                    var vault = fresh.Validate();
                    Assert.That(vault, Has.Some.Contains("Vault min forward"));
                    Assert.That(vault, Has.Some.Contains("Vault probe distance"));
                    Assert.That(vault, Has.Some.Contains("Vault knee height"));
                    Assert.That(vault, Has.Some.Contains("Vault max height must be above the min height"));
                    Assert.That(vault, Has.Some.Contains("Vault chest height must not be above the standing capsule"));
                    Assert.That(vault, Has.Some.Contains("Vault max depth"));
                    Assert.That(vault, Has.Some.Contains("Vault landing offset and clearance"));
                    Assert.That(vault, Has.Some.Contains("Vault duration"));
                    Assert.That(vault, Has.Some.Contains("Vault stamina cost"));

                    fresh.Motor.Vault = VaultSettings.Default;
                    fresh.Motor.Vault.MinHeight = 0.3f; // not above the step offset (0.35): a walk-over, not a vault
                    fresh.Motor.Vault.KneeHeight = 0.2f;
                    Assert.That(fresh.Validate(), Has.Some.Contains("Vault min height must be above the step offset"));
                    fresh.Motor.Vault = VaultSettings.Default;
                    fresh.Motor.Vault.ChestHeight = 1.1f; // below max height 1.2
                    Assert.That(fresh.Validate(), Has.Some.Contains("Vault chest height must be above the max height"));
                }
                finally
                {
                    Object.DestroyImmediate(fresh);
                }
            }
            finally
            {
                Object.DestroyImmediate(movement);
                Object.DestroyImmediate(hitboxes);
            }
        }

        [Test]
        public void Validate_RejectsACrouchCapsuleWiderThanTheStandingOne()
        {
            // Crouching is never fit-checked (going down is always allowed), so a wider crouch capsule could start a move
            // inside a wall the standing capsule was touching.
            var movement = ScriptableObject.CreateInstance<CharacterMovementDefinition>();
            try
            {
                movement.CrouchCapsule.Radius = movement.StandCapsule.Radius;
                Assert.That(movement.Validate(), Is.Empty, "as wide as standing is fine");
                movement.CrouchCapsule.Radius = movement.StandCapsule.Radius + 0.1f;
                Assert.That(movement.Validate(), Has.Some.Contains("Crouch capsule is wider than the standing one"));
                movement.CrouchCapsule.Radius = movement.StandCapsule.Radius - 0.05f;
                Assert.That(movement.Validate(), Is.Empty, "narrower is fine");
            }
            finally
            {
                Object.DestroyImmediate(movement);
            }
        }
    }
}
