using System.Collections.Generic;
using Game.Net;
using Game.Player;
using Game.Windows;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.Windows
{
    /// <summary>
    /// ADR 024 W2 with the real motor and CharacterController: the window's frame alone (the pane broken, so no glass at
    /// all) keeps everybody out of the opening. Walking, crouching, jumping, sprinting and vaulting at it, from the floor and
    /// from blocks of every height next to the wall, never take the body through the wall.
    /// </summary>
    public sealed class WindowFrameMotorTests
    {
        private const float Dt = 1f / 30f;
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

        [Test]
        public void TheShopWindow_LeavesAnOpeningLowerThanACrouchedBody()
        {
            var variant = WindowVariant.ShopDouble01();
            var crouch = CharacterMovementDefinition.DefaultCrouchCapsule;
            Assert.That(variant.OpeningTop - variant.OpeningBottom, Is.LessThan(crouch.Height));
            Assert.That(variant.OpeningBottom, Is.GreaterThan(0.35f + 0.3f), "a sill well above the 0.35 m step, not a step");
            var catalog = ScriptableObject.CreateInstance<WindowCatalog>();
            catalog.Variants.Add(variant);
            Assert.That(catalog.Validate(), Is.Empty);
            Object.DestroyImmediate(catalog);
        }

        [TestCase(0f)]
        [TestCase(0.33f)]
        [TestCase(0.5f)]
        [TestCase(0.62f)]
        [TestCase(0.7f)]
        [TestCase(0.75f)]
        [TestCase(0.85f)]
        [TestCase(1.0f)]
        public void NobodyGetsThrough_FromABlockOfThisHeight(float block)
        {
            Frame();
            if (block > 0f)
            {
                Box(new Vector3(-1.25f, block * 0.5f, -1.2f), new Vector3(4f, block, 2.17f)); // up to the wall's face
            }

            var body = Player();
            Physics.SyncTransforms();
            var planIndex = 0;
            foreach (var plan in Plans())
            {
                planIndex++;
                var settings = PlayerMotorSettings.Default;
                var state = PlayerMotorSimulation.Spawn(new Vector3(-1.25f, block + 0.02f, -1.5f), 0f, settings);
                var nearest = float.MinValue;
                for (var tick = 0; tick < 120; tick++)
                {
                    state = PlayerMotorSimulation.Step(state, plan(tick), Dt, settings, body);
                    Assert.That(state.Position.z, Is.LessThan(0f), $"plan {planIndex}: through the window at tick {tick} from a {block} m block");
                    nearest = Mathf.Max(nearest, state.Position.z);
                }

                // The body really pressed against the frame (face at -0.1125, radius 0.35): the test is not passed by standing still.
                Assert.That(nearest, Is.GreaterThan(-0.1125f - 0.35f - 0.06f), $"plan {planIndex} never reached the frame from a {block} m block");
            }
        }

        /// <summary>Crouched walk, crouched walk with jump presses, standing walk with jump presses (vaults), sprint and jump.</summary>
        private static IEnumerable<System.Func<int, PlayerInput>> Plans()
        {
            yield return t => new PlayerInput { Move = Vector2.up, RequestedPosture = Posture.Crouch };
            yield return t => new PlayerInput
            {
                Move = Vector2.up, RequestedPosture = Posture.Crouch, Buttons = t % 10 == 5 ? PlayerButtons.Jump : 0,
            };
            yield return t => new PlayerInput { Move = Vector2.up, Buttons = t % 12 == 6 ? PlayerButtons.Jump : 0 };
            yield return t => new PlayerInput
            {
                Move = Vector2.up, Buttons = PlayerButtons.Sprint | (t % 15 == 8 ? PlayerButtons.Jump : 0),
            };
            yield return t => new PlayerInput { Move = new Vector2(0.3f, 0.95f), RequestedPosture = Posture.Crouch };
        }

        private void Frame()
        {
            Box(new Vector3(0f, -0.5f, 0f), new Vector3(40f, 1f, 40f)); // the floor on both sides, top at 0
            var variant = WindowVariant.ShopDouble01();
            // The walls on either side, as in the island: a window is never a frame standing alone.
            Box(new Vector3(-7.5f, 1.5f, 0f), new Vector3(10f, 3f, 0.225f));
            Box(new Vector3(5f, 1.5f, 0f), new Vector3(10f, 3f, 0.225f));
            var frame = new GameObject("Frame") { layer = GameLayers.Level };
            _objects.Add(frame);
            foreach (var box in variant.Frame)
            {
                var collider = frame.AddComponent<BoxCollider>();
                (collider.center, collider.size) = (box.Center, box.Size);
            }
        }

        private void Box(Vector3 centre, Vector3 size)
        {
            var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
            box.transform.position = centre;
            box.transform.localScale = size;
            box.layer = GameLayers.Level;
            _objects.Add(box);
        }

        private CharacterControllerBody Player()
        {
            var player = new GameObject("Player") { layer = GameLayers.Player };
            _objects.Add(player);
            var controller = player.AddComponent<CharacterController>();
            CharacterMovementDefinition.Apply(null, controller, Posture.Stand);
            return new CharacterControllerBody(controller);
        }
    }
}
