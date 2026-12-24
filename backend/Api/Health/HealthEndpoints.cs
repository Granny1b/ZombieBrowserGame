using System.Globalization;
using System.Reflection;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.Health;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Game.Api.Health;

/// <summary>
/// Health endpoints.
/// <list type="bullet">
/// <item><c>GET /api/health</c> (<see cref="ApiRoutes.Health"/>): readiness. Probes PostgreSQL (at most once a second, see
/// <see cref="DatabaseProbe"/>) and returns the <see cref="HealthResponse"/> contract with 200 when the database is
/// reachable, 503 when it is not.</item>
/// <item><c>GET /api/health/live</c> (<see cref="ApiRoutes.HealthLive"/>): liveness. Never touches the database;
/// used by the Docker healthcheck so a database outage does not get the API container restarted.</item>
/// </list>
/// </summary>
public static class HealthEndpoints
{
    /// <summary>Service name reported in <see cref="HealthResponse.service"/>.</summary>
    public const string ServiceName = "api";

    private static readonly string Version =
        typeof(HealthEndpoints).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(HealthEndpoints).Assembly.GetName().Version?.ToString()
        ?? "unknown";

    /// <summary>Maps the endpoints on the /api route group.</summary>
    public static RouteGroupBuilder MapHealthEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.Health), GetHealthAsync).WithName("Health");
        api.MapGet(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.HealthLive), () => TypedResults.Text("ok")).WithName("Liveness");

        return api;
    }

    internal static async Task<JsonHttpResult<HealthResponse>> GetHealthAsync(DatabaseProbe database, CancellationToken requestAborted)
    {
        var databaseReachable = await database.IsReachableAsync(requestAborted);

        var response = new HealthResponse
        {
            status = databaseReachable ? HealthStatus.Ok : HealthStatus.Degraded,
            service = ServiceName,
            version = Version,
            database = databaseReachable,
            serverTimeUtc = DateTime.UtcNow.ToString(ContractFormats.DateTimeUtc, CultureInfo.InvariantCulture),
        };

        return TypedResults.Json(
            response,
            statusCode: databaseReachable ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
    }
}
