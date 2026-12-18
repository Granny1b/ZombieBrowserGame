using Game.Inventory;

namespace Game.Survival
{
    /// <summary>
    /// The slow survival effects (ADR 023 S2, D2 to D6). They only say what happens: the caller hurts through the damage
    /// service and heals through <c>IDamageService.Heal</c>, so the damage rules (safe zone, god mode) still decide. Integer
    /// only, no allocation.
    /// </summary>
    public static class SurvivalRules
    {
        /// <summary>
        /// One server tick of a living character. Food and water run down, and the damage and health of this tick come out;
        /// nothing is applied. In a safe zone the damage is refused by the damage rules and the clocks go on (D12).
        /// </summary>
        /// <param name="bleedCentiHp">Damage from bleeding this tick (D5).</param>
        /// <param name="hungerCentiHp">Damage from empty food and empty water this tick (D3), both together.</param>
        /// <param name="healCentiHp">Health back this tick (D4), never more than is missing.</param>
        public static void Step(ref SurvivalState state, SurvivalSettings settings, int healthCentiHp, int maxHealthCentiHp,
            out int bleedCentiHp, out int hungerCentiHp, out int healCentiHp)
        {
            bleedCentiHp = 0;
            hungerCentiHp = 0;
            healCentiHp = 0;
            var scale = settings.TimeScale < 1 ? 1 : settings.TimeScale;
            state.Food = Drain(state.Food, ref state.FoodClock, settings.FoodLastsTicks, scale);
            state.Water = Drain(state.Water, ref state.WaterClock, settings.WaterLastsTicks, scale);

            var empty = (state.Food <= 0 ? 1 : 0) + (state.Water <= 0 ? 1 : 0);
            if (empty == 0)
            {
                state.StarveClock = 0;
            }
            else if (++state.StarveClock >= settings.StarveIntervalTicks)
            {
                state.StarveClock = 0;
                hungerCentiHp = empty * settings.StarveCentiHp;
            }

            if (!state.Bleeding)
            {
                state.BleedClock = 0;
            }
            else if (++state.BleedClock >= settings.BleedIntervalTicks)
            {
                state.BleedClock = 0;
                bleedCentiHp = settings.BleedCentiHp;
            }

            var fed = state.Food > settings.RegenAbovePermille && state.Water > settings.RegenAbovePermille && !state.Bleeding &&
                      healthCentiHp > 0 && healthCentiHp < maxHealthCentiHp;
            if (!fed)
            {
                state.RegenClock = 0;
            }
            else if (++state.RegenClock >= settings.RegenIntervalTicks)
            {
                state.RegenClock = 0;
                var missing = maxHealthCentiHp - healthCentiHp;
                healCentiHp = settings.RegenCentiHp < missing ? settings.RegenCentiHp : missing;
            }
        }

        /// <summary>
        /// A hit that landed on a living character, with the damage after armor (ADR 023 S6, D6): a player's weapon from
        /// <see cref="SurvivalSettings.BleedStartCentiHp"/> on, a zombie's by chance, never water or the world. The hit that
        /// started the bleeding is who caused it (S5): later hits while it bleeds change nobody. True when it started now.
        /// </summary>
        public static bool OnHit(ref SurvivalState state, SurvivalSettings settings, int finalCentiHp, bool isZombie,
            bool isPlayerWeapon, int attackerId, int attackerClientId, IChance chance)
        {
            if (finalCentiHp <= 0 || state.Bleeding)
            {
                return false; // nothing landed, or it bleeds already: the first wound keeps the kill
            }

            bool bleeds;
            if (isZombie)
            {
                bleeds = settings.ZombieBleedPermille > 0 && chance != null && chance.NextPermille() < settings.ZombieBleedPermille;
            }
            else
            {
                bleeds = isPlayerWeapon && finalCentiHp >= settings.BleedStartCentiHp;
            }

            if (!bleeds)
            {
                return false;
            }

            state.Bleeding = true;
            state.BleedAttackerId = attackerId;
            state.BleedAttackerClientId = attackerClientId;
            state.BleedClock = 0;
            return true;
        }

        /// <summary>
        /// The use finished and its item was used up: bleeding stops, food and water go up (D7 to D10). Returns the health it
        /// gives back, which the caller heals (the damage service keeps it under the maximum).
        /// </summary>
        public static int ApplyUse(ref SurvivalState state, ItemSettings item)
        {
            state.EndUse();
            if (item == null)
            {
                return 0;
            }

            if (item.StopsBleeding)
            {
                StopBleeding(ref state);
            }

            state.Food = SurvivalState.Clamp(state.Food + item.FoodPermille);
            state.Water = SurvivalState.Clamp(state.Water + item.WaterPermille);
            return item.HealCentiHp > 0 ? item.HealCentiHp : 0;
        }

        /// <summary>The admin's heal (D15) also does this: full food and water, not bleeding.</summary>
        public static void Refill(ref SurvivalState state)
        {
            StopBleeding(ref state);
            state.Food = state.Water = SurvivalState.Clamp(SurvivalSettings.Full);
            state.StarveClock = 0;
        }

        public static void StopBleeding(ref SurvivalState state)
        {
            state.Bleeding = false;
            state.BleedAttackerId = state.BleedAttackerClientId = -1;
            state.BleedClock = 0;
        }

        // Exact over a whole bar: a full one lasts lastsTicks / scale ticks, however the per-mille steps fall.
        private static int Drain(int value, ref int clock, int lastsTicks, int scale)
        {
            if (lastsTicks < 1)
            {
                lastsTicks = 1;
            }

            clock += SurvivalSettings.Full * scale;
            if (clock < lastsTicks)
            {
                return value;
            }

            var drop = clock / lastsTicks;
            clock -= drop * lastsTicks;
            return value > drop ? value - drop : 0;
        }
    }
}
