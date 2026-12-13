using Game.Net;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>Load dummies: deterministic, inside the map, moving at walking speed.</summary>
    public sealed class LoadDummyWalkerTests
    {
        private const float Dt = NetworkTimings.ServerTickInterval;
        private const float HalfExtent = 190f;

        [Test]
        public void SameSeed_SamePath()
        {
            var a = new LoadDummyWalker(7, HalfExtent);
            var b = new LoadDummyWalker(7, HalfExtent);
            for (var tick = 0; tick < 3000; tick++)
            {
                a.Step(Dt);
                b.Step(Dt);
            }

            Assert.That(b.Position, Is.EqualTo(a.Position));
            Assert.That(b.Yaw, Is.EqualTo(a.Yaw));
        }

        [Test]
        public void DifferentSeeds_SpreadOverTheMap()
        {
            var first = new LoadDummyWalker(1, HalfExtent).Position;
            var second = new LoadDummyWalker(2, HalfExtent).Position;
            Assert.That(Vector3.Distance(first, second), Is.GreaterThan(1f));
        }

        [Test]
        public void StaysInsideTheArea_OnTheGround_AtWalkSpeed()
        {
            for (var seed = 0; seed < 20; seed++)
            {
                var walker = new LoadDummyWalker(seed, HalfExtent);
                for (var tick = 0; tick < 30 * 120; tick++) // two minutes
                {
                    var before = walker.Position;
                    walker.Step(Dt);
                    var after = walker.Position;

                    Assert.That(Mathf.Abs(after.x), Is.LessThanOrEqualTo(HalfExtent), $"seed {seed} tick {tick}");
                    Assert.That(Mathf.Abs(after.z), Is.LessThanOrEqualTo(HalfExtent), $"seed {seed} tick {tick}");
                    Assert.That(after.y, Is.Zero);
                    Assert.That(Vector3.Distance(before, after),
                        Is.LessThanOrEqualTo(LoadDummyWalker.WalkSpeed * Dt + 1e-4f), $"seed {seed} tick {tick}");
                }
            }
        }

        [Test]
        public void KeepsMoving_AtAboutWalkSpeed()
        {
            var walker = new LoadDummyWalker(3, HalfExtent);
            var travelled = 0f;
            for (var tick = 0; tick < 30 * 10; tick++)
            {
                var before = walker.Position;
                walker.Step(Dt);
                travelled += Vector3.Distance(before, walker.Position);
            }

            // Only the tick that reaches a waypoint is short, so ten seconds cover nearly 10 x WalkSpeed.
            Assert.That(travelled, Is.GreaterThan(0.9f * LoadDummyWalker.WalkSpeed * 10f));
        }
    }
}
