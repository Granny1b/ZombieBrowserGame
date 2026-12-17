using Npgsql;
using Testcontainers.PostgreSql;

namespace Game.Api.Tests;

/// <summary>
/// One throwaway PostgreSQL for the whole test run. Each test gets its own freshly created database, so tests never see each
/// other's schema or data.
/// <para>
/// Normally that is a Testcontainers container (same major version as infra/docker-compose.yml). Without Docker, set
/// <see cref="ExternalVariable"/> to the connection string of a server that may be thrown away afterwards: the databases
/// made here are not removed from it.
/// </para>
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string Image = "postgres:18";

    public const string ExternalVariable = "ZGZ_TEST_POSTGRES";

    private PostgreSqlContainer? _container;
    private string _connectionString = "";
    private int _databaseCounter;
    private string? _previousDatabase;

    /// <summary>The server named by <see cref="ExternalVariable"/>, or null.</summary>
    public static string? External =>
        Environment.GetEnvironmentVariable(ExternalVariable) is { Length: > 0 } connectionString ? connectionString : null;

    public async ValueTask InitializeAsync()
    {
        if (External is { } external)
        {
            _connectionString = external;
            return;
        }

        _container = new PostgreSqlBuilder(Image).Build();
        await _container.StartAsync();
        _connectionString = _container.GetConnectionString();
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    /// <summary>
    /// Creates an empty database and returns a connection string for it. The connections that the API left open to the one
    /// before are closed: each database has its own pool, an idle connection stays in it for minutes, and the server allows
    /// 100 in all.
    /// </summary>
    public async Task<string> CreateDatabaseAsync(CancellationToken cancellationToken)
    {
        if (_previousDatabase is not null)
        {
            await using var previous = new NpgsqlConnection(_previousDatabase);
            NpgsqlConnection.ClearPool(previous);
        }

        var name = $"test_{Interlocked.Increment(ref _databaseCounter)}_{Guid.NewGuid():N}";

        await using (var connection = new NpgsqlConnection(_connectionString))
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        _previousDatabase = new NpgsqlConnectionStringBuilder(_connectionString) { Database = name }.ConnectionString;
        return _previousDatabase;
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Postgres";
}
