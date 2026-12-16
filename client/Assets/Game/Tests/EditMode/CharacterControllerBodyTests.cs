using System.Collections.Generic;
using Game.Net;
using Game.Player;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// The CharacterController adapter's posture parts (ADR 003 step S8) against real physics: the stand-up check sees
    /// level geometry only (a 1.3 m ceiling blocks the 1.8 m capsule, not the 1.2 m one; players and triggers never
    /// block), the ground the player stands on does not count, and the shape keeps the feet at the root. Step S12: the
    /// level raycast (players, zombies and triggers never count, nor a collider the ray starts in), the vault check on real
    /// boxes, and the teleport the vault moves with.
    /// </summary>
    public sealed class CharacterControllerBodyTests
    {
        private readonly List<GameObject> _objects = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _objects)
            {
                Object.DestroyImmediate(o);
            }

            _objects.Clear();
        }

        private GameObject Box(Vector3 centre, Vector3 size, int layer, bool trigger = false)
        {
            var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
            box.transform.position = centre;
            box.transform.localScale = size;
            box.layer = layer;
            box.GetComponent<Collider>().isTrigger = trigger;
            _objects.Add(box);
            return box;
        }

        private CharacterControllerBody Player(out CharacterController controller)
        {
            var player = new GameObject("Player") { layer = GameLayers.Player };
            _objects.Add(player);
            controller = player.AddComponent<CharacterController>();
            CharacterMovementDefinition.Apply(null, controller, Posture.Stand);
            return new CharacterControllerBody(controller);
        }

        [Test]
        public void CanOccupy_ACeilingBlocksStanding_NotCrouching()
        {
            Box(new Vector3(0f, -0.5f, 0f), new Vector3(40f, 1f, 40f), GameLayers.Level); // ground, top at 0
            Box(new Vector3(0f, 1.45f, 0f), new Vector3(4f, 0.3f, 4f), GameLayers.Level); // ceiling, bottom at 1.3 m
            var body = Player(out _);
            Physics.SyncTransforms();

            var stand = CharacterMovementDefinition.DefaultStandCapsule;
            var crouch = CharacterMovementDefinition.DefaultCrouchCapsule;
            Assert.That(body.CanOccupy(Vector3.zero, stand.Height, stand.Radius), Is.False, "under the 1.3 m ceiling");
            Assert.That(body.CanOccupy(Vector3.zero, crouch.Height, crouch.Radius), Is.True, "crouched fits");
            Assert.That(body.CanOccupy(new Vector3(6f, 0f, 0f), stand.Height, stand.Radius), Is.True, "outside");
            // The ceiling ends at x = 2; a capsule of radius 0.35 clears it from x = 2.35 on.
            Assert.That(body.CanOccupy(new Vector3(2.4f, 0f, 0f), stand.Height, stand.Radius), Is.True, "just past the edge");
            Assert.That(body.CanOccupy(new Vector3(2.3f, 0f, 0f), stand.Height, stand.Radius), Is.False, "overlaps the edge");
        }

        /// <summary>Hills (ADR 008): a player running down keeps its feet on the ground, so it can sprint, shoot and jump there.</summary>
        [TestCase(10f)]
        [TestCase(20f)]
        [TestCase(30f)]
        [TestCase(40f)]
        public void SprintingDownASlope_StaysOnTheGround(float degrees)
        {
            var slope = Box(Vector3.zero, new Vector3(20f, 1f, 200f), GameLayers.Level).transform;
            slope.rotation = Quaternion.Euler(degrees, 0f, 0f); // down towards +Z
            slope.position = -slope.up * 0.5f;
            var body = Player(out _);
            Physics.SyncTransforms();
            var settings = PlayerMotorSettings.Default;
            var state = PlayerMotorSimulation.Spawn(new Vector3(0f, 0.1f, 0f), 0f, settings);
            var input = new PlayerInput { Move = Vector2.up, Buttons = PlayerButtons.Sprint };
            var airborne = 0;
            for (var tick = 0; tick < 90; tick++)
            {
                state = PlayerMotorSimulation.Step(state, input, 1f / 30f, settings, body);
                airborne += tick >= 10 && !state.Grounded ? 1 : 0;
            }

            Assert.That(airborne, Is.Zero, "ticks in the air of 80");
            Assert.That(state.Sprinting, Is.True);
            Assert.That(state.Position.z, Is.GreaterThan(12f));
        }

        /// <summary>Walking off an edge is a fall from rest, not a push downwards.</summary>
        [Test]
        public void RunningOffALedge_FallsFromRest()
        {
            Box(new Vector3(0f, -0.5f, 0f), new Vector3(4f, 1f, 4f), GameLayers.Level);
            var body = Player(out _);
            Physics.SyncTransforms();
            var settings = PlayerMotorSettings.Default;
            var state = PlayerMotorSimulation.Spawn(Vector3.zero, 0f, settings);
            var input = new PlayerInput { Move = Vector2.up, Buttons = PlayerButtons.Sprint };
            var edge = state;
            for (var tick = 0; tick < 60 && state.Grounded; tick++)
            {
                edge = state;
                state = PlayerMotorSimulation.Step(state, input, 1f / 30f, settings, body);
            }

            Assert.That(state.Grounded, Is.False);
            Assert.That(state.VerticalVelocity, Is.EqualTo(0f));
            Assert.That(edge.Position.y - state.Position.y, Is.LessThan(0.1f), "no visible drop in the tick it leaves the edge");
        }

        [Test]
        public void CanOccupy_IgnoresPlayersZombiesAndTriggers()
        {
            Box(new Vector3(0f, 1.45f, 0f), new Vector3(4f, 0.3f, 4f), GameLayers.Player);
            Box(new Vector3(0f, 1.45f, 0f), new Vector3(4f, 0.3f, 4f), GameLayers.Zombie);
            Box(new Vector3(0f, 1.45f, 0f), new Vector3(4f, 0.3f, 4f), GameLayers.Level, trigger: true);
            var body = Player(out _);
            Physics.SyncTransforms();
            Assert.That(body.CanOccupy(Vector3.zero, 1.8f, 0.35f), Is.True);
        }

        [Test]
        public void SetShape_KeepsTheFeetAtTheRoot()
        {
            var body = Player(out var controller);
            body.SetShape(1.2f, 0.35f);
            Assert.That(controller.height, Is.EqualTo(1.2f));
            Assert.That(controller.radius, Is.EqualTo(0.35f));
            Assert.That(controller.center, Is.EqualTo(new Vector3(0f, 0.6f, 0f)));
            body.SetShape(1.8f, 0.35f);
            Assert.That(controller.center.y, Is.EqualTo(0.9f));
        }

        [Test]
        public void Raycast_SeesLevelOnly_AndNotACollidersItStartsIn()
        {
            Box(new Vector3(0f, 0.5f, 2f), new Vector3(4f, 1f, 0.3f), GameLayers.Player);
            Box(new Vector3(0f, 0.5f, 2.5f), new Vector3(4f, 1f, 0.3f), GameLayers.Zombie);
            Box(new Vector3(0f, 0.5f, 3f), new Vector3(4f, 1f, 0.3f), GameLayers.Level, trigger: true);
            Box(new Vector3(0f, 0.5f, 4f), new Vector3(4f, 1f, 0.3f), GameLayers.Level);
            var body = Player(out _);
            Physics.SyncTransforms();

            Assert.That(body.Raycast(new Vector3(0f, 0.4f, 0f), Vector3.forward, 10f, out var hit), Is.True);
            Assert.That(hit, Is.EqualTo(3.85f).Within(1e-3f), "the level wall, past the player, zombie and trigger boxes");
            Assert.That(body.Raycast(new Vector3(0f, 0.4f, 0f), Vector3.forward, 3.8f, out _), Is.False, "beyond the distance");
            Assert.That(body.Raycast(new Vector3(0f, 0.4f, 4f), Vector3.forward, 10f, out _), Is.False, "started inside it");
        }

        [TestCase(0.5f, VaultCheck.OverObstacle)]
        [TestCase(1.0f, VaultCheck.OverObstacle)]
        [TestCase(1.2f, VaultCheck.OverObstacle)]
        [TestCase(1.5f, VaultCheck.TooHigh)]
        public void CheckVault_WithRealBoxes_MatchesTheRules(float height, VaultCheck expected)
        {
            var settings = PlayerMotorSettings.Default;
            Box(new Vector3(0f, -0.5f, 0f), new Vector3(40f, 1f, 40f), GameLayers.Level); // ground, top at 0
            Box(new Vector3(0f, height / 2f, 0.75f), new Vector3(3f, height, 0.3f), GameLayers.Level); // face at z = 0.6
            Box(new Vector3(0f, 0.5f, -6.5f), new Vector3(3f, 1f, 3f), GameLayers.Level); // a deep box behind
            var body = Player(out _);
            Physics.SyncTransforms();

            Assert.That(PlayerMotorSimulation.CheckVault(body, Vector3.zero, 0f, settings, out var plan), Is.EqualTo(expected));
            if (expected == VaultCheck.OverObstacle)
            {
                Assert.That(plan.ObstacleHeight, Is.EqualTo(height).Within(1e-3f));
                Assert.That(plan.End.y, Is.EqualTo(0f).Within(1e-3f));
                Assert.That(plan.End.z, Is.EqualTo(0.6f + settings.Vault.MaxDepth + settings.StandCapsule.Radius + settings.Vault.LandingOffset).Within(1e-3f));
            }

            // Turned around: onto the deep box (face at z = -5).
            Assert.That(PlayerMotorSimulation.CheckVault(body, new Vector3(0f, 0f, -4.4f), 180f, settings, out var onto),
                Is.EqualTo(VaultCheck.OntoObstacle));
            Assert.That(onto.End.y, Is.EqualTo(1f).Within(1e-3f));
        }

        [TestCase(0.5f)]
        [TestCase(1.2f)]
        public void CheckVault_FromASettledController_MeasuresFromTheGround(float height)
        {
            // Review round 4: a grounded CharacterController rests up to its skin width above the floor, which made the
            // 0.5 m wall read too low. Settle a real controller with moves, then check from where it really stands.
            var settings = PlayerMotorSettings.Default;
            Box(new Vector3(0f, -0.5f, 0f), new Vector3(40f, 1f, 40f), GameLayers.Level); // ground, top at 0
            Box(new Vector3(0f, height / 2f, 0.75f), new Vector3(3f, height, 0.3f), GameLayers.Level); // face at z = 0.6
            var body = Player(out var controller);
            Physics.SyncTransforms();
            var feet = new Vector3(0f, 0.3f, 0f);
            var grounded = false;
            for (var k = 0; k < 20; k++)
            {
                feet = body.Move(feet, Vector3.down * 0.1f, out grounded);
                Physics.SyncTransforms();
            }

            TestContext.WriteLine($"settled feet y {feet.y:0.0000} (skin {controller.skinWidth})");
            Assert.That(grounded, Is.True);
            Assert.That(feet.y, Is.InRange(0f, controller.skinWidth + 0.01f));
            Assert.That(PlayerMotorSimulation.CheckVault(body, feet, 0f, settings, out var plan), Is.EqualTo(VaultCheck.OverObstacle));
            Assert.That(plan.ObstacleHeight, Is.EqualTo(height).Within(1e-3f));
            Assert.That(plan.End.y, Is.EqualTo(0f).Within(1e-3f), "lands on the ground");
            Assert.That(feet.y + plan.ArcHeight, Is.EqualTo(height + settings.Vault.Clearance).Within(1e-3f));
        }

        [Test]
        public void CheckVault_IgnoresPlayersAndTriggers_AndRefusesABlockedLanding()
        {
            var settings = PlayerMotorSettings.Default;
            Box(new Vector3(0f, -0.5f, 0f), new Vector3(40f, 1f, 40f), GameLayers.Level);
            Box(new Vector3(0f, 0.5f, 0.75f), new Vector3(3f, 1f, 0.3f), GameLayers.Level);
            Box(new Vector3(0f, 0.9f, 1.8f), new Vector3(3f, 1.8f, 0.6f), GameLayers.Player); // a player on the landing
            Box(new Vector3(0f, 0.9f, 1.8f), new Vector3(3f, 1.8f, 0.6f), GameLayers.Level, trigger: true);
            var body = Player(out _);
            Physics.SyncTransforms();
            Assert.That(PlayerMotorSimulation.CheckVault(body, Vector3.zero, 0f, settings, out _), Is.EqualTo(VaultCheck.OverObstacle));

            Box(new Vector3(0f, 1.75f, 1.9f), new Vector3(3f, 0.5f, 1f), GameLayers.Level); // a slab from 1.5 m over the landing
            Physics.SyncTransforms();
            Assert.That(PlayerMotorSimulation.CheckVault(body, Vector3.zero, 0f, settings, out _), Is.EqualTo(VaultCheck.LandingBlocked));
        }

        [Test]
        public void Teleport_PutsTheControllerThere_WithoutCollision()
        {
            Box(new Vector3(0f, 0.5f, 1f), new Vector3(3f, 1f, 0.3f), GameLayers.Level);
            var body = Player(out var controller);
            Physics.SyncTransforms();
            body.Teleport(new Vector3(0f, 1.15f, 1f)); // over the wall's top, mid-vault
            Assert.That(controller.transform.position, Is.EqualTo(new Vector3(0f, 1.15f, 1f)));
            Assert.That(controller.enabled, Is.True);
        }
    }
}
