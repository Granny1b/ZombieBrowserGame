using System;
using System.Collections.Generic;
using Game.Net.Combat;
using NUnit.Framework;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// The owner's server-owned weapon values (holstered magazines, reserves; ADR 005 W1) under FishNet's arrival orders
    /// (review det-2, det-3): <see cref="OwnerLoadoutHistory"/> is what <c>FishNetPredictedMotor</c> runs on the owner
    /// (record after every step, restore on every reconcile, apply the server's message for a tick in every replay over
    /// it). The harness mirrors the motor: the server steps the owner's inputs (a lost input is never stepped, the
    /// weapon step is frozen on a fallback tick), sends a <c>WeaponInventory</c> message after a step that loaded rounds or
    /// holstered, and reconciles the active <see cref="WeaponState"/>; the owner predicts, restores and replays.
    /// </summary>
    public sealed class OwnerLoadoutHistoryTests
    {
        private struct Message
        {
            public uint Tick;
            public byte Slot;
            public byte Magazine;
            public int Reserve;
            public bool Holstered;
        }

        private static WeaponSettings Pistol()
        {
            var s = WeaponSettings.TestRifle;
            s.Class = WeaponClass.Pistol;
            s.Slot = WeaponSlot.Sidearm;
            s.FireModes = FireModeFlags.Semi;
            s.DefaultFireMode = FireMode.Semi;
            s.Rpm = 400;
            s.SemiRpm = 400;
            s.MagazineSize = 12;
            s.ReloadTacticalTicks = 45;
            s.EquipTicks = 12;
            s.HolsterTicks = 9;
            return s;
        }

        private static WeaponLoadout SpawnLoadout()
        {
            var loadout = new WeaponLoadout();
            loadout.Set(0, WeaponSlotLoadout.Of(WeaponSettings.TestRifle, 30, 90, ammoKey: 0));
            loadout.Set(2, WeaponSlotLoadout.Of(Pistol(), 12, 36, ammoKey: 1));
            return loadout;
        }

        private static WeaponState SpawnState() => WeaponState.Spawn(WeaponSlot.Primary, WeaponSettings.TestRifle, 30);

        private static WeaponStepResult Step(ref WeaponState state, ref WeaponLoadout loadout, in WeaponInput input)
        {
            var before = state;
            var result = WeaponSimulation.Step(ref state, input, loadout, default);
            loadout.Apply(result, before);
            return result;
        }

        /// <summary>
        /// Inputs by owner tick (index 0 unused): a spray, a rifle reload (ends about 81), a switch to the pistol (holstered
        /// about 118), two taps, a pistol reload (about 210), a switch back (about 229), another spray and reload (about 346).
        /// </summary>
        private static WeaponInput[] Script()
        {
            var inputs = new WeaponInput[400];
            var input = new WeaponInput { RequestedFireMode = FireMode.Auto };
            for (var t = 1; t < inputs.Length; t++)
            {
                input.Trigger = t <= 12 || t >= 260 && t <= 272;
                if (t == 15 || t == 280) input.ReloadSeq = WeaponInput.NextSeq(input.ReloadSeq);
                if (t == 100) input.RequestedSlot = 2;
                if (t == 150 || t == 160) input.TriggerSeq = WeaponInput.NextSeq(input.TriggerSeq);
                if (t == 165) input.ReloadSeq = WeaponInput.NextSeq(input.ReloadSeq);
                if (t == 220) input.RequestedSlot = 0;
                inputs[t] = input;
            }

            return inputs;
        }

        /// <summary>The server's timeline: state and values after each owner tick, and the messages it sent.</summary>
        private sealed class Server
        {
            public readonly WeaponState[] States;
            public readonly LoadoutAmmo[] Ammo;
            public readonly List<Message> Messages = new List<Message>();

            public Server(WeaponInput[] inputs, ICollection<int> lost)
            {
                States = new WeaponState[inputs.Length];
                Ammo = new LoadoutAmmo[inputs.Length];
                var state = SpawnState();
                var loadout = SpawnLoadout();
                States[0] = state;
                Ammo[0] = loadout.GetAmmo();
                for (var t = 1; t < inputs.Length; t++)
                {
                    if (!lost.Contains(t))
                    {
                        var before = state;
                        var result = Step(ref state, ref loadout, inputs[t]);
                        if (result.RoundsLoaded > 0 || result.Holstered)
                        {
                            var changed = result.Holstered ? result.HolsteredSlot : before.Slot;
                            var entry = loadout.Get(changed);
                            Messages.Add(new Message
                            {
                                Tick = (uint)t, Slot = changed, Magazine = entry.Magazine, Reserve = entry.Reserve,
                                Holstered = result.Holstered,
                            });
                        }
                    }

                    States[t] = state;
                    Ammo[t] = loadout.GetAmmo();
                }
            }
        }

        /// <summary>The owner as the motor runs it.</summary>
        private sealed class Owner
        {
            private readonly WeaponInput[] _inputs;
            public readonly OwnerLoadoutHistory History = new OwnerLoadoutHistory();
            public WeaponState State = SpawnState();
            public WeaponLoadout Loadout = SpawnLoadout();
            public uint Now;
            public int Corrections;

            public Owner(WeaponInput[] inputs)
            {
                _inputs = inputs;
                History.Reset(Loadout);
            }

            public void Predict()
            {
                Now++;
                Step(ref State, ref Loadout, _inputs[Now]);
                History.AfterStep(Now, ref State, ref Loadout);
            }

            public void Inventory(in Message m)
            {
                Corrections += History.OnInventory(m.Tick, m.Slot, m.Magazine, m.Reserve, m.Holstered) ? 1 : 0;
            }

            public void Reconcile(uint tick, in WeaponState server)
            {
                State = server;
                History.Restore(tick, ref Loadout);
                for (var t = tick + 1; t <= Now; t++)
                {
                    Step(ref State, ref Loadout, _inputs[t]);
                    History.AfterStep(t, ref State, ref Loadout);
                }
            }
        }

        /// <summary>The ticks of the owner's own reload and holster finishes (where a misprediction matters).</summary>
        private static List<int> EventTicks(WeaponInput[] inputs) =>
            new Server(inputs, Array.Empty<int>()).Messages.ConvertAll(m => (int)m.Tick);

        [Test]
        public void ReloadFinishedATickLater_MessageBeforeAnOlderReconcile_EndsOnTheServersValues()
        {
            // Review det-2 (a): a lost input inside the reload: the owner finishes it at X - 1, the server at X. The message
            // for X arrives first (the owner already predicted 60 for X: no correction), then the reconcile of X - 1 (the
            // server still reloading) is applied and the replay over X loads the magazine again from the restored values.
            var inputs = Script();
            var x0 = EventTicks(inputs)[0];
            var server = new Server(inputs, new[] { x0 - 5 });
            var x = (int)server.Messages[0].Tick;
            Assert.That(x, Is.EqualTo(x0 + 1), "the server finishes the reload a tick later");

            var owner = new Owner(inputs);
            while (owner.Now < x + 3)
            {
                owner.Predict();
            }

            owner.Inventory(server.Messages[0]);
            owner.Reconcile((uint)(x - 1), server.States[x - 1]);
            Assert.That(owner.Loadout.GetAmmo(), Is.EqualTo(server.Ammo[owner.Now]), "after the replay over X");
            Assert.That(owner.State, Is.EqualTo(server.States[owner.Now]));

            // Every later reconcile restores the server's values (the old delta scheme kept the doubled reload for good).
            owner.Predict();
            owner.Reconcile((uint)(x + 1), server.States[x + 1]);
            Assert.That(owner.Loadout.GetAmmo(), Is.EqualTo(server.Ammo[owner.Now]));
            owner.Reconcile((uint)x, server.States[x]);
            Assert.That(owner.Loadout.GetAmmo(), Is.EqualTo(server.Ammo[owner.Now]));
        }

        [Test]
        public void MessageAfterTheReconcileOfItsTick_IsRestoredByTheNextReconcile()
        {
            // The reconcile of X applied before the message for X (in flight): that restore misses it; the next reconcile
            // after the message restores it.
            var inputs = Script();
            var x0 = EventTicks(inputs)[0];
            var server = new Server(inputs, new[] { x0 - 5 });
            var x = (int)server.Messages[0].Tick;
            var owner = new Owner(inputs);
            while (owner.Now < x + 3)
            {
                owner.Predict();
            }

            owner.Reconcile((uint)x, server.States[x]);
            owner.Inventory(server.Messages[0]);
            owner.Predict();
            owner.Reconcile((uint)(x + 1), server.States[x + 1]);
            Assert.That(owner.Loadout.GetAmmo(), Is.EqualTo(server.Ammo[owner.Now]));
            Assert.That(owner.State, Is.EqualTo(server.States[owner.Now]));
        }

        [Test]
        public void MessageForATickNoLongerKept_StillRestoresExactly()
        {
            // Review det-2 (b): a stall longer than the 64-tick ring (a WebGL tab in the background): the message and the
            // reconcile are for ticks the ring no longer holds. The message counts as a correction (nothing to compare
            // with), and the restore uses the server's values, not the newest predicted loadout.
            var inputs = Script();
            var server = new Server(inputs, new[] { EventTicks(inputs)[0] - 5 });
            var x = (int)server.Messages[0].Tick;
            var owner = new Owner(inputs);
            while (owner.Now < x + OwnerLoadoutHistory.Capacity + 10)
            {
                owner.Predict();
            }

            Assert.That(owner.History.TryGetPredicted((uint)x, out _), Is.False, "out of the ring");
            owner.Inventory(server.Messages[0]);
            Assert.That(owner.Corrections, Is.EqualTo(1));
            owner.Reconcile((uint)(x + 2), server.States[x + 2]);
            Assert.That(owner.Loadout.GetAmmo(), Is.EqualTo(server.Ammo[owner.Now]));
            Assert.That(owner.State, Is.EqualTo(server.States[owner.Now]));
        }

        [Test]
        public void OwnerThatMissedTheServersChange_IsRestoredFromTheMessage()
        {
            // The opposite timing: the owner's ring holds no reload at X (90), the server loaded at X (60). A reconcile of
            // X or later restores 60, and the owner's own values after X are never patched by a delta.
            var history = new OwnerLoadoutHistory();
            var spawn = SpawnLoadout();
            history.Reset(spawn);
            for (var t = 1u; t <= 20u; t++)
            {
                history.Record(t, spawn.GetAmmo());
            }

            Assert.That(history.OnInventory(10, 0, 30, 60, holstered: false), Is.True, "predicted 90: a correction");
            Assert.That(history.TryGetPredicted(15, out var predicted15), Is.True);
            Assert.That(predicted15.Reserve0, Is.EqualTo(90), "the owner's own prediction is kept as it was");
            var loadout = spawn;
            Assert.That(history.Restore(9, ref loadout), Is.True);
            Assert.That(loadout.Get(0).Reserve, Is.EqualTo(90), "before the server's reload");
            Assert.That(history.Restore(12, ref loadout), Is.True);
            Assert.That(loadout.Get(0).Reserve, Is.EqualTo(60));
            Assert.That(loadout.Get(2).Reserve, Is.EqualTo(36), "other ammo untouched");

            // A holster message sets the holstered magazine; a message with the same values as predicted is no correction.
            history.Record(30, loadout.GetAmmo());
            var withHolster = loadout;
            var entry = withHolster.Get(0);
            entry.Magazine = 7;
            withHolster.Set(0, entry);
            history.Record(31, withHolster.GetAmmo());
            Assert.That(history.OnInventory(31, 0, 7, 60, holstered: true), Is.False);
            Assert.That(history.Restore(40, ref loadout), Is.True);
            Assert.That(loadout.Get(0).Magazine, Is.EqualTo(7));
        }

        /// <summary>
        /// A weapon is put away and rounds are picked up in the same tick: the message holds the values before the pickup
        /// (ADR 007 I5), so the owner must compare it with its own values before the pickup too.
        /// </summary>
        [TestCase(0, false)]
        [TestCase(1, true, Description = "a real difference is still seen")]
        public void AMessageOfTheTickOfAPickup_IsComparedWithTheValuesBeforeThePickup(int wrongRounds, bool correction)
        {
            var loadout = SpawnLoadout();
            var weapon = SpawnState();
            var history = new OwnerLoadoutHistory();
            history.Reset(loadout);
            var entry = loadout.Get(0);
            var change = new LoadoutChange { Tick = 10 };
            change.Reserves.Add(new LoadoutChange.ReserveChange { AmmoKey = entry.AmmoKey, Delta = 15 });
            Assert.That(history.OnChange(change), Is.False, "in time");
            history.AfterStep(10, ref weapon, ref loadout);
            Assert.That(loadout.Get(0).Reserve, Is.EqualTo(entry.Reserve + 15));
            Assert.That(history.OnInventory(10, 0, entry.Magazine, entry.Reserve + wrongRounds, holstered: false),
                Is.EqualTo(correction));
        }

        [Test]
        public void OldMessages_AreFoldedIntoTheBase_AndOlderReconcilesFallBackToThePrediction()
        {
            var history = new OwnerLoadoutHistory();
            var spawn = SpawnLoadout();
            history.Reset(spawn);
            for (var i = 1; i <= OwnerLoadoutHistory.MaxMessages + 5; i++)
            {
                history.OnInventory((uint)(i * 10), 2, 12, 100 - i, holstered: false);
            }

            Assert.That(history.MessageCount, Is.EqualTo(OwnerLoadoutHistory.MaxMessages));
            Assert.That(history.TryGetServerAmmo(10u * (OwnerLoadoutHistory.MaxMessages + 5), out var newest), Is.True);
            Assert.That(newest.Reserve2, Is.EqualTo(100 - OwnerLoadoutHistory.MaxMessages - 5));
            Assert.That(history.TryGetServerAmmo(60u, out _), Is.True, "the folded base covers tick 50 on");
            Assert.That(history.TryGetServerAmmo(49u, out _), Is.False, "older than the kept messages");

            var spawnAmmo = spawn.GetAmmo();
            history.Record(49u, spawnAmmo);
            var loadout = spawn;
            loadout.SetReserve(2, 1);
            Assert.That(history.Restore(49u, ref loadout), Is.True, "the owner's own prediction of that tick");
            Assert.That(loadout.GetAmmo(), Is.EqualTo(spawnAmmo));
        }

        [Test]
        public void EveryArrivalOrder_ConvergesOnTheServersValues_AndNeverCorrectsWithoutALostInput()
        {
            // The owner predicts tick T at time T; the server runs input T at T + 3; its message and its reconcile arrive
            // after their own delays, in either order, some reconciles lost. After every reconcile whose earlier messages
            // all arrived and with no lost input after it, the owner's state and values equal the server's of the
            // owner's present tick; at the end they are equal in every case.
            var inputs = Script();
            var events = EventTicks(inputs);
            Assert.That(events.Count, Is.GreaterThanOrEqualTo(5), "reloads and holsters: " + string.Join(", ", events));
            var lostSets = new List<int[]> { Array.Empty<int>() };
            foreach (var e in events)
            {
                lostSets.Add(new[] { e - 3 });
                lostSets.Add(new[] { e });
            }

            const int serverDelay = 3;
            var checkedReconciles = 0;
            foreach (var lost in lostSets)
            foreach (var messageDelay in new[] { 0, 2 })
            foreach (var reconcileDelay in new[] { 0, 1, 3 })
            foreach (var loseEvery in new[] { 0, 3 })
            foreach (var reconcileFirst in new[] { false, true })
            {
                var at = $"lost [{string.Join(",", lost)}] message +{messageDelay} reconcile +{reconcileDelay} " +
                         $"lose every {loseEvery} {(reconcileFirst ? "reconcile first" : "message first")}";
                var server = new Server(inputs, lost);
                var owner = new Owner(inputs);
                var last = inputs.Length - 1 - serverDelay - 4;
                var messageIndex = 0;
                var nextReconcile = 1;
                var delivered = 0u; // every message up to this tick has arrived

                void DeliverMessages(int time)
                {
                    while (messageIndex < server.Messages.Count &&
                           server.Messages[messageIndex].Tick + serverDelay + messageDelay <= time)
                    {
                        owner.Inventory(server.Messages[messageIndex]);
                        messageIndex++;
                    }

                    // Every message before the next undelivered one has arrived.
                    delivered = messageIndex < server.Messages.Count ? server.Messages[messageIndex].Tick - 1 : uint.MaxValue;
                }

                void DeliverReconciles(int time)
                {
                    for (; nextReconcile + serverDelay + reconcileDelay <= time && nextReconcile <= owner.Now; nextReconcile++)
                    {
                        if (loseEvery > 0 && nextReconcile % loseEvery == 0)
                        {
                            continue;
                        }

                        var r = nextReconcile;
                        owner.Reconcile((uint)r, server.States[r]);
                        var lostAfter = false;
                        foreach (var l in lost)
                        {
                            lostAfter |= l > r && l <= owner.Now;
                        }

                        if (!lostAfter && delivered >= r)
                        {
                            checkedReconciles++;
                            Assert.That(owner.State, Is.EqualTo(server.States[owner.Now]), $"{at}: state after reconcile {r}");
                            Assert.That(owner.Loadout.GetAmmo(), Is.EqualTo(server.Ammo[owner.Now]),
                                $"{at}: values after reconcile {r} at {owner.Now}");
                        }
                    }
                }

                for (var time = 1; time <= last; time++)
                {
                    if (reconcileFirst)
                    {
                        DeliverReconciles(time);
                        DeliverMessages(time);
                    }
                    else
                    {
                        DeliverMessages(time);
                        DeliverReconciles(time);
                    }

                    owner.Predict();
                }

                // Everything arrives; the newest reconcile.
                DeliverMessages(int.MaxValue);
                owner.Reconcile(owner.Now, server.States[owner.Now]);
                Assert.That(owner.State, Is.EqualTo(server.States[owner.Now]), $"{at}: final state");
                Assert.That(owner.Loadout.GetAmmo(), Is.EqualTo(server.Ammo[owner.Now]), $"{at}: final values");
                if (lost.Length == 0)
                {
                    Assert.That(owner.Corrections, Is.Zero, $"{at}: nothing to correct without a lost input");
                }
            }

            TestContext.WriteLine($"{checkedReconciles} reconciles checked against the server's present");
            Assert.That(checkedReconciles, Is.GreaterThan(1000));
        }
    }
}
