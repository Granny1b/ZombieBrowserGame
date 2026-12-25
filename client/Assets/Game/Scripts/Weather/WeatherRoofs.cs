using UnityEngine;

namespace Game.Weather
{
    /// <summary>
    /// The map from above: how high the highest solid thing is, so that nothing falls through roofs (ADR 044 W6). Made while the
    /// map is built or played (<c>WeatherRoofBaker</c>), so it always fits; never saved. Without it nothing falls.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class WeatherRoofs : MonoBehaviour
    {
        /// <summary>One byte for each square: 0 = open sky, else the height.</summary>
        public Texture2D Picture;

        /// <summary>The corner, x and z, and one over the size, metres.</summary>
        public Vector4 Area;

        /// <summary>The height that 0 means, and how much more 255 is, metres.</summary>
        public float Lowest, Range;
    }
}
