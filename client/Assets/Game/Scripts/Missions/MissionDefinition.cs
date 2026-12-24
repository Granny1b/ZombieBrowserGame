using System;
using System.Collections.Generic;
using Game.Net;
using UnityEngine;

namespace Game.Missions
{
    /// <summary>How a step of a mission is done. Saved in assets: append only.</summary>
    public enum MissionStepKind : byte
    {
        /// <summary>Hold F at the station until the bar is full. Letting go starts it again.</summary>
        Hold = 0,

        /// <summary>Stay near the station. Leaving only pauses it.</summary>
        Stay = 1,
    }

    /// <summary>What brings the guards of a step (ADR 039). Saved in assets: append only.</summary>
    public enum MissionGuardWhen : byte
    {
        /// <summary>A player who has this step to do comes near its place.</summary>
        OnArrival = 0,

        /// <summary>The work on this step is heard for the first time.</summary>
        OnNoise = 1,

        /// <summary>Only the mission's last step is left. They come to the place of the step they are set on.</summary>
        AtLastStep = 2,
    }

    /// <summary>Zombies that come for a step, once per run of the mission (ADR 039).</summary>
    [Serializable]
    public sealed class MissionGuard
    {
        [Tooltip("e.g. zombie.military_sentry")]
        public string ZombieId = string.Empty;

        [Min(0), Tooltip("0 = no guards.")]
        public int Number;

        public MissionGuardWhen When;

        public bool IsSet => Number > 0;
    }

    [Serializable]
    public sealed class MissionStep
    {
        [Tooltip("The place on the map, e.g. T03-1 (a MissionStation in the map's scene)")]
        public string StationId = string.Empty;

        [Tooltip("What the player reads, e.g. Recover the donated food")]
        public string Text = string.Empty;

        public MissionStepKind Kind;

        [Min(0.1f)]
        public float Seconds = 3f;

        [Min(0.5f), Tooltip("How near the player must be, metres.")]
        public float RadiusM = 2f;

        [Min(0f), Tooltip("A normal zombie hears it this far away while somebody works on it, metres. 0 = silent.")]
        public float NoiseM;

        [Tooltip("Zombies that come for this step. The mission never waits for them.")]
        public MissionGuard Guard = new MissionGuard();

        /// <summary>Server ticks until the step is done.</summary>
        public int Ticks => Mathf.Max(1, Mathf.RoundToInt(Seconds * NetworkTimings.ServerTickRate));
    }

    [Serializable]
    public sealed class MissionReward
    {
        [Tooltip("e.g. ammo.9mm")]
        public string ItemId = string.Empty;

        [Min(1)]
        public int Amount = 1;
    }

    /// <summary>
    /// One mission (ADR 013): its steps in order and what lies in the crate at the end. Shared: the server plays by it, the
    /// client draws it, and both must have the same. Edited in Tools > Mission Editor.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Missions/Mission", fileName = "mission.new")]
    public sealed class MissionDefinition : ScriptableObject
    {
        public const int MaxSteps = 12, MaxRewards = 12, MaxRepeatMinutes = 24 * 60, MaxGuards = 10, MaxIdLength = 64;
        public const float MaxSeconds = 120f, MaxRadiusM = 30f, MaxNoiseM = 200f;

        [Tooltip("Never changes, e.g. mission.t03")]
        public string Id = string.Empty;

        public string Title = string.Empty;

        [Tooltip("The name of the place, e.g. St Brigid")]
        public string Place = string.Empty;

        [Min(0), Tooltip("Minutes until the same character can do it again.")]
        public int RepeatMinutes = 60;

        public MissionStep[] Steps = Array.Empty<MissionStep>();
        public MissionReward[] Rewards = Array.Empty<MissionReward>();

        /// <summary>In words that the Mission Editor can show as they are.</summary>
        public List<string> Validate()
        {
            var problems = new List<string>();
            if (string.IsNullOrWhiteSpace(Id)) problems.Add("The mission has no id.");
            else if (!IsId(Id)) problems.Add($"The id {Id} cannot be saved: lower-case words with dots, at most {MaxIdLength} letters.");
            if (string.IsNullOrWhiteSpace(Title)) problems.Add("The mission has no name.");
            if (string.IsNullOrWhiteSpace(Place)) problems.Add("The mission has no place name.");
            if (RepeatMinutes < 0 || RepeatMinutes > MaxRepeatMinutes) problems.Add($"The waiting time must be 0 to {MaxRepeatMinutes} minutes.");
            if (Steps.Length == 0 || Steps.Length > MaxSteps) problems.Add($"A mission has 1 to {MaxSteps} steps.");
            if (Rewards.Length == 0 || Rewards.Length > MaxRewards) problems.Add($"The crate holds 1 to {MaxRewards} things.");
            if (Steps.Length > 0 && Steps[0].Kind != MissionStepKind.Hold)
            {
                problems.Add("Step 1 must be \"Hold F\", or everybody who walks past starts the mission.");
            }

            for (var i = 0; i < Steps.Length; i++)
            {
                var step = Steps[i];
                if (string.IsNullOrWhiteSpace(step.StationId)) problems.Add($"Step {i + 1} has no place on the map.");
                if (string.IsNullOrWhiteSpace(step.Text)) problems.Add($"Step {i + 1} has no text.");
                if (!Within(step.Seconds, 0.1f, MaxSeconds)) problems.Add($"Step {i + 1} must take 0.1 to {MaxSeconds:0} seconds.");
                if (!Within(step.RadiusM, 0.5f, MaxRadiusM)) problems.Add($"Step {i + 1}: the distance must be 0.5 to {MaxRadiusM:0} metres.");
                if (!Within(step.NoiseM, 0f, MaxNoiseM)) problems.Add($"Step {i + 1}: the noise must reach 0 to {MaxNoiseM:0} metres.");
                AddGuardProblems(i, problems);
            }

            foreach (var reward in Rewards)
            {
                if (string.IsNullOrWhiteSpace(reward.ItemId)) problems.Add("A thing in the crate is not chosen.");
                else if (reward.Amount < 1 || reward.Amount > 1000) problems.Add($"{reward.ItemId}: the amount must be 1 to 1000.");
            }

            return problems;
        }

        private void AddGuardProblems(int index, List<string> problems)
        {
            var guard = Steps[index].Guard;
            if (guard.Number < 0 || guard.Number > MaxGuards) problems.Add($"Step {index + 1}: there can be 0 to {MaxGuards} guards.");
            if (!guard.IsSet) return;
            if (string.IsNullOrWhiteSpace(guard.ZombieId)) problems.Add($"Step {index + 1}: choose what kind of zombie guards it.");
            if (guard.When == MissionGuardWhen.OnArrival && index == 0)
            {
                problems.Add("Step 1: guards cannot come when somebody comes near, or everybody who walks past calls them.");
            }

            if (guard.When == MissionGuardWhen.OnNoise && Steps[index].NoiseM <= 0f)
            {
                problems.Add($"Step {index + 1}: guards that come at the noise need a step that zombies hear.");
            }

            if (guard.When == MissionGuardWhen.AtLastStep && Steps.Length < 2)
            {
                problems.Add($"Step {index + 1}: a mission of one step has no last step that guards could come at.");
            }
        }

        /// <summary>The API's rule for ids (<c>JournalEntry.IsDefinitionId</c>): it leaves out progress under any other.</summary>
        private static bool IsId(string id)
        {
            var words = 1;
            for (var i = 0; i < id.Length; i++)
            {
                var c = id[i];
                if (c == '.')
                {
                    if (i == 0 || i == id.Length - 1 || id[i - 1] == '.') return false;
                    words++;
                }
                else if (!(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '_'))
                {
                    return false;
                }
            }

            return words > 1 && id.Length <= MaxIdLength;
        }

        public uint ComputeHash()
        {
            var h = StableHash.Add(StableHash.Begin(), Id);
            h = StableHash.Add(StableHash.Add(StableHash.Add(h, Title), Place), RepeatMinutes);
            h = StableHash.Add(h, Steps.Length);
            foreach (var step in Steps)
            {
                h = StableHash.Add(StableHash.Add(StableHash.Add(h, step.StationId), step.Text), (int)step.Kind);
                h = StableHash.Add(StableHash.Add(StableHash.Add(h, step.Seconds), step.RadiusM), step.NoiseM);
                if (step.Guard.IsSet) // a mission without guards keeps its hash
                {
                    h = StableHash.Add(StableHash.Add(StableHash.Add(h, step.Guard.ZombieId), step.Guard.Number), (int)step.Guard.When);
                }
            }

            h = StableHash.Add(h, Rewards.Length);
            foreach (var reward in Rewards)
            {
                h = StableHash.Add(StableHash.Add(h, reward.ItemId), reward.Amount);
            }

            return h;
        }

        // False for a number that is not one.
        private static bool Within(float value, float min, float max) => value >= min && value <= max;
    }
}
