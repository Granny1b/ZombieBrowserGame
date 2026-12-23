using UnityEngine;

namespace Game.Zombies
{
    /// <summary>
    /// The zombie zones of a server's map. <c>ZombieZoneSceneProcessor</c> puts one in the scene for a server build and for play
    /// mode in the editor; it is never saved in the scene and never in a client build (ADR 032).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ZombieZoneContent : MonoBehaviour
    {
        public ZombieZoneLayout Layout;
    }
}
