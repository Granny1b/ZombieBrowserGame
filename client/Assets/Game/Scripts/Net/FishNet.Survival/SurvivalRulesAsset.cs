#if UNITY_SERVER || UNITY_EDITOR
using System.Collections.Generic;
using Game.Survival;
using UnityEngine;

namespace Game.Net.FishNet.Survival
{
    /// <summary>
    /// Server: the survival rules the owner set (ADR 023 S2, <c>SurvivalDefinition</c> in
    /// <c>Resources/SurvivalRules</c>), baked with the time scale. The definition is read through its serialized fields,
    /// which have the names of <see cref="SurvivalNumbers"/>, so this assembly needs no reference to the one the
    /// ScriptableObject compiles into.
    /// </summary>
    public static class SurvivalRulesAsset
    {
        /// <summary>The same as <c>SurvivalDefinition.ResourcePath</c>.</summary>
        public const string ResourcePath = "SurvivalRules";

        private const string DefinitionType = "Game.Survival.SurvivalDefinition";

        /// <param name="warnings">What is wrong, in plain words; the server runs anyway.</param>
        public static SurvivalSettings Load(int timeScale, List<string> warnings)
        {
            var asset = Resources.Load<ScriptableObject>(ResourcePath);
            if (asset == null || asset.GetType().FullName != DefinitionType)
            {
                warnings?.Add($"no survival rules in Resources/{ResourcePath} (make them in Tools > Survival); the ADR's numbers are used");
                return SurvivalNumbers.Default.Bake(timeScale);
            }

            return FromJson(JsonUtility.ToJson(asset), timeScale, warnings);
        }

        /// <summary>The definition's fields as JSON (what <see cref="JsonUtility.ToJson(object)"/> makes of it), baked.</summary>
        public static SurvivalSettings FromJson(string json, int timeScale, List<string> warnings)
        {
            var numbers = SurvivalNumbers.Default;
            if (!string.IsNullOrEmpty(json))
            {
                JsonUtility.FromJsonOverwrite(json, numbers); // a field it does not have keeps the ADR's value
            }

            foreach (var problem in numbers.Validate())
            {
                warnings?.Add("survival rules: " + problem);
            }

            return numbers.Bake(timeScale);
        }
    }
}
#endif
