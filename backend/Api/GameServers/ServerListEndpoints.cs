namespace Game.Api.GameServers;

/// <summary>The list of game servers for logged-in players (ADR 036). Thread server-ops fills it.</summary>
internal static class ServerListEndpoints
{
    /// <param name="player">Routes behind <see cref="Auth.PlayerFilter"/>.</param>
    public static void MapServerListEndpoints(this RouteGroupBuilder player)
    {
    }
}
