using System;
using System.Linq;
using System.Text;
using Game.Inventory;
using Game.Net.Combat;
using Game.Survival;
using NUnit.Framework;

namespace Game.Net.FishNet.Survival.Tests
{
    /// <summary>The server's survival service (ADR 023 S4 to S9) with the real damage service.</summary>
    public sealed class SurvivalServiceTests
    {
        private static SurvivalSettings Fast()
        {
            var settings = SurvivalSettings.Default;
            settings.FoodLastsTicks = 10;
            settings.WaterLastsTicks = 10;
            settings.StarveIntervalTicks = 5;
            return settings;
        }

        // ------------------------------------------------------------------ characters

        [Test]
        public void TheFirstBody_StartsFull_AndTheOwnerIsToldAtOnce()
        {
            var world = new SurvivalWorld();
            var character = world.Join(10, 1);
            world.Step();

            var state = world.State(character);
            Assert.That((state.Food, state.Water, state.Bleeding), Is.EqualTo((1000, 1000, false)));
            Assert.That(world.Sent.Count, Is.EqualTo(1));
            Assert.That(world.Sent[0].Client, Is.EqualTo(10));
            Assert.That(world.Sent[0].Status.Food, Is.EqualTo(1000));
        }

        [Test]
        public void TheFirstBody_StartsAsItWasSaved()
        {
            var world = new SurvivalWorld();
            world.Service.SavedNeeds = (int client, out int food, out int water, out bool bleeding) =>
            {
                (food, water, bleeding) = (200, 300, true);
                return client == 10;
            };
            var character = world.Join(10, 1);
            world.Step();

            var state = world.State(character);
            Assert.That((state.Food, state.Water, state.Bleeding), Is.EqualTo((200, 300, true)));
            Assert.That(world.Service.TryGetNeeds(character, out var food, out var water, out var bleeding), Is.True);
            Assert.That((food, water, bleeding), Is.EqualTo((200, 300, true)), "what the inventory saves");
        }

        [Test]
        public void TheSavedNeeds_AreKeptByCharacter_WhenTheClientGoesBeforeTheFirstTick()
        {
            var world = new SurvivalWorld();
            var present = true; // the inventory answers by client only while the client is there
            var saved = (Food: 200, Water: 300, Bleeding: true);
            world.Service.SavedNeeds = (int client, out int food, out int water, out bool bleeding) =>
            {
                (food, water, bleeding) = saved;
                return client == 10 && present;
            };
            var character = world.Join(10, 1);
            present = false;
            world.Players.ClientLeft(10); // in the same network pass as its spawn: the body stays
            world.Step();

            var state = world.State(character);
            Assert.That((state.Food, state.Water, state.Bleeding), Is.EqualTo((200, 300, true)), "not a new life");

            // Back before the body went: the entry it has knows better than the save.
            saved = (900, 900, false);
            present = true;
            world.Players.Join(11, new PlayerIdentity(Guid.NewGuid(), character, "back", default));
            world.Step();
            state = world.State(character);
            Assert.That((state.Food, state.Bleeding), Is.EqualTo((200, true)));
        }

        [Test]
        public void AGoneCharacter_IsKeptForOneTick_SoTheLastSaveFindsIt()
        {
            var world = new SurvivalWorld();
            var character = world.Join(10, 1);
            world.Step();

            world.Players.ClientLeft(10);
            world.Players.BodyGone(1); // the inventory asks the needs source here
            world.Bodies.Clear();
            Assert.That(world.Service.TryGetNeeds(character, out _, out _, out _), Is.True);
            world.Step();
            Assert.That(world.Service.TryGetNeeds(character, out _, out _, out _), Is.False);
            Assert.That(world.Service.Count, Is.Zero);
        }

        [Test]
        public void ACharacterThatCameBack_BeforeTheNextTick_IsKept()
        {
            var world = new SurvivalWorld();
            var character = world.Join(10, 1);
            world.Step();
            world.Players.ClientLeft(10);
            world.Players.BodyGone(1);
            world.Players.Join(11, new PlayerIdentity(Guid.NewGuid(), character, "again", default));
            world.Step();
            Assert.That(world.Service.TryGetState(character, out _), Is.True);
        }

        [Test]
        public void TheStatus_IsSentAtMostTwiceASecond_AndAgainForANewBody()
        {
            var world = new SurvivalWorld();
            world.Join(10, 1);
            world.Join(20, 2);
            world.Step();
            world.Sent.Clear();

            world.Hit(2, 20, 1, 1500); // starts bleeding at the next flush
            world.Step();
            Assert.That(world.Sent, Is.Empty, "the spawn status went out one tick ago");
            world.Step(SurvivalService.SendEveryTicks - 2);
            Assert.That(world.Sent, Is.Empty);
            world.Step();
            Assert.That(world.Sent.Count, Is.EqualTo(1));
            Assert.That(world.Sent[0].Status.IsBleeding, Is.True);

            world.Step(30);
            Assert.That(world.Sent.Count, Is.EqualTo(1), "nothing changed since (a whole percent is far away)");

            world.Players.SetBody(5, 10); // a new body for client 10
            world.Damage.Register(5, 10);
            world.Bodies[0] = new SurvivalBody { EntityId = 5, Alive = true };
            world.Step();
            Assert.That(world.Sent.Count, Is.EqualTo(2), "a new body is told at once");
        }

        // ------------------------------------------------------------------ bleeding and hunger

        [Test]
        public void APlayersHitOf10Hp_StartsBleeding_AndTheBleedingIsTheAttackers()
        {
            var world = new SurvivalWorld();
            var victim = world.Join(10, 1);
            world.Join(20, 2);
            world.Hit(2, 20, 1, 1000);
            world.Step();
            Assert.That(world.State(victim).Bleeding, Is.True);
            Assert.That(world.State(victim).BleedAttackerClientId, Is.EqualTo(20));

            world.Damaged.Clear();
            world.Step(SurvivalSettings.Default.BleedIntervalTicks + 1); // the tick's hit lands in the next flush
            var bleed = world.Damaged.Single();
            Assert.That(bleed.Kind, Is.EqualTo(ShotKind.Survival));
            Assert.That(bleed.WeaponIndex, Is.EqualTo(KillFeed.BledOutWeaponIndex));
            Assert.That((bleed.AttackerId, bleed.AttackerClientId), Is.EqualTo((2, 20)));
            Assert.That(bleed.FinalCentiHp, Is.EqualTo(SurvivalSettings.Default.BleedCentiHp), "no armor, no falloff");
        }

        [Test]
        public void ASmallHit_WaterAndTheSurvivalHitsThemselves_NeverStartBleeding()
        {
            var world = new SurvivalWorld();
            var victim = world.Join(10, 1);
            world.Join(20, 2);
            world.Hit(2, 20, 1, 900);
            world.Hit(-1, KillFeed.WaterClientId, 1, 3000, ShotKind.Melee);
            world.Hit(2, 20, 1, 3000, ShotKind.Survival);
            world.Step();
            Assert.That(world.State(victim).Bleeding, Is.False);
            Assert.That(world.Damaged.Count, Is.EqualTo(3), "all three hurt");
        }

        [Test]
        public void AZombie_StartsBleeding_ByChance()
        {
            var world = new SurvivalWorld();
            var victim = world.Join(10, 1);
            world.Hit(70000, KillFeed.ZombieClientId, 1, 500, ShotKind.Melee);
            world.Step();
            Assert.That(world.State(victim).Bleeding, Is.False, "999 is not below 330");

            world.Chance.Value = 0;
            world.Hit(70000, KillFeed.ZombieClientId, 1, 500, ShotKind.Melee);
            world.Step();
            Assert.That(world.State(victim).Bleeding, Is.True);
            Assert.That(world.State(victim).BleedAttackerClientId, Is.EqualTo(KillFeed.ZombieClientId));
        }

        [Test]
        public void ABleedingDeath_CountsForTheAttacker_AndTheNextLifeStartsFull()
        {
            var world = new SurvivalWorld();
            var victim = world.Join(10, 1, 1050); // 10.5 HP: the 10 HP hit leaves half a point
            world.Join(20, 2);
            world.Hit(2, 20, 1, 1000);
            world.Step(SurvivalSettings.Default.BleedIntervalTicks + 2);

            var death = world.Deaths.Single();
            Assert.That((death.VictimId, death.KillerId, death.KillerClientId), Is.EqualTo((1, 2, 20)));
            Assert.That(death.WeaponIndex, Is.EqualTo(KillFeed.BledOutWeaponIndex));
            var state = world.State(victim);
            Assert.That((state.Food, state.Water, state.Bleeding), Is.EqualTo((1000, 1000, false)), "D1: a new life");
        }

        [Test]
        public void ABleedingFromABodyThatIsGone_HasNoAttackerEntity_ButKeepsItsClient()
        {
            var world = new SurvivalWorld();
            var victim = world.Join(10, 1);
            world.Join(20, 2);
            world.Hit(2, 20, 1, 1000);
            world.Step();
            world.Players.BodyGone(2); // the attacker died and its body went
            world.Damaged.Clear();
            world.Step(SurvivalSettings.Default.BleedIntervalTicks + 1);
            var bleed = world.Damaged.Single();
            Assert.That((bleed.AttackerId, bleed.AttackerClientId), Is.EqualTo((-1, 20)));
            Assert.That(world.State(victim).Bleeding, Is.True);
        }

        [Test]
        public void TheHitThatStartedTheBleeding_KeepsTheKill_WhateverHitsLater()
        {
            var world = new SurvivalWorld();
            var victim = world.Join(10, 1, 4000);
            world.Join(20, 2);
            world.Join(30, 3);
            world.Hit(2, 20, 1, 1000); // A starts it
            world.Step();
            world.Hit(3, 30, 1, 1500); // B hits the bleeding victim hard
            world.Chance.Value = 0;
            world.Hit(70000, KillFeed.ZombieClientId, 1, 500, ShotKind.Melee); // and a zombie bites, and would make it bleed
            world.Step();
            Assert.That((world.State(victim).BleedAttackerId, world.State(victim).BleedAttackerClientId), Is.EqualTo((2, 20)));

            world.Step(SurvivalSettings.Default.BleedIntervalTicks * 11); // 10 HP left, 1 HP per bleeding tick
            var death = world.Deaths.Single();
            Assert.That((death.KillerId, death.KillerClientId, death.WeaponIndex), Is.EqualTo((2, 20, KillFeed.BledOutWeaponIndex)),
                "the bleeding was A's");
        }

        [Test]
        public void AnAttackerThatHasGone_IsNobody_NotWhoeverHasItsClientIdNow()
        {
            var world = new SurvivalWorld();
            world.Join(10, 1);
            world.Join(20, 2);
            world.Hit(2, 20, 1, 1000);
            world.Step();

            world.Players.ClientLeft(20);
            world.Players.BodyGone(2); // its record ends
            world.Join(20, 3); // somebody new gets client id 20
            world.Damaged.Clear();
            world.Step(SurvivalSettings.Default.BleedIntervalTicks + 1);
            var bleed = world.Damaged.Single(d => d.Kind == ShotKind.Survival);
            Assert.That((bleed.AttackerId, bleed.AttackerClientId), Is.EqualTo((-1, -1)));
        }

        [Test]
        public void AnAttackerThatCameBack_IsNamedByItsNewClientId()
        {
            var world = new SurvivalWorld();
            world.Join(10, 1);
            var attacker = world.Join(20, 2);
            world.Hit(2, 20, 1, 1000);
            world.Step();

            // Its client goes, its body stays: the others still know it as 20...
            world.Players.ClientLeft(20);
            world.Damaged.Clear();
            world.Step(SurvivalSettings.Default.BleedIntervalTicks);
            Assert.That((world.Damaged.Single().AttackerId, world.Damaged.Single().AttackerClientId), Is.EqualTo((2, 20)));

            // ...until somebody else has 20: then nobody is named by it.
            world.Join(20, 3);
            world.Damaged.Clear();
            world.Step(SurvivalSettings.Default.BleedIntervalTicks);
            Assert.That(world.Damaged.Single(d => d.VictimId == 1).AttackerClientId, Is.EqualTo(-1));

            // It comes back as client 21 and takes its body over.
            world.Players.Join(21, new PlayerIdentity(Guid.NewGuid(), attacker, "back", default));
            world.Damaged.Clear();
            world.Step(SurvivalSettings.Default.BleedIntervalTicks);
            var bleed = world.Damaged.Single(d => d.VictimId == 1);
            Assert.That((bleed.AttackerId, bleed.AttackerClientId), Is.EqualTo((2, 21)));
        }

        [Test]
        public void EmptyFoodAndWater_Hurt_AsNobodysHit_AndKill_AsStarved()
        {
            var world = new SurvivalWorld(Fast());
            world.Join(10, 1, 300);
            world.Step(30);

            var hunger = world.Damaged.First();
            Assert.That(hunger.Kind, Is.EqualTo(ShotKind.Survival));
            Assert.That((hunger.AttackerId, hunger.AttackerClientId, hunger.WeaponIndex), Is.EqualTo((-1, KillFeed.HungerClientId, -1)));
            Assert.That(hunger.FinalCentiHp, Is.EqualTo(2 * SurvivalSettings.Default.StarveCentiHp), "food and water both empty");
            var death = world.Deaths.Single();
            Assert.That(death.KillerClientId, Is.EqualTo(KillFeed.HungerClientId));
        }

        [Test]
        public void SurvivalHits_GoThroughTheDamageRules()
        {
            var world = new SurvivalWorld(Fast());
            world.Join(10, 1);
            var refuse = new RefuseSurvival();
            DamageRules.Add(refuse);
            try
            {
                world.Step(30);
                Assert.That(world.Damaged, Is.Empty, "a safe zone or god mode refuses them");
            }
            finally
            {
                DamageRules.Remove(refuse);
            }
        }

        [Test]
        public void Regeneration_Heals_WhenFedAndNotBleeding()
        {
            var world = new SurvivalWorld();
            world.Join(10, 1, 6000);
            world.Step(SurvivalSettings.Default.RegenIntervalTicks);
            Assert.That(world.Damage.HealthCentiHp(1), Is.EqualTo(6000 + SurvivalSettings.Default.RegenCentiHp));
        }

        [Test]
        public void TheAdminsHeal_StopsBleeding_AndFillsFoodAndWater()
        {
            var world = new SurvivalWorld(Fast());
            var victim = world.Join(10, 1);
            world.Join(20, 2);
            world.Hit(2, 20, 1, 1000);
            world.Step(3);
            Assert.That(world.Service.Refill(victim), Is.True);
            var state = world.State(victim);
            Assert.That((state.Food, state.Water, state.Bleeding), Is.EqualTo((1000, 1000, false)));
            Assert.That(world.Service.Refill(Guid.NewGuid()), Is.False, "not here");
        }

        // ------------------------------------------------------------------ timed use

        [Test]
        public void AUse_StartsWithoutUsingUp_AndAtItsEnd_IsUsedUpThenWorks()
        {
            var world = new SurvivalWorld();
            var victim = world.Join(10, 1);
            world.Join(20, 2);
            world.Hit(2, 20, 1, 2000);
            world.Step();
            var uses = new FakeUses();
            var item = Guid.NewGuid();

            Assert.That(world.Begin(10, SurvivalWorld.Bandage, 4, uses, item), Is.EqualTo(InventoryReply.UseStarted));
            Assert.That(world.Begin(10, SurvivalWorld.Beans, 5, uses), Is.EqualTo(InventoryReply.Busy));
            world.Step(SurvivalWorld.Bandage.UseTicks);
            Assert.That(uses.Consumed, Is.Empty);
            Assert.That(world.State(victim).IsUsing, Is.True);

            world.Step();
            Assert.That(uses.Consumed.Single(), Is.EqualTo((10, item, 4)));
            var state = world.State(victim);
            Assert.That((state.IsUsing, state.Bleeding), Is.EqualTo((false, false)));
            var bled = SurvivalSettings.Default.BleedCentiHp; // one bleeding tick within the use's three seconds
            Assert.That(world.Damage.HealthCentiHp(1), Is.EqualTo(10000 - 2000 - bled + 500));
        }

        [Test]
        public void AUseThatCannotBeUsedUp_DoesNothing()
        {
            var world = new SurvivalWorld();
            var victim = world.Join(10, 1);
            world.Join(20, 2);
            world.Hit(2, 20, 1, 2000);
            world.Step();
            var uses = new FakeUses { Answer = false };
            world.Begin(10, SurvivalWorld.Bandage, 4, uses);
            world.Step(SurvivalWorld.Bandage.UseTicks + 1);

            Assert.That(uses.Consumed.Count, Is.EqualTo(1));
            var state = world.State(victim);
            Assert.That((state.IsUsing, state.Bleeding), Is.EqualTo((false, true)), "no effect without the item");
            StringAssert.Contains("\"itemGone\":1", Json(world));
        }

        [Test]
        public void NothingToGain_AndDead_AreRefused()
        {
            var world = new SurvivalWorld();
            world.Join(10, 1);
            world.Step();
            var uses = new FakeUses();
            Assert.That(world.Begin(10, SurvivalWorld.Bandage, 4, uses), Is.EqualTo(InventoryReply.NothingToGain));
            Assert.That(world.Begin(10, SurvivalWorld.Bandage, 4, uses, alive: false), Is.EqualTo(InventoryReply.Dead));
            Assert.That(world.Begin(99, SurvivalWorld.Bandage, 4, uses), Is.EqualTo((InventoryReply)InventoryError.NotYours));
        }

        [Test]
        public void Firing_ReloadingOrSwitching_CancelAUse_ButNotInTheTickItStarted()
        {
            foreach (var what in new[] { UseCancel.Fired, UseCancel.Reloading, UseCancel.Switching })
            {
                var world = new SurvivalWorld(Fast());
                var character = world.Join(10, 1);
                world.Step(12);
                var uses = new FakeUses();
                Assert.That(world.Begin(10, SurvivalWorld.Beans, 5, uses), Is.EqualTo(InventoryReply.UseStarted));

                SurvivalBody Doing(SurvivalBody body)
                {
                    body.Fired = what == UseCancel.Fired;
                    body.Reloading = what == UseCancel.Reloading;
                    body.Switching = what == UseCancel.Switching;
                    return body;
                }

                world.Step(1, Doing);
                Assert.That(world.State(character).IsUsing, Is.True, what + ": in the tick it started");
                world.Step(1, Doing);
                Assert.That(world.State(character).IsUsing, Is.False, what.ToString());
                world.Step(SurvivalWorld.Beans.UseTicks);
                Assert.That(uses.Consumed, Is.Empty, what + ": never used up");
                StringAssert.Contains("\"" + what.ToString().ToLowerInvariant() + "\":1", Json(world));
            }
        }

        [Test]
        public void AUseThatStartsOrEnds_IsToldAtOnce_PastTheTwiceASecondLimit()
        {
            var world = new SurvivalWorld();
            world.Join(10, 1);
            world.Join(20, 2);
            world.Hit(2, 20, 1, 2000);
            world.Step(); // bleeding: told in this tick
            world.Sent.Clear();

            world.Begin(10, SurvivalWorld.Bandage, 4, new FakeUses());
            world.Step();
            Assert.That(world.Sent.Single(s => s.Client == 10).Status.IsUsing, Is.True, "a bot stops firing when it hears this");

            world.Sent.Clear();
            world.Step(1, body =>
            {
                body.Fired = body.EntityId == 1;
                return body;
            });
            Assert.That(world.Sent.Single(s => s.Client == 10).Status.IsUsing, Is.False, "and fires again when it hears this");
        }

        [Test]
        public void LeavingOrDying_CancelsAUse()
        {
            var world = new SurvivalWorld(Fast());
            var character = world.Join(10, 1);
            world.Step(12);
            var uses = new FakeUses();
            world.Begin(10, SurvivalWorld.Beans, 5, uses);
            world.Players.ClientLeft(10);
            world.Step();
            Assert.That(world.State(character).IsUsing, Is.False);

            var other = world.Join(20, 2);
            world.Step(12);
            world.Begin(20, SurvivalWorld.Beans, 5, uses);
            world.Hit(-1, KillFeed.WaterClientId, 2, 20000, ShotKind.Melee);
            world.Step();
            Assert.That(world.State(other).IsUsing, Is.False);
            world.Step(SurvivalWorld.Beans.UseTicks);
            Assert.That(uses.Consumed, Is.Empty);
            var json = Json(world);
            StringAssert.Contains("\"left\":1", json);
            StringAssert.Contains("\"died\":1", json);
        }

        // ------------------------------------------------------------------ stats

        [Test]
        public void TheStats_CountWhatHappened()
        {
            var world = new SurvivalWorld();
            world.Join(10, 1, 1050);
            world.Join(20, 2);
            world.Hit(2, 20, 1, 1000);
            world.Step(SurvivalSettings.Default.BleedIntervalTicks + 2);

            var json = Json(world);
            Assert.That(json, Does.StartWith("{\"characters\":2,"));
            Assert.That(json, Does.EndWith("}"));
            StringAssert.Contains("\"bleedsStarted\":1", json);
            StringAssert.Contains("\"bledOut\":1", json);
            StringAssert.Contains("\"bleedHp\":1.0", json); // the whole tick, though only half a point was left
            Assert.That(json.Count(c => c == '{'), Is.EqualTo(json.Count(c => c == '}')));
        }

        private static string Json(SurvivalWorld world)
        {
            var j = new StringBuilder();
            world.Service.AppendJson(j);
            return j.ToString();
        }

        private sealed class RefuseSurvival : IDamageRule
        {
            public bool Allows(in ShotHit hit) => hit.Kind != ShotKind.Survival;

            public void Landed(in ShotHit hit)
            {
            }

            public bool IsPrey(int entityId, UnityEngine.Vector3 feet) => true;
        }
    }
}
