using System;
using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// What an upper body and the weapon in its hands do in one move, recorded from an animation clip on the player's model
    /// (<c>LocalMotionSetup</c>, editor). <see cref="PlayerWeaponView"/> plays it under its own hands: the back, the head, the
    /// hips and the way of the weapon come from here, the grip, both arms, the look pitch and the timing from the weapon
    /// system. Recorded from a bought clip it is paid art: it lives in the git-ignored local registry override only and is
    /// found by asset id; without one the weapon moves by <see cref="WeaponPoseModel"/> alone.
    /// </summary>
    public sealed class BodyMotion : ScriptableObject
    {
        /// <summary>
        /// One moment. Turns are away from the model's rest pose, in the body's space (forward = where the player faces), so
        /// they do not depend on what the hips below do.
        /// </summary>
        [Serializable]
        public struct Frame
        {
            public Quaternion Spine, Chest, UpperChest, Neck, Head;

            /// <summary>The weapon from the top of the back, in the turned chest's axes.</summary>
            public Vector3 WeaponPosition;

            public Quaternion WeaponRotation;

            /// <summary>Where the elbows point, the turned chest's axes.</summary>
            public Vector3 RightElbow, LeftElbow;

            /// <summary>Metres the hips are away from the middle between the feet, and degrees they are turned to the right.</summary>
            public Vector3 Hips;

            public float HipYaw;

            public static Frame Mix(in Frame a, in Frame b, float t) => new Frame
            {
                Spine = Quaternion.Slerp(a.Spine, b.Spine, t), Chest = Quaternion.Slerp(a.Chest, b.Chest, t),
                UpperChest = Quaternion.Slerp(a.UpperChest, b.UpperChest, t), Neck = Quaternion.Slerp(a.Neck, b.Neck, t),
                Head = Quaternion.Slerp(a.Head, b.Head, t), WeaponPosition = Vector3.Lerp(a.WeaponPosition, b.WeaponPosition, t),
                WeaponRotation = Quaternion.Slerp(a.WeaponRotation, b.WeaponRotation, t), RightElbow = Vector3.Slerp(a.RightElbow, b.RightElbow, t),
                LeftElbow = Vector3.Slerp(a.LeftElbow, b.LeftElbow, t), Hips = Vector3.Lerp(a.Hips, b.Hips, t), HipYaw = Mathf.Lerp(a.HipYaw, b.HipYaw, t),
            };
        }

        [Tooltip("Where in the motion (0..1) the weapon starts to strike, and where it is through.")]
        public float Raised = 0.33f, Through = 0.53f;

        [Tooltip("Metres the left foot steps ahead for it, the body's space; a player who stands still only.")]
        public Vector3 Step;

        [HideInInspector] public Frame[] Frames = Array.Empty<Frame>();

        /// <summary>The motion at <paramref name="t"/> (0..1).</summary>
        public Frame At(float t)
        {
            var place = Mathf.Clamp01(t) * (Frames.Length - 1);
            var i = Mathf.Min((int)place, Frames.Length - 2);
            return Frame.Mix(Frames[i], Frames[i + 1], place - i);
        }
    }
}
