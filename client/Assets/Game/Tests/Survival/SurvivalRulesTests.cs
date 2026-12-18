using NUnit.Framework;
using static Game.Survival.Tests.SurvivalItems;

namespace Game.Survival.Tests
{
    /// <summary>ADR 023 S2, D2 to D6: drain, empty food and water, health back, bleeding.</summary>
    public sealed class SurvivalRulesTests
    {
        private static readonly SurvivalSettings Settings = SurvivalSettings.Default;

        private static (int Bleed, int Hunger, int Heal) Run(ref SurvivalState state, int ticks, int health = MaxHealth,
            SurvivalSettings settings = null)
        {
            var total = (0, 0, 0);
            for (var i = 0; i < ticks; i++)
            {
                SurvivalRules.Step(ref state, settings ?? Settings, health, MaxHealth, out var bleed, out var hunger, out var heal);
                total = (total.Item1 + bleed, total.Item2 + hunger, total.Item3 + heal);
            }

            return total;
        }

        [Test]
        public void TheDefaults_AreTheAdrs()
        {
            Assert.That(Settings.FoodLastsTicks, Is.EqualTo(90 * 60 * 30));
            Assert.That(Settings.WaterLastsTicks, Is.EqualTo(60 * 60 * 30));
            Assert.That((Settings.StarveCentiHp, Settings.StarveIntervalTicks), Is.EqualTo((100, 300)));
            Assert.That((Settings.RegenCentiHp, Settings.RegenIntervalTicks, Settings.RegenAbovePermille), Is.EqualTo((100, 300, 500)));
            Assert.That((Settings.BleedCentiHp, Settings.BleedIntervalTicks), Is.EqualTo((100, 60)));
            Assert.That((Settings.BleedStartCentiHp, Settings.ZombieBleedPermille), Is.EqualTo((1000, 330)));
        }

        [Test]
        public void ANewLife_IsFull_AndADefaultStateUsesNothing()
        {
            var state = SurvivalState.NewLife;
            Assert.That((state.Food, state.Water, state.Bleeding, state.IsUsing, state.UseItem), Is.EqualTo((1000, 1000, false, false, -1)));
            Assert.That(default(SurvivalState).UseItem, Is.EqualTo(-1));
            var saved = SurvivalState.Saved(-5, 2000, true);
            Assert.That((saved.Food, saved.Water, saved.Bleeding), Is.EqualTo((0, 1000, true)), "put back inside");
        }

        [Test]
        public void FullWater_LastsExactlyAnHour_AndFoodTheShareOfNinetyMinutes()
        {
            var state = SurvivalState.NewLife;
            Run(ref state, 60 * 60 * 30 - 1);
            Assert.That(state.Water, Is.EqualTo(1), "one per mille left one tick before the hour");
            Run(ref state, 1);
            Assert.That(state.Water, Is.Zero);
            Assert.That(state.Food, Is.EqualTo(1000 - 60 * 1000 / 90), "two thirds of the food are gone");
            Run(ref state, 30 * 60 * 30);
            Assert.That(state.Food, Is.Zero);
        }

        [Test]
        public void TheTimeScale_RunsFoodAndWaterOutFaster()
        {
            var fast = Settings.WithTimeScale(60);
            var state = SurvivalState.NewLife;
            Run(ref state, 60 * 30 - 1, settings: fast);
            Assert.That(state.Water, Is.EqualTo(1));
            Run(ref state, 1, settings: fast);
            Assert.That(state.Water, Is.Zero, "an hour in a minute");
            Assert.That(Settings.WithTimeScale(0).TimeScale, Is.EqualTo(1));
            Assert.That(Settings.WithTimeScale(1000000).TimeScale, Is.EqualTo(SurvivalSettings.MaxTimeScale));
            Assert.That(Settings.TimeScale, Is.EqualTo(1), "a copy");
        }

        [Test]
        public void EmptyFood_HurtsOneHpEveryTenSeconds_AndBothEmptyTwice()
        {
            var state = SurvivalState.Saved(0, 1000, false);
            Assert.That(Run(ref state, 299).Hunger, Is.Zero);
            Assert.That(Run(ref state, 1).Hunger, Is.EqualTo(100));
            Assert.That(Run(ref state, 3000).Hunger, Is.EqualTo(1000));

            state = SurvivalState.Saved(0, 0, false);
            Assert.That(Run(ref state, 300).Hunger, Is.EqualTo(200));
            Assert.That(state.IsStarving && state.IsThirsty);

            // Eating stops it and starts the count again.
            state = SurvivalState.Saved(0, 1000, false);
            Run(ref state, 200);
            state.Food = 500;
            Assert.That(Run(ref state, 1000).Hunger, Is.Zero);
        }

        [Test]
        public void HealthComesBack_OnlyWhenFedAndNotBleeding_AndNeverAboveFull()
        {
            var state = SurvivalState.NewLife;
            Assert.That(Run(ref state, 299, 5000).Heal, Is.Zero);
            Assert.That(Run(ref state, 1, 5000).Heal, Is.EqualTo(100));
            Assert.That(Run(ref state, 3000, 5000).Heal, Is.EqualTo(1000));
            Assert.That(Run(ref state, 300, 9950).Heal, Is.EqualTo(50), "only what is missing");
            Assert.That(Run(ref state, 3000, MaxHealth).Heal, Is.Zero, "full");

            state = SurvivalState.Saved(500, 1000, false);
            Assert.That(Run(ref state, 3000, 5000).Heal, Is.Zero, "food at half is not above half");
            state = SurvivalState.Saved(1000, 500, false);
            Assert.That(Run(ref state, 3000, 5000).Heal, Is.Zero, "water at half is not above half");
            state = SurvivalState.Saved(1000, 1000, true);
            var bleeding = Run(ref state, 3000, 5000);
            Assert.That(bleeding.Heal, Is.Zero);
            Assert.That(bleeding.Bleed, Is.EqualTo(5000));
            state = SurvivalState.NewLife;
            Assert.That(Run(ref state, 3000, 0).Heal, Is.Zero, "the dead get nothing");
        }

        [Test]
        public void Bleeding_HurtsOneHpEveryTwoSeconds_UntilStopped()
        {
            var state = SurvivalState.Saved(1000, 1000, true);
            Assert.That(Run(ref state, 59).Bleed, Is.Zero);
            Assert.That(Run(ref state, 1).Bleed, Is.EqualTo(100));
            Assert.That(Run(ref state, 1800).Bleed, Is.EqualTo(3000), "30 HP a minute");
            SurvivalRules.StopBleeding(ref state);
            Assert.That(Run(ref state, 1800).Bleed, Is.Zero);
        }

        [Test]
        public void APlayersHit_StartsBleeding_From10HpAfterArmor()
        {
            var state = SurvivalState.NewLife;
            var chance = new FixedChance(0);
            Assert.That(SurvivalRules.OnHit(ref state, Settings, 999, false, true, 7, 3, chance), Is.False);
            Assert.That(state.Bleeding, Is.False);
            Assert.That(SurvivalRules.OnHit(ref state, Settings, 1000, false, true, 7, 3, chance), Is.True);
            Assert.That((state.Bleeding, state.BleedAttackerId, state.BleedAttackerClientId), Is.EqualTo((true, 7, 3)));
            Assert.That(chance.Rolls, Is.Zero, "a player's hit needs no luck");

            // Another hard hit does not start it again, and the hit that started it keeps the kill (S5).
            Assert.That(SurvivalRules.OnHit(ref state, Settings, 5000, false, true, 8, 4, chance), Is.False);
            Assert.That((state.BleedAttackerId, state.BleedAttackerClientId), Is.EqualTo((7, 3)));
        }

        [Test]
        public void AZombieBite_WhileBleeding_DoesNotTakeThePlayersKill()
        {
            var state = SurvivalState.NewLife;
            Assert.That(SurvivalRules.OnHit(ref state, Settings, 2500, false, true, 7, 3, new FixedChance(0)), Is.True);
            var bite = new FixedChance(0);
            Assert.That(SurvivalRules.OnHit(ref state, Settings, 500, true, false, 65540, -2, bite), Is.False);
            Assert.That((state.Bleeding, state.BleedAttackerId, state.BleedAttackerClientId), Is.EqualTo((true, 7, 3)));
            Assert.That(bite.Rolls, Is.Zero, "already bleeding: nothing to roll for");

            // Bleeding from a save has nobody to blame, and a later hit does not make somebody of it.
            state = SurvivalState.Saved(500, 500, true);
            Assert.That(SurvivalRules.OnHit(ref state, Settings, 5000, false, true, 8, 4, new FixedChance(0)), Is.False);
            Assert.That((state.BleedAttackerId, state.BleedAttackerClientId), Is.EqualTo((-1, -1)));
        }

        [Test]
        public void WaterAndTheWorld_NeverStartBleeding()
        {
            var state = SurvivalState.NewLife;
            var chance = new FixedChance(0);
            Assert.That(SurvivalRules.OnHit(ref state, Settings, 10000, false, false, -1, -3, chance), Is.False);
            Assert.That(state.Bleeding, Is.False);
            Assert.That(chance.Rolls, Is.Zero);
        }

        [Test]
        public void AZombiesHit_StartsBleeding_ByChance()
        {
            var state = SurvivalState.NewLife;
            Assert.That(SurvivalRules.OnHit(ref state, Settings, 100, true, false, 65540, -2, new FixedChance(330)), Is.False,
                "330 of 0..999 is outside 33 %");
            Assert.That(SurvivalRules.OnHit(ref state, Settings, 100, true, false, 65540, -2, new FixedChance(329)), Is.True);
            Assert.That((state.BleedAttackerId, state.BleedAttackerClientId), Is.EqualTo((65540, -2)));

            var none = new FixedChance(0);
            state = SurvivalState.NewLife;
            Assert.That(SurvivalRules.OnHit(ref state, Settings, 0, true, false, 65540, -2, none), Is.False);
            Assert.That(none.Rolls, Is.Zero, "a hit that did nothing does not roll");
        }

        [Test]
        public void TheServersLuck_IsEvenlySpread_AndRepeatsFromItsSeed()
        {
            var a = new SurvivalRandom(42);
            var b = new SurvivalRandom(42);
            var below = 0;
            for (var i = 0; i < 30000; i++)
            {
                var value = a.NextPermille();
                Assert.That(value, Is.InRange(0, 999));
                Assert.That(b.NextPermille(), Is.EqualTo(value));
                below += value < 330 ? 1 : 0;
            }

            Assert.That(below, Is.InRange(9500, 10300));
        }

        [Test]
        public void EachItem_DoesWhatTheAdrSays()
        {
            var state = SurvivalState.Saved(100, 100, true);
            Assert.That(SurvivalRules.ApplyUse(ref state, Bandage), Is.EqualTo(500));
            Assert.That(state.Bleeding, Is.False);
            Assert.That((state.BleedAttackerId, state.BleedAttackerClientId), Is.EqualTo((-1, -1)));

            state.Bleeding = true;
            Assert.That(SurvivalRules.ApplyUse(ref state, Medkit), Is.EqualTo(4000));
            Assert.That(state.Bleeding, Is.False);

            Assert.That(SurvivalRules.ApplyUse(ref state, Beans), Is.Zero);
            Assert.That((state.Food, state.Water), Is.EqualTo((450, 100)));
            Assert.That(SurvivalRules.ApplyUse(ref state, Water), Is.Zero);
            Assert.That((state.Food, state.Water), Is.EqualTo((450, 500)));

            state = SurvivalState.Saved(900, 800, false);
            SurvivalRules.ApplyUse(ref state, Beans);
            SurvivalRules.ApplyUse(ref state, Water);
            Assert.That((state.Food, state.Water), Is.EqualTo((1000, 1000)), "never above full");
        }

        [Test]
        public void AFinishedUse_EndsTheUse()
        {
            var state = SurvivalState.Saved(100, 100, false);
            UseRules.Begin(ref state, 3, Beans, 10u, System.Guid.NewGuid(), 5u);
            Assert.That(state.IsUsing);
            SurvivalRules.ApplyUse(ref state, Beans);
            Assert.That((state.IsUsing, state.UseItem, state.UseTicks, state.UseHandle), Is.EqualTo((false, -1, 0, 0u)));
        }

        [Test]
        public void TheAdminsHeal_FillsUpAndStopsBleeding()
        {
            var state = SurvivalState.Saved(0, 3, true);
            SurvivalRules.Refill(ref state);
            Assert.That((state.Food, state.Water, state.Bleeding), Is.EqualTo((1000, 1000, false)));
        }
    }
}
