using System;
using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using Game.Player;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Tests.EditMode
{
    /// <summary>No attacks in a safe zone (<see cref="WeaponContext.NoAttack"/>), decided in the predicted weapon step.</summary>
    public sealed class SafeZoneWeaponTests
    {
        private sealed class Harness
        {
            public WeaponState State;
            public WeaponLoadout Loadout;
            public WeaponInput Input;
            public bool Safe = true;
            public int Tick, Dry, Swings;
            public readonly List<int> ShotTicks = new List<int>();

            public Harness(in WeaponSettings weapon, int magazine, int reserve = 300)
            {
                Loadout.Set(0, WeaponSlotLoadout.Of(weapon, magazine, reserve));
                State = WeaponState.Spawn(WeaponSlot.Primary, weapon, magazine);
                Input.RequestedFireMode = State.Mode;
            }

            public void Press() => Input.TriggerSeq = WeaponInput.NextSeq(Input.TriggerSeq);

            public void Run(int ticks)
            {
                for (var i = 0; i < ticks; i++)
                {
                    var before = State;
                    var result = WeaponSimulation.Step(ref State, Input, Loadout, new WeaponContext { NoAttack = Safe });
                    Loadout.Apply(result, before);
                    if (result.Fired) ShotTicks.Add(Tick);
                    if (result.DryFire) Dry++;
                    if (result.SwingStarted) Swings++;
                    Tick++;
                }
            }
        }

        private static WeaponSettings Rifle(FireMode mode)
        {
            var s = WeaponSettings.TestRifle;
            s.DefaultFireMode = mode;
            return s;
        }

        [Test]
        public void AHeldTrigger_FiresNothingInside_AndAtItsOwnRateOutside()
        {
            var h = new Harness(Rifle(FireMode.Auto), 30) { Input = { Trigger = true, RequestedFireMode = FireMode.Auto } };
            h.Run(50);
            Assert.That(h.ShotTicks, Is.Empty);
            h.Safe = false;
            h.Run(60);

            var fresh = new Harness(Rifle(FireMode.Auto), 30) { Safe = false, Input = { Trigger = true, RequestedFireMode = FireMode.Auto } };
            fresh.Run(60);
            Assert.That(h.ShotTicks.ConvertAll(t => t - 50), Is.EqualTo(fresh.ShotTicks), "nothing was saved up inside");
        }

        [Test]
        public void ABurst_EndsAtTheBorder()
        {
            var h = new Harness(Rifle(FireMode.Burst), 30) { Safe = false };
            h.Press();
            h.Run(1);
            Assert.That(h.ShotTicks, Has.Count.EqualTo(1));
            Assert.That(h.State.Stage, Is.GreaterThan(0), "the burst runs");
            h.Safe = true;
            h.Run(1);
            Assert.That(h.State.Stage, Is.EqualTo(0));
            h.Safe = false;
            h.Run(60);
            Assert.That(h.ShotTicks, Has.Count.EqualTo(1), "the rest of it does not come outside");
            h.Press();
            h.Run(60);
            Assert.That(h.ShotTicks, Has.Count.EqualTo(4), "the next one is whole");
        }

        [Test]
        public void PressesFromInside_DoNotFireOutside()
        {
            var h = new Harness(Rifle(FireMode.Semi), 30);
            h.Press();
            h.Press(); // two in the last tick inside
            h.Run(1);
            h.Safe = false;
            h.Run(60);
            Assert.That(h.ShotTicks, Is.Empty);
            h.Press();
            h.Run(1);
            Assert.That(h.ShotTicks, Has.Count.EqualTo(1));
        }

        [Test]
        public void AnEmptyMagazine_DoesNotClick()
        {
            var h = new Harness(Rifle(FireMode.Semi), 0, reserve: 0);
            h.Press();
            h.Run(5);
            h.Safe = false;
            h.Run(5);
            Assert.That(h.Dry, Is.EqualTo(0));
            h.Press();
            h.Run(5);
            Assert.That(h.Dry, Is.EqualTo(1));
        }

        [Test]
        public void NobodySwings()
        {
            var axe = Rifle(FireMode.Semi);
            axe.Class = WeaponClass.Melee;
            axe.FireModes = FireModeFlags.Semi;
            axe.Rpm = axe.SemiRpm = 80;
            axe.MagazineSize = 0;
            axe.WindupTicks = 8;
            axe.ActiveTicks = 5;
            axe.RecoveryTicks = 11;
            axe.RecoilPattern = Array.Empty<RecoilKick>();
            var h = new Harness(axe, 0);
            h.Press();
            h.Run(5);
            h.Safe = false;
            h.Run(40);
            Assert.That(h.Swings, Is.EqualTo(0));
            h.Press();
            h.Run(5);
            Assert.That(h.Swings, Is.EqualTo(1));
        }

        [Test]
        public void ReloadingAndSwitching_GoOn_AndAPressDoesNotEndAReload()
        {
            var shotgun = Rifle(FireMode.Semi);
            shotgun.Class = WeaponClass.Shotgun;
            shotgun.FireModes = FireModeFlags.Semi;
            shotgun.Rpm = shotgun.SemiRpm = 70;
            shotgun.MagazineSize = 6;
            shotgun.PerShellReload = true;
            shotgun.ReloadStartTicks = 12;
            shotgun.ReloadPerRoundTicks = 17;
            shotgun.ReloadEndTicks = 15;
            var h = new Harness(shotgun, 1);
            h.Loadout.Set(2, WeaponSlotLoadout.Of(Rifle(FireMode.Semi), 12, 30));
            h.Input.ReloadSeq = WeaponInput.NextSeq(h.Input.ReloadSeq);
            h.Run(20);
            h.Press();
            h.Run(150);
            Assert.That(h.State.Magazine, Is.EqualTo(6));
            h.Input.RequestedSlot = 2;
            h.Run(80);
            Assert.That(h.State.Slot, Is.EqualTo(2));
            Assert.That(h.State.Phase, Is.EqualTo(WeaponPhase.Ready));
            h.Safe = false;
            h.Run(60);
            Assert.That(h.ShotTicks, Is.Empty);
        }

        /// <summary>A player of the motor: what the owner, its replays and the server all run.</summary>
        private struct Player
        {
            public MotorState State;
            public WeaponLoadout Loadout;

            public bool Step(in PlayerInput input)
            {
                var before = State;
                State = PlayerMotorSimulation.Step(State, input, NetworkTimings.ServerTickInterval, PlayerMotorSettings.Default,
                    FlatGround.Instance, Vector3.zero, Loadout, inputReceived: true, out var result);
                Loadout.Apply(result, before.Weapon);
                return result.Fired;
            }
        }

        [Test]
        public void RunningThroughAZone_TheStepStartsInsideDecides_AndEveryReplayIsTheSame()
        {
            const int ticks = 200;
            var map = new GameObject("Map").AddComponent<MapInfo>();
            try
            {
                map.Zones = new[] { new MapZone { Id = "safe", Radius = 5f, IsSafe = true } };
                MapInfo.Active = map;
                var rifle = Rifle(FireMode.Auto);
                var player = new Player { State = PlayerMotorSimulation.Spawn(new Vector3(0f, 0f, -9f), 0f, PlayerMotorSettings.Default) };
                player.State.Grounded = true;
                player.State.Armed = true;
                player.State.Weapon = WeaponState.Spawn(WeaponSlot.Primary, rifle, 200);
                player.Loadout.Set(0, WeaponSlotLoadout.Of(rifle, 200, 0));
                var input = new PlayerInput
                {
                    Move = Vector2.up, Buttons = PlayerButtons.Trigger, RequestedPosture = Posture.Stand,
                    Weapon = new WeaponInput { RequestedFireMode = FireMode.Auto }.Pack(),
                };

                var states = new List<Player>();
                var fired = new List<bool>();
                int before = 0, inside = 0, after = 0;
                for (var t = 0; t < ticks; t++)
                {
                    states.Add(player);
                    var safe = MapInfo.IsSafe(player.State.Position);
                    fired.Add(player.Step(input));
                    Assert.That(fired[t] && safe, Is.False, $"tick {t}");
                    if (safe) inside++;
                    else if (fired[t] && states[t].State.Position.z < 0f) before++;
                    else if (fired[t]) after++;
                }

                Assert.That(inside, Is.GreaterThan(30), "it ran through the zone");
                Assert.That((before > 0, after > 0), Is.EqualTo((true, true)), $"{before} shots before, {after} behind");

                for (var from = 0; from < ticks; from += 7)
                {
                    var replay = states[from];
                    for (var t = from; t < ticks; t++)
                    {
                        Assert.That(replay.Step(input), Is.EqualTo(fired[t]), $"replay from {from}, tick {t}");
                    }

                    Assert.That(replay.State.Weapon, Is.EqualTo(player.State.Weapon), $"replay from {from}");
                    Assert.That(replay.State.Position.Equals(player.State.Position), Is.True, $"replay from {from}");
                }
            }
            finally
            {
                MapInfo.Active = null;
                Object.DestroyImmediate(map.gameObject);
            }
        }
    }
}
