using System;
using UnityEngine;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Editor-only: the clips <see cref="CharacterAnimatorGenerator"/> builds the character's Animator Controller from.
    /// The asset lives in the git-ignored local folder (<see cref="LocalAssetRegistrySetup.ClipSetPath"/>), because it
    /// references paid clips (Synty ANIMATION Base Locomotion); its type is editor-only, so it never enters a build.
    /// Use in-place clips (not the RootMotion variants): the simulation moves the player, the Animator never does.
    /// </summary>
    public sealed class CharacterAnimationClipSet : ScriptableObject
    {
        /// <summary>Eight directions of one gait, and the speed the clips were authored at.</summary>
        [Serializable]
        public sealed class Directional
        {
            public AnimationClip Forward;
            public AnimationClip ForwardRight;
            public AnimationClip Right;
            public AnimationClip BackRight;
            public AnimationClip Back;
            public AnimationClip BackLeft;
            public AnimationClip Left;
            public AnimationClip ForwardLeft;

            [Tooltip("Ground speed the clips were authored at, m/s (measured from the RootMotion variants when filled " +
                     "automatically). 0 = unknown: played at normal speed.")]
            public float NaturalSpeed;

            [Tooltip("Where in its cycle each clip starts, 0..1, in the order of All(): so that it steps in time with the ring outside it. Empty = at 0.")]
            public float[] Phases = Array.Empty<float>();

            [Tooltip("The speed each clip is placed and played at, m/s, in the order of All(), when they were not all made for one. " +
                     "Empty or 0 = the ring's.")]
            public float[] Speeds = Array.Empty<float>();

            [Tooltip("Forward up and down a hill of SlopeDegrees, blended with Forward (LocalFootworkSetup).")]
            public AnimationClip Uphill, Downhill;

            /// <summary>The slope <see cref="Uphill"/> and <see cref="Downhill"/> were made for.</summary>
            public const float SlopeDegrees = 15f;

            /// <summary>Where <see cref="Uphill"/> and <see cref="Downhill"/> are in <see cref="Phases"/>: after the eight directions.</summary>
            public const int UphillAt = 8, DownhillAt = 9;

            public float Phase(int i) => Phases != null && i < Phases.Length ? Phases[i] : 0f;

            public float Speed(int i) => Speeds != null && i < Speeds.Length ? Speeds[i] : 0f;

            /// <summary>The clips with their unit direction (x = right, y = forward), in a fixed order.</summary>
            public (Vector2 Direction, AnimationClip Clip)[] All()
            {
                const float d = 0.70710678f;
                return new[]
                {
                    (new Vector2(0f, 1f), Forward), (new Vector2(d, d), ForwardRight), (new Vector2(1f, 0f), Right),
                    (new Vector2(d, -d), BackRight), (new Vector2(0f, -1f), Back), (new Vector2(-d, -d), BackLeft),
                    (new Vector2(-1f, 0f), Left), (new Vector2(-d, d), ForwardLeft),
                };
            }
        }

        /// <summary>Clips of one posture that play once; without them the controller is what it was before (LocalFootworkSetup).</summary>
        [Serializable]
        public sealed class Once
        {
            public AnimationClip LandSoft, LandHard, StopLeft, StopRight, SprintBrake;

            public bool Lands => LandSoft != null && LandHard != null;

            public bool Stops => StopLeft != null && StopRight != null && SprintBrake != null;
        }

        [Header("Standing locomotion (layer 0)")]
        public AnimationClip Idle;

        [Tooltip("Placed at the movement definition's WalkSpeed (the Walk toggle; also blended while speeding up and slowing down).")]
        public Directional Walk = new Directional();

        [Tooltip("Placed at the movement definition's RunSpeed (the default gait).")]
        public Directional Run = new Directional();

        [Tooltip("Forward only; placed at the movement definition's SprintSpeed.")]
        public AnimationClip SprintForward;

        [Tooltip("Ground speed the sprint clip was authored at, m/s. 0 = unknown.")]
        public float SprintNaturalSpeed;

        [Tooltip("Slow steps, played at the speed they were made for, inside the walk and the crouch ring (LocalFootworkSetup).")]
        public Directional Step = new Directional();

        public Directional CrouchStep = new Directional();

        public Once Standing = new Once();
        public Once Crouched = new Once();

        [Header("Air")]
        public AnimationClip JumpStart;
        public AnimationClip Fall;
        public AnimationClip Land;

        [Header("Playback")]
        [Tooltip("Scale each clip's playback by placement speed / natural speed (clamped 0.5-2), so the feet match the ground.")]
        public bool MatchClipSpeed = true;

        [Header("Crouch (the Crouch state, Posture = 1)")]
        [Tooltip("At 0 in the crouch tree.")]
        public AnimationClip CrouchIdle;

        [Tooltip("Placed at the movement definition's CrouchSpeed.")]
        public Directional Crouch = new Directional();

        [Header("Vault (the Vault state, Vaulting = true; ADR 003 step S12)")]
        [Tooltip("Played once per vault, scaled to the vault's duration. Base Locomotion has no vault or climb clip: the " +
                 "setup tool fills the running jump. Empty: the jump start clip.")]
        public AnimationClip Vault;
    }
}
