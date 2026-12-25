using System;
using Game.Net;
using Game.Net.Combat;
using Game.Player;
using NUnit.Framework;

namespace Game.Tests.EditMode
{
    /// <summary>When a player may look a weapon over, and what ends it (ADR 046, K6).</summary>
    public sealed class WeaponInspectTests
    {
        private const float Dt = 1f / 60f;

        private static WeaponInspectInput Rest(bool pressed = false) =>
            new WeaponInspectInput { Pressed = pressed, WeaponIndex = 2, AtRest = true, HealthCentiHp = 10000, Seconds = 1.9f };

        private static WeaponInspect Looking()
        {
            var inspect = default(WeaponInspect);
            inspect.Step(Rest(), Dt);
            Assert.AreEqual(0f, inspect.Step(Rest(true), Dt));
            Assert.Greater(inspect.Step(Rest(), Dt), 0f);
            return inspect;
        }

        [Test]
        public void ItRunsOnce_FromZeroToOne_InTheTimeOfTheWeapon()
        {
            var inspect = default(WeaponInspect);
            Assert.AreEqual(-1f, inspect.Step(Rest(), Dt), "nobody asked");
            var last = inspect.Step(Rest(true), Dt);
            var frames = 1;
            for (float now; (now = inspect.Step(Rest(), Dt)) >= 0f; frames++)
            {
                Assert.Greater(now, last);
                Assert.LessOrEqual(now, 1f);
                last = now;
            }

            Assert.AreEqual(1.9f, frames * Dt, 2f * Dt);
            Assert.AreEqual(-1f, inspect.Step(Rest(), Dt), "and stays off");
        }

        private static readonly TestCaseData[] Ends =
        {
            End("V again", (ref WeaponInspectInput i) => i.Pressed = true),
            End("shooting, aiming, a reload, a switch, a sprint, a vault", (ref WeaponInspectInput i) => i.AtRest = false),
            End("the aim button", (ref WeaponInspectInput i) => i.Aims = true),
            End("the trigger", (ref WeaponInspectInput i) => i.Fires = true),
            End("a screen", (ref WeaponInspectInput i) => i.ScreenOpen = true),
            End("damage", (ref WeaponInspectInput i) => i.HealthCentiHp -= 1),
            End("death", (ref WeaponInspectInput i) => i.Dead = true),
            End("another weapon", (ref WeaponInspectInput i) => i.WeaponIndex = 3),
            End("empty hands", (ref WeaponInspectInput i) => i.WeaponIndex = -1),
        };

        private delegate void Change(ref WeaponInspectInput input);

        private static TestCaseData End(string name, Change change) => new TestCaseData(change).SetName("AnythingThatHappens_EndsItAtOnce: " + name);

        [TestCaseSource(nameof(Ends))]
        public void AnythingThatHappens_EndsItAtOnce(object change)
        {
            var inspect = Looking();
            var input = Rest();
            ((Change)change)(ref input);
            Assert.AreEqual(-1f, inspect.Step(input, Dt));
            input.Pressed = false;
            Assert.AreEqual(-1f, inspect.Step(input, Dt), "and it does not come back by itself");
        }

        [Test]
        public void Healing_DoesNotEndIt()
        {
            var inspect = Looking();
            var input = Rest();
            input.HealthCentiHp += 500;
            Assert.Greater(inspect.Step(input, Dt), 0f);
        }

        [Test]
        public void ItStartsOnlyAtRest()
        {
            foreach (var change in new Change[]
            {
                (ref WeaponInspectInput i) => i.AtRest = false, (ref WeaponInspectInput i) => i.Aims = true, (ref WeaponInspectInput i) => i.Fires = true,
                (ref WeaponInspectInput i) => i.ScreenOpen = true, (ref WeaponInspectInput i) => i.Dead = true, (ref WeaponInspectInput i) => i.WeaponIndex = -1,
                (ref WeaponInspectInput i) => i.Seconds = 0f,
            })
            {
                var inspect = default(WeaponInspect);
                var input = Rest(true);
                change(ref input);
                Assert.AreEqual(-1f, inspect.Step(input, Dt));
                Assert.AreEqual(-1f, inspect.Step(Rest(), Dt), "a press is not kept for later");
            }
        }

        [Test]
        public void AtRest_MeansThatNothingRuns()
        {
            var rest = new MotorState { Armed = true, Weapon = WeaponState.Empty(0) };
            Assert.IsTrue(WeaponInspect.AtRest(rest));
            foreach (var change in new Func<MotorState, MotorState>[]
            {
                s => { s.Armed = false; return s; }, s => { s.Aiming = true; return s; }, s => { s.Sprinting = true; return s; }, s => { s.VaultTicksLeft = 3; return s; },
                s => { s.Weapon.Phase = WeaponPhase.Reloading; return s; }, s => { s.Weapon.Phase = WeaponPhase.Switching; return s; },
                s => { s.Weapon.Phase = WeaponPhase.Swing; return s; }, s => { s.Weapon.SprayIndex = 1; return s; }, s => { s.Weapon.Credit = 0; return s; },
            })
            {
                Assert.IsFalse(WeaponInspect.AtRest(change(rest)));
            }
        }
    }
}
