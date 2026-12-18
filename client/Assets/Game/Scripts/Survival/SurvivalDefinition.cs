using System.Collections.Generic;
using UnityEngine;

namespace Game.Survival
{
    /// <summary>
    /// The survival rules as the owner sets them (ADR 023 S2, S9): minutes, seconds, HP and percent, edited in
    /// <c>Tools &gt; Survival</c>. Server only: loaded from <c>Resources/</c><see cref="ResourcePath"/> and baked into
    /// <see cref="SurvivalSettings"/>; the client shows what the server sends, so it is in no hash. The logic is in
    /// <see cref="SurvivalNumbers"/>, which the tests cover.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Survival/Survival Rules", fileName = "SurvivalRules")]
    public sealed class SurvivalDefinition : ScriptableObject
    {
        /// <summary>Asset: <c>Assets/Game/Content/Survival/Resources/SurvivalRules.asset</c>.</summary>
        public const string ResourcePath = "SurvivalRules";

        public const string AssetPath = "Assets/Game/Content/Survival/Resources/" + ResourcePath + ".asset";

        [Header("Food and water (D2, D3)")]
        [Tooltip("Minutes of play a full food bar lasts.")]
        public float FoodLastsMinutes = 90f;

        [Tooltip("Minutes of play a full water bar lasts.")]
        public float WaterLastsMinutes = 60f;

        [Tooltip("HP lost for empty food, and again for empty water, each time.")]
        public float HungerDamageHp = 1f;

        [Tooltip("Seconds between two of those losses.")]
        public float HungerEverySeconds = 10f;

        [Header("Health back when fed (D4)")]
        [Tooltip("HP that comes back each time.")]
        public float RegenHp = 1f;

        [Tooltip("Seconds between two of those.")]
        public float RegenEverySeconds = 10f;

        [Range(0, 99), Tooltip("Food and water must both be above this many percent, and the player not bleeding.")]
        public int RegenAbovePercent = 50;

        [Header("Bleeding (D5, D6)")]
        [Tooltip("HP lost each time while bleeding.")]
        public float BleedDamageHp = 1f;

        [Tooltip("Seconds between two of those.")]
        public float BleedEverySeconds = 2f;

        [Tooltip("A single hit from a player's weapon that takes this many HP (after armor) starts bleeding.")]
        public float BleedFromHitHp = 10f;

        [Range(0, 100), Tooltip("Percent of zombie hits that start bleeding.")]
        public int ZombieBleedPercent = 33;

        /// <summary>Null when the asset is missing; the server then runs on <see cref="SurvivalSettings.Default"/>.</summary>
        public static SurvivalDefinition Load() => Resources.Load<SurvivalDefinition>(ResourcePath);

        public SurvivalNumbers ToNumbers() => new SurvivalNumbers
        {
            FoodLastsMinutes = FoodLastsMinutes, WaterLastsMinutes = WaterLastsMinutes, HungerDamageHp = HungerDamageHp,
            HungerEverySeconds = HungerEverySeconds, RegenHp = RegenHp, RegenEverySeconds = RegenEverySeconds,
            RegenAbovePercent = RegenAbovePercent, BleedDamageHp = BleedDamageHp, BleedEverySeconds = BleedEverySeconds,
            BleedFromHitHp = BleedFromHitHp, ZombieBleedPercent = ZombieBleedPercent,
        };

        public void CopyFrom(SurvivalNumbers numbers)
        {
            FoodLastsMinutes = numbers.FoodLastsMinutes;
            WaterLastsMinutes = numbers.WaterLastsMinutes;
            HungerDamageHp = numbers.HungerDamageHp;
            HungerEverySeconds = numbers.HungerEverySeconds;
            RegenHp = numbers.RegenHp;
            RegenEverySeconds = numbers.RegenEverySeconds;
            RegenAbovePercent = numbers.RegenAbovePercent;
            BleedDamageHp = numbers.BleedDamageHp;
            BleedEverySeconds = numbers.BleedEverySeconds;
            BleedFromHitHp = numbers.BleedFromHitHp;
            ZombieBleedPercent = numbers.ZombieBleedPercent;
        }

        /// <param name="timeScale">Food and water run out this many times faster (<c>-survivalTimeScale</c>).</param>
        public SurvivalSettings Bake(int timeScale = 1) => ToNumbers().Bake(timeScale);

        /// <summary>Every problem in plain words; empty = fine.</summary>
        public List<string> Validate() => ToNumbers().Validate();

        /// <summary>The ADR's values (Reset in the inspector menu).</summary>
        private void Reset() => CopyFrom(SurvivalNumbers.Default);
    }
}
