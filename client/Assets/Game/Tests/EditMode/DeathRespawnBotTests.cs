using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using Game.Player;
using Game.UI;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// ADR 005 round 2, steps 4, 5 and 7 (pure parts): the dead player's step (input lock, no weapon step), the respawn
    /// point and delay, the starter kit's weapon override (<c>-botWeapon</c>), the remote shot cursor (each fired state
    /// shown once, in order, on the view timeline), the bot's combat planner and the launch option. The FishNet glue
    /// (SyncVars, despawn and respawn, the Died message) needs a live run.
    /// </summary>
    public class DeathRespawnBotTests
    {
        private static WeaponCatalog Catalog()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<WeaponCatalog>(Game.DevTools.Editor.StarterWeaponsGenerator.CatalogPath);
            Assert.That(catalog, Is.Not.Null, "committed weapon catalog");
            Assert.That(catalog.StarterKit, Is.Not.Null);
            return catalog;
        }

        private static MotorState ArmedSpawn(WeaponCatalog catalog, int overrideIndex, out WeaponLoadout loadout)
        {
            Assert.That(catalog.StarterKit.TryBuild(catalog, overrideIndex, out loadout, out var weapon), Is.True);
            var state = PlayerMotorSimulation.Spawn(Vector3.zero, 0f, PlayerMotorSettings.Default);
            state.Armed = true;
            state.Weapon = weapon;
            return state;
        }

        // ---- death: input lock ----

        [Test]
        public void DeadStep_RunsNoWeaponStep_AndIgnoresTheInput()
        {
            var catalog = Catalog();
            var state = ArmedSpawn(catalog, StarterKitDefinition.NoOverride, out var loadout);
            var input = new PlayerInput
            {
                Move = Vector2.up,
                Yaw = 90f,
                Pitch = 20f,
                Buttons = PlayerButtons.Trigger | PlayerButtons.Jump | PlayerButtons.Sprint,
                Weapon = new WeaponInput
                {
                    RequestedSlot = state.Weapon.Slot, RequestedFireMode = state.Weapon.Mode,
                    TriggerSeq = WeaponInput.NextSeq(state.Weapon.SeenTriggerSeq),
                    ReloadSeq = WeaponInput.NextSeq(state.Weapon.SeenReloadSeq),
                }.Pack(),
            };

            var alive = PlayerMotorSimulation.Step(state, input, 1f / 30f, PlayerMotorSettings.Default, FlatGround.Instance,
                Vector3.zero, loadout, true, alive: true, out var aliveWeapon);
            Assert.That(aliveWeapon.Fired, Is.True, "control: the same input fires while alive");
            Assert.That(alive.Yaw, Is.EqualTo(90f));

            var next = state;
            for (var i = 0; i < 30; i++)
            {
                next = PlayerMotorSimulation.Step(next, input, 1f / 30f, PlayerMotorSettings.Default, FlatGround.Instance,
                    Vector3.zero, loadout, true, alive: false, out var weapon);
                Assert.That(weapon.Fired || weapon.SwingStarted || weapon.ReloadStarted, Is.False);
            }

            Assert.That(next.Weapon, Is.EqualTo(state.Weapon), "the weapon state never moves while dead");
            Assert.That(Vector3.Distance(next.Position, state.Position), Is.LessThan(1e-4f), "no move, no jump");
            Assert.That(next.Yaw, Is.EqualTo(state.Yaw), "the look is locked");
            Assert.That(next.Stamina, Is.EqualTo(state.Stamina), "no sprint, no jump");
        }

        [Test]
        public void DeathInput_IsNeutral_AndKeepsTheStatesLookPostureAndCounters()
        {
            var state = PlayerMotorSimulation.Spawn(new Vector3(1f, 0f, 2f), 33f, PlayerMotorSettings.Default);
            state.Pitch = -12f;
            state.Posture = Posture.Crouch;
            state.Armed = true;
            state.Weapon = new WeaponState { Slot = 2, Mode = FireMode.Semi, SeenTriggerSeq = 3, SeenReloadSeq = 1 };

            var input = PlayerMotorSimulation.DeathInput(state);
            var weapon = input.WeaponInput;
            Assert.That(input.Move, Is.EqualTo(Vector2.zero));
            Assert.That(input.Buttons, Is.EqualTo(PlayerButtons.None));
            Assert.That(input.Yaw, Is.EqualTo(33f));
            Assert.That(input.Pitch, Is.EqualTo(-12f));
            Assert.That(input.RequestedPosture, Is.EqualTo(Posture.Crouch));
            Assert.That(weapon.RequestedSlot, Is.EqualTo(2));
            Assert.That(weapon.RequestedFireMode, Is.EqualTo(FireMode.Semi));
            Assert.That(WeaponInput.Pending(state.Weapon.SeenTriggerSeq, weapon.TriggerSeq), Is.Zero);
            Assert.That(WeaponInput.Pending(state.Weapon.SeenReloadSeq, weapon.ReloadSeq), Is.Zero);
        }

        // ---- respawn ----

        [Test]
        public void RespawnPoint_IsTheFarthestFromTheKiller_Horizontally_LowestIndexOnATie()
        {
            var points = new List<Vector3> { new Vector3(0f, 0f, 0f), new Vector3(10f, 0f, 0f), new Vector3(-30f, 0f, 0f) };
            Assert.That(RespawnPoints.Choose(RespawnRule.FarthestFromKiller, points, true, new Vector3(5f, 0f, 0f), 0), Is.EqualTo(2));
            Assert.That(RespawnPoints.Choose(RespawnRule.FarthestFromKiller, points, true, new Vector3(-40f, 0f, 0f), 0), Is.EqualTo(1));

            var high = new List<Vector3> { new Vector3(0f, 100f, 0f), new Vector3(20f, 0f, 0f) };
            Assert.That(RespawnPoints.Choose(RespawnRule.FarthestFromKiller, high, true, Vector3.zero, 0), Is.EqualTo(1),
                "height does not count");

            var tie = new List<Vector3> { new Vector3(10f, 0f, 0f), new Vector3(-10f, 0f, 0f) };
            Assert.That(RespawnPoints.Choose(RespawnRule.FarthestFromKiller, tie, true, Vector3.zero, 1), Is.Zero);
        }

        [Test]
        public void RespawnPoint_WithoutAKillerOrForTheRandomRule_IsTheWrappedFallback_AndNoneWithoutPoints()
        {
            var points = new List<Vector3> { Vector3.zero, Vector3.one, Vector3.right };
            Assert.That(RespawnPoints.Choose(RespawnRule.FarthestFromKiller, points, false, Vector3.zero, 4), Is.EqualTo(1));
            Assert.That(RespawnPoints.Choose(RespawnRule.Random, points, true, Vector3.zero, 2), Is.EqualTo(2));
            Assert.That(RespawnPoints.Choose(RespawnRule.Random, points, true, Vector3.zero, -1), Is.EqualTo(2));
            Assert.That(RespawnPoints.Choose(RespawnRule.FarthestFromKiller, new List<Vector3>(), true, Vector3.zero, 0), Is.EqualTo(-1));
            Assert.That(RespawnPoints.Choose(RespawnRule.FarthestFromKiller, null, true, Vector3.zero, 0), Is.EqualTo(-1));
        }

        [Test]
        public void RespawnDelay_IsTheDeathScreenTimeInTicks_AtLeastOne()
        {
            var rules = CombatRulesSettings.Default;
            Assert.That(rules.DeathScreenMs, Is.EqualTo(5000));
            Assert.That(RespawnPoints.DelayTicks(rules), Is.EqualTo(150));
            rules.DeathScreenMs = 0;
            Assert.That(RespawnPoints.DelayTicks(rules), Is.EqualTo(1));
        }

        [Test]
        public void DeathScreenLine_NamesKillerWeaponRegionAndDistance()
        {
            var line = HudText.DeathLine(new LocalDeathInfo
            {
                KillerClientId = 3, WeaponId = "weapon.shotgun_pump", Region = HitboxRegion.Head, DistanceMetres = 12.4f,
            });
            Assert.That(line, Is.EqualTo("Killed by Player 3 with weapon.shotgun_pump (Head, 12.4 m)"));
            Assert.That(HudText.DeathLine(new LocalDeathInfo { KillerClientId = -1, DistanceMetres = 0f }),
                Is.EqualTo("You died (0.0 m)"));
        }

        // ---- starter kit override (-botWeapon) ----

        [TestCase("weapon.sniper_bolt", 0)]
        [TestCase("weapon.ar_battle", 0)]
        [TestCase("weapon.ar_carbine", 0)]
        [TestCase("weapon.shotgun_pump", 1)]
        [TestCase("weapon.pistol_heavy", 2)]
        [TestCase("weapon.pistol_light", 2)]
        [TestCase("weapon.melee_fireaxe", 3)]
        public void KitOverride_PutsTheWeaponInItsSlot_Full_WithReserve_AndStartsThere(string id, int slot)
        {
            var catalog = Catalog();
            var index = catalog.IndexOf(id);
            Assert.That(index, Is.GreaterThanOrEqualTo(0), id);
            Assert.That(catalog.StarterKit.OverrideSlot(catalog.Weapons[index]), Is.EqualTo(slot));

            Assert.That(catalog.StarterKit.TryBuild(catalog, index, out var loadout, out var weapon), Is.True);
            var entry = loadout.Get(slot);
            Assert.That(entry.WeaponIndex, Is.EqualTo(index));
            Assert.That(weapon.Slot, Is.EqualTo((byte)slot), "the bot starts with the forced weapon in hand");
            Assert.That(weapon.Phase, Is.EqualTo(WeaponPhase.Ready));
            if (!entry.Settings.IsMelee)
            {
                Assert.That(weapon.Magazine, Is.EqualTo((byte)entry.Settings.MagazineSize), "full magazine");
                Assert.That(entry.Reserve, Is.GreaterThan(0), "the kit carries reserve ammo for every starter gun");
            }

            for (var other = 0; other < 4; other++)
            {
                Assert.That(loadout.Has(other), Is.True, "the other slots keep the kit's weapons");
            }
        }

        [Test]
        public void KitOverride_None_IsThePlainKit()
        {
            var catalog = Catalog();
            Assert.That(catalog.StarterKit.TryBuild(catalog, out var plain, out var plainWeapon), Is.True);
            Assert.That(catalog.StarterKit.TryBuild(catalog, StarterKitDefinition.NoOverride, out var none, out var noneWeapon), Is.True);
            Assert.That(noneWeapon, Is.EqualTo(plainWeapon));
            Assert.That(none.GetAmmo(), Is.EqualTo(plain.GetAmmo()));
            for (var slot = 0; slot < 4; slot++)
            {
                Assert.That(none.Get(slot).WeaponIndex, Is.EqualTo(plain.Get(slot).WeaponIndex));
            }
        }

        // ---- remote shot effects: the cursor ----

        private static PoseSample Sample(uint tick, bool fired) => new PoseSample
        {
            Tick = tick, Flags = PoseFlagBits.Pack(Posture.Stand, false, false, false, false, fired),
        };

        private static List<uint> Scan(ref RemoteShotCursor cursor, PoseBuffer buffer, uint view)
        {
            var ticks = new List<uint>();
            cursor.Begin(buffer, view);
            while (cursor.Next(buffer, out var fired))
            {
                ticks.Add(fired.Tick);
            }

            return ticks;
        }

        [Test]
        public void ShotCursor_ReportsEachFiredState_Once_InOrder_WhenTheViewReachesIt()
        {
            var buffer = new PoseBuffer();
            for (uint t = 100; t <= 110; t++)
            {
                buffer.Add(Sample(t, t == 103 || t == 104 || t == 108));
            }

            var cursor = default(RemoteShotCursor);
            Assert.That(Scan(ref cursor, buffer, 101), Is.Empty, "the first call only places the cursor");
            Assert.That(Scan(ref cursor, buffer, 102), Is.Empty);
            Assert.That(Scan(ref cursor, buffer, 104), Is.EqualTo(new[] { 103u, 104u }));
            Assert.That(Scan(ref cursor, buffer, 104), Is.Empty, "never twice");
            Assert.That(Scan(ref cursor, buffer, 107), Is.Empty);
            buffer.Add(Sample(111, true));
            Assert.That(Scan(ref cursor, buffer, 111), Is.EqualTo(new[] { 108u, 111u }));
        }

        [Test]
        public void ShotCursor_AfterAJump_CatchesUpAtMostHalfASecond_AndAfterResetOnlyPlaces()
        {
            var buffer = new PoseBuffer(64);
            for (uint t = 1; t <= 60; t++)
            {
                buffer.Add(Sample(t, true));
            }

            var cursor = default(RemoteShotCursor);
            Scan(ref cursor, buffer, 1);
            var caught = Scan(ref cursor, buffer, 60);
            Assert.That(caught.Count, Is.EqualTo((int)RemoteShotCursor.MaxCatchUpTicks));
            Assert.That(caught[0], Is.EqualTo(60u - RemoteShotCursor.MaxCatchUpTicks + 1));

            cursor.Reset();
            Assert.That(cursor.IsPlaced, Is.False);
            Assert.That(Scan(ref cursor, buffer, 60), Is.Empty);
            Assert.That(cursor.IsPlaced, Is.True);
        }

        [Test]
        public void ShotCursor_SkipsAStateThatArrivesAfterTheViewPassedIt()
        {
            var buffer = new PoseBuffer();
            buffer.Add(Sample(10, false));
            buffer.Add(Sample(12, false));
            var cursor = default(RemoteShotCursor);
            Scan(ref cursor, buffer, 10);
            Assert.That(Scan(ref cursor, buffer, 12), Is.Empty);
            buffer.Add(Sample(11, true)); // late: the view already showed tick 12
            Assert.That(Scan(ref cursor, buffer, 13), Is.Empty);
        }

        // ---- bots ----

        private static BotTarget Target(float distance, bool visible = true, bool canAim = true) => new BotTarget
        {
            Exists = true, Distance = distance, Visible = visible, CanAim = canAim,
        };

        private static WeaponInput Planned(BotCombat bot, ref MotorState state, in WeaponLoadout loadout, BotTarget target,
            out bool held, bool sourceTrigger = false)
        {
            var input = new PlayerInput { Buttons = sourceTrigger ? PlayerButtons.Trigger : PlayerButtons.None };
            var planned = bot.Plan(input, state, loadout, target);
            held = planned.Has(PlayerButtons.Trigger);
            return planned.WeaponInput;
        }

        [Test]
        public void Bot_AtAVisibleTargetInRange_HoldsTheTrigger_AndPressesOnce()
        {
            var catalog = Catalog();
            var state = ArmedSpawn(catalog, StarterKitDefinition.NoOverride, out var loadout);
            var bot = new BotCombat(1, forcedSlot: 0);
            var weapon = Planned(bot, ref state, loadout, Target(20f), held: out var held);
            Assert.That(held, Is.True);
            Assert.That(bot.Engaged, Is.True);
            Assert.That(WeaponInput.Pending(state.Weapon.SeenTriggerSeq, weapon.TriggerSeq), Is.EqualTo(1));
            Assert.That(weapon.RequestedSlot, Is.EqualTo(state.Weapon.Slot));

            // The press was not consumed yet (same state): no second press, so the 2-bit counter can never wrap.
            for (var i = 0; i < 10; i++)
            {
                weapon = Planned(bot, ref state, loadout, Target(20f), held: out _);
                Assert.That(WeaponInput.Pending(state.Weapon.SeenTriggerSeq, weapon.TriggerSeq), Is.LessThanOrEqualTo(1));
            }
        }

        [Test]
        public void Bot_DropsTheTrigger_BeforeTheTick_WhenTheTargetCannotBeSeenOrAimedAt()
        {
            var catalog = Catalog();
            var state = ArmedSpawn(catalog, StarterKitDefinition.NoOverride, out var loadout);
            var stats = new BotCombatStats();
            var bot = new BotCombat(2, 0, stats);
            Planned(bot, ref state, loadout, Target(20f, visible: false), sourceTrigger: true, held: out var held);
            Assert.That(held, Is.False, "never a shot at a target behind a wall (round 1 sent no request after firing it)");
            Planned(bot, ref state, loadout, Target(20f, canAim: false), sourceTrigger: true, held: out held);
            Assert.That(held, Is.False);
            Assert.That(stats.TriggerDrops, Is.EqualTo(2));

            // Without a target the input source's spells still fire along the look.
            Planned(bot, ref state, loadout, default, sourceTrigger: true, held: out held);
            Assert.That(held, Is.True);
        }

        [Test]
        public void Bot_FiresBursts_WithPauses_WithinTheConfiguredLengths()
        {
            var catalog = Catalog();
            var state = ArmedSpawn(catalog, StarterKitDefinition.NoOverride, out var loadout);
            var bot = new BotCombat(7, forcedSlot: 0);
            var runs = new List<int>();
            var pauses = new List<int>();
            var run = 0;
            var pause = 0;
            for (var i = 0; i < 600; i++)
            {
                Planned(bot, ref state, loadout, Target(15f), held: out var held);
                if (held)
                {
                    if (pause > 0) pauses.Add(pause);
                    pause = 0;
                    run++;
                }
                else
                {
                    if (run > 0) runs.Add(run);
                    run = 0;
                    pause++;
                }
            }

            Assert.That(runs.Count, Is.GreaterThan(5));
            Assert.That(runs, Has.All.InRange(BotCombat.MinBurstTicks, BotCombat.MaxBurstTicks));
            Assert.That(pauses, Has.All.InRange(BotCombat.MinPauseTicks, BotCombat.MaxPauseTicks));
        }

        [Test]
        public void Bot_ReloadsAtEmpty_Once_UntilThePressIsConsumed()
        {
            var catalog = Catalog();
            var state = ArmedSpawn(catalog, StarterKitDefinition.NoOverride, out var loadout);
            state.Weapon.Magazine = 0;
            var stats = new BotCombatStats();
            var bot = new BotCombat(3, -1, stats);
            var weapon = Planned(bot, ref state, loadout, default, held: out _);
            Assert.That(WeaponInput.Pending(state.Weapon.SeenReloadSeq, weapon.ReloadSeq), Is.EqualTo(1));
            weapon = Planned(bot, ref state, loadout, default, held: out _);
            Assert.That(WeaponInput.Pending(state.Weapon.SeenReloadSeq, weapon.ReloadSeq), Is.EqualTo(1));
            Assert.That(stats.Reloads, Is.EqualTo(1));
        }

        [Test]
        public void Bot_OutOfAmmo_SwitchesToTheNextSlotWithAmmo_EvenAForcedOne()
        {
            var catalog = Catalog();
            var state = ArmedSpawn(catalog, StarterKitDefinition.NoOverride, out var loadout);
            var slot = state.Weapon.Slot;
            state.Weapon.Magazine = 0;
            loadout.SetReserve(slot, 0);
            var bot = new BotCombat(4, forcedSlot: slot);
            var weapon = Planned(bot, ref state, loadout, default, held: out _);
            Assert.That(weapon.RequestedSlot, Is.Not.EqualTo(slot));
            Assert.That(loadout.Has(weapon.RequestedSlot), Is.True);
        }

        [Test]
        public void Bot_SwitchesToMeleeWithinTwoMetres_AndBackBeyondTheLeaveRange_UnlessForced()
        {
            var catalog = Catalog();
            var state = ArmedSpawn(catalog, StarterKitDefinition.NoOverride, out var loadout);
            var start = state.Weapon.Slot;
            var stats = new BotCombatStats();
            var bot = new BotCombat(5, -1, stats);
            var weapon = Planned(bot, ref state, loadout, Target(1.5f), held: out _);
            Assert.That(loadout.Get(weapon.RequestedSlot).Settings.IsMelee, Is.True);
            Assert.That(stats.MeleeSwitches, Is.EqualTo(1));
            weapon = Planned(bot, ref state, loadout, Target(3f), held: out _);
            Assert.That(loadout.Get(weapon.RequestedSlot).Settings.IsMelee, Is.True, "hysteresis: stays within 3.5 m");
            weapon = Planned(bot, ref state, loadout, Target(6f), held: out _);
            Assert.That(weapon.RequestedSlot, Is.EqualTo(start));

            var forced = new BotCombat(5, forcedSlot: start);
            weapon = Planned(forced, ref state, loadout, Target(1.5f), held: out _);
            Assert.That(weapon.RequestedSlot, Is.EqualTo(start), "-botWeapon keeps its slot");
        }

        [Test]
        public void Bot_WithAMeleeWeaponInHand_PressesForEverySwing_WhenReady()
        {
            var catalog = Catalog();
            var axe = catalog.IndexOf("weapon.melee_fireaxe");
            var state = ArmedSpawn(catalog, axe, out var loadout);
            Assert.That(loadout.Get(state.Weapon.Slot).Settings.IsMelee, Is.True);
            var bot = new BotCombat(6, forcedSlot: state.Weapon.Slot);
            var weapon = Planned(bot, ref state, loadout, Target(1.5f), held: out var held);
            Assert.That(held, Is.True);
            Assert.That(WeaponInput.Pending(state.Weapon.SeenTriggerSeq, weapon.TriggerSeq), Is.EqualTo(1));

            // The swing consumed it; ready again: the next press.
            state.Weapon.SeenTriggerSeq = weapon.TriggerSeq;
            weapon = Planned(bot, ref state, loadout, Target(1.5f), held: out _);
            Assert.That(WeaponInput.Pending(state.Weapon.SeenTriggerSeq, weapon.TriggerSeq), Is.EqualTo(1));
        }

        [Test]
        public void Bot_ChangesSlotVoluntarily_EveryFewSpells_WithoutAForcedSlot()
        {
            var catalog = Catalog();
            var state = ArmedSpawn(catalog, StarterKitDefinition.NoOverride, out var loadout);
            var stats = new BotCombatStats();
            var bot = new BotCombat(8, -1, stats);
            var start = state.Weapon.Slot;
            var switched = false;
            for (var i = 0; i < 2000 && !switched; i++)
            {
                var weapon = Planned(bot, ref state, loadout, default, sourceTrigger: i % 20 < 8, held: out _);
                switched = weapon.RequestedSlot != start;
            }

            Assert.That(switched, Is.True);
            Assert.That(stats.Switches, Is.GreaterThanOrEqualTo(1));
            Assert.That(stats.Spells % BotCombat.VoluntarySwitchEverySpells, Is.Zero);
        }

        [Test]
        public void BotWeapon_LaunchOption_IsNormalised()
        {
            var o = LaunchOptions.Parse(new[] { "x", "-bot", "-connect", "ws://h:7770", "-botWeapon", "sniper_bolt" }, _ => null, false);
            Assert.That(o.Mode, Is.EqualTo(LaunchMode.Bot));
            Assert.That(o.BotWeapon, Is.EqualTo("weapon.sniper_bolt"));
            o = LaunchOptions.Parse(new[] { "x", "-bot", "-connect", "ws://h:7770", "-botWeapon", "weapon.melee_fireaxe" }, _ => null, false);
            Assert.That(o.BotWeapon, Is.EqualTo("weapon.melee_fireaxe"));
            o = LaunchOptions.Parse(new[] { "x", "-bot", "-connect", "ws://h:7770" }, _ => null, false);
            Assert.That(o.BotWeapon, Is.Null);
        }

        [Test]
        public void Bot_StrafeTarget_IsPassive_NeverFiresSwitchesOrReloads()
        {
            // Review finding on round 2: the -strafe M6 target must stay a target (no bursts, no melee switch at 2 m).
            var catalog = Catalog();
            var state = ArmedSpawn(catalog, StarterKitDefinition.NoOverride, out var loadout);
            var start = state.Weapon.Slot;
            var stats = new BotCombatStats();
            var bot = new BotCombat(9, -1, stats, passive: true);
            Assert.That(bot.Passive, Is.True);
            foreach (var target in new[] { Target(20f), Target(1.5f), Target(0.5f), default(BotTarget) })
            {
                for (var i = 0; i < 60; i++)
                {
                    var weapon = Planned(bot, ref state, loadout, target, sourceTrigger: i % 3 == 0, held: out var held);
                    Assert.That(held, Is.False, "never holds the trigger");
                    Assert.That(weapon.RequestedSlot, Is.EqualTo(start), "never switches");
                    Assert.That(WeaponInput.Pending(state.Weapon.SeenTriggerSeq, weapon.TriggerSeq), Is.Zero, "no press");
                    Assert.That(WeaponInput.Pending(state.Weapon.SeenReloadSeq, weapon.ReloadSeq), Is.Zero, "no reload");
                    Assert.That(weapon.RequestedFireMode, Is.EqualTo(state.Weapon.Mode));
                }
            }

            // Even with an empty magazine and reserve.
            state.Weapon.Magazine = 0;
            loadout.SetReserve(start, 0);
            var empty = Planned(bot, ref state, loadout, Target(1f), held: out var emptyHeld);
            Assert.That(emptyHeld, Is.False);
            Assert.That(empty.RequestedSlot, Is.EqualTo(start));
            Assert.That(stats.Presses + stats.Reloads + stats.Switches + stats.MeleeSwitches + stats.Spells, Is.Zero);
            Assert.That(bot.Engaged, Is.False);
        }

        [Test]
        public void DevLoadout_IsIgnoredUnlessAllowed_OncePerConnection_BeforeItsFirstSpawn()
        {
            // Review finding on round 2: a client must never choose its own loadout on a real server.
            var off = new DevLoadoutGate(false);
            Assert.That(off.Offer(1, 3, true), Is.EqualTo(DevLoadoutDecision.Disabled));
            Assert.That(off.Offer(1, 3, true), Is.EqualTo(DevLoadoutDecision.Disabled));
            Assert.That(off.TryGet(1, out _), Is.False);
            Assert.That(off.Accepted, Is.Zero);
            Assert.That(off.Ignored, Is.EqualTo(2));

            var on = new DevLoadoutGate(true);
            Assert.That(on.Offer(1, 3, true), Is.EqualTo(DevLoadoutDecision.Accepted));
            Assert.That(on.TryGet(1, out var weapon) && weapon == 3, Is.True);
            Assert.That(on.Offer(1, 5, true), Is.EqualTo(DevLoadoutDecision.Late), "one per connection");
            Assert.That(on.TryGet(1, out weapon) && weapon == 3, Is.True, "the first stays");

            on.OnSpawned(2);
            Assert.That(on.Offer(2, 3, true), Is.EqualTo(DevLoadoutDecision.Late), "after the first spawn");
            Assert.That(on.TryGet(2, out _), Is.False);

            Assert.That(on.Offer(4, 200, false), Is.EqualTo(DevLoadoutDecision.NotInCatalog));
            Assert.That(on.Offer(4, 3, true), Is.EqualTo(DevLoadoutDecision.Late), "the one request was spent");

            // A disconnect frees the client id for a later connection.
            on.Forget(1);
            Assert.That(on.TryGet(1, out _), Is.False);
            Assert.That(on.Offer(1, 5, true), Is.EqualTo(DevLoadoutDecision.Accepted));
            Assert.That(on.Accepted, Is.EqualTo(2));
            Assert.That(on.Ignored, Is.EqualTo(4));
        }

        [Test]
        public void AllowDevLoadout_LaunchOption_IsOffByDefault_AndInTheServerLaunchLine()
        {
            var plain = LaunchOptions.Parse(new[] { "x", "-server" }, _ => null, true);
            Assert.That(plain.AllowDevLoadout, Is.False);
            Assert.That(plain.Describe(), Does.Not.Contain("allowDevLoadout"));
            var dev = LaunchOptions.Parse(new[] { "x", "-server", "-allowDevLoadout" }, _ => null, true);
            Assert.That(dev.AllowDevLoadout, Is.True);
            Assert.That(dev.Describe(), Does.Contain(" allowDevLoadout"));
        }
    }
}
