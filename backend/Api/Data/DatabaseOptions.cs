namespace Game.Api.Data;

/// <summary>Settings from the "Database" configuration section (env: <c>Database__*</c>).</summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    /// <summary>Name of the connection string (<c>ConnectionStrings__Default</c>).</summary>
    public const string ConnectionStringName = "Default";

    /// <summary>Apply pending EF Core migrations when the API starts. Default false; true in the dev compose stack.</summary>
    public bool MigrateOnStartup { get; set; }

    /// <summary>How often startup migration is attempted before the API gives up and exits.</summary>
    public int MigrateMaxAttempts { get; set; } = 10;

    /// <summary>Delay between startup migration attempts.</summary>
    public int MigrateRetryDelaySeconds { get; set; } = 3;

    /// <summary>Upper bound for the database probe in GET /api/health, so the endpoint never hangs.</summary>
    public int HealthCheckTimeoutSeconds { get; set; } = 3;
}
