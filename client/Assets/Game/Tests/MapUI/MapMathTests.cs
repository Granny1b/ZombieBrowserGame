using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Game.MapUI.Tests
{
    public sealed class MapMathTests
    {
        private static readonly MapArea Island = new MapArea(Vector2.zero, 1650f);

        [Test]
        public void APlace_GoesToThePictureAndBack()
        {
            var area = new MapArea(new Vector2(40f, -25f), 730f);
            for (var x = -300f; x <= 300f; x += 60f)
            {
                for (var z = -300f; z <= 300f; z += 60f)
                {
                    var back = area.ToWorld(area.ToUv(new Vector3(x, 17f, z)));
                    Assert.That(back.x, Is.EqualTo(x).Within(0.001f));
                    Assert.That(back.y, Is.EqualTo(z).Within(0.001f));
                }
            }
        }

        [Test]
        public void NorthIsUp_AndEastIsRight()
        {
            Assert.That(Island.ToUv(Vector3.zero), Is.EqualTo(new Vector2(0.5f, 0.5f)));
            Assert.That(Island.ToUv(new Vector3(0f, 0f, 825f)).y, Is.EqualTo(1f).Within(1e-5f));
            Assert.That(Island.ToUv(new Vector3(825f, 0f, 0f)).x, Is.EqualTo(1f).Within(1e-5f));
        }

        [TestCase(0.01f, 0.99f, "A1")]
        [TestCase(0.99f, 0.99f, "H1")]
        [TestCase(0.01f, 0.01f, "A8")]
        [TestCase(0.26f, 0.51f, "C4")]
        [TestCase(-3f, 5f, "A1")]
        [TestCase(1f, 0f, "H8")]
        public void Squares_AreReadLikeOnPaper(float u, float v, string square) =>
            Assert.That(MapArea.SquareOf(new Vector2(u, v)), Is.EqualTo(square));

        [Test]
        public void TheMap_NeverLeavesItsFrame()
        {
            var view = new MapCamera(1000f);
            var random = new System.Random(4);
            for (var i = 0; i < 2000; i++)
            {
                var at = new Vector2(random.Next(-500, 501), random.Next(-500, 501));
                switch (random.Next(3))
                {
                    case 0: view.Drag(at); break;
                    case 1: view.ZoomAt(at, view.Zoom * (random.Next(2) == 0 ? 1.4f : 0.7f)); break;
                    default: view.LookAt(at / 100f); break;
                }

                Assert.That(view.Zoom, Is.InRange(MapCamera.MinZoom, MapCamera.MaxZoom));
                var low = view.ToUv(new Vector2(-500f, -500f));
                var high = view.ToUv(new Vector2(500f, 500f));
                Assert.That(Mathf.Min(low.x, low.y), Is.GreaterThan(-1e-4f));
                Assert.That(Mathf.Max(high.x, high.y), Is.LessThan(1f + 1e-4f));
            }
        }

        [Test]
        public void Zooming_KeepsWhatIsUnderThePointer()
        {
            var view = new MapCamera(1000f);
            view.ZoomAt(new Vector2(50f, 30f), 2f);
            var pointer = new Vector2(120f, -80f);
            var before = view.ToUv(pointer);
            view.ZoomAt(pointer, 3.5f);
            Assert.That((view.ToUv(pointer) - before).magnitude, Is.LessThan(1e-5f));
        }

        [Test]
        public void Dragging_MovesTheMapWithThePointer()
        {
            var view = new MapCamera(1000f);
            view.ZoomAt(Vector2.zero, 4f);
            var held = view.ToUv(new Vector2(10f, 10f));
            view.Drag(new Vector2(60f, -40f));
            Assert.That((view.ToView(held) - new Vector2(70f, -30f)).magnitude, Is.LessThan(0.01f));
        }

        // ---- the compass ----

        [TestCase(0f, 0f, 0f)]
        [TestCase(0f, 90f, 90f)]
        [TestCase(90f, 0f, -90f)]
        [TestCase(359f, 1f, 2f)]
        [TestCase(1f, 359f, -2f)]
        [TestCase(180f, 180f, 0f)]
        [TestCase(-540f, 170f, -10f)]
        public void ADirection_IsMeasuredTheShortWay(float yaw, float towards, float expected)
        {
            var place = new Vector3(100f, 3f, -40f) + Quaternion.Euler(0f, towards, 0f) * Vector3.forward * 80f;
            Assert.That(CompassPlace.Angle(new Vector3(100f, 9f, -40f), yaw, place), Is.EqualTo(expected).Within(0.01f));
        }

        [Test]
        public void WhatIsOutside_WaitsAtTheNearerEnd()
        {
            Assert.That(CompassPlace.X(10f, 4f, 200f, out var edge), Is.EqualTo(40f));
            Assert.That(edge, Is.Zero);
            Assert.That(CompassPlace.X(50.1f, 4f, 200f, out edge), Is.EqualTo(200f));
            Assert.That(edge, Is.EqualTo(1));
            Assert.That(CompassPlace.X(-179f, 4f, 200f, out edge), Is.EqualTo(-200f));
            Assert.That(edge, Is.EqualTo(-1));
        }

        [Test]
        public void ExactlyBehindAndOnTheSpot_AreStillNumbers()
        {
            Assert.That(Mathf.Abs(CompassPlace.Angle(Vector3.zero, 0f, Vector3.back)), Is.EqualTo(180f).Within(0.01f));
            Assert.That(CompassPlace.Angle(Vector3.one, 77f, Vector3.one), Is.InRange(-180f, 180f));
        }

        // ---- room on the map ----

        [Test]
        public void PinsOnEachOther_StandBesideEachOther_AndStayNearTheirPlace()
        {
            var exact = new[] { Vector2.zero, new Vector2(3f, 5f), new Vector2(400f, 0f) };
            var shown = new Vector2[3];
            MapLayout.Spread(exact, shown, 3, 30f);
            var apart = shown[1] - shown[0];
            Assert.That(Mathf.Max(Mathf.Abs(apart.x), Mathf.Abs(apart.y)), Is.GreaterThan(24f));
            Assert.That(shown[2], Is.EqualTo(exact[2]), "nothing is near it");
            for (var i = 0; i < 3; i++)
            {
                Assert.That((shown[i] - exact[i]).magnitude, Is.LessThanOrEqualTo(MapLayout.MaxShift + 0.01f));
            }
        }

        [Test]
        public void Names_NeverCoverEachOther_AndTheMoreImportantOneStays()
        {
            var pins = new[] { new Vector2(0f, 0f), new Vector2(60f, 0f), new Vector2(120f, 0f), new Vector2(180f, 0f) };
            var sizes = new Vector2[4];
            System.Array.Fill(sizes, new Vector2(100f, 20f));
            var offset = new float[4];
            new MapLayout().Names(pins, sizes, new[] { 2, 1, 0, 3 }, 4, 32f, offset);
            Assert.That(offset[2], Is.LessThan(0f), "the most important one: below its pin");
            Assert.That(offset[1], Is.GreaterThan(0f), "the next one: above");
            Assert.That(offset[0], Is.LessThan(0f), "far enough from the first");
            Assert.That(offset[3], Is.GreaterThan(0f), "far enough from the second");

            var random = new System.Random(8);
            const int count = 31;
            (pins, sizes, offset) = (new Vector2[count], new Vector2[count], new float[count]);
            var order = new int[count];
            for (var i = 0; i < count; i++)
            {
                (pins[i], sizes[i], order[i]) = (new Vector2(random.Next(500), random.Next(500)), new Vector2(random.Next(60, 160), 21f), i);
            }

            new MapLayout().Names(pins, sizes, order, count, 32f, offset);
            var taken = new List<Rect>();
            for (var i = 0; i < count; i++)
            {
                if (offset[i] == 0f)
                {
                    continue;
                }

                var rect = new Rect(pins[i] + new Vector2(0f, offset[i]) - sizes[i] * 0.5f, sizes[i]);
                Assert.That(taken.Exists(rect.Overlaps), Is.False);
                taken.Add(rect);
            }

            Assert.That(taken.Count, Is.GreaterThan(5));
        }
    }
}
