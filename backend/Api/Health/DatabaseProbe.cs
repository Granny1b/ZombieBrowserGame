using Game.Api.Data;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Game.Api.Health;

/// <summary>
/// Whether PostgreSQL answers, asked with a fresh connection at most once a second however many ask: the route is public, and
/// every connection costs the database a process and one of its places. Singleton.
/// </summary>
internal sealed partial class DatabaseProbe(
    IConfiguration configuration, IOptions<DatabaseOptions> options, TimeProvider time, ILogger<DatabaseProbe> logger)
{
    public static readonly TimeSpan KeptFor = TimeSpan.FromSeconds(1);

    private readonly Lock _gate = new();
    private Task<bool>? _probe;
    private DateTimeOffset _doneAt;

    /// <param name="requestAborted">Ends only this caller's waiting: the probe belongs to everybody who asks.</param>
    public Task<bool> IsReachableAsync(CancellationToken requestAborted)
    {
        Task<bool> probe;
        lock (_gate)
        {
            if (_probe is null || (_probe.IsCompleted && !IsFresh()))
            {
                _probe = Task.Run(ProbeAsync, CancellationToken.None);
            }

            probe = _probe;
        }

        return probe.WaitAsync(requestAborted);
    }

    private bool IsFresh() => time.GetUtcNow() - _doneAt is var age && age >= TimeSpan.Zero && age < KeptFor;

    private async Task<bool> ProbeAsync()
    {
        var isReachable = await CanReachAsync();
        _doneAt = time.GetUtcNow();
        return isReachable;
    }

    /// <summary>
    /// Opens a fresh, unpooled connection with the API's connection string and runs <c>SELECT 1</c>.
    /// Unpooled on purpose: a pooled connection can be an idle socket that the server already closed (PostgreSQL
    /// stopped or restarted), so opening one proves nothing. A missing connection string counts as unreachable
    /// (503), never as a 500.
    /// </summary>
    private async Task<bool> CanReachAsync()
    {
        try
        {
            var seconds = Math.Max(1, options.Value.HealthCheckTimeoutSeconds);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
            var connectionString = configuration.GetConnectionString(DatabaseOptions.ConnectionStringName);
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                LogConnectionStringMissing(logger, DatabaseOptions.ConnectionStringName);
                return false;
            }

            var probe = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false, Timeout = seconds };
            await using var connection = new NpgsqlConnection(probe.ConnectionString);
            await connection.OpenAsync(timeout.Token);
            await using var command = new NpgsqlCommand("SELECT 1", connection);
            await command.ExecuteScalarAsync(timeout.Token);
            return true;
        }
        catch (Exception ex)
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
