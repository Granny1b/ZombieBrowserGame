using System;
using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using Game.Player;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// ADR 005 round 1, second half: the weapon step inside the player's tick (<see cref="PlayerMotorSimulation.Step"/>
    /// with a loadout), the input's Trigger and weapon byte, the reconcile with the weapon block, the replay matrix under
    /// the lost-input fallbacks, the bit-identical determinism including the weapon fields, and the cheat cases: the
    /// server's own step never produces a shot without ammo, faster than the rate, during a reload or on a fallback tick
    /// (W2: a request for an input whose server step did not fire is <see cref="FireVerdict.RejectedNotFired"/>, which
    /// <c>ShotValidationTests</c> covers).
    /// </summary>
    public sealed class WeaponIntegrationTests
    {
        private const float Dt = NetworkTimings.ServerTickInterval;
        private static readonly PlayerMotorSettings Settings = PlayerMotorSettings.Default;

        private static WeaponSettings Rifle() => WeaponSettings.TestRifle;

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
            s.ReloadEmptyTicks = 54;
            return s;
        }

        /// <summary>One player's simulation, as the server (or the owner) runs it: motor + weapon, loadout applied.</summary>
        private struct Player
        {
            public MotorState State;
            public WeaponLoadout Loadout;

            public WeaponStepResult Step(in PlayerInput input, IMotorBody body, bool received = true)
            {
                var before = State;
                State = PlayerMotorSimulation.Step(State, input, Dt, Settings, body, Vector3.zero, Loadout, received,
                    out var result);
                Loadout.Apply(result, before.Weapon);
                return result;
            }
        }

        private static Player Armed(int rifleMagazine = 30, int rifleReserve = 90, int pistolReserve = 36)
        {
            var player = new Player { State = PlayerMotorSimulation.Spawn(new Vector3(2f, 0f, -3f), 0f, Settings) };
            player.State.Grounded = true;
            player.Loadout.Set(0, WeaponSlotLoadout.Of(Rifle(), rifleMagazine, rifleReserve, ammoKey: 0, weaponIndex: 3));
            player.Loadout.Set(2, WeaponSlotLoadout.Of(Pistol(), 12, pistolReserve, ammoKey: 1, weaponIndex: 0));
            player.State.Armed = true;
            player.State.Weapon = WeaponState.Spawn(WeaponSlot.Primary, Rifle(), rifleMagazine);
            return player;
        }

        /// <summary>Every round the player holds: the active magazine (the state's), holstered magazines, reserves.</summary>
        private static int Total(in Player player)
        {
            var total = 0;
            for (var slot = 0; slot < 4; slot++)
            {
                if (!player.Loadout.Has(slot))
                {
                    continue;
                }

                var entry = player.Loadout.Get(slot);
                total += (slot == player.State.Weapon.Slot ? player.State.Weapon.Magazine : entry.Magazine) + entry.Reserve;
            }

            return total; // rifle and pistol load different ammo: no shared reserve counted twice
        }

        private static PlayerInput Input(PlayerButtons buttons = PlayerButtons.None, Vector2 move = default,
            byte slot = 0, FireMode mode = FireMode.Auto, byte trigger = 0, byte reload = 0) => new PlayerInput
        {
            Move = move,
            Buttons = buttons,
            RequestedPosture = Posture.Stand,
            Weapon = new WeaponInput
            {
                RequestedSlot = slot, RequestedFireMode = mode, TriggerSeq = (byte)(trigger & 3),
                ReloadSeq = (byte)(reload & 3),
            }.Pack(),
        };

        [Test]
        public void CombinedStep_RunsTheWeaponAfterTheMotor_AndCarriesItThrough()
        {
            var player = Armed();
            var result = player.Step(Input(PlayerButtons.Trigger), FlatGround.Instance);
            Assert.That(result.Fired, Is.True, "a held trigger at rest fires at once (credit 1800)");
            Assert.That(player.State.Armed, Is.True);
            Assert.That(player.State.Weapon.Magazine, Is.EqualTo(29));

            // The motor part is the plain step's.
            var plain = PlayerMotorSimulation.Spawn(new Vector3(2f, 0f, -3f), 0f, Settings);
            plain.Grounded = true;
            var walk = Input(PlayerButtons.Aim, Vector2.up);
            var armed = Armed();
            armed.Step(walk, FlatGround.Instance);
            var motorOnly = PlayerMotorSimulation.Step(plain, walk, Dt, Settings, FlatGround.Instance);
            Assert.That(armed.State.Position, Is.EqualTo(motorOnly.Position).Using(PlayerMotorSimulationTests.BitwiseVector3.Comparer));

            // Unarmed: nothing happens to the weapon fields.
            var unarmed = new Player { State = plain };
            var none = unarmed.Step(Input(PlayerButtons.Trigger, trigger: 1), FlatGround.Instance);
            Assert.That(none.Fired, Is.False);
            Assert.That(unarmed.State.Armed, Is.False);
            Assert.That(unarmed.State.Weapon, Is.EqualTo(default(WeaponState)));
        }

        [Test]
        public void HeldTrigger_ReleasesSprint_SoSprintingNeverFires()
        {
            var player = Armed();
            var run = Input(PlayerButtons.Sprint, Vector2.up);
            player.Step(run, FlatGround.Instance);
            Assert.That(player.State.Sprinting, Is.True);

            var shoot = Input(PlayerButtons.Sprint | PlayerButtons.Trigger, Vector2.up);
            var sanitized = PlayerMotorSimulation.Sanitize(shoot, player.State, Settings);
            Assert.That(sanitized.Has(PlayerButtons.Sprint), Is.False, "Sanitize: Sprint counts as released");
            var result = player.Step(shoot, FlatGround.Instance);
            Assert.That(player.State.Sprinting, Is.False);
            Assert.That(result.Fired, Is.True);
        }

        [Test]
        public void FallbackTick_AndVaultTick_FreezeTheWeapon()
        {
            var player = Armed();
            player.Step(Input(PlayerButtons.Trigger), FlatGround.Instance);
            var before = player.State.Weapon;
            for (var i = 0; i < 10; i++)
            {
                var result = player.Step(Input(PlayerButtons.Trigger, trigger: 2, reload: 1, slot: 2), FlatGround.Instance,
                    received: false);
                Assert.That(result.Fired || result.ReloadStarted || result.Holstered, Is.False, "fallback tick");
                Assert.That(player.State.Weapon, Is.EqualTo(before), "frozen on a fallback tick");
            }

            // A vault tick: the step does not run (the facing is locked to the vault).
            var vaulting = Armed();
            vaulting.State.VaultTicksLeft = 5;
            vaulting.State.VaultStart = vaulting.State.Position;
            vaulting.State.VaultEnd = vaulting.State.Position + new Vector3(0f, 0f, 1.5f);
            vaulting.State.VaultArcHeight = 1.1f;
            vaulting.State.VaultRise = 0.3f;
            var weaponBefore = vaulting.State.Weapon;
            var vaultResult = vaulting.Step(Input(PlayerButtons.Trigger), new FakeCeilingBody());
            Assert.That(vaultResult.Fired, Is.False);
            Assert.That(vaulting.State.Weapon, Is.EqualTo(weaponBefore));
        }

        // ---------------------------------------------------------------- cheat cases (the server's own step)

        [Test]
        public void Cheat_NoAmmo_NeverFires()
        {
            var player = Armed(rifleMagazine: 0, rifleReserve: 0, pistolReserve: 0);
            player.Loadout.Set(2, default); // only the empty rifle
            byte trigger = 0;
            for (var tick = 0; tick < 600; tick++)
            {
                trigger = WeaponInput.NextSeq(trigger); // a press every tick, every mode, trigger held
                var mode = (FireMode)(tick % 3);
                var result = player.Step(Input(PlayerButtons.Trigger, mode: mode, trigger: trigger, reload: (byte)tick),
                    FlatGround.Instance);
                Assert.That(result.Fired, Is.False, $"tick {tick}");
            }

            Assert.That(player.State.Weapon.Magazine, Is.Zero);
        }

        [Test]
        public void Cheat_FasterThanTheRate_NeverExceedsTheRpm()
        {
            // A modified client: trigger held and a new press on every tick, the mode flipped every few ticks. The
            // server's step still fires at most RPM shots a minute (credit accumulator) and at most one shot a tick.
            var player = Armed(rifleMagazine: 30, rifleReserve: 100000);
            int shots = 0, reloads = 0;
            byte trigger = 0, reload = 0;
            for (var tick = 0; tick < 30 * 60; tick++)
            {
                trigger = WeaponInput.NextSeq(trigger);
                if (player.State.Weapon.Magazine == 0)
                {
                    reload = WeaponInput.NextSeq(reload);
                }

                var mode = (FireMode)(tick / 7 % 3);
                var result = player.Step(Input(PlayerButtons.Trigger, mode: mode, trigger: trigger, reload: reload),
                    FlatGround.Instance);
                shots += result.Fired ? 1 : 0;
                reloads += result.ReloadStarted ? 1 : 0;
            }

            var rifle = Rifle();
            var fastest = Math.Max(rifle.Rpm, Math.Max(rifle.SemiRpm, rifle.BurstRpm));
            TestContext.WriteLine($"shots {shots}, reloads {reloads} (fastest mode {fastest} RPM)");
            Assert.That(shots, Is.LessThanOrEqualTo(fastest + 1));
            Assert.That(shots, Is.GreaterThan(100), "it did fire");
            Assert.That(reloads, Is.GreaterThan(0));
        }

        [Test]
        public void Cheat_DuringReload_NeverFires_AndTheReloadIsNotSkipped()
        {
            var player = Armed(rifleMagazine: 10, rifleReserve: 90);
            var result = player.Step(Input(reload: 1), FlatGround.Instance);
            Assert.That(result.ReloadStarted, Is.True);
            byte trigger = 0;
            var ticks = 0;
            while (player.State.Weapon.Phase == WeaponPhase.Reloading)
            {
                trigger = WeaponInput.NextSeq(trigger);
                var mode = (FireMode)(ticks % 3);
                result = player.Step(Input(PlayerButtons.Trigger, mode: mode, trigger: trigger, reload: 1), FlatGround.Instance);
                if (player.State.Weapon.Phase == WeaponPhase.Reloading)
                {
                    Assert.That(result.Fired, Is.False, $"reload tick {ticks}");
                }

                Assert.That(ticks++, Is.LessThan(200));
            }

            Assert.That(ticks, Is.GreaterThanOrEqualTo(Rifle().ReloadTacticalTicks - 1), "the reload took its time");
            Assert.That(Total(player) - player.Loadout.Get(2).Magazine - player.Loadout.Get(2).Reserve, Is.InRange(99, 100),
                "no ammo created");
        }

        [Test]
        public void Cheat_FallbackTicks_NeverFire_InAnyMode()
        {
            foreach (var mode in new[] { LostInputFallback.Repeat, LostInputFallback.Stand, LostInputFallback.Hold })
            {
                var player = Armed();
                var last = Input(PlayerButtons.Trigger, trigger: 1);
                player.Step(last, FlatGround.Instance);
                for (var missed = 1; missed <= 30; missed++)
                {
                    if (PlayerMotorSimulation.HoldsState(mode, missed, Settings))
                    {
                        continue;
                    }

                    var fallback = PlayerMotorSimulation.FallbackInput(last, player.State, mode, missed, Settings);
                    Assert.That(fallback.Has(PlayerButtons.Trigger), Is.False, $"{mode}: the trigger is never repeated");
                    var result = player.Step(fallback, FlatGround.Instance, received: false);
                    Assert.That(result.Fired, Is.False, $"{mode} missed {missed}");
                }
            }
        }

        // ---------------------------------------------------------------- determinism and replays

        [Test]
        public void SameInputs_GiveBitIdenticalStates_IncludingTheWeapon_ThroughTheReconcile()
        {
            // Server (a) and owner (b, reset to the reconcile's decoded state every tick, its loadout kept as its own
            // last-known copy) over 3000 ticks of random movement and weapon input: sprays, taps, bursts, reloads,
            // switches between rifle and pistol and mode changes. Every field equal bit for bit, and the reconcile sizes
            // stay within the R1 gate (36 B idle and at most 41 B on the ground).
            var a = Armed(rifleReserve: 400, pistolReserve: 200);
            var b = a;
            var random = new System.Random(4321);
            var body = new FakeCeilingBody { IsUnderCeiling = _ => false };
            var bodyB = new FakeCeilingBody { IsUnderCeiling = _ => false };
            byte trigger = 0, reload = 0, slot = 0;
            var mode = FireMode.Auto;
            int shots = 0, reloads = 0, switches = 0, modeChanges = 0, timerBlocks = 0, maxGround = 0, minArmed = int.MaxValue;
            var held = false;
            for (var tick = 0; tick < 3000; tick++)
            {
                if (random.Next(0, 12) == 0) held = !held;
                if (random.Next(0, 8) == 0) trigger = WeaponInput.NextSeq(trigger);
                if (random.Next(0, 90) == 0) reload = WeaponInput.NextSeq(reload);
                if (random.Next(0, 200) == 0) slot = (byte)(slot == 0 ? 2 : 0);
                if (random.Next(0, 150) == 0) mode = (FireMode)random.Next(0, 3);
                var buttons = (PlayerButtons)random.Next(0, 0x10000) & ~PlayerButtons.Trigger;
                if (held) buttons |= PlayerButtons.Trigger;
                if (random.Next(0, 20) != 0) buttons &= ~PlayerButtons.Jump;
                var input = new PlayerInput
                {
                    Move = new Vector2((float)random.NextDouble() * 2f - 1f, (float)random.NextDouble() * 2f - 1f),
                    Yaw = (float)random.NextDouble() * 360f,
                    Pitch = (float)random.NextDouble() * 120f - 60f,
                    Buttons = buttons,
                    RequestedPosture = (Posture)random.Next(0, 3),
                    Weapon = new WeaponInput
                    {
                        RequestedSlot = slot, RequestedFireMode = mode, TriggerSeq = trigger, ReloadSeq = reload,
                    }.Pack(),
                };

                var ra = a.Step(input, body);
                b.State = MotorStateCodecTests.RoundTrip(b.State);
                var rb = b.Step(input, bodyB);
                PlayerMotorSimulationTests.AssertBitIdentical(b.State, a.State, $"tick {tick}");
                Assert.That(rb, Is.EqualTo(ra), $"tick {tick}: step result");
                Assert.That(b.Loadout.GetAmmo(), Is.EqualTo(a.Loadout.GetAmmo()), $"tick {tick}: loadout");
                MotorStateCodecTests.AssertBitwise(MotorStateCodecTests.RoundTrip(a.State), a.State, $"tick {tick}: reconcile");

                shots += ra.Fired ? 1 : 0;
                reloads += ra.ReloadStarted ? 1 : 0;
                switches += ra.Equipped ? 1 : 0;
                modeChanges += ra.ModeChanged ? 1 : 0;
                var size = MotorStateCodec.Size(a.State);
                if (!a.State.Weapon.TimersAtRest) timerBlocks++;
                if (a.State.Grounded && a.State.VaultTicksLeft == 0 && Bits(a.State.VerticalVelocity) == 0u)
                {
                    maxGround = Math.Max(maxGround, size);
                }

                minArmed = Math.Min(minArmed, size);
            }

            TestContext.WriteLine($"shots {shots} reloads {reloads} switches {switches} modes {modeChanges} timer blocks {timerBlocks} max ground {maxGround} B min {minArmed} B");
            Assert.That(shots, Is.GreaterThan(150));
            Assert.That(reloads, Is.GreaterThan(3));
            Assert.That(switches, Is.GreaterThan(3));
            Assert.That(modeChanges, Is.GreaterThan(3));
            Assert.That(maxGround, Is.EqualTo(41), "at most 41 B on the ground");
            Assert.That(minArmed, Is.EqualTo(36), "36 B idle on the ground");
        }

        private static uint Bits(float f) => MotorStateCodec.Bits(f);

        /// <summary>
        /// Nine seconds of scripted input: an auto spray, a reload press on a tick without the trigger, a switch to the pistol
        /// and two taps, back to the rifle, Semi, three taps, a held trigger in Burst.
        /// </summary>
        private static List<PlayerInput> Script(out int presses)
        {
            var inputs = new List<PlayerInput>();
            byte trigger = 0, reload = 0, slot = 0;
            var mode = FireMode.Auto;
            presses = 0;
            for (var tick = 0; tick < 270; tick++)
            {
                var buttons = PlayerButtons.Aim;
                if (tick < 20) buttons |= PlayerButtons.Trigger; // spray
                if (tick == 25) reload = WeaponInput.NextSeq(reload);
                if (tick == 100) slot = 2; // holster 18 + equip 24 ticks: ready at 143
                if (tick == 150 || tick == 165)
                {
                    trigger = WeaponInput.NextSeq(trigger); // pistol taps (held for one tick)
                    buttons |= PlayerButtons.Trigger;
                    presses++;
                }

                if (tick == 175) slot = 0; // ready at 218; the Semi request applies once it is
                if (tick == 200) mode = FireMode.Semi;
                if (tick == 230 || tick == 240 || tick == 250)
                {
                    trigger = WeaponInput.NextSeq(trigger);
                    buttons |= PlayerButtons.Trigger;
                    presses++;
                }

                inputs.Add(new PlayerInput
                {
                    Move = new Vector2(0.3f, 0.6f), Yaw = 15f, Pitch = 3f, Buttons = buttons, RequestedPosture = Posture.Stand,
                    Weapon = new WeaponInput
                    {
                        RequestedSlot = slot, RequestedFireMode = mode, TriggerSeq = trigger, ReloadSeq = reload,
                    }.Pack(),
                });
            }

            return inputs;
        }

        [Test]
        public void ReplayMatrix_RepeatHoldStand_LostAndLate_WithWeaponState()
        {
            // For every fallback mode, lost and late, and a gap on a spray tick, the reload press, the switch and each
            // tap: the server never fires on a fallback tick, no press is lost or doubled (the counters are absolute),
            // no ammo is created, and the owner's replay from any reconciled server tick (state through the codec,
            // loadout as the server holds it, which the WeaponInventory messages keep in step) ends exactly on the
            // server's state.
            var inputs = Script(out var presses);
            var owner = Armed();
            int ownerShots = 0;
            foreach (var input in inputs)
            {
                ownerShots += owner.Step(input, FlatGround.Instance).Fired ? 1 : 0;
            }

            var ownerTotal = Total(owner);
            var startTotal = Total(Armed());
            Assert.That(startTotal - ownerTotal, Is.EqualTo(ownerShots), "the owner spent one round a shot");

            foreach (var mode in new[] { LostInputFallback.Repeat, LostInputFallback.Hold, LostInputFallback.Stand })
            foreach (var late in new[] { false, true })
            foreach (var gapAt in new[] { 10, 25, 100, 150, 165, 230 })
            {
                var at = $"{mode} {(late ? "late" : "lost")} gap at {gapAt}";
                var server = Armed();
                var states = new List<Player>(); // after each received input
                int serverShots = 0, semiShots = 0;
                for (var i = 0; i < inputs.Count; i++)
                {
                    if (i == gapAt)
                    {
                        for (var missed = 1; missed <= 2; missed++)
                        {
                            if (PlayerMotorSimulation.HoldsState(mode, missed, Settings))
                            {
                                continue;
                            }

                            var fallback = PlayerMotorSimulation.FallbackInput(inputs[i - 1], server.State, mode, missed, Settings);
                            Assert.That(server.Step(fallback, FlatGround.Instance, received: false).Fired, Is.False,
                                $"{at}: no shot on a fallback tick");
                        }

                        if (!late)
                        {
                            states.Add(default); // never simulated
                            continue;
                        }
                    }

                    var result = server.Step(inputs[i], FlatGround.Instance);
                    serverShots += result.Fired ? 1 : 0;
                    semiShots += result.Fired && i >= 140 ? 1 : 0;
                    states.Add(server);
                }

                Assert.That(semiShots, Is.EqualTo(presses), $"{at}: every tap fired once (never lost, never doubled)");
                Assert.That(serverShots, Is.InRange(ownerShots - 1, ownerShots), $"{at}: at most the lost spray tick's shot");
                Assert.That(server.State.Weapon.SeenReloadSeq, Is.EqualTo(owner.State.Weapon.SeenReloadSeq), $"{at}: the reload press");
                Assert.That(server.State.Weapon.Slot, Is.EqualTo(owner.State.Weapon.Slot), $"{at}");
                Assert.That(server.State.Weapon.Mode, Is.EqualTo(owner.State.Weapon.Mode), $"{at}");
                var serverTotal = Total(server);
                Assert.That(startTotal - serverTotal, Is.EqualTo(serverShots), $"{at}: no ammo created or lost");

                // Replays from reconciled server ticks after the gap reproduce the server's present exactly.
                foreach (var reconciled in new[] { gapAt + 1, gapAt + 7, inputs.Count - 30 })
                {
                    if (reconciled >= inputs.Count || reconciled <= gapAt)
                    {
                        continue;
                    }

                    var replay = states[reconciled];
                    replay.State = MotorStateCodecTests.RoundTrip(replay.State);
                    for (var i = reconciled + 1; i < inputs.Count; i++)
                    {
                        replay.Step(inputs[i], FlatGround.Instance);
                    }

                    PlayerMotorSimulationTests.AssertBitIdentical(replay.State, server.State, $"{at}: replay from {reconciled}");
                    Assert.That(replay.Loadout.GetAmmo(), Is.EqualTo(server.Loadout.GetAmmo()), $"{at}: loadout after the replay");
                }
            }
        }

        [Test]
        public void OwnersPrediction_EqualsTheServer_ThroughTheReconcilePath_WhenNoInputIsLost()
        {
            // The R1 gate in miniature (review DT4), along the motor's real path: the owner predicts each tick; the server
            // runs each input 3 ticks later and sends a WeaponInventory message after a reload or holster (arriving 2 ticks
            // after that). On each tick the reconcile of tick t - 3 arrives: its state goes through the codec, is compared
            // field by field with the owner's prediction of that tick (WeaponPredictionStats), resets the owner, whose
            // server-owned values are restored by OwnerLoadoutHistory, and the owner replays its inputs to the present.
            // With every input received: zero weapon-field mismatches, zero inventory corrections, and the owner ends bit
            // for bit on the server's state and values.
            const int serverDelay = 3, messageDelay = 2;
            var inputs = Script(out _);
            var server = Armed();
            var serverStates = new List<MotorState>();
            var messages = new List<(uint Tick, byte Slot, byte Magazine, int Reserve, bool Holstered)>();
            for (var i = 0; i < inputs.Count; i++)
            {
                var before = server.State.Weapon;
                var result = server.Step(inputs[i], FlatGround.Instance);
                if (result.RoundsLoaded > 0 || result.Holstered)
                {
                    var changed = result.Holstered ? result.HolsteredSlot : before.Slot;
                    var entry = server.Loadout.Get(changed);
                    messages.Add(((uint)(i + 1), changed, entry.Magazine, entry.Reserve, result.Holstered));
                }

                serverStates.Add(server.State);
            }

            Assert.That(messages.Count, Is.GreaterThanOrEqualTo(3), "reloads and holsters in the script");
            var owner = Armed();
            var history = new OwnerLoadoutHistory();
            history.Reset(owner.Loadout);
            var predicted = new List<MotorState>();
            var stats = new WeaponPredictionStats();
            int corrections = 0, delivered = 0;
            for (var t = 0; t < inputs.Count; t++)
            {
                // Arrivals before this tick's prediction (input index i is FishNet tick i + 1; tick 0 is never used).
                while (delivered < messages.Count && messages[delivered].Tick - 1 + serverDelay + messageDelay <= t)
                {
                    var m = messages[delivered++];
                    corrections += history.OnInventory(m.Tick, m.Slot, m.Magazine, m.Reserve, m.Holstered) ? 1 : 0;
                }

                var r = t - serverDelay;
                if (r >= 0)
                {
                    var reconciled = MotorStateCodecTests.RoundTrip(serverStates[r]);
                    stats.Compare(predicted[r].Armed, predicted[r].Weapon, reconciled.Armed, reconciled.Weapon);
                    owner.State = reconciled;
                    history.Restore((uint)(r + 1), ref owner.Loadout);
                    for (var i = r + 1; i < t; i++)
                    {
                        owner.Step(inputs[i], FlatGround.Instance);
                        history.AfterStep((uint)(i + 1), ref owner.State.Weapon, ref owner.Loadout);
                        predicted[i] = owner.State;
                    }
                }

                owner.Step(inputs[t], FlatGround.Instance);
                history.AfterStep((uint)(t + 1), ref owner.State.Weapon, ref owner.Loadout);
                predicted.Add(owner.State);
            }

            Assert.That(stats.Compared, Is.EqualTo(inputs.Count - serverDelay));
            Assert.That(stats.FieldMismatches, Is.Zero, stats.Describe());
            Assert.That(corrections, Is.Zero, "every WeaponInventory message matched the owner's prediction of its tick");
            PlayerMotorSimulationTests.AssertBitIdentical(owner.State, server.State, "the owner's present");
            Assert.That(owner.Loadout.GetAmmo(), Is.EqualTo(server.Loadout.GetAmmo()));

            // The counter itself: field counts and their description.
            var off = owner.State.Weapon;
            off.Magazine++;
            off.Credit = 7;
            stats.Compare(true, off, true, server.State.Weapon);
            Assert.That(stats.Mismatched, Is.EqualTo(1));
            Assert.That(stats.Describe(), Is.EqualTo("magazine 1, credit 1"));
        }

        // ---------------------------------------------------------------- input, loadout, fire request

        [Test]
        public void Sampler_PressCounters_NeverWrap_AndThePackedByteCarriesThem()
        {
            byte seq = 0;
            for (var i = 0; i < 10; i++)
            {
                seq = PlayerInputSampler.Press(seq, 0);
            }

            Assert.That(WeaponInput.Pending(0, seq), Is.EqualTo(3), "at most 3 presses wait");
            Assert.That(PlayerInputSampler.Press(seq, 1), Is.EqualTo(0), "one consumed: one more may wait");

            var input = new PlayerInput
            {
                Buttons = PlayerButtons.Trigger,
                Weapon = new WeaponInput { RequestedSlot = 3, RequestedFireMode = FireMode.Burst, TriggerSeq = 2, ReloadSeq = 1 }.Pack(),
            };
            var weapon = input.WeaponInput;
            Assert.That(weapon.Trigger, Is.True);
            Assert.That(weapon.RequestedSlot, Is.EqualTo(3));
            Assert.That(weapon.RequestedFireMode, Is.EqualTo(FireMode.Burst));
            Assert.That(weapon.TriggerSeq, Is.EqualTo(2));
            Assert.That(weapon.ReloadSeq, Is.EqualTo(1));
            Assert.That(PlayerMotorSimulation.KnownButtons & PlayerButtons.Trigger, Is.EqualTo(PlayerButtons.Trigger));
            Assert.That((int)PlayerButtons.Trigger, Is.EqualTo(4), "the old Fire bit");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Recoil_OwnerAimAndServerSnapshot_UseTheSameOffset_ThroughASpray(bool aiming)
        {
            // ADR 005 W5 cross-test (review finding on round 2): the owner's shot look (WeaponFireSender.Fire through
            // ShotRecoil) and the server's (ShooterSnapshot.FromStep, what the direction check measures against) come from
            // one helper fed the state after the step, the loadout after Apply and the step result. Pinned to the spray
            // index each shot was fired at (0, 1, 2, ... while the trigger is held), not the state's incremented one.
            var player = Armed(rifleMagazine: 30, rifleReserve: 0);
            var buttons = PlayerButtons.Trigger | (aiming ? PlayerButtons.Aim : PlayerButtons.None);
            var shots = 0;
            var nonZero = 0;
            for (uint tick = 1; tick <= 120 && player.State.Weapon.Magazine > 0; tick++)
            {
                var input = Input(buttons);
                input.Yaw = 30f;
                input.Pitch = -5f;
                var result = player.Step(input, FlatGround.Instance);
                var owner = ShotRecoil.ShotLook(player.State, player.Loadout, result);
                var snapshot = ShooterSnapshot.FromStep(tick, tick + 100u, player.State, player.Loadout, result);
                Assert.That(snapshot.Fire, Is.EqualTo(result.Fired), $"tick {tick}");
                if (!result.Fired)
                {
                    Assert.That(snapshot.RecoilPitchMillideg | snapshot.RecoilYawMillideg, Is.Zero);
                    continue;
                }

                Assert.That(player.State.Aiming, Is.EqualTo(aiming));
                Assert.That(snapshot.SprayIndex, Is.EqualTo(shots), $"shot {shots}: the index it was fired at");
                RecoilModel.Offset(Rifle(), shots, aiming, out var pitch, out var yaw);
                Assert.That(snapshot.RecoilPitchMillideg, Is.EqualTo(pitch), $"shot {shots}");
                Assert.That(snapshot.RecoilYawMillideg, Is.EqualTo(yaw), $"shot {shots}");
                Assert.That(owner, Is.EqualTo(snapshot.ShotLook), $"shot {shots}: owner and server, bit for bit");
                Assert.That(owner, Is.EqualTo(AimMath.ShotLook(player.State.Yaw, player.State.Pitch, pitch, yaw)));
                Assert.That(snapshot.Kind, Is.EqualTo(ShotKind.Bullet));
                Assert.That(snapshot.WeaponIndex, Is.EqualTo(3));
                Assert.That(snapshot.AmmoKey, Is.EqualTo(0));
                Assert.That(snapshot.Aiming, Is.EqualTo(aiming));
                if ((pitch | yaw) != 0)
                {
                    nonZero++;
                }

                shots++;
            }

            Assert.That(shots, Is.GreaterThanOrEqualTo(10), "a spray");
            Assert.That(nonZero, Is.EqualTo(shots - 1), "every shot after the first carries a kick");

            // A swing or an idle step has no offset: the plain look.
            var idle = default(WeaponStepResult);
            ShotRecoil.Offset(player.State, player.Loadout, idle, out var idlePitch, out var idleYaw);
            Assert.That(idlePitch | idleYaw, Is.Zero);
        }

        [Test]
        public void Loadout_SharesReserveByAmmo_AndSnapshotsRoundTrip()
        {
            var loadout = new WeaponLoadout();
            loadout.Set(0, WeaponSlotLoadout.Of(Rifle(), 30, 90, ammoKey: 4));
            loadout.Set(1, WeaponSlotLoadout.Of(Rifle(), 20, 90, ammoKey: 4));
            loadout.Set(2, WeaponSlotLoadout.Of(Pistol(), 12, 24, ammoKey: 1));
            loadout.SetReserve(0, 60);
            Assert.That(loadout.Get(1).Reserve, Is.EqualTo(60), "same ammo, same reserve");
            Assert.That(loadout.Get(2).Reserve, Is.EqualTo(24));

            var snapshot = loadout.GetAmmo();
            loadout.SetReserve(2, 0);
            var entry = loadout.Get(1);
            entry.Magazine = 3;
            loadout.Set(1, entry);
            Assert.That(loadout.GetAmmo(), Is.Not.EqualTo(snapshot));
            loadout.SetAmmo(snapshot);
            Assert.That(loadout.GetAmmo(), Is.EqualTo(snapshot));
            Assert.That(loadout.Get(1).Magazine, Is.EqualTo(20));
            Assert.That(loadout.CycleSlot(0, 1), Is.EqualTo(1));
            Assert.That(loadout.CycleSlot(2, 1), Is.EqualTo(0), "the empty melee slot is skipped");
            Assert.That(loadout.CycleSlot(0, -1), Is.EqualTo(2));
        }

        [Test]
        public void StarterKit_BuildsAFullReadyLoadout_TheSameEveryTime()
        {
            // Server and owner each build the spawn loadout from their own kit asset (FishNetPredictedMotor.OnStartNetwork);
            // that the two builds hold the same kit is what the kit hash in the [Defs] line shows (review DT2,
            // WeaponDefinitionTests.StarterKitHash_*). This pins what one build produces: deterministic, full, ready.
            var catalog = AssetDatabase.LoadAssetAtPath<WeaponCatalog>(Game.DevTools.Editor.StarterWeaponsGenerator.CatalogPath);
            Assert.That(catalog, Is.Not.Null);
            Assert.That(catalog.StarterKit.TryBuild(catalog, out var loadout, out var weapon), Is.True);
            Assert.That(catalog.StarterKit.TryBuild(catalog, out var again, out var weaponAgain), Is.True);
            Assert.That(again.GetAmmo(), Is.EqualTo(loadout.GetAmmo()));
            Assert.That(weaponAgain, Is.EqualTo(weapon));
            Assert.That(weapon.Slot, Is.EqualTo((byte)catalog.StarterKit.StartSlot));
            Assert.That(weapon.Phase, Is.EqualTo(WeaponPhase.Ready));
            Assert.That(weapon.TimersAtRest, Is.True, "spawned at rest: 36 B on the ground");
            for (var slot = 0; slot < 4; slot++)
            {
                if (!loadout.Has(slot))
                {
                    continue;
                }

                var entry = loadout.Get(slot);
                Assert.That(entry.Magazine, Is.EqualTo(entry.Settings.MagazineSize), $"slot {slot}: full magazine");
                Assert.That(entry.WeaponIndex, Is.GreaterThanOrEqualTo(0), $"slot {slot}");
                Assert.That(entry.Settings.IsMelee ? entry.AmmoKey : 0, Is.LessThanOrEqualTo(0));
            }

            Assert.That(weapon.Magazine, Is.EqualTo(loadout.Get(weapon.Slot).Magazine));
        }

        private struct Bytes : IStateByteWriter, IStateByteReader
        {
            public byte[] Data;
            public int Count;
            public int Position;
            public void WriteByte(byte value) => Data[Count++] = value;
            public int Remaining => Count - Position;
            public byte ReadByte() => Data[Position++];
        }

        /// <summary>The angle in double precision (atan2 of cross and dot): <c>Vector3.Angle</c>'s float acos cannot resolve 0.01 degrees.</summary>
        private static float AngleDegrees(Vector3 a, Vector3 b)
        {
            double ax = a.x, ay = a.y, az = a.z, bx = b.x, by = b.y, bz = b.z;
            var cx = ay * bz - az * by;
            var cy = az * bx - ax * bz;
            var cz = ax * by - ay * bx;
            var cross = Math.Sqrt(cx * cx + cy * cy + cz * cz);
            return (float)(Math.Atan2(cross, ax * bx + ay * by + az * bz) * 180.0 / Math.PI);
        }

        [Test]
        public void FireRequestCodec_Is12Bytes_Lossless_ExceptTheQuantizedDirectionAndAlpha()
        {
            var random = new System.Random(77);
            var worst = 0f;
            for (var i = 0; i < 20000; i++)
            {
                var direction = new Vector3((float)random.NextDouble() * 2f - 1f, (float)random.NextDouble() * 2f - 1f,
                    (float)random.NextDouble() * 2f - 1f);
                if (direction.sqrMagnitude < 1e-6f) continue;
                FireRequestCodec.EncodeDirection(direction, out var u, out var v);
                worst = Mathf.Max(worst, AngleDegrees(direction, FireRequestCodec.DecodeDirection(u, v)));
            }

            TestContext.WriteLine($"octahedral worst error {worst * 1000f:0.0} millidegrees");
            Assert.That(worst, Is.LessThan(0.01f), "degrees");
            foreach (var axis in new[] { Vector3.up, Vector3.down, Vector3.left, Vector3.right, Vector3.forward, Vector3.back })
            {
                FireRequestCodec.EncodeDirection(axis, out var u, out var v);
                Assert.That(AngleDegrees(axis, FireRequestCodec.DecodeDirection(u, v)), Is.LessThan(0.01f), axis.ToString());
            }

            var request = new FireRequest
            {
                Direction = new Vector3(0.3f, -0.2f, 0.93f).normalized, InputTick = 123456789u, Tick = 123456700u,
                Alpha = 0.37f, Kind = ShotKind.Pellets,
            };
            var bytes = new Bytes { Data = new byte[32] };
            FireRequestCodec.Write(ref bytes, FireRequestCodec.Pack(request));
            Assert.That(bytes.Count, Is.EqualTo(FireRequestCodec.Bytes).And.EqualTo(12));
            Assert.That(FireRequestCodec.Read(ref bytes, out var wire), Is.True);
            var back = FireRequestCodec.Unpack(wire, arrivalTick: 123456795u);
            var quantized = FireRequestCodec.Quantize(request);
            Assert.That(back.InputTick, Is.EqualTo(request.InputTick));
            Assert.That(back.Tick, Is.EqualTo(request.Tick), "view tick unwrapped against the arrival tick");
            Assert.That(back.Kind, Is.EqualTo(ShotKind.Pellets));
            Assert.That(back.Alpha, Is.EqualTo(quantized.Alpha), "the client fires with what the server sees");
            Assert.That(back.Direction, Is.EqualTo(quantized.Direction).Using(PlayerMotorSimulationTests.BitwiseVector3.Comparer));
            Assert.That(quantized.Alpha, Is.EqualTo(95f / 256f));

            // Cut short: nothing read, the default (an invalid request).
            var shortBytes = new Bytes { Data = new byte[32], Count = 11 };
            Assert.That(FireRequestCodec.Read(ref shortBytes, out _), Is.False);
            Assert.That(shortBytes.Position, Is.Zero);

            // A spare bit in the kind byte: zero direction (rejected as invalid).
            wire.Kind |= 0x10;
            Assert.That(FireRequestCodec.Unpack(wire, 123456795u).Direction, Is.EqualTo(Vector3.zero));
        }

        [Test]
        public void FireRequestCodec_UnwrapsTheViewTick_NearTheArrival()
        {
            Assert.That(FireRequestCodec.UnwrapTick(0xFFFF, 0x10003u), Is.EqualTo(0xFFFFu), "across the 16-bit wrap");
            Assert.That(FireRequestCodec.UnwrapTick(5, 0x1FFFEu), Is.EqualTo(0x20005u), "a view ahead of the arrival (future)");
            Assert.That(FireRequestCodec.UnwrapTick(100, 120u), Is.EqualTo(100u));
            Assert.That(FireRequestCodec.UnwrapTick(0xFFF0, 5u), Is.EqualTo(uint.MaxValue), "before tick 0: future/invalid");
            Assert.That(FireRequestCodec.QuantizeAlpha(float.NaN), Is.Zero);
            Assert.That(FireRequestCodec.QuantizeAlpha(-1f), Is.Zero);
            Assert.That(FireRequestCodec.QuantizeAlpha(0.9999f), Is.EqualTo(255), "never 1");
        }
    }
}
