using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// Values of <see cref="PlayerAnimationDriver"/>. Client-only feel: they never reach the simulation or the hitboxes.
    /// </summary>
    [Serializable]
    public struct CharacterAnimationSettings
    {
        [Tooltip("SmoothDamp time of MoveX/MoveZ/Speed, seconds. Hides tick steps and the 1/128 m pose quantization; " +
                 "longer hides foot sliding at speed changes but makes starts and stops lag.")]
        public float MoveSmoothTime;

        [Tooltip("Seconds airborne without rising before Grounded turns false (steps, slope flicker, remote noise).")]
        public float UngroundedDelay;

        [Tooltip("Upward speed (m/s) at which leaving the ground counts as a jump (Jump trigger at once).")]
        public float JumpDetectSpeed;

        [Header("Upper-body aim pitch (ADR 003 D6, procedural, humanoid rigs only)")]
        [Tooltip("Share of the aim pitch the Spine bone turns by (0..1).")]
        public float SpinePitchWeight;

        [Tooltip("Share of the aim pitch the Chest bone turns by (0..1; also takes UpperChest's share on rigs without one).")]
        public float ChestPitchWeight;

        [Tooltip("Share of the aim pitch the UpperChest bone turns by (0..1). The three shares add up to how far the " +
                 "upper body follows the look pitch (1 = all of it).")]
        public float UpperChestPitchWeight;

        [Header("Landing and stopping (only with the clips for them)")]
        [Tooltip("Metres a second at the end of a fall up to which a landing is soft. A jump on level ground lands at the jump speed (5.5).")]
        public float SoftLandingSpeed;

        [Tooltip("Metres a second at the end of a fall from which a landing is as hard as it gets.")]
        public float HardLandingSpeed;

        [Tooltip("The hips settle after a stop from at least this speed (m/s), and after one from BrakeSpeed as out of a sprint.")]
        public float StopSpeed;

        public float BrakeSpeed;

        [Tooltip("Metres a second below which the slow steps are shown (aiming at a walk). At or above it the walk and the run play alone.")]
        public float SlowSpeed;

        public static CharacterAnimationSettings Default => new CharacterAnimationSettings
        {
            MoveSmoothTime = 0.1f,
            UngroundedDelay = 0.12f,
            JumpDetectSpeed = 1f,
            SpinePitchWeight = 0.3f,
            ChestPitchWeight = 0.3f,
            UpperChestPitchWeight = 0.4f,
            SoftLandingSpeed = 6f,
            HardLandingSpeed = 11f,
            StopSpeed = 3f,
            BrakeSpeed = 5.5f,
            SlowSpeed = 1.8f,
        };

        /// <summary>How far the upper body follows the aim pitch in total (the three bone shares).</summary>
        public float TotalPitchWeight => SpinePitchWeight + ChestPitchWeight + UpperChestPitchWeight;
    }

    /// <summary>
    /// Animation tuning (client-only content data, rule 5; not part of the character settings hash). The generated
    /// <c>NetPlayer</c> prefab's <see cref="PlayerAnimationDriver"/> references it (<c>NetSceneSetup</c> creates
    /// <c>Assets/Game/Content/Characters/PlayerAnimation.asset</c> with the defaults when missing and never overwrites
    /// it, so regenerating the scene keeps tuned values). Read every frame, so edits in play mode apply at once. Dev
    /// tool: its inspector validates the values.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Characters/Character Animation", fileName = "PlayerAnimation")]
    public sealed class CharacterAnimationDefinition : ScriptableObject
    {
        public CharacterAnimationSettings Settings = CharacterAnimationSettings.Default;

        /// <summary>Problems that make the values unusable or suspicious (empty when fine).</summary>
        public List<string> Validate() => Validate(Settings);

        private static bool InUnitRange(float value) => value >= 0f && value <= 1f;

        public static List<string> Validate(in CharacterAnimationSettings s)
        {
            var problems = new List<string>();
            if (s.MoveSmoothTime < 0f) problems.Add("Move smooth time must not be negative.");
            else if (s.MoveSmoothTime > 0.5f) problems.Add($"Move smooth time {s.MoveSmoothTime} s is long: starts and stops will visibly lag.");
            if (s.UngroundedDelay < 0f) problems.Add("Ungrounded delay must not be negative.");
            else if (s.UngroundedDelay > 0.5f) problems.Add($"Ungrounded delay {s.UngroundedDelay} s is long: short drops will never show the fall animation.");
            if (s.JumpDetectSpeed <= 0f) problems.Add("Jump detect speed must be positive (walking down a slope would count as a jump).");
            if (!InUnitRange(s.SpinePitchWeight) || !InUnitRange(s.ChestPitchWeight) || !InUnitRange(s.UpperChestPitchWeight))
            {
                problems.Add("Spine, chest and upper chest pitch weights must each lie within 0..1.");
            }
            else if (s.TotalPitchWeight > 1.25f)
            {
                problems.Add($"The pitch weights add up to {s.TotalPitchWeight:0.##}: the upper body would bend further than the look pitch.");
            }

            if (!(s.SoftLandingSpeed > 0f) || !(s.HardLandingSpeed > s.SoftLandingSpeed)) problems.Add("The hard landing speed must lie above the soft one, and both above 0.");
            if (!(s.StopSpeed > 0f) || !(s.BrakeSpeed >= s.StopSpeed)) problems.Add("The brake speed must not lie below the stop speed, and both above 0.");

            if (!(s.SlowSpeed > 0f)) problems.Add("The slow speed must be above 0, or the slow steps never show.");
            return problems;
        }
    }
}
