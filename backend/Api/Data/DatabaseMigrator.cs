using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Game.Api.Data;

public static partial class DatabaseMigrator
{
    /// <summary>
    /// Applies pending EF Core migrations when <c>Database:MigrateOnStartup</c> is true.
    /// Retries a bounded number of times (the database may still be starting), then throws so the
    /// process exits and the container restart policy takes over. A missing connection string is a
    /// configuration error, not a transient one: it fails at once, without retries.
    /// </summary>
    public static async Task MigrateDatabaseIfEnabledAsync(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<IOptions<DatabaseOptions>>().Value;
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DatabaseMigrator).FullName!);
        var stopping = app.Lifetime.ApplicationStopping;

        if (!options.MigrateOnStartup)
        {
            LogMigrationsSkipped(logger);
            return;
        }

        if (string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString(DatabaseOptions.ConnectionStringName)))
        {
            LogConnectionStringMissing(logger, DatabaseOptions.ConnectionStringName);
            throw new InvalidOperationException(
                $"Database:MigrateOnStartup is true but connection string '{DatabaseOptions.ConnectionStringName}' " +
                $"is not configured. Set the environment variable ConnectionStrings__{DatabaseOptions.ConnectionStringName}.");
        }

        var maxAttempts = Math.Max(1, options.MigrateMaxAttempts);
        var delay = TimeSpan.FromSeconds(Math.Max(0, options.MigrateRetryDelaySeconds));

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var scope = app.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

                var pending = (await db.Database.GetPendingMigrationsAsync(stopping)).ToList();
                if (pending.Count == 0)
                {
                    LogNoPendingMigrations(logger);
                    return;
                }

                LogApplyingMigrations(logger, pending.Count, pending);
                await db.Database.MigrateAsync(stopping);
                LogMigrationsApplied(logger, pending.Count);
                return;
            }
            catch (Exception ex) when (attempt < maxAttempts && !stopping.IsCancellationRequested)
            {
                LogMigrationAttemptFailed(logger, ex, attempt, maxAttempts, delay.TotalSeconds);
                await Task.Delay(delay, stopping);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Database:MigrateOnStartup is false; skipping database migrations")]
    private static partial void LogMigrationsSkipped(ILogger logger);

    [LoggerMessage(Level = LogLevel.Critical,
        Message = "Database:MigrateOnStartup is true but connection string '{Name}' is not configured; not retrying")]
    private static partial void LogConnectionStringMissing(ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Information, Message = "Database schema is up to date; no pending migrations")]
    private static partial void LogNoPendingMigrations(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Applying {Count} database migration(s): {Migrations}")]
    private static partial void LogApplyingMigrations(ILogger logger, int count, IEnumerable<string> migrations);

    [LoggerMessage(Level = LogLevel.Information, Message = "Applied {Count} database migration(s)")]
    private static partial void LogMigrationsApplied(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Database migration attempt {Attempt}/{MaxAttempts} failed; retrying in {DelaySeconds}s")]
    private static partial void LogMigrationAttemptFailed(
        ILogger logger, Exception exception, int attempt, int maxAttempts, double delaySeconds);
}
