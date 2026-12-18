using UnityEngine;

namespace Game.Survival.UI.Tests
{
    /// <summary>A stand-in for the rules asset: the same fields, so the tool copies to and from it the same way.</summary>
    public sealed class FakeSurvivalRules : ScriptableObject
    {
        public float FoodLastsMinutes = 90f;
        public float WaterLastsMinutes = 60f;
        public float HungerDamageHp = 1f;
        public float HungerEverySeconds = 10f;
        public float RegenHp = 1f;
        public float RegenEverySeconds = 10f;
        public int RegenAbovePercent = 50;
        public float BleedDamageHp = 1f;
        public float BleedEverySeconds = 2f;
        public float BleedFromHitHp = 10f;
        public int ZombieBleedPercent = 33;
    }
}
