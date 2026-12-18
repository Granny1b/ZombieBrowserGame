using System;
using Game.Inventory;
using NUnit.Framework;
using static Game.Survival.Tests.SurvivalItems;

namespace Game.Survival.Tests
{
    /// <summary>ADR 023 S4, Q1, D11: may it be used, how long it takes, what cancels it.</summary>
    public sealed class UseRulesTests
    {
        private static UseCheck Check(in SurvivalState state, ItemSettings item, int health = MaxHealth, bool alive = true) =>
            UseRules.CanUse(state, item, health, MaxHealth, alive);

        [Test]
        public void ABandage_IsRefused_WhenNotBleedingAndAtFullHealth()
        {
            Assert.That(Check(SurvivalState.NewLife, Bandage), Is.EqualTo(UseCheck.NothingToGain));
            Assert.That(Check(SurvivalState.NewLife, Bandage, MaxHealth - 1), Is.EqualTo(UseCheck.Ok), "hurt");
            Assert.That(Check(SurvivalState.Saved(1000, 1000, true), Bandage), Is.EqualTo(UseCheck.Ok), "bleeding");
            Assert.That(Check(SurvivalState.NewLife, Medkit), Is.EqualTo(UseCheck.NothingToGain));
            Assert.That(Check(SurvivalState.Saved(1000, 1000, true), Medkit), Is.EqualTo(UseCheck.Ok));
        }

        [Test]
        public void BeansAndWater_AreRefused_WhenThatBarIsFull()
        {
            Assert.That(Check(SurvivalState.NewLife, Beans, 100), Is.EqualTo(UseCheck.NothingToGain), "hurt does not matter");
            Assert.That(Check(SurvivalState.Saved(999, 1000, false), Beans), Is.EqualTo(UseCheck.Ok));
            Assert.That(Check(SurvivalState.Saved(999, 1000, false), Water), Is.EqualTo(UseCheck.NothingToGain));
            Assert.That(Check(SurvivalState.Saved(1000, 0, false), Water), Is.EqualTo(UseCheck.Ok));
        }

        [Test]
        public void TheDead_TheBusy_AndItemsWithoutAUseTime_AreRefused()
        {
            var hurt = SurvivalState.Saved(0, 0, true);
            Assert.That(Check(hurt, Medkit, alive: false), Is.EqualTo(UseCheck.Dead));
            Assert.That(Check(hurt, Medkit, 0), Is.EqualTo(UseCheck.Dead));

            var instant = Beans;
            instant.UseTicks = 0;
            Assert.That(Check(hurt, instant), Is.EqualTo(UseCheck.NotTimed));
            Assert.That(Check(hurt, new ItemSettings { Id = "misc.rock", UseTicks = 30 }), Is.EqualTo(UseCheck.NotTimed), "not usable");
            Assert.That(Check(hurt, null), Is.EqualTo(UseCheck.NotTimed));

            UseRules.Begin(ref hurt, 1, Bandage, 100u, Guid.NewGuid(), 9u);
            Assert.That(Check(hurt, Medkit), Is.EqualTo(UseCheck.Busy));
            Assert.That(Check(hurt, Water), Is.EqualTo(UseCheck.Busy));
        }

        [Test]
        public void AUse_TakesItsTicks_AndRemembersTheItem()
        {
            var state = SurvivalState.Saved(1000, 1000, true);
            var id = Guid.NewGuid();
            UseRules.Begin(ref state, 4, Bandage, 100u, id, 77u);
            Assert.That((state.UseItem, state.UseStartTick, state.UseEndTick, state.UseTicks), Is.EqualTo((4, 100u, 190u, 90)));
            Assert.That((state.UseItemId, state.UseHandle), Is.EqualTo((id, 77u)));
            Assert.That(UseRules.IsDone(state, 189u), Is.False);
            Assert.That(UseRules.IsDone(state, 190u), Is.True);
            Assert.That(UseRules.IsDone(state, 400u), Is.True);

            // Across the tick counter's wrap.
            UseRules.Begin(ref state, 4, Medkit, uint.MaxValue - 10u, id, 77u);
            Assert.That(UseRules.IsDone(state, uint.MaxValue), Is.False);
            Assert.That(UseRules.IsDone(state, 168u), Is.False);
            Assert.That(UseRules.IsDone(state, 169u), Is.True);
            Assert.That(state.UseTicks, Is.EqualTo(180));

            UseRules.Cancel(ref state);
            Assert.That((state.IsUsing, state.UseItemId, UseRules.IsDone(state, 1000u)), Is.EqualTo((false, Guid.Empty, false)));
            Assert.That(state.Bleeding, Is.True, "a cancelled use does nothing");
        }

        [Test]
        public void TheWeapon_CountsOnlyAfterTheStartTick()
        {
            var state = SurvivalState.Saved(1000, 1000, true);
            Assert.That(UseRules.IsAfterStart(state, 100u), Is.False, "nothing runs");
            UseRules.Begin(ref state, 4, Bandage, 100u, Guid.NewGuid(), 7u);
            Assert.That(UseRules.IsAfterStart(state, 99u), Is.False);
            Assert.That(UseRules.IsAfterStart(state, 100u), Is.False, "its weapon step may have come before the request");
            Assert.That(UseRules.IsAfterStart(state, 101u), Is.True);

            UseRules.Begin(ref state, 4, Bandage, uint.MaxValue, Guid.NewGuid(), 7u);
            Assert.That(UseRules.IsAfterStart(state, uint.MaxValue), Is.False);
            Assert.That(UseRules.IsAfterStart(state, 0u), Is.True, "across the wrap");
        }

        [Test]
        public void FiringReloadingSwitchingDyingOrLeaving_CancelIt_GettingHitDoesNot()
        {
            var state = SurvivalState.NewLife;
            Assert.That(UseRules.ShouldCancel(state, true, true, true, true, true), Is.EqualTo(UseCancel.None), "nothing runs");

            UseRules.Begin(ref state, 2, Beans, 5u, Guid.NewGuid(), 1u);
            Assert.That(UseRules.ShouldCancel(state, false, false, false, false, false), Is.EqualTo(UseCancel.None));
            Assert.That(UseRules.ShouldCancel(state, true, false, false, false, false), Is.EqualTo(UseCancel.Fired));
            Assert.That(UseRules.ShouldCancel(state, false, true, false, false, false), Is.EqualTo(UseCancel.Reloading));
            Assert.That(UseRules.ShouldCancel(state, false, false, true, false, false), Is.EqualTo(UseCancel.Switching));
            Assert.That(UseRules.ShouldCancel(state, false, false, false, true, false), Is.EqualTo(UseCancel.Died));
            Assert.That(UseRules.ShouldCancel(state, false, false, false, false, true), Is.EqualTo(UseCancel.Left));
            Assert.That(UseRules.ShouldCancel(state, true, true, true, true, true), Is.EqualTo(UseCancel.Died), "death first");

            // A hit changes health and maybe bleeding, never the use.
            SurvivalRules.OnHit(ref state, SurvivalSettings.Default, 5000, false, true, 1, 1, new FixedChance(0));
            Assert.That(state.IsUsing);
        }
    }
}
