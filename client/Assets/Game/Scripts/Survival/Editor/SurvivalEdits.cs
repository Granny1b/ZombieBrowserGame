using System;
using System.Collections.Generic;
using System.Globalization;
using Game.Inventory;
using Game.Inventory.Editor;
using Game.Net;
using UnityEditor;
using UnityEngine;

namespace Game.Survival.Editor
{
    /// <summary>One number of the survival rules as the owner sees it: words, unit, limits (ADR 023 S9).</summary>
    public sealed class RuleRow
    {
        public readonly string Name;
        public readonly string Unit;
        public readonly string Tooltip;
        public readonly float Min;
        public readonly float Max;
        public readonly bool Whole;
        private readonly Func<SurvivalNumbers, float> _get;
        private readonly Action<SurvivalNumbers, float> _set;

        public RuleRow(string name, string unit, string tooltip, float min, float max, bool whole,
            Func<SurvivalNumbers, float> get, Action<SurvivalNumbers, float> set)
        {
            Name = name;
            Unit = unit;
            Tooltip = tooltip;
            Min = min;
            Max = max;
            Whole = whole;
            _get = get;
            _set = set;
        }

        public float Get(SurvivalNumbers numbers) => _get(numbers);

        /// <summary>Puts the value inside the limits (a whole number where one is needed) and returns what was kept.</summary>
        public float Set(SurvivalNumbers numbers, float value)
        {
            var kept = SurvivalEdits.Limit(value, Min, Max, Whole);
            _set(numbers, kept);
            return kept;
        }
    }

    /// <summary>
    /// The Survival tool's rules, without a window (ADR 023 S9, ADR 012): the survival rules in minutes, seconds, HP and
    /// percent, and what using an item does. The rules asset's type lives outside every assembly this one may reference,
    /// so it is found by its path and copied to and from <see cref="SurvivalNumbers"/>, which has the same fields.
    /// </summary>
    public static class SurvivalEdits
    {
        /// <summary>The longest use the wire carries, in seconds (<see cref="ItemCatalog.MaxUseTicks"/>).</summary>
        public static float MaxUseSeconds => ItemCatalog.MaxUseTicks / (float)NetworkTimings.ServerTickRate;

        /// <summary>The most HP one use can give back (<see cref="ItemCatalog.MaxHealCentiHp"/>).</summary>
        public static int MaxHealHp => ItemCatalog.MaxHealCentiHp / 100;

        public static readonly RuleRow[] Rules =
        {
            new RuleRow("Full food lasts", "minutes", "Minutes of play from a full food bar to an empty one.", 1f,
                SurvivalNumbers.MaxMinutes, false, n => n.FoodLastsMinutes, (n, v) => n.FoodLastsMinutes = v),
            new RuleRow("Full water lasts", "minutes", "Minutes of play from a full water bar to an empty one.", 1f,
                SurvivalNumbers.MaxMinutes, false, n => n.WaterLastsMinutes, (n, v) => n.WaterLastsMinutes = v),
            new RuleRow("Empty food or water takes", "HP", "Lost for empty food, and again for empty water, each time.", 0f,
                SurvivalNumbers.MaxHp, false, n => n.HungerDamageHp, (n, v) => n.HungerDamageHp = v),
            new RuleRow("... every", "seconds", "Time between two of those losses.", SurvivalNumbers.MinSeconds,
                SurvivalNumbers.MaxSeconds, false, n => n.HungerEverySeconds, (n, v) => n.HungerEverySeconds = v),
            new RuleRow("Health comes back by", "HP", "Given back each time while food and water are high enough.", 0f,
                SurvivalNumbers.MaxHp, false, n => n.RegenHp, (n, v) => n.RegenHp = v),
            new RuleRow("... every", "seconds", "Time between two of those.", SurvivalNumbers.MinSeconds,
                SurvivalNumbers.MaxSeconds, false, n => n.RegenEverySeconds, (n, v) => n.RegenEverySeconds = v),
            new RuleRow("... when food and water are above", "%", "Both must be above this, and the player not bleeding.", 0f,
                99f, true, n => n.RegenAbovePercent, (n, v) => n.RegenAbovePercent = (int)v),
            new RuleRow("Bleeding takes", "HP", "Lost each time while bleeding.", 0f, SurvivalNumbers.MaxHp, false,
                n => n.BleedDamageHp, (n, v) => n.BleedDamageHp = v),
            new RuleRow("... every", "seconds", "Time between two of those.", SurvivalNumbers.MinSeconds,
                SurvivalNumbers.MaxSeconds, false, n => n.BleedEverySeconds, (n, v) => n.BleedEverySeconds = v),
            new RuleRow("A player's hit starts bleeding from", "HP", "One hit from a weapon that takes this much (after armor).",
                0.01f, SurvivalNumbers.MaxHitHp, false, n => n.BleedFromHitHp, (n, v) => n.BleedFromHitHp = v),
            new RuleRow("Zombie hits that start bleeding", "%", "The share of zombie hits that start bleeding.", 0f, 100f, true,
                n => n.ZombieBleedPercent, (n, v) => n.ZombieBleedPercent = (int)v),
        };

        /// <summary>Inside the limits; a value that is not a number becomes the lowest.</summary>
        public static float Limit(float value, float min, float max, bool whole)
        {
            if (float.IsNaN(value))
            {
                value = min;
            }

            value = Mathf.Clamp(value, min, max);
            return whole ? Mathf.Round(value) : value;
        }

        // ------------------------------------------------------------------ the rules asset

        /// <summary>The survival rules asset, null when there is none yet.</summary>
        public static ScriptableObject LoadRules() =>
            AssetDatabase.LoadMainAssetAtPath(ItemContentGenerator.SurvivalRulesPath) as ScriptableObject;

        /// <summary>Makes the rules asset with the ADR's values when it is missing; the asset, or null without its type.</summary>
        public static ScriptableObject EnsureRules()
        {
            ItemContentGenerator.CreateSurvivalRulesIfMissing();
            return LoadRules();
        }

        /// <summary>The numbers of a rules asset (or of anything with the same fields).</summary>
        public static SurvivalNumbers Read(UnityEngine.Object rules)
        {
            var numbers = SurvivalNumbers.Default;
            if (rules != null)
            {
                JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(rules), numbers);
            }

            return numbers;
        }

        /// <summary>Puts the numbers into a rules asset. The window records Undo and saves.</summary>
        public static void Write(SurvivalNumbers numbers, UnityEngine.Object rules) =>
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(numbers), rules);

        /// <summary>What the numbers mean in play, in a few lines.</summary>
        public static string Explain(SurvivalNumbers numbers)
        {
            var settings = numbers.Bake();
            var starveHpPerMinute = settings.StarveIntervalTicks > 0
                ? settings.StarveCentiHp / 100f * 60f * SurvivalSettings.TicksPerSecond / settings.StarveIntervalTicks
                : 0f;
            var bleedHpPerMinute = settings.BleedIntervalTicks > 0
                ? settings.BleedCentiHp / 100f * 60f * SurvivalSettings.TicksPerSecond / settings.BleedIntervalTicks
                : 0f;
            return string.Format(CultureInfo.InvariantCulture,
                "Empty food takes {0:0.#} HP a minute, and empty water as much again.\nBleeding takes {1:0.#} HP a minute.",
                starveHpPerMinute, bleedHpPerMinute);
        }

        /// <summary>Everything the window shows, as text: it is drawn again only when this changed.</summary>
        public static string Signature()
        {
            var rules = LoadRules();
            var text = new System.Text.StringBuilder(rules != null ? JsonUtility.ToJson(rules) : "-");
            foreach (var item in Consumables(ItemContentGenerator.LoadItems().Items))
            {
                text.Append('|').Append(item.Id).Append(item.Usable).Append(item.UseSeconds.ToString(CultureInfo.InvariantCulture))
                    .Append(item.HealHp).Append(item.StopsBleeding).Append(item.FoodPercent).Append(item.WaterPercent);
            }

            return text.ToString();
        }

        // ------------------------------------------------------------------ consumables

        /// <summary>The items a use is for: usable ones, and those with an effect that cannot be used (a mistake to show).</summary>
        public static List<ItemDefinition> Consumables(ItemCatalogDefinition catalog)
        {
            var items = new List<ItemDefinition>();
            foreach (var item in catalog != null ? catalog.Items : Array.Empty<ItemDefinition>())
            {
                if (item != null && (item.Usable || HasEffect(item)))
                {
                    items.Add(item);
                }
            }

            return items;
        }

        /// <summary>
        /// It has a use time or does something when used: the item catalog's own test (<see cref="ItemSettings.HasUseEffect"/>),
        /// on the baked item, so the tool and the game cannot disagree.
        /// </summary>
        public static bool HasEffect(ItemDefinition item) => item.Bake(null).HasUseEffect;

        /// <summary>It heals, stops bleeding, feeds or quenches thirst: what needs a use time.</summary>
        public static bool DoesSomething(ItemDefinition item)
        {
            var settings = item.Bake(null);
            return settings.HealCentiHp > 0 || settings.StopsBleeding || settings.FoodPermille > 0 || settings.WaterPermille > 0;
        }

        /// <summary>The shortest use time the tool keeps, in seconds: one tenth, which is more than one tick.</summary>
        public const float MinUseSeconds = 0.1f;

        /// <summary>
        /// Seconds in tenths, up to the longest use the wire carries. An item that does something keeps at least
        /// <see cref="MinUseSeconds"/>: the item catalog refuses it without a use time.
        /// </summary>
        public static void SetUseSeconds(ItemDefinition item, float seconds)
        {
            var min = DoesSomething(item) ? MinUseSeconds : 0f;
            item.UseSeconds = Mathf.Round(Limit(seconds, min, MaxUseSeconds, false) * 10f) / 10f;
        }

        public static void SetHealHp(ItemDefinition item, int hp)
        {
            item.HealHp = (int)Limit(hp, 0f, MaxHealHp, true);
            KeepAUseTime(item);
        }

        public static void SetStopsBleeding(ItemDefinition item, bool stops)
        {
            item.StopsBleeding = stops;
            KeepAUseTime(item);
        }

        public static void SetFoodPercent(ItemDefinition item, int percent)
        {
            item.FoodPercent = (int)Limit(percent, 0f, 100f, true);
            KeepAUseTime(item);
        }

        public static void SetWaterPercent(ItemDefinition item, int percent)
        {
            item.WaterPercent = (int)Limit(percent, 0f, 100f, true);
            KeepAUseTime(item);
        }

        /// <summary>An effect given to an item without a use time gets the shortest one, or the catalog would refuse it.</summary>
        private static void KeepAUseTime(ItemDefinition item)
        {
            if (DoesSomething(item) && item.UseTicks <= 0)
            {
                item.UseSeconds = MinUseSeconds;
            }
        }

        /// <summary>What a use of it does, in one line, e.g. "Takes 3 s: stops bleeding, +5 HP".</summary>
        public static string Describe(ItemDefinition item)
        {
            var parts = new List<string>();
            if (item.StopsBleeding)
            {
                parts.Add("stops bleeding");
            }

            if (item.HealHp > 0)
            {
                parts.Add("+" + item.HealHp.ToString(CultureInfo.InvariantCulture) + " HP");
            }

            if (item.FoodPercent > 0)
            {
                parts.Add("+" + item.FoodPercent.ToString(CultureInfo.InvariantCulture) + " % food");
            }

            if (item.WaterPercent > 0)
            {
                parts.Add("+" + item.WaterPercent.ToString(CultureInfo.InvariantCulture) + " % water");
            }

            var effect = parts.Count > 0 ? string.Join(", ", parts) : "does nothing";
            var time = item.UseTicks > 0
                ? "Takes " + item.UseSeconds.ToString("0.#", CultureInfo.InvariantCulture) + " s: "
                : "No use time: ";
            return time + effect;
        }

        /// <summary>
        /// What is wrong with an item's use, in plain words; empty = fine. Every use rule of <see cref="ItemCatalog.Validate"/>
        /// is here, checked on the baked item as the catalog checks it, so an item the tool calls fine never breaks the
        /// catalog. One more is the tool's own: a usable item that does nothing.
        /// </summary>
        public static List<string> Problems(ItemDefinition item)
        {
            var problems = new List<string>();
            var name = string.IsNullOrEmpty(item.DisplayName) ? item.Id : item.DisplayName;
            var settings = item.Bake(null);
            var effect = settings.HasUseEffect;
            if (effect && !settings.Usable)
            {
                problems.Add($"{name} has an effect but cannot be used. Tick \"Can be used\" or take the effect away.");
            }

            if (settings.Usable && !effect)
            {
                problems.Add($"Using {name} does nothing: it would only be thrown away.");
            }

            if ((effect || settings.Usable) && settings.EquipSlots != EquipSlotFlags.None)
            {
                problems.Add($"{name} is worn, so it cannot be used.");
            }
            else if ((effect || settings.Usable) &&
                     (settings.Category == ItemCategory.Weapon || settings.Category == ItemCategory.Ammo))
            {
                problems.Add($"{name} is a weapon or ammo, so it cannot be used.");
            }

            if (effect && settings.UseTicks <= 0)
            {
                problems.Add(string.Format(CultureInfo.InvariantCulture,
                    "{0} does something, so it needs a use time of at least {1:0.#} seconds.", name, MinUseSeconds));
            }

            if (settings.UseTicks > ItemCatalog.MaxUseTicks)
            {
                problems.Add(string.Format(CultureInfo.InvariantCulture, "{0} takes longer than {1:0} seconds to use.", name,
                    MaxUseSeconds));
            }

            if (settings.FoodPermille < 0 || settings.FoodPermille > ItemCatalog.MaxNeedPermille ||
                settings.WaterPermille < 0 || settings.WaterPermille > ItemCatalog.MaxNeedPermille)
            {
                problems.Add($"Food and water of {name} must be 0 to 100 %.");
            }

            if (settings.HealCentiHp < 0 || settings.HealCentiHp > ItemCatalog.MaxHealCentiHp)
            {
                problems.Add($"{name} must give back 0 to {MaxHealHp} HP.");
            }

            return problems;
        }
    }
}
