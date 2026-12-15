using System;
using UnityEngine;

namespace Game.Weapons
{
    /// <summary>
    /// A hand's fingers, in degrees from the model's flat rest hand. Fitted per weapon and hand to the weapon's surface by
    /// <c>Tools &gt; Animation &gt; Fit Hands</c>, so fingers close on the grip instead of floating over it.
    /// </summary>
    [Serializable]
    public struct HandShape
    {
        [Tooltip("x = turned in front of the palm, y = bend of the first two joints, z = bend of the tip.")]
        public Vector3 Thumb;

        [Tooltip("Bend per joint, from the knuckle to the tip.")]
        public Vector3 Index;

        [Tooltip("Bend per joint of the other three fingers.")]
        public Vector3 Fingers;

        public HandShape(Vector3 thumb, Vector3 index, Vector3 fingers)
        {
            Thumb = thumb;
            Index = index;
            Fingers = fingers;
        }

        /// <summary>A hand on its way, holding nothing.</summary>
        public static HandShape Relaxed => new HandShape(new Vector3(15f, 12f, 12f), new Vector3(20f, 28f, 15f), new Vector3(30f, 35f, 20f));

        /// <summary>A hand around something small: a magazine, a round, a bolt.</summary>
        public static HandShape Pinch => new HandShape(new Vector3(45f, 20f, 15f), new Vector3(42f, 42f, 20f), new Vector3(48f, 48f, 25f));

        public static HandShape Lerp(in HandShape a, in HandShape b, float t) => new HandShape(
            Vector3.Lerp(a.Thumb, b.Thumb, t), Vector3.Lerp(a.Index, b.Index, t), Vector3.Lerp(a.Fingers, b.Fingers, t));
    }
}
