using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// Values of the local player's third-person camera rig (<see cref="ThirdPersonCameraRig"/>, maths in
    /// <see cref="CameraRigMath"/>). Client-only feel: they never reach the simulation. The rig: pivot = smoothed
    /// graphics position + the eye height it is given; shoulder = pivot + the shoulder offset (rotated by yaw, mirrored by
    /// the shoulder side); camera = shoulder + distance backwards along the look rotation. Aiming (right mouse held)
    /// blends every "Aim" value in.
    /// </summary>
    [Serializable]
    public struct ThirdPersonCameraSettings
    {
        [Header("Rig")]
        [Tooltip("Shoulder relative to the pivot (eye): x = to the side (mirrored by the shoulder swap), y = up, metres. " +
                 "Rotated by yaw only.")]
        public Vector2 ShoulderOffset;

        [Tooltip("Camera distance behind the shoulder along the look direction, metres.")]
        public float Distance;

        [Tooltip("Vertical field of view, degrees.")]
        public float FieldOfView;

        [Tooltip("SmoothDamp time of the pivot height when the eye height changes (posture), seconds.")]
        public float EyeHeightSmoothTime;

        [Tooltip("SmoothDamp time of the shoulder swap (Q), seconds.")]
        public float ShoulderSwapTime;

        [Header("Aim (right mouse held; camera only in this round)")]
        [Tooltip("Shoulder offset while aiming (x mirrored by the shoulder side), metres.")]
        public Vector2 AimShoulderOffset;

        [Tooltip("Camera distance behind the shoulder while aiming, metres.")]
        public float AimDistance;

        [Tooltip("Vertical field of view while aiming, degrees. Mouse sensitivity scales with tan(fov/2).")]
        public float AimFieldOfView;

        [Tooltip("Time of the aim blend in either direction (eased), seconds.")]
        public float AimBlendTime;

        [Header("Look")]
        [Tooltip("Mouse look at the normal field of view, degrees per pixel.")]
        public float MouseDegreesPerPixel;

        [Tooltip("Highest the camera looks (negative pitch = up), degrees.")]
        public float MinPitch;

        [Tooltip("Lowest the camera looks (positive pitch = down), degrees.")]
        public float MaxPitch;

        [Header("Collision (level geometry only)")]
        [Tooltip("Radius of the sphere casts pivot -> shoulder and shoulder -> camera, metres.")]
        public float CollisionRadius;

        [Tooltip("Closest the camera comes to the shoulder when level geometry is in the way, metres (unless the pivot -> " +
                 "camera line is blocked: the camera is never placed inside geometry).")]
        public float MinDistance;

        [Tooltip("SmoothDamp time of easing back out after a collision pulled the rig in (pulling in is instant), seconds.")]
        public float CollisionRecoveryTime;

        [Tooltip("The local character's renderers are hidden while the camera is closer than this to the pivot, metres.")]
        public float HideCharacterDistance;

        [Header("Crosshair")]
        [Tooltip("Diameter of the crosshair dot at the screen centre, pixels (0 = none).")]
        public float CrosshairSize;

        public static ThirdPersonCameraSettings Default => new ThirdPersonCameraSettings
        {
            ShoulderOffset = new Vector2(0.6f, 0.3f),
            Distance = 4f,
            FieldOfView = 60f,
            EyeHeightSmoothTime = 0.2f,
            ShoulderSwapTime = 0.15f,
            AimShoulderOffset = new Vector2(0.45f, 0.3f),
            AimDistance = 1.6f,
            AimFieldOfView = 45f,
            AimBlendTime = 0.15f,
            MouseDegreesPerPixel = 0.12f,
            MinPitch = -60f,
            MaxPitch = 70f,
            CollisionRadius = 0.2f,
            MinDistance = 0.3f,
            CollisionRecoveryTime = 0.4f,
            HideCharacterDistance = 0.5f,
            CrosshairSize = 4f,
        };
    }

    /// <summary>
    /// Third-person camera tuning (client-only content data, rule 5; not part of the character settings hash, since the
    /// server never uses it). <c>GreyBoxSceneGenerator</c> puts a <see cref="ThirdPersonCameraRig"/> with this asset on
    /// the scene's main camera (the dedicated server boots the same scene, but the component disables itself there).
    /// Read every frame, so edits in play mode apply at once. Dev tool: its inspector validates the values and draws
    /// the pivot, both shoulders, the camera (normal and aiming), the collision sphere and the hide distance in the
    /// Scene view.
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
            if (s.Distance <= 0f) problems.Add("Distance must be positive: the camera sits inside the shoulder.");
            if (s.AimDistance <= 0f) problems.Add("Aim distance must be positive: the camera sits inside the shoulder.");
            if (s.AimDistance > s.Distance) problems.Add($"Aim distance {s.AimDistance} m is beyond the normal distance ({s.Distance} m): aiming would zoom out.");
            if (s.CollisionRadius <= 0f) problems.Add("Collision radius must be positive (the camera would clip into walls).");
            if (s.MinDistance < 0f) problems.Add("Min distance must not be negative.");
            else if (s.MinDistance > Mathf.Min(s.Distance, s.AimDistance)) problems.Add($"Min distance {s.MinDistance} m is beyond the camera distance ({Mathf.Min(s.Distance, s.AimDistance):0.##} m).");
            if (!ValidFov(s.FieldOfView)) problems.Add($"Field of view {s.FieldOfView} must be between 1 and 179 degrees.");
            if (!ValidFov(s.AimFieldOfView)) problems.Add($"Aim field of view {s.AimFieldOfView} must be between 1 and 179 degrees.");
            if (s.AimFieldOfView > s.FieldOfView) problems.Add("Aim field of view is wider than the normal one: aiming would zoom out.");
            if (s.EyeHeightSmoothTime < 0f || s.ShoulderSwapTime < 0f || s.AimBlendTime < 0f || s.CollisionRecoveryTime < 0f)
                problems.Add("Smoothing and blend times must not be negative.");
            if (s.MouseDegreesPerPixel <= 0f) problems.Add("Mouse degrees per pixel must be positive.");
            if (s.MinPitch < -89f || s.MaxPitch > 89f || s.MinPitch >= s.MaxPitch)
                problems.Add($"Pitch limits {s.MinPitch}..{s.MaxPitch} must lie within -89..89 with min below max.");
            if (s.HideCharacterDistance < 0f) problems.Add("Hide character distance must not be negative.");
            if (s.CrosshairSize < 0f) problems.Add("Crosshair size must not be negative.");
            return problems;
        }

        private static bool ValidFov(float fov) => fov >= 1f && fov <= 179f;
    }
}
