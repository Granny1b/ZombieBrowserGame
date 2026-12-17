namespace Game.Net.Combat
{
    /// <summary>
    /// The pure, integer weapon step (ADR 005 W1, W3, W4, "Rules in WeaponSimulation.Step"). Runs after the motor step in
    /// the same predicted tick, on the owner and on the server, so the server's own step decides that a shot happened
    /// (W2). Deterministic from (<see cref="WeaponState"/>, <see cref="WeaponInput"/>, <see cref="WeaponLoadout"/>,
    /// <see cref="WeaponContext"/>): a replay from a reconciled state reproduces every field bit for bit.
    /// <para>
    /// Order within a tick: (1) the running stage's timer counts down and finishes (reload rounds, holster, equip, swing
    /// stages, burst cooldown); (2) a slot request starts a switch (from Ready or a reload, which it cancels); (3) the
    /// fire mode follows the request when ready and no burst runs; (4) one reload press; (5) the trigger (one press per
    /// tick, held trigger for Auto, the running burst); (6) the fire credit advances (<see cref="FireTiming.Advance"/>); (7) the spray index recovers while the
    /// trigger is up.
    /// </para>
    /// <para>
    /// Presses: a Semi/Burst press waits while the credit or the burst cooldown is not ready (two taps on consecutive ticks
    /// both fire, the second when the rate allows); a press on an empty magazine is a dry fire; presses during a reload,
    /// a switch or a swing are dropped, except that a press during a per-shell reload ends it (the end stage plays, then
    /// the press fires). Sprinting drops presses (the motor never sprints with Trigger held). So does a safe zone
    /// (<see cref="WeaponContext.NoAttack"/>), which also ends a running burst and does not let a press end a reload.
    /// </para>
    /// </summary>
    public static class WeaponSimulation
    {
        /// <summary>
        /// Whether the weapon step runs for a tick (ADR 005 W3, D8): never while dead, never on a server fallback tick (no
        /// received input: the server never fires or spends ammo on a tick the client never sent; the step is frozen),
        /// never during a vault tick.
        /// </summary>
        public static bool Runs(bool alive, bool inputReceived, bool vaultTick) => alive && inputReceived && !vaultTick;

        public static WeaponStepResult Step(ref WeaponState state, in WeaponInput input, in WeaponLoadout loadout,
            in WeaponContext context)
        {
            var result = default(WeaponStepResult);
            if (!loadout.Has(state.Slot))
            {
                // Empty hands (the weapon was dropped or never there): presses are consumed, and asking for a slot that holds
                // a weapon takes it out. There is nothing to put away first, but the interval of the last shot still runs.
                if (state.PhaseTicks > 0)
                {
                    state.PhaseTicks--;
                }

                state.SeenTriggerSeq = (byte)(input.TriggerSeq & 3);
                state.SeenReloadSeq = (byte)(input.ReloadSeq & 3);
                var wanted = input.RequestedSlot & 3;
                if (wanted != state.Slot && loadout.Has(wanted))
                {
                    TakeOut(ref state, wanted, loadout, state.PhaseTicks);
                    state.Mode = loadout.Get(wanted).Settings.ModeOrDefault(input.RequestedFireMode);
                }

                return result;
            }

            // (1) Timers.
            if (state.PhaseTicks > 0)
            {
                state.PhaseTicks--;
                if (state.PhaseTicks == 0)
                {
                    FinishStage(ref state, ref result, input, loadout);
                }
            }

            var settings = loadout.Get(state.Slot).Settings;

            // (2) Slot change.
            var requestedSlot = input.RequestedSlot & 3;
            if (requestedSlot != state.Slot && loadout.Has(requestedSlot) &&
                (state.Phase == WeaponPhase.Ready || state.Phase == WeaponPhase.Reloading))
            {
                result.ReloadCancelled = state.Phase == WeaponPhase.Reloading;
                state.Phase = WeaponPhase.Switching;
                state.Stage = WeaponState.StageHolster;
                state.PhaseTicks = PhaseTicks(settings.HolsterTicks);
            }

            // (3) Fire mode.
            if (state.Phase == WeaponPhase.Ready && state.Stage == 0 && input.RequestedFireMode != state.Mode &&
                settings.Supports(input.RequestedFireMode))
            {
                state.Mode = input.RequestedFireMode;
                result.ModeChanged = true;
            }

            // (4) Reload press.
            if (WeaponInput.Pending(state.SeenReloadSeq, input.ReloadSeq) > 0)
            {
                state.SeenReloadSeq = WeaponInput.NextSeq(state.SeenReloadSeq);
                var reserve = loadout.Get(state.Slot).Reserve;
                if (state.Phase == WeaponPhase.Ready && state.Stage == 0 && !settings.IsMelee &&
                    state.Magazine < settings.MagazineSize && reserve > 0)
                {
                    StartReload(ref state, ref result, settings);
                }
            }

            // (5) Trigger.
            var fired = settings.IsMelee
                ? Swing(ref state, ref result, input, context, settings)
                : Shoot(ref state, ref result, input, context, settings);

            // (6) Credit.
            var held = state.Phase == WeaponPhase.Ready && (input.Trigger || state.Stage > 0) && !settings.IsMelee;
            state.Credit = FireTiming.Advance(state.Credit, settings.RateFor(state.Mode), held,
                fired || result.SwingStarted);

            // (7) Recovery while the trigger is up (and no burst runs): a held spray keeps its index.
            if (!fired && !held && !input.Trigger && state.SprayIndex > 0 && settings.RecoveryPerSecond > 0)
            {
                var sub = state.RecoverySub + settings.RecoveryPerSecond;
                var recovered = sub / CombatUnits.TickRate;
                sub -= recovered * CombatUnits.TickRate;
                var index = state.SprayIndex - recovered;
                state.SprayIndex = (byte)(index > 0 ? index : 0);
                state.RecoverySub = (byte)(state.SprayIndex > 0 ? sub : 0);
            }

            // Melee: report the active tick after every transition of this tick.
            if (state.Phase == WeaponPhase.Swing && state.Stage == WeaponState.StageActive && state.PhaseTicks > 0)
            {
                result.SwingActive = true;
                result.SwingActiveIndex = (byte)(PhaseTicks(settings.ActiveTicks) - state.PhaseTicks);
            }

            return result;
        }

        /// <summary>
        /// Whatever <paramref name="slot"/> holds now comes into the hands: the equip time and a weapon at rest, or empty
        /// hands. The press counters go on.
        /// </summary>
        /// <param name="busyTicks">
        /// <see cref="BusyTicks"/> of what was in the hands before: the next weapon is not ready any sooner, so moving a weapon
        /// to another slot (or dropping it and taking it back) never shortens the time between two shots.
        /// </param>
        public static void TakeOut(ref WeaponState state, int slot, in WeaponLoadout loadout, int busyTicks)
        {
            var entry = loadout.Get(slot);
            var next = WeaponState.Empty(slot);
            next.SeenTriggerSeq = state.SeenTriggerSeq;
            next.SeenReloadSeq = state.SeenReloadSeq;
            if (entry.HasWeapon)
            {
                next.Magazine = entry.Magazine;
                next.Mode = entry.Settings.DefaultFireMode;
                next.Phase = WeaponPhase.Switching;
                next.Stage = WeaponState.StageEquip;
                next.PhaseTicks = PhaseTicks(entry.Settings.EquipTicks > busyTicks ? entry.Settings.EquipTicks : busyTicks);
            }
            else if (busyTicks > 0)
            {
                next.PhaseTicks = PhaseTicks(busyTicks); // empty hands, counted down by Step
            }

            state = next;
        }

        /// <summary>
        /// After a step: the ticks until the hands could shoot again at the earliest, when the weapon in them goes away now.
        /// 0 for a weapon at rest; a reload that ends this way costs nothing more.
        /// </summary>
        public static int BusyTicks(in WeaponState state, in WeaponLoadout loadout)
        {
            var busy = state.Phase == WeaponPhase.Reloading ? 0 : state.PhaseTicks;
            if (!loadout.Has(state.Slot) || FireTiming.CanShoot(state.Credit))
            {
                return busy;
            }

            // The credit grows at the end of every step and is read in the next one: + 1.
            var rate = loadout.Get(state.Slot).Settings.RateFor(state.Mode);
            var interval = rate > 0 ? (FireTiming.CreditPerShot - state.Credit + rate - 1) / rate + 1 : 0;
            return interval > busy ? interval : busy;
        }

        private static bool Shoot(ref WeaponState state, ref WeaponStepResult result, in WeaponInput input,
            in WeaponContext context, in WeaponSettings settings)
        {
            var pending = WeaponInput.Pending(state.SeenTriggerSeq, input.TriggerSeq) > 0;
            if (context.NoAttack)
            {
                Drop(ref state, input, pending); // all of them, or the last ones would fire behind the border
                pending = false;
            }

            if (state.Phase == WeaponPhase.Reloading)
            {
                if (settings.PerShellReload)
                {
                    // A press ends a shell-by-shell reload after the current step (the end stage, e.g. the pump), then fires.
                    if (pending && (state.Stage == WeaponState.StageShellStart || state.Stage == WeaponState.StageShellRound))
                    {
                        state.Stage = WeaponState.StageShellEnd;
                        state.PhaseTicks = PhaseTicks(settings.ReloadEndTicks);
                    }

                    return false; // the press waits
                }

                Drop(ref state, input, pending);
                return false;
            }

            if (state.Phase != WeaponPhase.Ready)
            {
                Drop(ref state, input, pending);
                return false;
            }

            if (context.NoAttack)
            {
                if (state.Stage > 0)
                {
                    EndBurst(ref state, settings);
                }

                return false; // not even the click of an empty magazine
            }

            var cooling = state.PhaseTicks > 0; // burst cooldown
            if (state.Stage > 0)
            {
                // A burst is running: it fires its shots at the burst rate whatever the trigger does.
                if (state.Magazine == 0)
                {
                    EndBurst(ref state, settings);
                    return false;
                }

                if (!context.Sprinting && FireTiming.CanShoot(state.Credit))
                {
                    Fire(ref state, ref result);
                    state.Stage--;
                    if (state.Stage == 0)
                    {
                        EndBurst(ref state, settings);
                    }

                    return true;
                }

                return false;
            }

            if (pending && state.Magazine == 0)
            {
                state.SeenTriggerSeq = WeaponInput.NextSeq(state.SeenTriggerSeq);
                result.DryFire = true;
                return false;
            }

            if (context.Sprinting)
            {
                Drop(ref state, input, pending);
                return false;
            }

            if (state.Mode == FireMode.Auto)
            {
                // Held trigger fires; presses only matter for the dry fire above.
                state.SeenTriggerSeq = (byte)(input.TriggerSeq & 3);
                if (input.Trigger && !cooling && state.Magazine > 0 && FireTiming.CanShoot(state.Credit))
                {
                    Fire(ref state, ref result);
                    return true;
                }

                return false;
            }

            if (!pending || cooling || !FireTiming.CanShoot(state.Credit))
            {
                return false; // nothing pressed, or the press waits for the rate / the burst cooldown
            }

            state.SeenTriggerSeq = WeaponInput.NextSeq(state.SeenTriggerSeq);
            Fire(ref state, ref result);
            if (state.Mode == FireMode.Burst)
            {
                var left = settings.BurstCount - 1;
                state.Stage = (byte)(left < 0 ? 0 : left > 3 ? 3 : left);
                if (state.Stage == 0)
                {
                    EndBurst(ref state, settings);
                }
            }

            return true;
        }

        private static bool Swing(ref WeaponState state, ref WeaponStepResult result, in WeaponInput input,
            in WeaponContext context, in WeaponSettings settings)
        {
            var pending = WeaponInput.Pending(state.SeenTriggerSeq, input.TriggerSeq) > 0;
            if (!pending)
            {
                return false;
            }

            if (state.Phase != WeaponPhase.Ready || context.Sprinting || context.NoAttack)
            {
                state.SeenTriggerSeq = WeaponInput.NextSeq(state.SeenTriggerSeq); // dropped mid-swing, switching, sprinting, in a safe zone
                return false;
            }

            if (state.PhaseTicks > 0 || !FireTiming.CanShoot(state.Credit))
            {
                return false; // waits for the swing rate
            }

            state.SeenTriggerSeq = WeaponInput.NextSeq(state.SeenTriggerSeq);
            state.Credit = (ushort)(state.Credit - FireTiming.CreditPerShot);
            state.Phase = WeaponPhase.Swing;
            state.Stage = WeaponState.StageWindup;
            state.PhaseTicks = PhaseTicks(settings.WindupTicks);
            result.SwingStarted = true;
            return false;
        }

        private static void Fire(ref WeaponState state, ref WeaponStepResult result)
        {
            result.Fired = true;
            result.ShotSprayIndex = state.SprayIndex;
            state.Credit = (ushort)(state.Credit - FireTiming.CreditPerShot);
            state.Magazine--;
            if (state.SprayIndex < byte.MaxValue)
            {
                state.SprayIndex++;
            }

            state.RecoverySub = 0;
        }

        private static void EndBurst(ref WeaponState state, in WeaponSettings settings)
        {
            state.Stage = 0;
            var cooldown = settings.BurstCooldownTicks; // may be 0 (no cooldown beyond the rate)
            state.PhaseTicks = (byte)(cooldown < 0 ? 0 : cooldown > CombatUnits.MaxPhaseTicks ? CombatUnits.MaxPhaseTicks : cooldown);
        }

        /// <summary>Consumes every pending press without effect.</summary>
        private static void Drop(ref WeaponState state, in WeaponInput input, bool pending)
        {
            if (pending)
            {
                state.SeenTriggerSeq = (byte)(input.TriggerSeq & 3);
            }
        }

        private static void StartReload(ref WeaponState state, ref WeaponStepResult result, in WeaponSettings settings)
        {
            state.Phase = WeaponPhase.Reloading;
            result.ReloadStarted = true;
            if (settings.PerShellReload)
            {
                state.Stage = WeaponState.StageShellStart;
                state.PhaseTicks = PhaseTicks(settings.ReloadStartTicks);
            }
            else
            {
                state.Stage = WeaponState.StageReloadWhole;
                state.PhaseTicks = PhaseTicks(state.Magazine == 0 ? settings.ReloadEmptyTicks : settings.ReloadTacticalTicks);
            }
        }

        /// <summary>The running stage's timer reached 0.</summary>
        private static void FinishStage(ref WeaponState state, ref WeaponStepResult result, in WeaponInput input,
            in WeaponLoadout loadout)
        {
            var slot = loadout.Get(state.Slot);
            var settings = slot.Settings;
            switch (state.Phase)
            {
                case WeaponPhase.Ready:
                    return; // burst cooldown over

                case WeaponPhase.Reloading:
                    FinishReloadStage(ref state, ref result, settings, slot.Reserve);
                    return;

                case WeaponPhase.Switching:
                    if (state.Stage == WeaponState.StageHolster)
                    {
                        result.Holstered = true;
                        result.HolsteredSlot = state.Slot;
                        result.HolsteredMagazine = state.Magazine;
                        var next = input.RequestedSlot & 3;
                        if (next != state.Slot && loadout.Has(next))
                        {
                            // A different weapon comes out: it starts at rest. The fire rate across a switch is then
                            // bounded by the old weapon's holster plus its own equip on the way back, which
                            // WeaponDefinition.Validate requires to be at least one shot interval of its slowest mode.
                            state.Slot = (byte)next;
                            state.Magazine = loadout.Get(next).Magazine;
                            settings = loadout.Get(next).Settings;
                            state.Credit = WeaponState.RestCredit;
                            state.SprayIndex = 0;
                            state.RecoverySub = 0;
                        }

                        // Cancelled back to the same slot (the request returned before the holster ended): the same
                        // weapon is equipped again and keeps its credit, spray index and recovery counter, so a
                        // switch request never refills the fire rate or skips the recoil pattern (review auth-1).
                        state.Mode = settings.ModeOrDefault(input.RequestedFireMode);
                        state.Stage = WeaponState.StageEquip;
                        state.PhaseTicks = PhaseTicks(settings.EquipTicks);
                    }
                    else
                    {
                        state.Phase = WeaponPhase.Ready;
                        state.Stage = 0;
                        result.Equipped = true;
                    }

                    return;

                case WeaponPhase.Swing:
                    if (state.Stage == WeaponState.StageWindup)
                    {
                        state.Stage = WeaponState.StageActive;
                        state.PhaseTicks = PhaseTicks(settings.ActiveTicks);
                    }
                    else if (state.Stage == WeaponState.StageActive)
                    {
                        state.Stage = WeaponState.StageRecovery;
                        state.PhaseTicks = PhaseTicks(settings.RecoveryTicks);
                    }
                    else
                    {
                        state.Phase = WeaponPhase.Ready;
                        state.Stage = 0;
                    }

                    return;
            }
        }

        private static void FinishReloadStage(ref WeaponState state, ref WeaponStepResult result,
            in WeaponSettings settings, int reserve)
        {
            var capacity = settings.MagazineSize;
            switch (state.Stage)
            {
                case WeaponState.StageShellStart:
                    NextShellStep(ref state, settings, reserve);
                    return;

                case WeaponState.StageShellRound:
                    if (state.Magazine < capacity && reserve > 0)
                    {
                        state.Magazine++;
                        result.RoundsLoaded = 1;
                    }

                    NextShellStep(ref state, settings, reserve - result.RoundsLoaded);
                    return;

                case WeaponState.StageShellEnd:
                    state.Phase = WeaponPhase.Ready;
                    state.Stage = 0;
                    return;

                default:
                {
                    var rounds = capacity - state.Magazine;
                    if (rounds > reserve)
                    {
                        rounds = reserve;
                    }

                    if (rounds > 0)
                    {
                        state.Magazine = (byte)(state.Magazine + rounds);
                        result.RoundsLoaded = (byte)rounds;
                    }

                    state.Phase = WeaponPhase.Ready;
                    state.Stage = 0;
                    return;
                }
            }
        }

        private static void NextShellStep(ref WeaponState state, in WeaponSettings settings, int reserveLeft)
        {
            if (state.Magazine < settings.MagazineSize && reserveLeft > 0)
            {
                state.Stage = WeaponState.StageShellRound;
                state.PhaseTicks = PhaseTicks(settings.ReloadPerRoundTicks);
            }
            else
            {
                state.Stage = WeaponState.StageShellEnd;
                state.PhaseTicks = PhaseTicks(settings.ReloadEndTicks);
            }
        }

        /// <summary>A stage duration as the state's byte: at least 1 tick (a stage always takes a tick), at most 255.</summary>
        private static byte PhaseTicks(int ticks) => (byte)(ticks < 1 ? 1 : ticks > CombatUnits.MaxPhaseTicks ? CombatUnits.MaxPhaseTicks : ticks);
    }
}
