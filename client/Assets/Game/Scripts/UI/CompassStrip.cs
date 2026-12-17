using System.Runtime.CompilerServices;
using UnityEngine;

[assembly: InternalsVisibleTo("Game.MapUI.Tests")]

namespace Game.UI
{
    /// <summary>The compass that is on the screen, for whoever hangs something on it (the markers of ADR 018).</summary>
    public sealed class CompassStrip
    {
        /// <summary>Its middle is at the lower edge of the strip, under the needle. Hidden together with the compass.</summary>
        public RectTransform Area;

        public float UnitsPerDegree;

        /// <summary>From the needle to the end of the strip.</summary>
        public float HalfWidth;

        private static CompassStrip _current;

        /// <summary>Null when the HUD has no compass of its own (without the Field Kit art).</summary>
        public static CompassStrip Current
        {
            get => _current != null && _current.Area != null ? _current : null;
            internal set => _current = value;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void Clear() => _current = null;
    }
}
