using Game.DevTools.Editor;
using Game.Net;
using UnityEngine;

namespace Game.Windows.Editor
{
    /// <summary>
    /// The map's breakable windows (ADR 024 W7). Runs with the other map steps, before the zombies' paths are baked, so the
    /// frames' sills are walls for them; the panes are on the glass layer, which the bake does not see.
    /// </summary>
    public sealed class WindowMapStep : IMapStep
    {
        public int Order => 50;

        public void Add(Transform world, MapInfo info) => WindowBuilder.Add(world, info);
    }
}
