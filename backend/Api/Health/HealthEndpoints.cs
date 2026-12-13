using System.Globalization;
using System.Reflection;
using Game.Api.Data;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.Health;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Game.Api.Health;

/// <summary>
/// Health endpoints.
/// <list type="bullet">
/// <item><c>GET /api/health</c> (<see cref="ApiRoutes.Health"/>): readiness. Probes PostgreSQL and returns the
/// <see cref="HealthResponse"/> contract with 200 when the database is reachable, 503 when it is not.</item>
/// <item><c>GET /api/health/live</c> (<see cref="ApiRoutes.HealthLive"/>): liveness. Never touches the database;
/// used by the Docker healthcheck so a database outage does not get the API container restarted.</item>
/// </list>
/// </summary>
public static partial class HealthEndpoints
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
        api.MapGet(RelativeToPrefix(ApiRoutes.Health), GetHealthAsync).WithName("Health");
        api.MapGet(RelativeToPrefix(ApiRoutes.HealthLive), () => TypedResults.Text("ok")).WithName("Liveness");

        return api;
    }

    /// <summary>ApiRoutes are absolute ("/api/health"); the route group already carries the "/api" prefix.</summary>
    private static string RelativeToPrefix(string route)
    {
        if (!route.StartsWith(ApiRoutes.Prefix + "/", StringComparison.Ordinal))
        {
            throw new ArgumentException($"Route '{route}' does not start with '{ApiRoutes.Prefix}/'.", nameof(route));
        }

        return route[ApiRoutes.Prefix.Length..];
    }

    internal static async Task<JsonHttpResult<HealthResponse>> GetHealthAsync(
        IConfiguration configuration,
        IOptions<DatabaseOptions> options,
        ILoggerFactory loggerFactory,
        CancellationToken requestAborted)
    {
        var logger = loggerFactory.CreateLogger(typeof(HealthEndpoints).FullName!);
        var databaseReachable = await CanReachDatabaseAsync(configuration, options.Value, logger, requestAborted);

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

    /// <summary>
    /// Opens a fresh, unpooled connection with the API's connection string and runs <c>SELECT 1</c>.
    /// Unpooled on purpose: a pooled connection can be an idle socket that the server already closed (PostgreSQL
    /// stopped or restarted), so opening one proves nothing. A missing connection string counts as unreachable
    /// (503), never as a 500.
    /// </summary>
    private static async Task<bool> CanReachDatabaseAsync(
        IConfiguration configuration, DatabaseOptions options, ILogger logger, CancellationToken requestAborted)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, options.HealthCheckTimeoutSeconds)));

        try
        {
            var connectionString = configuration.GetConnectionString(DatabaseOptions.ConnectionStringName);
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                LogConnectionStringMissing(logger, DatabaseOptions.ConnectionStringName);
                return false;
            }

            var probe = new NpgsqlConnectionStringBuilder(connectionString)
            {
                Pooling = false,
                Timeout = Math.Max(1, options.HealthCheckTimeoutSeconds),
            };

            await using var connection = new NpgsqlConnection(probe.ConnectionString);
            await connection.OpenAsync(timeout.Token);
            await using var command = new NpgsqlCommand("SELECT 1", connection);
            await command.ExecuteScalarAsync(timeout.Token);
            return true;
        }
        catch (Exception ex) when (!requestAborted.IsCancellationRequested)
        {
            LogDatabaseUnreachable(logger, ex);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Health check: connection string '{Name}' is not configured; reporting the database as unreachable")]
    private static partial void LogConnectionStringMissing(ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Health check: database is unreachable")]
    private static partial void LogDatabaseUnreachable(ILogger logger, Exception exception);
}
