using Game.Contracts.Api;

namespace Game.Api;

/// <summary>Helpers for mapping the shared <see cref="ApiRoutes"/> on the <c>/api</c> route group.</summary>
internal static class ApiRouteGroupExtensions
{
    /// <summary>ApiRoutes are absolute ("/api/health"); the route group already carries the "/api" prefix.</summary>
    public static string RelativeToPrefix(string route)
    {
        if (!route.StartsWith(ApiRoutes.Prefix + "/", StringComparison.Ordinal))
        {
            throw new ArgumentException($"Route '{route}' does not start with '{ApiRoutes.Prefix}/'.", nameof(route));
        }

        return route[ApiRoutes.Prefix.Length..];
    }
}
