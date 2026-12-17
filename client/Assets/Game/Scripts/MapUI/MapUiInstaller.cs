using System.Runtime.CompilerServices;
using Game.Core;
using Game.Missions;
using Game.UI;
using UnityEngine;
using UnityEngine.Scripting;

[assembly: AlwaysLinkAssembly] // nothing refers to it
[assembly: InternalsVisibleTo("Game.MapUI.Tests")]
[assembly: InternalsVisibleTo("Game.MapUI.Editor")]

namespace Game.MapUI
{
    /// <summary>Puts the map, the compass markers and the mission markers on the HUD (ADR 018). Clients only.</summary>
    internal static class MapUiInstaller
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Install()
        {
            if (GameInfo.IsDedicatedServer || Application.isBatchMode)
            {
                return;
            }

            HudParts.Register(() => new MissionMarkers(ClientMissions.Local)); // first: the others show what it says
            HudParts.Register(() => new CompassMarkers());
            HudParts.Register(() => new MapScreen(ClientMissions.Local, MapPictures.Load(), AssetRegistry.LocalOverride));
        }
    }
}
