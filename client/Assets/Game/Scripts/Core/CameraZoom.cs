using UnityEngine;

namespace Game.Core
{
    /// <summary>
    /// How much the player's camera magnifies in this frame: 1 = the normal view, 4 = a 4x scope. Written by the camera rig.
    /// Whatever draws less in the distance asks for <see cref="Apparent"/>, or a body far away in the scope is a crude one.
    /// </summary>
    public static class CameraZoom
    {
        public static float Factor { get; private set; } = 1f;

        /// <summary>The distance at which the normal view would show a thing as large as it is shown now.</summary>
        public static float Apparent(float metres) => metres / Factor;

        public static void Set(float factor) => Factor = factor > 0f ? factor : 1f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Clear() => Factor = 1f;
    }
}
