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
    /// block), the ground the player stands on does not count, and the shape keeps the feet at the root.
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
    }
}
