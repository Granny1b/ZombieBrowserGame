using Game.Net;
using Game.UI;

namespace Game.Admin.UI
{
    /// <summary>"Teleport here" on the map. The server finds the ground, or says that nobody can stand there.</summary>
    public sealed class AdminMapAction : IMapAction
    {
        public string Label => "Teleport here";

        public bool IsOffered => ClientPlayers.LocalRole == PlayerRole.Admin;

        public void Run(float x, float z) =>
            AdminPanel.Ask(Label, new AdminRequest { Action = AdminAction.TeleportToPlace, X = x, Z = z });
    }
}
