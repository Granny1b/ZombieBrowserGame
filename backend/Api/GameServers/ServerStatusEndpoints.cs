namespace Game.Api.GameServers;

/// <summary>The numbers a game server reports about itself (ADR 036). Thread server-ops fills it.</summary>
internal static class ServerStatusEndpoints
{
    public static IServiceCollection AddServerStatus(this IServiceCollection services) => services;

    /// <param name="servers">Routes behind <see cref="Auth.GameServerTokenFilter"/>.</param>
    public static void MapServerStatusEndpoints(this RouteGroupBuilder servers)
    {
    }
}
