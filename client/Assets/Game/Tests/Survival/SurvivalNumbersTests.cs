using NUnit.Framework;

namespace Game.Survival.Tests
{
    /// <summary>
    /// ADR 023 S9: the owner's words (minutes, seconds, HP, percent) baked into the rules' numbers, and the plain-word checks.
    /// <c>SurvivalDefinition</c> only copies its fields into <see cref="SurvivalNumbers"/>.
    /// </summary>
    public sealed class SurvivalNumbersTests
    {
        [Test]
        public void TheDefaults_BakeIntoTheAdrsNumbers()
        {
            var baked = SurvivalNumbers.Default.Bake();
            var expected = SurvivalSettings.Default;
            Assert.That(baked.FoodLastsTicks, Is.EqualTo(expected.FoodLastsTicks));
            Assert.That(baked.WaterLastsTicks, Is.EqualTo(expected.WaterLastsTicks));
            Assert.That((baked.StarveCentiHp, baked.StarveIntervalTicks), Is.EqualTo((expected.StarveCentiHp, expected.StarveIntervalTicks)));
            Assert.That((baked.RegenCentiHp, baked.RegenIntervalTicks, baked.RegenAbovePermille),
                Is.EqualTo((expected.RegenCentiHp, expected.RegenIntervalTicks, expected.RegenAbovePermille)));
            Assert.That((baked.BleedCentiHp, baked.BleedIntervalTicks), Is.EqualTo((expected.BleedCentiHp, expected.BleedIntervalTicks)));
            Assert.That((baked.BleedStartCentiHp, baked.ZombieBleedPermille),
                Is.EqualTo((expected.BleedStartCentiHp, expected.ZombieBleedPermille)));
            Assert.That(baked.TimeScale, Is.EqualTo(1));
            Assert.That(SurvivalNumbers.Default.Validate(), Is.Empty);
        }

        [Test]
        public void OtherNumbers_BakeInTicksCentiHpAndPerMille()
        {
            var numbers = new SurvivalNumbers
            {
                FoodLastsMinutes = 2.5f, WaterLastsMinutes = 1f, HungerDamageHp = 0.5f, HungerEverySeconds = 1.5f, RegenHp = 3f,
                RegenEverySeconds = 0.1f, RegenAbovePercent = 75, BleedDamageHp = 2.25f, BleedEverySeconds = 0.5f,
                BleedFromHitHp = 12.5f, ZombieBleedPercent = 100,
            };
            var baked = numbers.Bake(4);
            Assert.That((baked.FoodLastsTicks, baked.WaterLastsTicks), Is.EqualTo((4500, 1800)));
            Assert.That((baked.StarveCentiHp, baked.StarveIntervalTicks), Is.EqualTo((50, 45)));
            Assert.That((baked.RegenCentiHp, baked.RegenIntervalTicks, baked.RegenAbovePermille), Is.EqualTo((300, 3, 750)));
            Assert.That((baked.BleedCentiHp, baked.BleedIntervalTicks), Is.EqualTo((225, 15)));
            Assert.That((baked.BleedStartCentiHp, baked.ZombieBleedPermille, baked.TimeScale), Is.EqualTo((1250, 1000, 4)));
            Assert.That(numbers.Validate(), Is.Empty);
        }

        [Test]
        public void WrongNumbers_AreNamedInPlainWords_AndNeverBakeIntoNonsense()
        {
            var numbers = new SurvivalNumbers
            {
                FoodLastsMinutes = 0f, WaterLastsMinutes = float.NaN, HungerEverySeconds = 0f, RegenAbovePercent = 100,
                BleedDamageHp = -1f, BleedFromHitHp = 0f, ZombieBleedPercent = 101,
            };
            var problems = numbers.Validate();
            Assert.That(problems, Has.Count.EqualTo(7));
            Assert.That(problems, Has.Some.StartsWith("Full food must last 1 to 1440 minutes, not 0."));
            Assert.That(problems, Has.Some.StartsWith("Full water must last"));
            Assert.That(problems, Has.Some.StartsWith("Hunger and thirst must hurt every 0.1 to 600 seconds"));
            Assert.That(problems, Has.Some.StartsWith("Food and water must be above 0 to 99 %"));
            Assert.That(problems, Has.Some.StartsWith("Bleeding may take 0 to 100 HP"));
            Assert.That(problems, Has.Some.StartsWith("A hit that starts bleeding must take"));
            Assert.That(problems, Has.Some.StartsWith("The share of zombie hits that start bleeding must be 0 to 100 %"));

            var baked = numbers.Bake(0);
            Assert.That(baked.FoodLastsTicks, Is.GreaterThanOrEqualTo(1));
            Assert.That(baked.WaterLastsTicks, Is.GreaterThanOrEqualTo(1));
            Assert.That(baked.StarveIntervalTicks, Is.GreaterThanOrEqualTo(1));
            Assert.That(baked.RegenAbovePermille, Is.EqualTo(990));
            Assert.That(baked.BleedCentiHp, Is.Zero);
            Assert.That(baked.BleedStartCentiHp, Is.EqualTo(1));
            Assert.That(baked.ZombieBleedPermille, Is.EqualTo(1000));
            Assert.That(baked.TimeScale, Is.EqualTo(1));
        }
    }
}
