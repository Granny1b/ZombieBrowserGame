using System;
using Game.Inventory;

namespace Game.Survival
{
    /// <summary>Whether an item may be used now (ADR 023 S2, S4, D11).</summary>
    public enum UseCheck : byte
    {
        Ok = 0,

        /// <summary>It would do nothing (D11): it is refused and kept.</summary>
        NothingToGain = 1,

        /// <summary>Another use is running.</summary>
        Busy = 2,

        Dead = 3,

        /// <summary>The item has no use time or is not usable: not a timed use.</summary>
        NotTimed = 4,
    }

    /// <summary>Why a running use stopped before its end (Q1). Nothing is used up then.</summary>
    public enum UseCancel : byte
    {
        None = 0,
        Fired = 1,
        Reloading = 2,
        Switching = 3,
        Died = 4,
        Left = 5,

        /// <summary>The player used another item. Not decided by <see cref="UseRules.ShouldCancel"/>: the caller knows.</summary>
        AnotherUse = 6,
    }

    /// <summary>
    /// Timed use (ADR 023 S4, Q1): a bar fills while walking and running go on; firing, reloading or switching weapons cancels
    /// it, getting hit does not. Nothing is used up until the end. Integer only, no allocation.
    /// </summary>
    public static class UseRules
    {
        /// <summary>D11 and S4.2: dead first, then another use, then whether it would do anything.</summary>
        public static UseCheck CanUse(in SurvivalState state, ItemSettings item, int healthCentiHp, int maxHealthCentiHp,
            bool alive)
        {
            if (!alive || healthCentiHp <= 0)
            {
                return UseCheck.Dead;
            }

            if (item == null || !item.Usable || item.UseTicks <= 0)
            {
                return UseCheck.NotTimed;
            }

            if (state.IsUsing)
            {
                return UseCheck.Busy;
            }

            return WouldGain(state, item, healthCentiHp, maxHealthCentiHp) ? UseCheck.Ok : UseCheck.NothingToGain;
        }

        /// <summary>
        /// D11: a bandage helps while bleeding or hurt, beans below full food, water below full water. An item without any
        /// effect never helps.
        /// </summary>
        public static bool WouldGain(in SurvivalState state, ItemSettings item, int healthCentiHp, int maxHealthCentiHp) =>
            item != null && (item.StopsBleeding && state.Bleeding ||
                             item.HealCentiHp > 0 && healthCentiHp < maxHealthCentiHp ||
                             item.FoodPermille > 0 && state.Food < SurvivalSettings.Full ||
                             item.WaterPermille > 0 && state.Water < SurvivalSettings.Full);

        /// <summary>Starts the use; it is done on <see cref="SurvivalState.UseEndTick"/>. Ask <see cref="CanUse"/> first.</summary>
        public static void Begin(ref SurvivalState state, int catalogIndex, ItemSettings item, uint tick, Guid itemId,
            uint handle)
        {
            state.UseItem = catalogIndex;
            state.UseStartTick = tick;
            state.UseEndTick = tick + (uint)(item != null && item.UseTicks > 0 ? item.UseTicks : 0);
            state.UseItemId = itemId;
            state.UseHandle = handle;
        }

        /// <summary>
        /// <paramref name="tick"/> comes after the tick the use started in (wraps like the tick does). Firing, reloading or
        /// switching cancel only from then on: the weapon step of the start tick may have run before the request (S4.3).
        /// </summary>
        public static bool IsAfterStart(in SurvivalState state, uint tick) =>
            state.IsUsing && (int)(tick - state.UseStartTick) > 0;

        /// <summary>The use has run its time on <paramref name="tick"/> (wraps like the tick does).</summary>
        public static bool IsDone(in SurvivalState state, uint tick) => state.IsUsing && (int)(tick - state.UseEndTick) >= 0;

        /// <summary>
        /// What of this tick ends a running use, in this order (Q1, S4.3): death, leaving, firing, reloading, switching.
        /// <see cref="UseCancel.None"/> when nothing does or nothing runs.
        /// </summary>
        public static UseCancel ShouldCancel(in SurvivalState state, bool fired, bool reloading, bool switching, bool died,
            bool left)
        {
            if (!state.IsUsing)
            {
                return UseCancel.None;
            }

            return died ? UseCancel.Died
                : left ? UseCancel.Left
                : fired ? UseCancel.Fired
                : reloading ? UseCancel.Reloading
                : switching ? UseCancel.Switching
                : UseCancel.None;
        }

        /// <summary>Stops the use; nothing is used up.</summary>
        public static void Cancel(ref SurvivalState state) => state.EndUse();
    }
}
