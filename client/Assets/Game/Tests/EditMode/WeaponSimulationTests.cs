using System;
using System.Collections.Generic;
using Game.Net.Combat;
using NUnit.Framework;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// <see cref="WeaponSimulation"/> (ADR 005 W1-W4, "Rules in WeaponSimulation.Step", Validation round 1): exact RPM over a
    /// minute, taps, bursts, reloads (whole and per shell, interrupted), switches, melee phases, spray recovery, the rest
    /// values of the timer block, and bit-identical replays.
    /// </summary>
    public sealed class WeaponSimulationTests
    {
        /// <summary>Drives one player's weapon: applies each step's inventory changes like the server does.</summary>
        private sealed class Harness
        {
            public WeaponState State;
            public WeaponLoadout Loadout;
            public WeaponInput Input;
            public WeaponContext Context;
            public int Tick;
            public readonly List<int> ShotTicks = new List<int>();
            public WeaponStepResult Last;

            public Harness(in WeaponSettings primary, int magazine = -1, int reserve = 300)
            {
                var mag = magazine < 0 ? primary.MagazineSize : magazine;
                Loadout.Set(0, WeaponSlotLoadout.Of(primary, mag, reserve));
                State = WeaponState.Spawn(WeaponSlot.Primary, primary, mag);
                Input.RequestedFireMode = State.Mode;
            }

            public void Press() => Input.TriggerSeq = WeaponInput.NextSeq(Input.TriggerSeq);
            public void PressReload() => Input.ReloadSeq = WeaponInput.NextSeq(Input.ReloadSeq);

            public WeaponStepResult Step()
            {
                var before = State;
                Last = WeaponSimulation.Step(ref State, Input, Loadout, Context);
                Loadout.Apply(Last, before);
                if (Last.Fired)
                {
                    ShotTicks.Add(Tick);
                }

                Tick++;
                return Last;
            }

            public void Run(int ticks)
            {
                for (var i = 0; i < ticks; i++)
                {
                    Step();
                }
            }
        }

        private static WeaponSettings Rifle(FireModeFlags modes = FireModeFlags.Semi | FireModeFlags.Burst | FireModeFlags.Auto,
            FireMode mode = FireMode.Auto, int rpm = 700)
        {
            var s = WeaponSettings.TestRifle;
            s.FireModes = modes;
            s.DefaultFireMode = mode;
            s.Rpm = rpm;
            s.SemiRpm = Math.Min(rpm, 600);
            return s;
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
            s.MagazineSize = 15;
            s.EquipTicks = 12;
            s.HolsterTicks = 9;
            return s;
        }

        private static WeaponSettings Shotgun()
        {
            var s = WeaponSettings.TestRifle;
            s.Class = WeaponClass.Shotgun;
            s.FireModes = FireModeFlags.Semi;
            s.DefaultFireMode = FireMode.Semi;
            s.Rpm = 70;
            s.SemiRpm = 70;
            s.MagazineSize = 6;
            s.PerShellReload = true;
            s.ReloadStartTicks = 12;
            s.ReloadPerRoundTicks = 17;
            s.ReloadEndTicks = 15;
            return s;
        }

        private static WeaponSettings Axe()
        {
            var s = WeaponSettings.TestRifle;
            s.Class = WeaponClass.Melee;
            s.Slot = WeaponSlot.Melee;
            s.FireModes = FireModeFlags.Semi;
            s.DefaultFireMode = FireMode.Semi;
            s.Rpm = 80;
            s.SemiRpm = 80;
            s.MagazineSize = 0;
            s.WindupTicks = 8;
            s.ActiveTicks = 5;
            s.RecoveryTicks = 11;
            s.RecoilPattern = Array.Empty<RecoilKick>();
            return s;
        }

        // ------------------------------------------------------------------ rate of fire

        [Test]
        public void HeldAuto_FiresExactlyRpmShots_InAMinute([Values(45, 70, 400, 600, 700, 900, 1200, 1800)] int rpm)
        {
            var h = new Harness(Rifle(FireModeFlags.Auto, FireMode.Auto, rpm)) { Input = { Trigger = true, RequestedFireMode = FireMode.Auto } };
            for (var tick = 0; tick < CombatUnits.TicksPerMinute; tick++)
            {
                h.State.Magazine = 255; // endless magazine: only the rate counts
                h.Step();
            }

            Assert.That(h.ShotTicks.Count, Is.EqualTo(rpm), "exactly RPM shots per 1800 ticks");
            for (var n = 0; n < h.ShotTicks.Count; n++)
            {
                Assert.That(h.ShotTicks[n], Is.EqualTo(FireTiming.ShotTick(n, rpm)), $"shot {n}");
            }
        }

        [Test]
        public void HeldAuto_At700Rpm_AlternatesTwoAndThreeTickGaps()
        {
            var h = new Harness(Rifle()) { Input = { Trigger = true } };
            h.Run(30);
            Assert.That(h.ShotTicks, Is.EqualTo(new[] { 0, 3, 6, 8, 11, 13, 16, 18, 21, 24, 26, 29 }));
            Assert.That(h.State.Magazine, Is.EqualTo(30 - 12));
        }

        [Test]
        public void SemiTap_ShorterThanATick_Fires_AndAHeldTriggerFiresOnce()
        {
            var h = new Harness(Pistol());
            h.Input.Trigger = true; // latched: the press happened during this tick
            h.Press();
            h.Step();
            Assert.That(h.ShotTicks, Is.EqualTo(new[] { 0 }));

            h.Run(60); // held, no new press
            Assert.That(h.ShotTicks, Is.EqualTo(new[] { 0 }), "semi needs a new press");
        }

        [Test]
        public void SemiTaps_OnConsecutiveTicks_BothFire_TheSecondWhenTheRateAllows()
        {
            var h = new Harness(Pistol()); // 400 RPM: 4.5 ticks per shot
            h.Input.Trigger = true;
            h.Press();
            h.Step();
            h.Press(); // a second tap on the next tick
            h.Step();
            h.Input.Trigger = false;
            h.Run(20);
            Assert.That(h.ShotTicks, Is.EqualTo(new[] { 0, FireTiming.ShotTick(1, 400) }));
            Assert.That(FireTiming.ShotTick(1, 400), Is.EqualTo(5));
        }

        [Test]
        public void SemiMode_IsCappedAtTheSemiRate()
        {
            var h = new Harness(Rifle(mode: FireMode.Semi)) { Input = { Trigger = true, RequestedFireMode = FireMode.Semi } };
            for (var tick = 0; tick < CombatUnits.TicksPerMinute; tick++)
            {
                if (h.Input.TriggerSeq == h.State.SeenTriggerSeq)
                {
                    h.Press(); // a macro pressing as fast as the weapon takes presses
                }

                h.State.Magazine = 255;
                h.Step();
            }

            Assert.That(h.ShotTicks.Count, Is.EqualTo(600), "700 RPM rifle, semi capped at 600");
        }

        [Test]
        public void Burst_FiresThreeAtTheBurstRate_ThenCoolsDown()
        {
            var h = new Harness(Rifle(mode: FireMode.Burst)) { Input = { RequestedFireMode = FireMode.Burst } };
            h.Input.Trigger = true;
            h.Press();
            h.Step();
            h.Input.Trigger = false; // the burst completes on its own
            h.Run(4);
            Assert.That(h.ShotTicks, Is.EqualTo(new[] { 0, 2, 4 }), "900 RPM burst");
            Assert.That(h.State.Stage, Is.EqualTo(0));
            Assert.That(h.State.PhaseTicks, Is.EqualTo(8), "cooldown starts with the last shot");

            h.Press(); // tick 5: waits for the cooldown
            h.Run(20);
            Assert.That(h.ShotTicks, Is.EqualTo(new[] { 0, 2, 4, 12, 14, 16 }));
        }

        [Test]
        public void HeldTrigger_BetweenSemiTaps_BanksNothing()
        {
            var h = new Harness(Rifle(mode: FireMode.Semi)) { Input = { Trigger = true, RequestedFireMode = FireMode.Semi } };
            h.Press();
            h.Run(40); // held without a new press
            h.Press();
            h.Step();
            h.Press();
            h.Run(10);
            Assert.That(h.ShotTicks, Is.EqualTo(new[] { 0, 40, 43 }), "600 RPM: 3 ticks after the tap, never sooner");
        }

        [Test]
        public void Burst_WithTheTriggerHeld_KeepsTheBurstRateAfterTheCooldown()
        {
            var h = new Harness(Rifle(mode: FireMode.Burst)) { Input = { Trigger = true, RequestedFireMode = FireMode.Burst } };
            for (var i = 0; i < 20; i++)
            {
                if (h.Input.TriggerSeq == h.State.SeenTriggerSeq)
                {
                    h.Press();
                }

                h.Step();
            }

            Assert.That(h.ShotTicks, Is.EqualTo(new[] { 0, 2, 4, 12, 14, 16 }));
        }

        [Test]
        public void Burst_StopsWhenTheMagazineRunsOut_WithoutADryFire()
        {
            var h = new Harness(Rifle(mode: FireMode.Burst), magazine: 2) { Input = { RequestedFireMode = FireMode.Burst } };
            h.Press();
            var dry = 0;
            for (var i = 0; i < 6; i++)
            {
                dry += h.Step().DryFire ? 1 : 0;
            }

            Assert.That(h.ShotTicks, Is.EqualTo(new[] { 0, 2 }));
            Assert.That(dry, Is.EqualTo(0));
            Assert.That(h.State.Stage, Is.EqualTo(0));
        }

        [Test]
        public void EmptyMagazine_DryFiresOncePerPress_AndNeverReloadsByItself()
        {
            var h = new Harness(Rifle(), magazine: 0) { Input = { Trigger = true } };
            h.Press();
            Assert.That(h.Step().DryFire, Is.True);
            for (var i = 0; i < 30; i++)
            {
                Assert.That(h.Step().DryFire, Is.False, "holding the trigger is not a new press");
            }

            Assert.That(h.ShotTicks, Is.Empty);
            Assert.That(h.State.Phase, Is.EqualTo(WeaponPhase.Ready), "no automatic reload");
            Assert.That(h.State.Credit, Is.EqualTo(1800), "a blocked weapon banks nothing");
            h.Press();
            Assert.That(h.Step().DryFire, Is.True);
        }

        [Test]
        public void FireMode_FollowsTheRequest_OnlyWhenSupported()
        {
            var h = new Harness(Rifle(FireModeFlags.Semi | FireModeFlags.Auto));
            h.Input.RequestedFireMode = FireMode.Burst; // not supported: keeps Auto
            h.Step();
            Assert.That(h.State.Mode, Is.EqualTo(FireMode.Auto));
            h.Input.RequestedFireMode = FireMode.Semi;
            Assert.That(h.Step().ModeChanged, Is.True);
            Assert.That(h.State.Mode, Is.EqualTo(FireMode.Semi));
        }

        [Test]
        public void Sprinting_DropsPresses_AndNeverFires()
        {
            var h = new Harness(Pistol()) { Context = { Sprinting = true } };
            h.Input.Trigger = true;
            h.Press();
            h.Run(10);
            Assert.That(h.ShotTicks, Is.Empty);
            h.Context.Sprinting = false;
            h.Run(10);
            Assert.That(h.ShotTicks, Is.Empty, "the press was dropped, not kept for later");
        }

        // ------------------------------------------------------------------ reload

        [Test]
        public void Reload_Tactical_TakesItsTicks_AndMovesRoundsFromTheReserve()
        {
            var h = new Harness(Rifle(), magazine: 10, reserve: 100);
            h.PressReload();
            Assert.That(h.Step().ReloadStarted, Is.True);
            Assert.That(h.State.Phase, Is.EqualTo(WeaponPhase.Reloading));
            h.Run(65);
            Assert.That(h.State.Phase, Is.EqualTo(WeaponPhase.Reloading), "66 ticks: not yet on tick 65");
            var done = h.Step(); // tick 66
            Assert.That(done.RoundsLoaded, Is.EqualTo(20));
            Assert.That(h.State.Magazine, Is.EqualTo(30));
            Assert.That(h.State.Phase, Is.EqualTo(WeaponPhase.Ready));
            Assert.That(h.Loadout.Get(0).Reserve, Is.EqualTo(80));
        }

        [Test]
        public void Reload_FromEmpty_UsesTheEmptyTime_AndAPartialReserve()
        {
            var h = new Harness(Rifle(), magazine: 0, reserve: 7);
            h.PressReload();
            h.Step();
            h.Run(83);
            Assert.That(h.State.Phase, Is.EqualTo(WeaponPhase.Reloading));
            h.Step(); // tick 84
            Assert.That(h.State.Magazine, Is.EqualTo(7));
            Assert.That(h.Loadout.Get(0).Reserve, Is.EqualTo(0));
        }

        [Test]
        public void Reload_IsIgnored_WithAFullMagazine_OrNoReserve()
        {
            var full = new Harness(Rifle());
            full.PressReload();
            Assert.That(full.Step().ReloadStarted, Is.False);
            Assert.That(full.State.SeenReloadSeq, Is.EqualTo(full.Input.ReloadSeq), "the press is used up");

            var dry = new Harness(Rifle(), magazine: 3, reserve: 0);
            dry.PressReload();
            Assert.That(dry.Step().ReloadStarted, Is.False);
        }

        [Test]
        public void TriggerPresses_DuringAWholeReload_AreDropped()
        {
            var h = new Harness(Pistol(), magazine: 2, reserve: 30);
            h.PressReload();
            h.Step();
            h.Input.Trigger = true;
            h.Press();
            h.Run(80);
            Assert.That(h.ShotTicks, Is.Empty);
            Assert.That(h.State.Magazine, Is.EqualTo(15));
        }

        [Test]
        public void ReloadInterruptedBySwitch_LoadsNothing_AndHolstersTheOldMagazine()
        {
            var h = new Harness(Rifle(), magazine: 10, reserve: 100);
            h.Loadout.Set(2, WeaponSlotLoadout.Of(Pistol(), 9, 40));
            h.PressReload();
            h.Run(10);
            h.Input.RequestedSlot = 2;
            var cancel = h.Step(); // tick 10
            Assert.That(cancel.ReloadCancelled, Is.True);
            Assert.That(h.State.Phase, Is.EqualTo(WeaponPhase.Switching));

            h.Run(17);
            var holstered = h.Step(); // tick 28: 18 holster ticks
            Assert.That(holstered.Holstered, Is.True);
            Assert.That(holstered.HolsteredSlot, Is.EqualTo(0));
            Assert.That(holstered.HolsteredMagazine, Is.EqualTo(10), "no rounds moved");
            Assert.That(h.Loadout.Get(0).Reserve, Is.EqualTo(100));
            Assert.That(h.State.Slot, Is.EqualTo(2));
            Assert.That(h.State.Magazine, Is.EqualTo(9), "the pistol's holstered magazine");
            Assert.That(h.State.Mode, Is.EqualTo(FireMode.Semi), "the pistol has no Auto: its default");

            h.Run(11);
            Assert.That(h.Step().Equipped, Is.True, "tick 40: 12 equip ticks");
            Assert.That(h.State.Phase, Is.EqualTo(WeaponPhase.Ready));
            Assert.That(h.Loadout.Get(0).Magazine, Is.EqualTo(10), "the rifle keeps its magazine while holstered");
        }

        [Test]
        public void PerShellReload_LoadsOneRoundPerStep_ThenEnds()
        {
            var h = new Harness(Shotgun(), magazine: 3, reserve: 10);
            h.PressReload();
            h.Step();
            var loaded = new List<int>();
            for (var i = 0; i < 100 && h.State.Phase == WeaponPhase.Reloading; i++)
            {
                if (h.Step().RoundsLoaded > 0)
                {
                    loaded.Add(h.Tick - 1);
                }
            }

            Assert.That(loaded, Is.EqualTo(new[] { 29, 46, 63 }), "start 12, then 17 per shell");
            Assert.That(h.Tick - 1, Is.EqualTo(63 + 15), "end stage (pump) 15 ticks");
            Assert.That(h.State.Magazine, Is.EqualTo(6));
            Assert.That(h.Loadout.Get(0).Reserve, Is.EqualTo(7));
        }

        [Test]
        public void PerShellReload_StopsAtTheReserve()
        {
            var h = new Harness(Shotgun(), magazine: 0, reserve: 2);
            h.PressReload();
            h.Run(200);
            Assert.That(h.State.Magazine, Is.EqualTo(2));
            Assert.That(h.State.Phase, Is.EqualTo(WeaponPhase.Ready));
        }

        [Test]
        public void PerShellReload_IsInterruptedByATriggerPress_WhichFiresAfterTheEndStage()
        {
            var h = new Harness(Shotgun(), magazine: 3, reserve: 10);
            h.PressReload();
            h.Run(20);
            h.Input.Trigger = true;
            h.Press(); // tick 20, during the first shell
            h.Step();
            Assert.That(h.State.Stage, Is.EqualTo(WeaponState.StageShellEnd));
            h.Input.Trigger = false;
            h.Run(30);
            Assert.That(h.ShotTicks, Is.EqualTo(new[] { 35 }), "end stage of 15 ticks, then the press fires");
            Assert.That(h.State.Magazine, Is.EqualTo(2), "no shell was loaded");
        }

        // ------------------------------------------------------------------ switch

        [Test]
        public void Switch_TakesHolsterPlusEquipTicks_AndResetsTheSpray()
        {
            var h = new Harness(Rifle()) { Input = { Trigger = true } };
            h.Loadout.Set(2, WeaponSlotLoadout.Of(Pistol(), 15, 30));
            h.Run(7); // shots on ticks 0, 3, 6
            Assert.That(h.State.SprayIndex, Is.EqualTo(3));
            h.Input.Trigger = false;
            h.Input.RequestedSlot = 2;
            h.Step(); // tick 7: holster starts
            h.Run(17 + 12);
            Assert.That(h.State.Phase, Is.EqualTo(WeaponPhase.Switching), "not before 18 + 12 ticks");
            Assert.That(h.Step().Equipped, Is.True);
            Assert.That(h.State.SprayIndex, Is.EqualTo(0));
            Assert.That(h.State.Credit, Is.EqualTo(WeaponState.RestCredit));

            h.Input.Trigger = true;
            h.Press();
            h.Step();
            Assert.That(h.ShotTicks[h.ShotTicks.Count - 1], Is.EqualTo(h.Tick - 1), "fires on the first ready tick");
        }

        [Test]
        public void SwitchCancelledBackToTheSameSlot_KeepsCreditAndSpray_SoTheRateHolds()
        {
            // Review auth-1: fire, request another slot for one tick and the same slot again the next. The holster ends on
            // the same weapon, which keeps its credit and spray index: the next shot comes no earlier than the rate allows,
            // even with a holster + equip (6 + 6 ticks) far shorter than the 70 RPM interval (26 ticks).
            var pump = Shotgun();
            pump.HolsterTicks = 6;
            pump.EquipTicks = 6;
            pump.RecoveryPerSecond = 1; // one spray index per 30 ticks of trigger up: the holster cannot recover it
            var h = new Harness(pump);
            h.Loadout.Set(2, WeaponSlotLoadout.Of(Pistol(), 15, 30));
            h.Press();
            Assert.That(h.Step().Fired, Is.True, "tick 0");
            var spray = h.State.SprayIndex;
            h.Input.RequestedSlot = 2;
            h.Step(); // tick 1: the holster starts
            Assert.That(h.State.Phase, Is.EqualTo(WeaponPhase.Switching));
            h.Input.RequestedSlot = 0; // back before the holster ends
            while (h.State.Stage == WeaponState.StageHolster)
            {
                h.Step();
            }

            Assert.That(h.State.Slot, Is.EqualTo(0), "the same weapon comes out again");
            Assert.That(h.State.Credit, Is.LessThan(WeaponState.RestCredit), "the credit is not refilled by the holster");
            Assert.That(h.State.SprayIndex, Is.EqualTo(spray), "nor the spray index reset");

            // Keep a press pending from now on: the second shot comes on the rate's tick, not after holster + equip.
            for (var i = 0; i < 60 && h.ShotTicks.Count < 2; i++)
            {
                if (WeaponInput.Pending(h.State.SeenTriggerSeq, h.Input.TriggerSeq) == 0)
                {
                    h.Press();
                }

                h.Step();
            }

            Assert.That(h.ShotTicks.Count, Is.EqualTo(2));
            Assert.That(h.ShotTicks[1] - h.ShotTicks[0], Is.GreaterThanOrEqualTo(FireTiming.ShotTick(1, 70)),
                "no faster than 70 RPM across a cancelled switch");
        }

        [Test]
        public void Switch_ToAnEmptySlot_IsIgnored()
        {
            var h = new Harness(Rifle()) { Input = { RequestedSlot = 1 } };
            h.Step();
            Assert.That(h.State.Phase, Is.EqualTo(WeaponPhase.Ready));
            Assert.That(h.State.Slot, Is.EqualTo(0));
        }

        // ------------------------------------------------------------------ melee

        [Test]
        public void MeleeSwing_RunsWindupActiveRecovery_OncePerPress()
        {
            var h = new Harness(Axe());
            h.Press();
            var started = h.Step();
            Assert.That(started.SwingStarted, Is.True);
            Assert.That(h.State.Phase, Is.EqualTo(WeaponPhase.Swing));

            var active = new List<(int tick, int index)>();
            h.Press(); // a press mid-swing is dropped
            for (var i = 0; i < 30; i++)
            {
                var r = h.Step();
                if (r.SwingActive)
                {
                    active.Add((h.Tick - 1, r.SwingActiveIndex));
                }

                Assert.That(r.SwingStarted, Is.False, "one swing per press");
            }

            Assert.That(active, Is.EqualTo(new[] { (8, 0), (9, 1), (10, 2), (11, 3), (12, 4) }));
            Assert.That(h.State.Phase, Is.EqualTo(WeaponPhase.Ready));
            Assert.That(h.State.Magazine, Is.EqualTo(0));
        }

        [Test]
        public void MeleeSwing_IsReadyAgain_AfterWindupActiveAndRecovery()
        {
            var h = new Harness(Axe());
            h.Press();
            h.Step();
            h.Run(23);
            Assert.That(h.State.Phase, Is.EqualTo(WeaponPhase.Swing), "8 + 5 + 11 = 24 ticks");
            h.Step();
            Assert.That(h.State.Phase, Is.EqualTo(WeaponPhase.Ready));
            h.Press();
            Assert.That(h.Step().SwingStarted, Is.True, "tick 25");
        }

        // ------------------------------------------------------------------ spray index and rest

        [Test]
        public void SprayIndex_CountsShots_AndRecoversOnlyWithTheTriggerUp()
        {
            var h = new Harness(Rifle(), magazine: 6) { Input = { Trigger = true } };
            h.Run(40); // 6 shots, then held on an empty magazine
            Assert.That(h.State.SprayIndex, Is.EqualTo(6));
            Assert.That(h.State.RecoverySub, Is.EqualTo(0), "no recovery while held");

            h.Input.Trigger = false; // 15 per second: one index per 2 ticks
            h.Step();
            Assert.That(((int)h.State.SprayIndex, (int)h.State.RecoverySub), Is.EqualTo((6, 15)));
            h.Step();
            Assert.That(((int)h.State.SprayIndex, (int)h.State.RecoverySub), Is.EqualTo((5, 0)));
            h.Run(10);
            Assert.That(h.State.SprayIndex, Is.EqualTo(0));
            Assert.That(h.State.TimersAtRest, Is.True, "credit back at 1800, nothing left");
        }

        [Test]
        public void Timers_ReturnToTheirRestValues_AfterAnything()
        {
            var h = new Harness(Rifle(mode: FireMode.Burst), reserve: 100) { Input = { RequestedFireMode = FireMode.Burst } };
            h.Loadout.Set(2, WeaponSlotLoadout.Of(Pistol(), 15, 30));
            h.Press();
            h.Run(3);
            h.PressReload();
            h.Run(100);
            h.Input.RequestedSlot = 2;
            h.Run(100);
            Assert.That(h.State.TimersAtRest, Is.True, h.State.ToString());
        }

        // ------------------------------------------------------------------ input, gating, determinism

        [Test]
        public void WeaponInput_PacksEveryByte_AndFallbackStripsOnlyTheTrigger()
        {
            for (var b = 0; b < 256; b++)
            {
                var input = WeaponInput.Unpack((byte)b, trigger: true);
                Assert.That(input.Pack(), Is.EqualTo(b));
                var fallback = WeaponInput.Fallback(input);
                Assert.That(fallback.Trigger, Is.False);
                Assert.That(fallback.Pack(), Is.EqualTo(b), "counters, slot and mode unchanged");
            }

            Assert.That(WeaponInput.Pending(3, 0), Is.EqualTo(1), "counters roll over");
        }

        [Test]
        public void Step_DoesNotRun_WhileDead_OnFallbackTicks_OrWhileVaulting()
        {
            Assert.That(WeaponSimulation.Runs(alive: true, inputReceived: true, vaultTick: false), Is.True);
            Assert.That(WeaponSimulation.Runs(alive: false, inputReceived: true, vaultTick: false), Is.False);
            Assert.That(WeaponSimulation.Runs(alive: true, inputReceived: false, vaultTick: false), Is.False, "D8 fallback: frozen");
            Assert.That(WeaponSimulation.Runs(alive: true, inputReceived: true, vaultTick: true), Is.False);
        }

        [Test]
        public void LateInput_ReproducesTheOwnersState_WhenTheServerFreezesFallbackTicks()
        {
            // The owner runs every input; the server misses input `gap` (late) for one tick: it runs a fallback tick with
            // the repeated input (the motor's D8 fallback; the weapon step is gated by WeaponSimulation.Runs, which is
            // false without a received input), then runs the late input on the next tick. Review det-4: the gap is a tick
            // where stepping the fallback input would change the weapon state, so a weapon step on a fallback tick fails.
            var inputs = RandomInputs(new Random(5), 120);
            var owner = new Harness(Rifle());
            owner.Loadout.Set(2, WeaponSlotLoadout.Of(Pistol(), 15, 30));
            var start = (owner.State, owner.Loadout);
            var ownerStates = new List<WeaponState>();
            var ownerLoadouts = new List<WeaponLoadout>();
            foreach (var input in inputs)
            {
                owner.Input = input;
                owner.Step();
                ownerStates.Add(owner.State);
                ownerLoadouts.Add(owner.Loadout);
            }

            // The first gap from tick 5 on whose fallback step, if it ran as a received input, would change the state.
            var gap = -1;
            for (var i = 5; i < inputs.Count && gap < 0; i++)
            {
                var probe = new Harness(Rifle()) { State = ownerStates[i - 1], Loadout = ownerLoadouts[i - 1] };
                probe.Input = WeaponInput.Fallback(inputs[i - 1]);
                probe.Step();
                if (!probe.State.Equals(ownerStates[i - 1]))
                {
                    gap = i;
                }
            }

            Assert.That(gap, Is.GreaterThan(0), "a tick where a weapon step on a fallback tick would show");

            var server = new Harness(Rifle()) { State = start.Item1, Loadout = start.Item2 };
            for (var i = 0; i < inputs.Count; i++)
            {
                if (i == gap)
                {
                    // Fallback tick: the repeated input without the trigger, not received.
                    var frozen = server.State;
                    if (WeaponSimulation.Runs(alive: true, inputReceived: false, vaultTick: false))
                    {
                        server.Input = WeaponInput.Fallback(inputs[i - 1]);
                        server.Step();
                    }

                    Assert.That(server.State, Is.EqualTo(frozen), "the fallback tick leaves the weapon state as it was");

                    // Negative check: the same fallback input stepped as if it had been received changes the state.
                    var received = new Harness(Rifle()) { State = frozen, Loadout = server.Loadout };
                    received.Input = WeaponInput.Fallback(inputs[i - 1]);
                    received.Step();
                    Assert.That(received.State, Is.Not.EqualTo(frozen), "a weapon step on that tick would diverge");
                }

                server.Input = inputs[i]; // the late input, run on the tick after the fallback
                server.Step();
            }

            Assert.That(server.State, Is.EqualTo(owner.State));
            Assert.That(server.Loadout.GetAmmo(), Is.EqualTo(owner.Loadout.GetAmmo()));
            Assert.That(server.ShotTicks.Count, Is.EqualTo(owner.ShotTicks.Count));
        }

        [Test]
        public void RandomInputs_ReplayBitIdentically_FromAnyReconciledState()
        {
            var inputs = RandomInputs(new Random(1234), 3000);
            var run = Record(inputs, 0, null, out var loadouts);
            var again = Record(inputs, 0, null, out _);
            Assert.That(again, Is.EqualTo(run), "same inputs, same states");

            foreach (var from in new[] { 1, 17, 400, 1499, 2950 })
            {
                var replay = Record(inputs, from, (run[from - 1], loadouts[from - 1]), out _);
                for (var t = from; t < inputs.Count; t++)
                {
                    Assert.That(replay[t], Is.EqualTo(run[t]), $"replay from {from}, tick {t}");
                }
            }

            Assert.That(run.FindAll(s => s.Phase == WeaponPhase.Reloading).Count, Is.GreaterThan(0), "the inputs reload");
            Assert.That(run.FindAll(s => s.Phase == WeaponPhase.Switching).Count, Is.GreaterThan(0), "and switch");
            Assert.That(run.FindAll(s => s.Phase == WeaponPhase.Swing).Count, Is.GreaterThan(0), "and swing");
        }

        private static List<WeaponState> Record(List<WeaponInput> inputs, int from, (WeaponState, WeaponLoadout)? start,
            out List<WeaponLoadout> loadouts)
        {
            var h = new Harness(Rifle(), reserve: 200);
            h.Loadout.Set(1, WeaponSlotLoadout.Of(Shotgun(), 6, 24));
            h.Loadout.Set(2, WeaponSlotLoadout.Of(Pistol(), 15, 45));
            h.Loadout.Set(3, WeaponSlotLoadout.Of(Axe(), 0, 0));
            if (start.HasValue)
            {
                h.State = start.Value.Item1;
                h.Loadout = start.Value.Item2;
            }

            var states = new List<WeaponState>();
            loadouts = new List<WeaponLoadout>();
            for (var t = 0; t < inputs.Count; t++)
            {
                if (t >= from)
                {
                    h.Input = inputs[t];
                    h.Context.Sprinting = t % 97 < 5 && !inputs[t].Trigger;
                    h.Step();
                }

                states.Add(h.State);
                loadouts.Add(h.Loadout);
            }

            return states;
        }

        /// <summary>Inputs like a player's: held spells, taps, reloads, slot and mode changes, counters that roll over.</summary>
        private static List<WeaponInput> RandomInputs(Random random, int count)
        {
            var list = new List<WeaponInput>(count);
            var input = default(WeaponInput);
            for (var i = 0; i < count; i++)
            {
                if (random.NextDouble() < 0.1) input.Trigger = !input.Trigger;
                if (random.NextDouble() < 0.08) input.TriggerSeq = WeaponInput.NextSeq(input.TriggerSeq);
                if (random.NextDouble() < 0.02) input.ReloadSeq = WeaponInput.NextSeq(input.ReloadSeq);
                if (random.NextDouble() < 0.01) input.RequestedSlot = (byte)random.Next(4);
                if (random.NextDouble() < 0.01) input.RequestedFireMode = (FireMode)random.Next(3);
                list.Add(input);
            }

            return list;
        }
    }
}
