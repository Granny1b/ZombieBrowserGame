using Game.Player;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>The way of an empty magazine to the ground (ADR 046, K7).</summary>
    public sealed class MagazineFallTests
    {
        private static readonly Vector3 Half = new Vector3(0.015f, 0.09f, 0.035f);

        private static float Lowest(Vector3 middle, Quaternion turn)
        {
            var lowest = float.MaxValue;
            for (var i = 0; i < 8; i++)
            {
                var corner = Vector3.Scale(Half, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i >> 2) * 2 - 1));
                lowest = Mathf.Min(lowest, (middle + turn * corner).y);
            }

            return lowest;
        }

        [Test]
        public void ItFalls_BouncesOnce_AndLiesFlatOnTheFloor([Values(0f, 77f, 200f)] float yaw, [Values(0.75f, 1.2f, 2.4f)] float height)
        {
            const float floor = 3f;
            var from = new Vector3(5f, floor + height, -2f);
            var fall = MagazineFall.Start(from, Quaternion.Euler(20f, yaw, 10f), yaw, Half, floor);
            fall.At(0f, out var middle, out var turn);
            Assert.Less(Vector3.Distance(from, middle), 1e-5f, "from the hand");

            var last = middle;
            var lastTurn = turn;
            var highest = 0f;
            for (var t = 1f / 240f; t < 2f; t += 1f / 240f)
            {
                fall.At(t, out middle, out turn);
                Assert.GreaterOrEqual(Lowest(middle, turn), floor - 0.02f, $"at {t:0.000} s in the floor");
                Assert.Less(Vector3.Distance(last, middle), 0.045f, $"at {t:0.000} s a jump");
                Assert.Less(Quaternion.Angle(lastTurn, turn), 20f, $"at {t:0.000} s a jump of its turn");
                if (t > fall.LandsAfter)
                {
                    highest = Mathf.Max(highest, Lowest(middle, turn) - floor);
                }

                (last, lastTurn) = (middle, turn);
            }

            Assert.That(highest, Is.InRange(0.015f, 0.04f), "one small bounce");
            Assert.AreEqual(floor, Lowest(middle, turn), 2e-3f, "it lies on the floor");
            Assert.AreEqual(floor + Half.x, middle.y, 2e-3f, "on its flat side");
            Assert.Less((Mathf.Sqrt(1f + 19.62f * height) - 1f) / 9.81f - fall.LandsAfter, 0.05f);
            fall.At(7f, out var later, out var laterTurn);
            Assert.AreEqual((middle, turn), (later, laterTurn), "and stays there");
        }

        [Test]
        public void ItLands_AboutWhereTheFloorIsAskedFor()
        {
            var from = new Vector3(1f, 1.2f, 1f);
            var fall = MagazineFall.Start(from, Quaternion.identity, 40f, Half, 0f);
            fall.At(8f, out var middle, out _);
            var near = MagazineFall.LandsNear(from, 40f);
            Assert.Less(new Vector2(near.x - middle.x, near.z - middle.z).magnitude, 0.12f);
            Assert.AreEqual(from.y, near.y);
        }

        [Test]
        public void WithTheFloorAboveIt_ItJustLies()
        {
            var fall = MagazineFall.Start(Vector3.zero, Quaternion.identity, 0f, Half, 0.5f);
            Assert.AreEqual(0f, fall.LandsAfter);
            fall.At(1f, out var middle, out _);
            Assert.AreEqual(0.5f + Half.x, middle.y, 1e-3f);
        }
    }
}
