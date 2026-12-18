using Game.Net;
using UnityEngine;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Something a feature adds to a map while <see cref="LocalMapGenerator"/> makes it: a class without arguments that implements
    /// this is found by itself, so features do not edit the generator.
    /// <para>It runs before the map's markers are used and before the places and paths of the zombies are made, so a safe zone it
    /// adds to <see cref="MapInfo.Zones"/> keeps them out. <see cref="MapInfo.GroundPoints"/> is still empty.</para>
    /// </summary>
    public interface IMapStep
    {
        /// <summary>Lower ones go first.</summary>
        int Order { get; }

        /// <param name="world">
        /// The map's own objects. A server build keeps only the colliders below it (<see cref="MapSceneProcessor.Strip"/>), so
        /// anything the game finds by its component goes to the root of the scene.
        /// </param>
        void Add(Transform world, MapInfo info);
    }
}
