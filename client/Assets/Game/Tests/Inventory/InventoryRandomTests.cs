using System;
using System.Collections.Generic;
using System.Linq;
using Game.Inventory.Server;
using NUnit.Framework;
using static Game.Inventory.Tests.Fixture;

namespace Game.Inventory.Tests
{
    /// <summary>
    /// Thousands of random operations, many of them nonsense (stale items, other players' items, wild slots and amounts):
    /// nothing is ever duplicated or lost, and a refusal changes nothing (ADR 007 V1-V3).
    /// </summary>
    public sealed class InventoryRandomTests
    {
        private const int Steps = 6000;

        private static readonly string[] Operations =
        {
            "pickup", "drop", "move", "split", "equip", "use", "load", "unload", "fire", "wear", "spawn", "kit", "death",
            "expire", "remove", "trade", "fit", "unfit",
        };

        private InventoryWorld _world;
        private MirrorJournal _journal;
        private LootRandom _random;
        private List<Guid> _players;
        private List<Guid> _everSeen;
        private List<ItemContainer> _crates;
        private List<ItemContainer> _bodies;

        private int Below(int bound) => (int)_random.Below(bound);

        private T Any<T>(IReadOnlyList<T> list) => list[Below(list.Count)];

        [Test]
        public void RandomOperations_NeverDuplicateOrLoseAnything([Values(1UL, 2UL, 3UL, 4UL, 5UL, 6UL, 7UL, 8UL)] ulong seed)
        {
            _world = World(out _journal);
            _random = new LootRandom(seed);
            _players = Enumerable.Range(0, 4).Select(i => CountingIds.Of(1000001 + i)).ToList();
            _players.ForEach(p => _world.AddCharacter(p));
            _crates = new List<ItemContainer> { _world.AddCrate(6), _world.AddCrate(2) };
            _bodies = new List<ItemContainer>();
            _everSeen = new List<Guid>();

            var done = Operations.ToDictionary(o => o, _ => 0);
            var refused = new Dictionary<InventoryError, int>();
            var overweight = Weights();
            for (var step = 0; step < Steps; step++)
            {
                var operation = Below(10) == 0 ? "trade" : Any(Operations); // trades need two ready players: more tries
                var before = Snapshot(_world);
                var changesBefore = _journal.All.Count;
                var result = Run(operation);
                var context = $"seed {seed} step {step} {operation}: {result}";
                if (result.Ok)
                {
                    done[operation]++;
                }
                else
                {
                    refused.TryGetValue(result.Error, out var n);
                    refused[result.Error] = n + 1;
                    Assert.That(Snapshot(_world).SequenceEqual(before), Is.True, context);
                    Assert.That(_journal.All, Has.Count.EqualTo(changesBefore), context);
                }

                _everSeen.AddRange(result.Changes.Where(c => c.Created).Select(c => c.ItemId));
                try
                {
                    AssertSound(_world, _journal, operation == "kit" ? Weights() : overweight);
                    overweight = Weights(); // whoever is too heavy never gets heavier by itself
                }
                catch (AssertionException e)
                {
                    Assert.Fail($"{context}\n{e.Message}");
                }
            }

            // The run only proves something if every operation also succeeded and was refused for many reasons.
            Assert.That(done.Where(d => d.Value < 20).Select(d => $"{d.Key} {d.Value}"), Is.Empty, "operations that hardly ran");
            Assert.That(new[]
            {
                InventoryError.ItemGone, InventoryError.NotYours, InventoryError.NoSpace, InventoryError.TooHeavy,
                InventoryError.WrongSlot, InventoryError.StackFull, InventoryError.SlotOccupied, InventoryError.InvalidSlot,
                InventoryError.InvalidAmount, InventoryError.UnknownContainer, InventoryError.DoesNotFit,
            }.Except(refused.Keys), Is.Empty, "reasons that never came");
        }

        private Dictionary<Guid, long> Weights() => _world.Characters.ToDictionary(c => c.Id, c => c.CarriedGrams);

        private InventoryResult Run(string operation)
        {
            var actor = Any(_players);
            switch (operation)
            {
                case "pickup": return _world.Pickup(actor, SomeItem(actor, mine: false), SomeAmount(), Below(2) == 0);
                case "drop": return _world.Drop(actor, SomeItem(actor), SomeAmount());
                case "move": return Move(actor);
                case "split": return _world.Split(actor, SomeItem(actor, fits: i => i.Quantity > 1), Below(30) - 1);
                case "equip": return _world.Equip(actor, SomeItem(actor, fits: i => Catalog[i.Item].EquipSlots != EquipSlotFlags.None));
                case "use": return _world.Use(actor, SomeItem(actor, fits: i => Catalog[i.Item].Usable), 1 + Below(2));
                case "load": return Load(actor);
                case "unload": return _world.Unload(actor, SomeItem(actor, fits: i => i.LoadedRounds > 0));
                case "fire": return _world.SetLoadedRounds(SomeItem(actor, fits: i => i.LoadedRounds > 0), Below(32) - 1);
                case "wear": return _world.Wear(SomeItem(actor, fits: i => i.Durability > 0), Below(40));
                case "spawn": return Spawn();
                case "kit": return _world.GiveKit(actor, SomeSpecs());
                case "death": return Below(7) == 0 ? Die(actor) : _world.Drop(actor, Guid.Empty);
                case "expire": return Below(2) == 0 ? _world.Expire(SomeItem(actor, mine: false)) : _world.Expire(Guid.Empty);
                case "trade": return Trade(actor);
                case "fit": return Fit(actor);
                case "unfit": return Unfit(actor);
                default: return RemoveBody();
            }
        }

        private InventoryResult Move(Guid actor)
        {
            var item = SomeItem(actor);
            var to = SomeSlot(actor);
            if (Below(3) == 0 && _world.TryFind(item, out var from, out var moved))
            {
                // Onto another item of the same kind: a merge, or a refusal when that stack is full.
                var full = Below(2) == 0;
                var same = SomeItem(actor, fits: i => i.Item == moved.Item && i.Id != moved.Id &&
                                                      (!full || i.Quantity == Catalog[i.Item].MaxStack));
                to = _world.TryFind(same, out var at, out _) ? at : from;
            }

            return _world.Move(actor, item, to, SomeAmount());
        }

        /// <summary>ADR 021 V2: offers of both, now and then a copy that is no longer true, a stranger's item or one twice.</summary>
        private InventoryResult Trade(Guid actor)
        {
            var other = Any(_players);
            var result = _world.Trade(actor, Offer(actor), other, Offer(other));
            if (result.Ok)
            {
                var traded = result.Changes.Where(c => !c.FromOwner.Equals(c.ToOwner)).Select(c => c.ItemId).ToList();
                Assert.That(result.Changes.Select(c => c.Related), Is.EquivalentTo(traded), "the traded items form a ring");
            }

            return result;
        }

        /// <summary>ADR 034: mostly a part and a weapon it goes on, now and then any two things.</summary>
        private InventoryResult Fit(Guid actor)
        {
            var part = SomeItem(actor, fits: i => Catalog[i.Item].PartNumber > 0);
            return _world.Fit(actor, part, SomeItem(actor, fits: i =>
                _world.TryFind(part, out _, out var p) && Catalog[p.Item].PartNumber > 0 && Catalog.PartFits(i.Item, p.Item)));
        }

        /// <summary>Mostly somebody who has a weapon with a part, and the place it is in.</summary>
        private InventoryResult Unfit(Guid actor)
        {
            var owners = _players.Where(p => Carried(p).Any(i => !i.Parts.IsEmpty)).ToList();
            actor = Below(8) > 0 && owners.Count > 0 ? Any(owners) : actor;
            var weapon = SomeItem(actor, fits: i => !i.Parts.IsEmpty);
            var place = Below(WeaponParts.Places + 2) - 1;
            if (Below(4) > 0 && _world.TryFind(weapon, out _, out var item) && !item.Parts.IsEmpty)
            {
                place = Any(Enumerable.Range(0, WeaponParts.Places).Where(n => item.Parts[n] > 0).ToList());
            }

            return _world.Unfit(actor, weapon, place);
        }

        private IEnumerable<ItemInstance> Carried(Guid who) => _world.Containers.Where(c => c.Owner.IsCharacter(who))
            .SelectMany(c => Enumerable.Range(0, c.SlotCount).Select(slot => c[slot])).Where(i => !i.IsEmpty);

        private List<ItemInstance> Offer(Guid who)
        {
            var offer = new List<ItemInstance>();
            for (var i = Below(3); i > 0; i--)
            {
                var backpack = _world.FindCharacter(who).Backpack;
                var packed = Enumerable.Range(0, backpack.SlotCount).Select(slot => backpack[slot]).Where(item => !item.IsEmpty).ToList();
                var id = Below(8) > 0 && packed.Count > 0 ? Any(packed).Id : SomeItem(who);
                if (_world.TryFind(id, out _, out var item))
                {
                    offer.Add(Below(25) == 0 ? item.WithQuantity(item.Quantity + 1) : item);
                }
                else if (Below(2) == 0)
                {
                    offer.Add(new ItemInstance(id, 0, 1));
                }
            }

            if (offer.Count > 0 && Below(15) == 0)
            {
                offer.Add(offer[0]);
            }

            return offer;
        }

        private InventoryResult Load(Guid actor)
        {
            var weapon = SomeItem(actor, fits: i => Catalog[i.Item].MagazineSize > 0);
            var ammo = Below(Catalog.Count + 1) - 1;
            if (Below(4) > 0 && _world.TryFind(weapon, out _, out var gun))
            {
                // Ammo the weapon takes and, when there is any, that the character has.
                var fitting = Enumerable.Range(0, Catalog.Count).Where(a => Catalog.Accepts(gun.Item, a)).ToList();
                var carried = fitting.Where(a => _world.FindCharacter(actor).CountInBackpack(a) > 0).ToList();
                ammo = carried.Count > 0 ? Any(carried) : fitting.Count > 0 ? Any(fitting) : ammo;
            }

            return _world.Load(actor, weapon, ammo, SomeAmount());
        }

        private InventoryResult Spawn()
        {
            var target = Below(3) == 0 ? Any(_crates) : _world.Ground;
            return Below(2) == 0 ? _world.Spawn(target.Id, SomeSpecs()) : _world.Refill(target.Id, SomeSpecs());
        }

        private InventoryResult Die(Guid actor)
        {
            var result = _world.MoveToBody(actor, out var body);
            if (body != null)
            {
                _bodies.Add(body);
            }

            return result;
        }

        private InventoryResult RemoveBody()
        {
            if (_bodies.Count == 0 || Below(8) == 0)
            {
                return _world.RemoveContainer(Below(400));
            }

            var body = Any(_bodies);
            var result = _world.RemoveContainer(body.Id);
            _bodies.Remove(body);
            return result;
        }

        private ItemSpec[] SomeSpecs()
        {
            var specs = new ItemSpec[1 + Below(3)];
            for (var i = 0; i < specs.Length; i++)
            {
                var item = Below(Catalog.Count);
                var settings = Catalog[item];
                specs[i] = new ItemSpec(item, settings.MaxStack > 1 ? 1 + Below(settings.MaxStack + 10) : 1,
                    Below(settings.MagazineSize + 1));
            }

            return specs;
        }

        /// <summary>Mostly an item the operation can use, sometimes anybody's, sometimes one that is long gone.</summary>
        private Guid SomeItem(Guid actor, bool mine = true, Func<ItemInstance, bool> fits = null)
        {
            var kind = Below(10);
            if (kind == 0 && _everSeen.Count > 0)
            {
                return Any(_everSeen);
            }

            var items = _world.Containers
                .Where(c => kind == 1 || (mine ? c.Owner.IsCharacter(actor) : c.Owner.Kind == OwnerKind.World))
                .SelectMany(c => Enumerable.Range(0, c.SlotCount).Select(s => c[s]))
                .Where(i => !i.IsEmpty).ToList();
            if (fits != null && kind > 2 && items.Any(fits))
            {
                items = items.Where(fits).ToList();
            }

            return items.Count > 0 ? Any(items).Id : CountingIds.Of(2000000);
        }

        private SlotAddress SomeSlot(Guid actor)
        {
            var character = _world.FindCharacter(Below(12) == 0 ? Any(_players) : actor);
            switch (Below(8))
            {
                case 0: return character.Equipment.Slot(Below(CarryRules.EquipSlotCount));
                case 1: return Any(_crates).Slot(Below(6));
                case 2: return _bodies.Count > 0 ? Any(_bodies).Slot(Below(20)) : new SlotAddress(Below(40), Below(5));
                case 3: return new SlotAddress(Below(40) - 1, Below(40) - 2);
                default: return character.Backpack.Slot(Below(character.UsableSlots));
            }
        }

        private int SomeAmount() => Below(3) == 0 ? InventoryWorld.All : Below(70) - 3;
    }
}
