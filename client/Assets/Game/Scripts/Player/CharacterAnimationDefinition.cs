using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// Values of <see cref="PlayerAnimationDriver"/> and the remote airborne estimate. Client-only feel: they never reach
    /// the simulation or the hitboxes.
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

        [Tooltip("Remote players: falling faster than this (m/s) counts as airborne even without free-fall acceleration " +
                 "(terminal fall speed). Keep it above any downhill walk or sprint.")]
        public float RemoteFallingSpeed;

        public static CharacterAnimationSettings Default => new CharacterAnimationSettings
        {
            MoveSmoothTime = 0.1f,
            UngroundedDelay = 0.12f,
            JumpDetectSpeed = 1f,
            RemoteFallingSpeed = 12f,
        };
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

        public static List<string> Validate(in CharacterAnimationSettings s)
        {
            var problems = new List<string>();
            if (s.MoveSmoothTime < 0f) problems.Add("Move smooth time must not be negative.");
            else if (s.MoveSmoothTime > 0.5f) problems.Add($"Move smooth time {s.MoveSmoothTime} s is long: starts and stops will visibly lag.");
            if (s.UngroundedDelay < 0f) problems.Add("Ungrounded delay must not be negative.");
            else if (s.UngroundedDelay > 0.5f) problems.Add($"Ungrounded delay {s.UngroundedDelay} s is long: short drops will never show the fall animation.");
            if (s.JumpDetectSpeed <= 0f) problems.Add("Jump detect speed must be positive (walking down a slope would count as a jump).");
            if (s.RemoteFallingSpeed <= 0f) problems.Add("Remote falling speed must be positive.");
            else if (s.RemoteFallingSpeed < 8f) problems.Add($"Remote falling speed {s.RemoteFallingSpeed} m/s is low: running down a steep ramp could count as falling.");
            return problems;
        }
    }
}
