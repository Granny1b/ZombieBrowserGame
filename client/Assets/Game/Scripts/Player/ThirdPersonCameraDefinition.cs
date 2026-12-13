using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Player
{
    /// <summary>Values of the local player's follow camera. Client-only feel: they never reach the simulation.</summary>
    [Serializable]
    public struct ThirdPersonCameraSettings
    {
        [Tooltip("Orbit pivot relative to the player's feet, metres.")]
        public Vector3 PivotOffset;

        [Tooltip("Camera position relative to the pivot in the look rotation: x = shoulder side, z = back (negative), metres.")]
        public Vector3 CameraOffset;

        [Tooltip("Radius of the sphere cast that keeps the camera out of level geometry, metres.")]
        public float CollisionRadius;

        [Tooltip("Closest the camera comes to the pivot when level geometry is in the way, metres.")]
        public float MinDistance;

        /// <summary>The Phase 1 values of <see cref="PlayerFollowCamera"/>.</summary>
        public static ThirdPersonCameraSettings Default => new ThirdPersonCameraSettings
        {
            PivotOffset = new Vector3(0f, 1.6f, 0f),
            CameraOffset = new Vector3(0.6f, 0.3f, -4f),
            CollisionRadius = 0.2f,
            MinDistance = 0.3f,
        };
    }

    /// <summary>
    /// Third-person camera tuning (client-only content data, rule 5; not part of the character settings hash, since the
    /// server never uses it). <c>GreyBoxSceneGenerator</c> puts a <see cref="PlayerFollowCamera"/> with this asset on
    /// the scene's main camera (the dedicated server boots the same scene, but the component disables itself there).
    /// Dev tool: its inspector validates the values and draws the pivot and camera position in the Scene view. The full rig (shoulder swap, ADS, smoothing) extends it in ADR 003 step S6.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Characters/Third-Person Camera", fileName = "PlayerCamera")]
    public sealed class ThirdPersonCameraDefinition : ScriptableObject
    {
        public ThirdPersonCameraSettings Settings = ThirdPersonCameraSettings.Default;

        /// <summary>Problems that make the values unusable or suspicious (empty when fine).</summary>
        public List<string> Validate() => Validate(Settings);

        public static List<string> Validate(in ThirdPersonCameraSettings s)
        {
            var problems = new List<string>();
            var distance = s.CameraOffset.magnitude;
            if (s.CollisionRadius <= 0f) problems.Add("Collision radius must be positive (the camera would clip into walls).");
            if (s.MinDistance < 0f) problems.Add("Min distance must not be negative.");
            if (distance <= 0f) problems.Add("Camera offset is zero: the camera sits inside the pivot.");
            else if (s.MinDistance > distance) problems.Add($"Min distance {s.MinDistance} m is beyond the camera offset ({distance:0.##} m).");
            if (s.CameraOffset.z > 0f) problems.Add("Camera offset z is positive: the camera is in front of the player.");
            if (s.PivotOffset.y <= 0f) problems.Add("Pivot is at or below the feet.");
            return problems;
        }
    }
}
