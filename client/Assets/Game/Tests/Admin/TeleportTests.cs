using Game.Net;
using Game.Net.Server;
using Game.Player;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.Admin
{
    /// <summary>A teleport as the others see it, and as the server rewinds it for their shots (ADR 017 A5).</summary>
    public sealed class TeleportTests
    {
        private const int Player = 7;
        private static readonly Vector3 Old = new Vector3(-400f, 12f, 300f), New = new Vector3(420f, 30f, -250f);

        [Test]
        public void ThePictureAndTheRewind_AreTheSame_AndNeverBetweenTheTwoPlaces()
        {
            var drawn = new PoseBuffer();
            var history = new HitboxHistory();
            for (var tick = 1u; tick <= 10u; tick++)
            {
                var feet = (tick < 6u ? Old : New) + new Vector3(0.2f * tick, 0f, 0f);
                var sample = new PoseSample { Tick = tick, Feet = feet, Yaw = 40f };
                drawn.Add(sample);
                history.Record(new NetTick(tick), HitboxPose.FromSample(Player, sample));
            }

            for (var tick = 2u; tick < 9u; tick++)
            {
                for (var alpha = 0f; alpha < 1f; alpha += 0.125f)
                {
                    var view = new ViewTime(tick, alpha);
                    Assert.That(drawn.TrySample(view, out PoseSample seen, out _));
                    using (history.Rewind(view))
                    {
                        Assert.That(history.TryGetActivePose(Player, out var pose));
                        Assert.That(pose.Feet.x == seen.Feet.x && pose.Feet.y == seen.Feet.y && pose.Feet.z == seen.Feet.z, $"the same at {tick} + {alpha}");
                    }

                    var moved = tick > 5u || tick == 5u && alpha >= 0.5f;
                    Assert.That(Vector3.Distance(seen.Feet, moved ? New : Old), Is.LessThan(3f), $"at {tick} + {alpha}");
                }
            }
        }

        [Test]
        public void SpeedAcrossATeleport_IsNone()
        {
            var drawn = new PoseBuffer();
            for (var tick = 1u; tick <= 10u; tick++)
            {
                drawn.Add(new PoseSample { Tick = tick, Feet = (tick < 6u ? Old : New) + new Vector3(0.2f * tick, 0f, 0f) });
            }

            for (var tick = 2u; tick < 9u; tick++)
            {
                for (var alpha = 0f; alpha < 1f; alpha += 0.25f)
                {
                    Assert.That(CharacterAnimationMath.SampleRemote(drawn, new ViewTime(tick, alpha), 30f, out var velocity, out _));
                    Assert.That(velocity.magnitude, Is.LessThan(7f), $"at {tick} + {alpha}");
                }
            }
        }

        [TestCase(1.34f, false)] // a fall at full speed in one tick
        [TestCase(7.9f, false)]
        [TestCase(8.1f, true)]
        public void OnlyWhatNobodyCanDo_IsATeleport(float metres, bool isJump)
        {
            var to = Old + new Vector3(0f, -metres, 0f);
            Assert.That(PoseInterpolation.IsJump(Old, to), Is.EqualTo(isJump));
            Assert.That(PoseInterpolation.Feet(Old, to, 0.25f).y, Is.EqualTo(isJump ? Old.y : Old.y - metres * 0.25f).Within(1e-4f));
        }

        [Test]
        public void AKickedPlayer_DoesNotComeBackByItself()
        {
            Assert.That(JoinRefusal.Kicked.TryAgain(), Is.False);
            Assert.That(((JoinRefusal)10).TryAgain(), "one this build does not know yet");
            Assert.That((byte)JoinRefusal.Kicked, Is.EqualTo(9));
        }
    }
}
