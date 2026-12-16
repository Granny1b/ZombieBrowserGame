using Game.Net;
using Game.Net.Combat;

namespace Game.Player
{
    /// <summary>What a bot knows about its target before a tick (filled by the netcode adapter's <c>BotAim</c>).</summary>
    public struct BotTarget
    {
        /// <summary>A drawn, living other player within view distance.</summary>
        public bool Exists;

        /// <summary>From the bot's eye to the target's torso centre, metres.</summary>
        public float Distance;

        /// <summary>The eye's level ray to the torso centre is clear (an honest player could see it).</summary>
        public bool Visible;

        /// <summary>
        /// The look can be turned onto the target this tick: not sprinting (the trigger would end the sprint), no Jump
        /// pressed (turning would turn a vault probe), not vaulting (no shot in a vault tick), pitch within the posture's
        /// limits.
        /// </summary>
        public bool CanAim;
    }

    /// <summary>Totals of a bot's combat decisions (kept across respawns by the caller; the <c>[Bot]</c> line).</summary>
    public sealed class BotCombatStats
    {
        /// <summary>Trigger spells and bursts started (each picks the next fire mode).</summary>
        public int Spells;

        /// <summary>Trigger presses counted (<see cref="WeaponInput.TriggerSeq"/>).</summary>
        public int Presses;

        public int Reloads;

        /// <summary>Slot requests that changed the slot (voluntary, out of ammo, to and from melee).</summary>
        public int Switches;

        /// <summary>Of <see cref="Switches"/>: switches to the melee slot because a target came within <see cref="BotCombat.MeleeRange"/>.</summary>
        public int MeleeSwitches;

        /// <summary>
        /// Ticks the trigger was held back before simulation because the target could not be shot honestly (not visible
        /// from the eye) or aimed at (sprinting, Jump, vault, pitch limits). Round 1 sent no request for such a shot after
        /// the step had fired it; now the shot never happens.
        /// </summary>
        public int TriggerDrops;

        /// <summary>Ticks the bot held the trigger in a burst at a visible target in range.</summary>
        public int EngagedTicks;
    }

    /// <summary>
    /// A bot's weapon decisions (ADR 005 round 2, pure, deterministic per seed; the netcode adapter's <c>BotAim</c> calls
    /// it before every tick and turns the look): the weapon byte (absolute slot and fire mode, rolling press counters)
    /// and the held trigger.
    /// <list type="bullet">
    /// <item>At a visible target within the active weapon's range the bot fires held-trigger bursts
    /// (<see cref="MinBurstTicks"/>-<see cref="MaxBurstTicks"/> ticks, pauses of <see cref="MinPauseTicks"/>-<see cref="MaxPauseTicks"/>);
    /// without one it follows the input source's random trigger spells (shots along its look).</item>
    /// <item>Semi, Burst and melee need presses: while the trigger is held the bot presses whenever the previous press was
    /// consumed and the weapon is ready (never more than one pending, so the 2-bit counter never wraps).</item>
    /// <item>Every spell picks the next fire mode (Auto, Auto, Burst, Semi; a weapon without it keeps its own).</item>
    /// <item>The trigger is held back (<see cref="BotCombatStats.TriggerDrops"/>) while a target exists that the eye cannot
    /// see or the look cannot reach: so every shot the step fires has an honest request (round 1 skipped requests).</item>
    /// <item>Reload at an empty magazine with reserve; out of ammo: the next slot with ammo, finally melee.</item>
    /// <item>Slot switches: every <see cref="VoluntarySwitchEverySpells"/>th spell the next gun slot with ammo; to melee
    /// when a target is within <see cref="MeleeRange"/>, back to the gun beyond <see cref="MeleeLeaveRange"/>.</item>
    /// <item>A forced slot (<c>-botWeapon</c>) is never left voluntarily (only when it is out of ammo).</item>
    /// <item>A passive bot (<c>-bot -strafe</c>, the M6 shooting target) never holds the trigger, presses, reloads or
    /// switches: it keeps its spawned slot and fire mode whatever target it sees.</item>
    /// </list>
    /// </summary>
    public sealed class BotCombat
    {
        /// <summary>A target this close makes the bot switch to its melee weapon, metres (the plan's "melee within 2 m").</summary>
        public const float MeleeRange = 2f;

        /// <summary>Beyond this the bot switches back from melee to the gun it held, metres.</summary>
        public const float MeleeLeaveRange = 3.5f;

        public const int MinBurstTicks = 8;
        public const int MaxBurstTicks = 24;
        public const int MinPauseTicks = 6;
        public const int MaxPauseTicks = 20;

        /// <summary>Every this many spells (without a forced slot) the bot switches to its next gun.</summary>
        public const int VoluntarySwitchEverySpells = 5;

        private readonly System.Random _random;
        private readonly BotCombatStats _stats;
        private readonly int _forcedSlot;
        private readonly bool _passive;
        private bool _started;
        private byte _slot;
        private int _returnSlot = -1;
        private byte _triggerSeq;
        private byte _reloadSeq;
        private bool _wasHeld;
        private FireMode _mode = FireMode.Auto;
        private int _burstLeft;
        private int _pauseLeft;

        /// <param name="seed">Own random stream (burst and pause lengths).</param>
        /// <param name="forcedSlot">The slot to keep (-1 = none: voluntary and melee switches).</param>
        /// <param name="stats">Where the counters go (shared across respawns by the caller); null = a private one.</param>
        /// <param name="passive">Never fire or switch (the <c>-strafe</c> target).</param>
        public BotCombat(int seed, int forcedSlot = -1, BotCombatStats stats = null, bool passive = false)
        {
            _random = new System.Random(unchecked(seed * 389 + 61));
            _forcedSlot = forcedSlot;
            _passive = passive;
            _stats = stats ?? new BotCombatStats();
        }

        /// <summary>This bot never fires or switches (<c>-bot -strafe</c>).</summary>
        public bool Passive => _passive;

        public BotCombatStats Stats => _stats;

        /// <summary>The slot the bot asks for.</summary>
        public int RequestedSlot => _slot;

        /// <summary>The last <see cref="Plan"/> fired at a target (held trigger in a burst).</summary>
        public bool Engaged { get; private set; }

        /// <summary>The trigger is held in the planned input.</summary>
        public bool TriggerHeld { get; private set; }

        /// <summary>
        /// Before a tick: <paramref name="input"/> (the input source's) with the weapon byte and the trigger decided from the
        /// predicted <paramref name="state"/> (before this tick), the owner's <paramref name="loadout"/> and the target.
        /// An unarmed state passes the input unchanged.
        /// </summary>
        public PlayerInput Plan(PlayerInput input, in MotorState state, in WeaponLoadout loadout, in BotTarget target)
        {
            Engaged = false;
            if (_passive)
            {
                // The M6 target: no trigger, no presses, no reload, no switch; the weapon byte keeps the spawned slot and
                // mode (the first plan's), so nothing the input source sends can start a shot or a switch.
                input.Buttons &= ~PlayerButtons.Trigger;
                TriggerHeld = false;
                if (state.Armed)
                {
                    if (!_started)
                    {
                        _started = true;
                        _slot = state.Weapon.Slot;
                        _mode = state.Weapon.Mode;
                    }

                    input.Weapon = new WeaponInput
                    {
                        RequestedSlot = _slot,
                        RequestedFireMode = _mode,
                        TriggerSeq = state.Weapon.SeenTriggerSeq,
                        ReloadSeq = state.Weapon.SeenReloadSeq,
                    }.Pack();
                }

                return input;
            }

            if (!state.Armed)
            {
                TriggerHeld = input.Has(PlayerButtons.Trigger);
                return input;
            }

            var weapon = state.Weapon;
            if (!_started)
            {
                _started = true;
                _slot = _forcedSlot >= 0 && loadout.Has(_forcedSlot) ? (byte)_forcedSlot : weapon.Slot;
            }

            if (!loadout.Has(_slot))
            {
                TakeAnyWeapon(loadout, weapon.Slot); // it was dropped or moved away (ADR 007)
            }

            var meleeSlot = MeleeSlot(loadout);
            PlanMelee(loadout, target, meleeSlot);

            var active = loadout.Get(weapon.Slot);
            var settings = active.Settings;
            var inRange = target.Exists && target.Distance <= (settings.IsMelee ? MeleeRange : settings.MaxRangeCm / 100f);
            var engageable = target.Exists && target.Visible && target.CanAim;
            bool want;
            if (inRange && engageable && weapon.Slot == _slot)
            {
                want = Burst();
                Engaged = want;
                if (want)
                {
                    _stats.EngagedTicks++;
                }
            }
            else
            {
                _burstLeft = 0;
                _pauseLeft = 0;
                want = input.Has(PlayerButtons.Trigger);
            }

            if (want && target.Exists && !engageable)
            {
                _stats.TriggerDrops++; // round 1 leftover (a): never fire at a target the eye cannot see or the look cannot reach
                want = false;
            }

            if (want && !_wasHeld)
            {
                // A new spell: the next fire mode, and now and then the next gun (slot switches exercised live).
                _mode = (_stats.Spells++ % 4) switch { 2 => FireMode.Burst, 3 => FireMode.Semi, _ => FireMode.Auto };
                if (_forcedSlot < 0 && _returnSlot < 0 && _stats.Spells % VoluntarySwitchEverySpells == 0)
                {
                    SwitchToNextGun(loadout, weapon.Slot);
                }

                Press(weapon);
            }
            else if (want && (settings.IsMelee || weapon.Mode != FireMode.Auto) && CanAcceptPress(weapon, settings))
            {
                Press(weapon); // Semi, Burst and swings fire one press each
            }

            _wasHeld = want;
            PlanReloadAndSwitch(weapon, loadout);
            input.Buttons = want ? input.Buttons | PlayerButtons.Trigger : input.Buttons & ~PlayerButtons.Trigger;
            TriggerHeld = want;
            input.Weapon = new WeaponInput
            {
                RequestedSlot = _slot,
                RequestedFireMode = _mode,
                TriggerSeq = _triggerSeq,
                ReloadSeq = _reloadSeq,
            }.Pack();
            return input;
        }

        private bool Burst()
        {
            if (_burstLeft > 0)
            {
                if (--_burstLeft == 0)
                {
                    _pauseLeft = _random.Next(MinPauseTicks, MaxPauseTicks + 1);
                }

                return true;
            }

            if (_pauseLeft > 0)
            {
                _pauseLeft--;
                return false;
            }

            _burstLeft = _random.Next(MinBurstTicks, MaxBurstTicks + 1) - 1;
            return true;
        }

        private void Press(in WeaponState weapon)
        {
            if (WeaponInput.Pending(weapon.SeenTriggerSeq, _triggerSeq) != 0)
            {
                return; // one press at a time: the 2-bit counter must never wrap
            }

            _triggerSeq = WeaponInput.NextSeq(_triggerSeq);
            _stats.Presses++;
        }

        private static bool CanAcceptPress(in WeaponState weapon, in WeaponSettings settings) =>
            weapon.Phase == WeaponPhase.Ready && weapon.Stage == 0 && weapon.PhaseTicks == 0 &&
            (settings.IsMelee || weapon.Magazine > 0);

        private static int MeleeSlot(in WeaponLoadout loadout)
        {
            for (var slot = 0; slot < 4; slot++)
            {
                if (loadout.Has(slot) && loadout.Get(slot).Settings.IsMelee)
                {
                    return slot;
                }
            }

            return -1;
        }

        private void PlanMelee(in WeaponLoadout loadout, in BotTarget target, int meleeSlot)
        {
            if (_forcedSlot >= 0 || meleeSlot < 0)
            {
                return;
            }

            if (_slot != meleeSlot && target.Exists && target.Distance <= MeleeRange)
            {
                _returnSlot = _slot;
                _slot = (byte)meleeSlot;
                _stats.Switches++;
                _stats.MeleeSwitches++;
                return;
            }

            if (_slot == meleeSlot && _returnSlot >= 0 && (!target.Exists || target.Distance > MeleeLeaveRange))
            {
                if (HasAmmo(loadout, _returnSlot, -1, 0))
                {
                    _slot = (byte)_returnSlot;
                    _stats.Switches++;
                }

                _returnSlot = -1;
            }
        }

        private void TakeAnyWeapon(in WeaponLoadout loadout, int activeSlot)
        {
            _returnSlot = -1;
            for (var slot = 0; slot < 4; slot++)
            {
                // In slot order, so the melee weapon only without a gun that can fire.
                if (HasAmmo(loadout, slot, activeSlot, 0))
                {
                    _slot = (byte)slot;
                    _stats.Switches++;
                    return;
                }
            }
        }

        private void SwitchToNextGun(in WeaponLoadout loadout, int activeSlot)
        {
            for (var i = 1; i < 4; i++)
            {
                var next = (_slot + i) & 3;
                if (loadout.Has(next) && !loadout.Get(next).Settings.IsMelee && HasAmmo(loadout, next, activeSlot, 0))
                {
                    _slot = (byte)next;
                    _stats.Switches++;
                    return;
                }
            }
        }

        /// <summary>A gun in <paramref name="slot"/> with rounds (its holstered magazine, or the active one) or reserve.</summary>
        private static bool HasAmmo(in WeaponLoadout loadout, int slot, int activeSlot, int activeMagazine)
        {
            var entry = loadout.Get(slot);
            return entry.HasWeapon && (entry.Settings.IsMelee || entry.Reserve > 0 ||
                                       (slot == activeSlot ? activeMagazine : entry.Magazine) > 0);
        }

        private void PlanReloadAndSwitch(in WeaponState weapon, in WeaponLoadout loadout)
        {
            if (weapon.Phase != WeaponPhase.Ready || weapon.Slot != _slot || weapon.Magazine > 0)
            {
                return;
            }

            var active = loadout.Get(weapon.Slot);
            if (active.Settings.IsMelee)
            {
                return;
            }

            if (active.Reserve > 0)
            {
                if (WeaponInput.Pending(weapon.SeenReloadSeq, _reloadSeq) == 0)
                {
                    _reloadSeq = WeaponInput.NextSeq(_reloadSeq);
                    _stats.Reloads++;
                }

                return;
            }

            // Out of ammo for this weapon (a forced slot too): the next slot that has some, else the melee weapon.
            for (var i = 1; i < 4; i++)
            {
                var next = (weapon.Slot + i) & 3;
                if (HasAmmo(loadout, next, weapon.Slot, weapon.Magazine))
                {
                    _slot = (byte)next;
                    _stats.Switches++;
                    return;
                }
            }
        }
    }
}
