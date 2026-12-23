using System;

namespace Game.Net.Combat
{
    /// <summary>
    /// The predicted, reconciled state of the active weapon (ADR 005 W1, "The model"). Integer only, so a replay is
    /// bit-identical on every platform (G2). Holstered magazines and reserve ammo are not here: they are server-owned and
    /// reach the owner through <see cref="WeaponLoadout"/> (the <c>WeaponInventory</c> message).
    /// <para>
    /// Wire (<c>MotorStateCodec</c> flag bit 7, part of <c>MotorState.Weapon</c>): a 3 B core (<see cref="Slot"/>, <see cref="Mode"/>,
    /// <see cref="Phase"/>, <see cref="Magazine"/>, the two seen press counters) and a 5 B timer block that is omitted
    /// only when every timer field is at its rest value (<see cref="TimersAtRest"/>).
    /// </para>
    /// </summary>
    public struct WeaponState : IEquatable<WeaponState>
    {
        /// <summary>The credit of a weapon at rest: one shot's worth (ready to fire at once; ADR 005 W4).</summary>
        public const ushort RestCredit = FireTiming.CreditPerShot;

        /// <summary>Stages of <see cref="WeaponPhase.Reloading"/> (<see cref="Stage"/>).</summary>
        public const byte StageReloadWhole = 0, StageShellStart = 1, StageShellRound = 2, StageShellEnd = 3;

        /// <summary>Stages of <see cref="WeaponPhase.Switching"/>.</summary>
        public const byte StageHolster = 0, StageEquip = 1;

        /// <summary>Stages of <see cref="WeaponPhase.Swing"/>.</summary>
        public const byte StageWindup = 0, StageActive = 1, StageRecovery = 2;

        /// <summary>Active slot (0..3, <see cref="WeaponSlot"/>).</summary>
        public byte Slot;

        public FireMode Mode;
        public WeaponPhase Phase;

        /// <summary>Rounds in the active weapon's magazine.</summary>
        public byte Magazine;

        /// <summary>The last <see cref="WeaponInput.TriggerSeq"/> press consumed (2 bits).</summary>
        public byte SeenTriggerSeq;

        /// <summary>The last <see cref="WeaponInput.ReloadSeq"/> press consumed (2 bits).</summary>
        public byte SeenReloadSeq;

        // ------------------------------------------------------------------ timer block (rest: 1800, 0, 0, 0, 0)

        /// <summary>
        /// Ticks left in the current stage of <see cref="Phase"/>; in <see cref="WeaponPhase.Ready"/> the burst cooldown, with
        /// empty hands what is left of the last shot's interval.
        /// </summary>
        public byte PhaseTicks;

        /// <summary>Fire credit in 1/1800 shots (<see cref="FireTiming"/>): at most 1800 + RPM (3600).</summary>
        public ushort Credit;

        /// <summary>Shots in the current spray (recoil pattern position and bloom), saturating at 255.</summary>
        public byte SprayIndex;

        /// <summary>Recovery remainder, 1/30 spray-index units (0..29; 6 bits on the wire).</summary>
        public byte RecoverySub;

        /// <summary>
        /// 2 bits: in <see cref="WeaponPhase.Ready"/> the shots left in the running burst (ADR 005 "burstLeft"); in the
        /// other phases which stage of it runs (<see cref="StageShellStart"/>, <see cref="StageEquip"/>, ...).
        /// </summary>
        public byte Stage;

        /// <summary>Every timer field at its rest value: the wire omits the timer block and the reader restores exactly these.</summary>
        public bool TimersAtRest =>
            Credit == RestCredit && PhaseTicks == 0 && SprayIndex == 0 && RecoverySub == 0 && Stage == 0;

        /// <summary>A burst is running (shots left to fire).</summary>
        public bool BurstRunning => Phase == WeaponPhase.Ready && Stage > 0;

        /// <summary>
        /// A fresh weapon state for a spawn: <paramref name="slot"/> equipped and ready, with <paramref name="magazine"/>
        /// rounds, the weapon's default mode and the press counters the client starts with (0).
        /// </summary>
        public static WeaponState Spawn(WeaponSlot slot, in WeaponSettings settings, int magazine) => new WeaponState
        {
            Slot = (byte)slot,
            Mode = settings.DefaultFireMode,
            Phase = WeaponPhase.Ready,
            Magazine = (byte)Math.Max(0, Math.Min(magazine, byte.MaxValue)),
            Credit = RestCredit,
        };

        /// <summary>Empty hands at <paramref name="slot"/>: no weapon there, every timer at rest.</summary>
        public static WeaponState Empty(int slot) => new WeaponState { Slot = (byte)(slot & 3), Credit = RestCredit };

        public bool Equals(WeaponState o) =>
            Slot == o.Slot && Mode == o.Mode && Phase == o.Phase && Magazine == o.Magazine &&
            SeenTriggerSeq == o.SeenTriggerSeq && SeenReloadSeq == o.SeenReloadSeq && PhaseTicks == o.PhaseTicks &&
            Credit == o.Credit && SprayIndex == o.SprayIndex && RecoverySub == o.RecoverySub && Stage == o.Stage;

        public override bool Equals(object obj) => obj is WeaponState other && Equals(other);

        public override int GetHashCode()
        {
            var h = StableHash.Begin();
            h = StableHash.Add(h, Slot | (int)Mode << 8 | (int)Phase << 16 | Magazine << 24);
            h = StableHash.Add(h, SeenTriggerSeq | SeenReloadSeq << 8 | PhaseTicks << 16 | Stage << 24);
            return (int)StableHash.Add(h, Credit | SprayIndex << 16 | RecoverySub << 24);
        }

        public override string ToString() =>
            $"slot {Slot} {Mode} {Phase}/{Stage} mag {Magazine} seen {SeenTriggerSeq}/{SeenReloadSeq} phaseTicks {PhaseTicks} " +
            $"credit {Credit} spray {SprayIndex}+{RecoverySub}/30";
    }

    /// <summary>
    /// The weapon part of one tick of input (ADR 005 W3), on the wire as <see cref="PlayerButtons"/> value 4 (Trigger,
    /// held and latched) plus one byte (<see cref="Pack"/>). Never a toggle or an edge: slot and fire mode are absolute,
    /// presses are rolling 2-bit counters the sampler increments in Update, so a lost input is recovered by the next one
    /// and a repeated one adds nothing.
    /// </summary>
    public struct WeaponInput : IEquatable<WeaponInput>
    {
        /// <summary>Trigger held at the tick or pressed at any time during it (latched).</summary>
        public bool Trigger;

        /// <summary>The slot the player wants (absolute, 0..3).</summary>
        public byte RequestedSlot;

        /// <summary>The fire mode the player wants (absolute; ignored when the weapon does not support it).</summary>
        public FireMode RequestedFireMode;

        /// <summary>Rolling trigger press counter (2 bits).</summary>
        public byte TriggerSeq;

        /// <summary>Rolling reload press counter (2 bits).</summary>
        public byte ReloadSeq;

        /// <summary>slot 2 b | mode 2 b | triggerSeq 2 b | reloadSeq 2 b (the input's weapon byte).</summary>
        public byte Pack() => (byte)((RequestedSlot & 3) | ((int)RequestedFireMode & 3) << 2 | (TriggerSeq & 3) << 4 |
                                     (ReloadSeq & 3) << 6);

        public static WeaponInput Unpack(byte packed, bool trigger) => new WeaponInput
        {
            Trigger = trigger,
            RequestedSlot = (byte)(packed & 3),
            RequestedFireMode = (FireMode)((packed >> 2) & 3),
            TriggerSeq = (byte)((packed >> 4) & 3),
            ReloadSeq = (byte)((packed >> 6) & 3),
        };

        /// <summary>
        /// What a server fallback tick would carry (ADR 005 W3, D8): no Trigger, counters, slot and mode unchanged. The weapon
        /// step does not run on fallback ticks at all (<see cref="WeaponSimulation.Runs"/>); this keeps a repeated input
        /// harmless for anything else that reads it.
        /// </summary>
        public static WeaponInput Fallback(in WeaponInput last)
        {
            var input = last;
            input.Trigger = false;
            return input;
        }

        /// <summary>The next value of a 2-bit press counter.</summary>
        public static byte NextSeq(byte seq) => (byte)((seq + 1) & 3);

        /// <summary>Presses not consumed yet: (now - seen) mod 4.</summary>
        public static int Pending(byte seen, byte now) => (now - seen) & 3;

        public bool Equals(WeaponInput o) => Trigger == o.Trigger && Pack() == o.Pack();
        public override bool Equals(object obj) => obj is WeaponInput other && Equals(other);
        public override int GetHashCode() => Pack() | (Trigger ? 256 : 0);
    }

    /// <summary>
    /// What the owner and the server know about the player's weapons besides <see cref="WeaponState"/> (ADR 005 W1): per
    /// slot the baked settings, the holstered magazine and the reserve of the slot's ammo. Server-owned; the owner has
    /// its last-known values. Read-only for <see cref="WeaponSimulation.Step"/>, which reports changes in
    /// <see cref="WeaponStepResult"/> for the caller to apply (reloads transfer from the reserve, a holster stores the
    /// magazine).
    /// </summary>
    public struct WeaponLoadout
    {
        public WeaponSlotLoadout Primary;
        public WeaponSlotLoadout Secondary;
        public WeaponSlotLoadout Sidearm;
        public WeaponSlotLoadout Melee;

        public WeaponSlotLoadout Get(int slot) => (slot & 3) switch
        {
            0 => Primary,
            1 => Secondary,
            2 => Sidearm,
            _ => Melee,
        };

        public void Set(int slot, in WeaponSlotLoadout value)
        {
            switch (slot & 3)
            {
                case 0: Primary = value; break;
                case 1: Secondary = value; break;
                case 2: Sidearm = value; break;
                default: Melee = value; break;
            }
        }

        public bool Has(int slot) => Get(slot).HasWeapon;

        /// <summary>The catalog index of the weapon in <paramref name="slot"/>, -1 when there is none.</summary>
        public int WeaponIndexAt(int slot)
        {
            var entry = Get(slot);
            return entry.HasWeapon ? entry.WeaponIndex : -1;
        }

        /// <summary>Spare rounds of an ammo key; 0 when no slot loads it.</summary>
        public int ReserveOf(int ammoKey)
        {
            for (var i = 0; i < 4; i++)
            {
                var entry = Get(i);
                if (entry.HasWeapon && entry.AmmoKey == ammoKey)
                {
                    return entry.Reserve;
                }
            }

            return 0;
        }

        /// <summary>
        /// Applies a step's inventory changes (the caller's bookkeeping: tests, the server, the owner's last-known values):
        /// rounds loaded leave the reserve of the active slot's ammo (every slot that loads the same ammo shares it), a
        /// finished holster stores the magazine of the holstered slot.
        /// </summary>
        public void Apply(in WeaponStepResult result, in WeaponState stateBefore)
        {
            if (result.RoundsLoaded > 0)
            {
                var slot = Get(stateBefore.Slot);
                SetReserve(stateBefore.Slot, Math.Max(0, slot.Reserve - result.RoundsLoaded));
            }

            if (result.Holstered)
            {
                var holstered = Get(result.HolsteredSlot);
                holstered.Magazine = result.HolsteredMagazine;
                Set(result.HolsteredSlot, holstered);
            }
        }

        /// <summary>
        /// Sets the reserve of <paramref name="slot"/>'s ammo: every slot with the same <see cref="WeaponSlotLoadout.AmmoKey"/>
        /// (ADR 005 W1: reserve is kept per ammo id) gets it.
        /// </summary>
        public void SetReserve(int slot, int reserve)
        {
            var key = Get(slot).AmmoKey;
            for (var i = 0; i < 4; i++)
            {
                if (i == (slot & 3) || key >= 0 && Get(i).HasWeapon && Get(i).AmmoKey == key)
                {
                    var entry = Get(i);
                    entry.Reserve = reserve;
                    Set(i, entry);
                }
            }
        }

        /// <summary>The changing part (magazines and reserves per slot), for the owner's per-tick history.</summary>
        public LoadoutAmmo GetAmmo() => new LoadoutAmmo
        {
            Magazine0 = Primary.Magazine, Magazine1 = Secondary.Magazine, Magazine2 = Sidearm.Magazine,
            Magazine3 = Melee.Magazine, Reserve0 = Primary.Reserve, Reserve1 = Secondary.Reserve,
            Reserve2 = Sidearm.Reserve, Reserve3 = Melee.Reserve,
        };

        public void SetAmmo(in LoadoutAmmo ammo)
        {
            Primary.Magazine = ammo.Magazine0;
            Secondary.Magazine = ammo.Magazine1;
            Sidearm.Magazine = ammo.Magazine2;
            Melee.Magazine = ammo.Magazine3;
            Primary.Reserve = ammo.Reserve0;
            Secondary.Reserve = ammo.Reserve1;
            Sidearm.Reserve = ammo.Reserve2;
            Melee.Reserve = ammo.Reserve3;
        }

        /// <summary>Any slot has a weapon.</summary>
        public bool Armed => Primary.HasWeapon || Secondary.HasWeapon || Sidearm.HasWeapon || Melee.HasWeapon;

        /// <summary>
        /// The slot after (or, with <paramref name="step"/> -1, before) <paramref name="slot"/> that has a weapon, wrapping;
        /// <paramref name="slot"/> when no other has one (the mouse wheel, ADR 005 W25).
        /// </summary>
        public int CycleSlot(int slot, int step)
        {
            for (var i = 1; i <= 4; i++)
            {
                var next = ((slot + i * (step < 0 ? -1 : 1)) % 4 + 4) % 4;
                if (Has(next))
                {
                    return next;
                }
            }

            return slot & 3;
        }
    }

    /// <summary>
    /// The holstered magazines and reserves of a <see cref="WeaponLoadout"/> (what a step can change), kept per tick by
    /// the owner so a replay after a reconcile starts from the loadout it had after the reconciled tick.
    /// </summary>
    public struct LoadoutAmmo : IEquatable<LoadoutAmmo>
    {
        public byte Magazine0, Magazine1, Magazine2, Magazine3;
        public int Reserve0, Reserve1, Reserve2, Reserve3;

        public byte Magazine(int slot) => (slot & 3) switch { 0 => Magazine0, 1 => Magazine1, 2 => Magazine2, _ => Magazine3 };

        public int Reserve(int slot) => (slot & 3) switch { 0 => Reserve0, 1 => Reserve1, 2 => Reserve2, _ => Reserve3 };

        public bool Equals(LoadoutAmmo o) =>
            Magazine0 == o.Magazine0 && Magazine1 == o.Magazine1 && Magazine2 == o.Magazine2 && Magazine3 == o.Magazine3 &&
            Reserve0 == o.Reserve0 && Reserve1 == o.Reserve1 && Reserve2 == o.Reserve2 && Reserve3 == o.Reserve3;

        public override bool Equals(object obj) => obj is LoadoutAmmo other && Equals(other);

        public override int GetHashCode() =>
            (Magazine0 | Magazine1 << 8 | Magazine2 << 16 | Magazine3 << 24) ^ Reserve0 * 31 ^ Reserve1 * 997 ^
            Reserve2 * 7919 ^ Reserve3 * 104729;
    }

    /// <summary>One slot of <see cref="WeaponLoadout"/>.</summary>
    public struct WeaponSlotLoadout
    {
        public bool HasWeapon;
        public WeaponSettings Settings;

        /// <summary>The magazine while holstered (the active slot's live magazine is <see cref="WeaponState.Magazine"/>).</summary>
        public byte Magazine;

        /// <summary>Reserve rounds of this slot's ammo (shared by slots that load the same ammo id).</summary>
        public int Reserve;

        /// <summary>
        /// Which ammo the slot loads (the catalog's ammo index; -1 = none, e.g. melee): slots with the same key share one
        /// reserve (<see cref="WeaponLoadout.SetReserve"/>).
        /// </summary>
        public int AmmoKey;

        /// <summary>The weapon's catalog index (the wire's weapon index; -1 = unknown).</summary>
        public int WeaponIndex;

        /// <summary>The parts on it (<see cref="FittedParts"/>); their effects are in <see cref="Settings"/> already (ADR 034).</summary>
        public ulong Parts;

        public static WeaponSlotLoadout Of(in WeaponSettings settings, int magazine, int reserve, int ammoKey = -1,
            int weaponIndex = -1) => new WeaponSlotLoadout
        {
            HasWeapon = true,
            Settings = settings,
            Magazine = (byte)Math.Max(0, Math.Min(magazine, byte.MaxValue)),
            Reserve = reserve,
            AmmoKey = ammoKey,
            WeaponIndex = weaponIndex,
        };
    }

    /// <summary>What the motor step decided this tick that the weapon step needs (ADR 005 "Rules in WeaponSimulation.Step").</summary>
    public struct WeaponContext
    {
        /// <summary>The motor sprinted this tick (it never does while Trigger is held): no shot, no swing.</summary>
        public bool Sprinting;

        /// <summary>
        /// The tick began in a safe zone (<see cref="MapInfo.IsSafe"/>): no shot, no swing, and no press is kept for later.
        /// Reloading and switching go on.
        /// </summary>
        public bool NoAttack;
    }

    /// <summary>What happened in one <see cref="WeaponSimulation.Step"/> (events for FX, the server's shot record and the inventory).</summary>
    public struct WeaponStepResult
    {
        /// <summary>A shot left the weapon this tick (at most one per tick).</summary>
        public bool Fired;

        /// <summary>The spray index the shot was fired at (before it was counted): its recoil offset and bloom.</summary>
        public byte ShotSprayIndex;

        /// <summary>A trigger press on an empty magazine (no automatic reload).</summary>
        public bool DryFire;

        /// <summary>A melee swing started (its windup).</summary>
        public bool SwingStarted;

        /// <summary>This tick is an active tick of a melee swing: the server sweeps it.</summary>
        public bool SwingActive;

        /// <summary>0-based index of the active tick (0 .. ActiveTicks - 1).</summary>
        public byte SwingActiveIndex;

        public bool ReloadStarted;

        /// <summary>A reload was cancelled by a switch (no rounds moved).</summary>
        public bool ReloadCancelled;

        /// <summary>Rounds moved from the reserve into the magazine this tick.</summary>
        public byte RoundsLoaded;

        /// <summary>The weapon of <see cref="HolsteredSlot"/> finished holstering with <see cref="HolsteredMagazine"/> rounds.</summary>
        public bool Holstered;

        public byte HolsteredSlot;
        public byte HolsteredMagazine;

        /// <summary>The new weapon finished equipping (ready to fire).</summary>
        public bool Equipped;

        public bool ModeChanged;
    }
}
