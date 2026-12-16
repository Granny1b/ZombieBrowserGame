using System;
using UnityEngine;

namespace Game.Inventory.Match
{
    /// <summary>
    /// The loot tables of a server. <c>LootSceneProcessor</c> puts one in the scene for a server build and for play mode in
    /// the editor; it is never saved in the scene and never in a client build.
    /// </summary>
    public sealed class LootContent : MonoBehaviour
    {
        public LootTableDefinition[] Tables = Array.Empty<LootTableDefinition>();
    }
}
