using Game.Net.Combat;
using NUnit.Framework;

namespace Game.Tests.EditMode
{
    /// <summary>The bots' measurement of late loadout changes (ADR 034).</summary>
    public sealed class LoadoutChangeWatchTests
    {
        [SetUp, TearDown]
        public void Clear() => System.Array.Clear(LoadoutChangeWatch.All, 0, LoadoutChangeWatch.All.Length);

        private static LoadoutChange Change(uint tick, sbyte from)
        {
            var change = new LoadoutChange { Tick = tick };
            change.Slots.Add(new LoadoutChange.SlotChange { Slot = 1, From = from, Entry = new WeaponSlotLoadout { Settings = WeaponSettings.TestRifle, HasWeapon = true } });
            return change;
        }

        [Test]
        public void ALatePart_IsWrongUntilTheNextReconcile_AndRightWhenOneWithTheChangeAgrees()
        {
            var watch = new LoadoutChangeWatch();
            watch.Arrived(Change(100u, 1), true, 103u);
            watch.Arrived(Change(200u, LoadoutChange.NotFromSlot), false, 190u);
            watch.Reconciled(97u, true, 104u);
            watch.Reconciled(98u, true, 105u); // from before the change: says nothing
            watch.Reconciled(100u, false, 107u);
            watch.Reconciled(101u, true, 108u);
            var parts = LoadoutChangeWatch.All[(int)LoadoutChangeWatch.Kind.Parts];
            Assert.That((parts.Changes, parts.Late, parts.LateTicksMax, parts.WrongTicksMax), Is.EqualTo((1, 1, 3, 4)));
            Assert.That((parts.RightAgain, parts.RightAgainTicksMax), Is.EqualTo((1, 5)));
            var weapons = LoadoutChangeWatch.All[(int)LoadoutChangeWatch.Kind.Weapons];
            Assert.That((weapons.Changes, weapons.Late), Is.EqualTo((1, 0)));
        }

        [Test]
        public void ADeathInBetween_IsCountedApart()
        {
            var watch = new LoadoutChangeWatch();
            watch.Arrived(Change(100u, 1), true, 103u);
            watch.Reset();
            watch.Reconciled(101u, true, 105u);
            var parts = LoadoutChangeWatch.All[(int)LoadoutChangeWatch.Kind.Parts];
            Assert.That((parts.Late, parts.RightAgain, parts.Died), Is.EqualTo((1, 0, 1)));
        }
    }
}
