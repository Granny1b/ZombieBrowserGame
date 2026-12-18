using System;
using System.Collections.Generic;
using Game.Contracts.GameServer;
using Game.Net;
using NUnit.Framework;
using UnityEngine;

namespace Game.Inventory.Tests
{
    /// <summary>Food, water and bleeding are saved with the character (ADR 023 S8, D1, D14).</summary>
    public sealed partial class SavedCharacterTests
    {
        /// <summary>What the survival feature would say, by character.</summary>
        private readonly Dictionary<Guid, (int Food, int Water, bool Bleeding)> _needs = new Dictionary<Guid, (int, int, bool)>();

        private void TellNeeds() =>
            _match.Server.NeedsSource = (Guid character, out int food, out int water, out bool bleeding) =>
            {
                var known = _needs.TryGetValue(character, out var needs);
                (food, water, bleeding) = needs;
                return known;
            };

        [Test]
        public void Needs_GoWithTheCharacter_AndComeBackAtTheNextVisit()
        {
            _needs.Clear();
            TellNeeds();
            var character = _api.NewCharacter();
            var first = Join(character);
            Assert.That(_match.Server.TryGetNeeds(first.ClientId, out var food, out var water, out var bleeding), Is.False, "a new life");
            Assert.That((food, water, bleeding), Is.EqualTo((1000, 1000, false)));

            _needs[Guid.Parse(character)] = (250, 700, true);
            Leave(first);
            var saved = _api.StateOf(character);
            Assert.That((saved.hasNeeds, saved.food, saved.water, saved.bleeding), Is.EqualTo((true, 250, 700, true)));

            _api.Restart();
            StartServer(); // a new server knows nothing: everything comes from the API
            Assert.That(Ask(++_lastClient, character), Is.EqualTo(JoinRefusal.None));
            Assert.That(_match.Server.TryGetNeeds(_lastClient, out food, out water, out bleeding));
            Assert.That((food, water, bleeding), Is.EqualTo((250, 700, true)));
        }

        [Test]
        public void ABodyThatGoes_KeepsItsNeeds_ForTheNextOne_ButADeathForgetsThem()
        {
            _needs.Clear();
            TellNeeds();
            var character = _api.NewCharacter();
            var old = Join(character, new Vector3(5f, 0f, 5f));
            _needs[Guid.Parse(character)] = (100, 0, false);

            // Taken over from another window: the new body starts as the old one went.
            Assert.That(Ask(9, character, page: 2), Is.EqualTo(JoinRefusal.None));
            Remove(old);
            Assert.That(_match.Server.TryGetNeeds(9, out var food, out var water, out var bleeding));
            Assert.That((food, water, bleeding), Is.EqualTo((100, 0, false)));

            var now = Spawn(9);
            now.IsAlive = false;
            now.HealthCentiHp = 0;
            _match.Server.OnDied(now);
            Remove(now);
            Assert.That(_match.Server.TryGetNeeds(9, out _, out _, out _), Is.False, "a new life is full and not bleeding");
        }

        /// <summary>Without the survival feature, or when it does not know the character, the API keeps what it has.</summary>
        [Test]
        public void WithoutASource_NoNeedsAreSaved()
        {
            var character = _api.NewCharacter();
            Leave(Join(character));
            Assert.That(_api.StateOf(character).hasNeeds, Is.False);

            _needs.Clear();
            TellNeeds();
            Leave(Join(character));
            Assert.That(_api.StateOf(character).hasNeeds, Is.False, "it does not know this one");
            Assert.That(GameServerRules.FullNeeds, Is.EqualTo(1000));
        }
    }
}
