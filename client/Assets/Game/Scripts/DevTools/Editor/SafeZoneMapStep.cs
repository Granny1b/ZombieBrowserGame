using Game.Net;
using Game.SafeZone.Editor;
using UnityEngine;

namespace Game.DevTools.Editor
{
    /// <summary>The safe zones of the map with their chests and quest givers (ADR 020). Early: nobody else builds where they are.</summary>
    public sealed class SafeZoneMapStep : IMapStep
    {
        public int Order => -100;

        public void Add(Transform world, MapInfo info) => Debug.Log($"[Create Map] {SafeZoneBuilder.Add(info)} safe zones");
    }
}
