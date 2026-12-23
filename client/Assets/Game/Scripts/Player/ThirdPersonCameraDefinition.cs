using System;
using System.Collections.Generic;
using Game.Net;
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

        [Tooltip("With a scope: how long its picture takes to open once the weapon is up, seconds.")]
        public float ScopeOpenTime;

        [Header("Look")]
        [Tooltip("Mouse look at the normal field of view, degrees per pixel. (The pitch limits are shared with the server " +
                 "and live in the movement definition, per posture.)")]
        public float MouseDegreesPerPixel;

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

        [Header("Aim resolution (ADR 003 D5, step S10; client-only display)")]
        [Tooltip("The eye's ray to the aim point counts as blocked only when level geometry is more than this before the " +
                 "aim point, metres (an aim point on a wall is reached by the eye at about the same distance).")]
        public float BlockedMargin;

        [Tooltip("Crosshair colour while the eye cannot see the aim point (the shot would hit the blocking geometry).")]
        public Color CrosshairBlockedColor;

        [Tooltip("Size of the marker drawn where the shot would be blocked, pixels (0 = none).")]
        public float BlockedMarkerSize;

        [Tooltip("How long the debug tracer of a local shot stays visible, seconds (0 = no tracer). Visual only.")]
        public float TracerSeconds;

        [Tooltip("Width of the debug tracer, metres.")]
        public float TracerWidth;

        [Tooltip("Tracer start without a humanoid model (whose right hand is used): relative to the eye, x to the " +
                 "shoulder side (mirrored by the swap), y up, z forward along the facing, metres. Visual only: shots " +
                 "always start at the eye.")]
        public Vector3 MuzzleFallbackOffset;

        [Header("Feel (shake and recoil; client-only)")]
        public CameraFeelSettings Feel;

        public static ThirdPersonCameraSettings Default => new ThirdPersonCameraSettings
        {
            ShoulderOffset = new Vector2(0.6f, 0.3f),
            Distance = 4f,
            FieldOfView = 60f,
            EyeHeightSmoothTime = 0.2f,
            ShoulderSwapTime = 0.15f,
            AimShoulderOffset = new Vector2(0.58f, 0.3f),
            AimDistance = 1.6f,
            AimFieldOfView = 45f,
            AimBlendTime = 0.15f,
            ScopeOpenTime = 0.12f,
            MouseDegreesPerPixel = 0.12f,
            CollisionRadius = 0.2f,
            MinDistance = 0.3f,
            CollisionRecoveryTime = 0.4f,
            HideCharacterDistance = 0.5f,
            CrosshairSize = 4f,
            BlockedMargin = 0.1f,
            CrosshairBlockedColor = new Color(1f, 0.25f, 0.2f, 1f),
            BlockedMarkerSize = 8f,
            TracerSeconds = 0.08f,
            TracerWidth = 0.03f,
            MuzzleFallbackOffset = new Vector3(0.3f, -0.25f, 0.4f),
            Feel = CameraFeelSettings.Default,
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
            if (s.EyeHeightSmoothTime < 0f || s.ShoulderSwapTime < 0f || s.AimBlendTime < 0f || s.ScopeOpenTime < 0f || s.CollisionRecoveryTime < 0f)
                problems.Add("Smoothing and blend times must not be negative.");
            if (s.MouseDegreesPerPixel <= 0f) problems.Add("Mouse degrees per pixel must be positive.");
            if (s.HideCharacterDistance < 0f) problems.Add("Hide character distance must not be negative.");
            if (s.CrosshairSize < 0f) problems.Add("Crosshair size must not be negative.");
            if (!(s.BlockedMargin >= 0f) || s.BlockedMargin > 2f) problems.Add($"Blocked margin {s.BlockedMargin} m must be in [0, 2].");
            if (s.BlockedMarkerSize < 0f) problems.Add("Blocked marker size must not be negative.");
            if (s.TracerSeconds < 0f || s.TracerSeconds > 2f) problems.Add($"Tracer time {s.TracerSeconds} s must be in [0, 2].");
            if (s.TracerWidth <= 0f || s.TracerWidth > 0.5f) problems.Add($"Tracer width {s.TracerWidth} m must be in (0, 0.5].");
            if (!(s.Feel.RecoilFollowTime >= 0f) || s.Feel.RecoilFollowTime > 0.05f) problems.Add($"Recoil follow time {s.Feel.RecoilFollowTime} s must be in [0, 0.05]: slower, and automatic fire leaves the crosshair.");
            if (s.Feel.ShotFov < 0f || s.Feel.ShotPush < 0f || s.Feel.Dip < 0f) problems.Add("The shake values must not be negative.");
            if (s.Feel.ShotPush > 0.15f) problems.Add("Shot push above 0.15 m would put the camera into walls.");
            if (s.MuzzleFallbackOffset.magnitude > 2f) problems.Add("Muzzle fallback offset is more than 2 m from the eye.");
            return problems;
        }

        private static bool ValidFov(float fov) => fov >= 1f && fov <= 179f;

        /// <summary>
        /// The farthest the camera ray passes from the eye it is re-based on (<see cref="AimResolver.RebaseCamera"/>): the
        /// larger shoulder offset, normal or aiming, metres.
        /// </summary>
        public static float LargestShoulderOffset(in ThirdPersonCameraSettings s) =>
            Mathf.Max(s.ShoulderOffset.magnitude, s.AimShoulderOffset.magnitude);

        /// <summary>
        /// Cross-check with the shared hitbox definition (review round 4): the server allows a shot direction off the
        /// input's look by asin(<see cref="ShotRules.ParallaxRadius"/> / d) + the tolerance, which only covers an aim
        /// point picked by a camera ray at most that far from the eye. A larger shoulder offset makes honest close-range
        /// shots fail the server's direction check. Null when fine.
        /// </summary>
        public static string ParallaxProblem(in ThirdPersonCameraSettings s, in ShotRules shots)
        {
            var offset = LargestShoulderOffset(s);
            return offset > shots.ParallaxRadius
                ? $"Shoulder offset {offset:0.###} m is beyond the hitbox definition's parallax radius ({shots.ParallaxRadius:0.###} m): " +
                  "the server would reject honest close-range shots. Raise ParallaxRadius in PlayerHitboxes (shared) or reduce the offset."
                : null;
        }
    }
}
