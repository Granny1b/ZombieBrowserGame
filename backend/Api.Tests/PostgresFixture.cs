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

    /// <summary>Creates an empty database and returns a connection string for it.</summary>
    public async Task<string> CreateDatabaseAsync(CancellationToken cancellationToken)
    {
        var name = $"test_{Interlocked.Increment(ref _databaseCounter)}_{Guid.NewGuid():N}";

        await using (var connection = new NpgsqlConnection(_connectionString))
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        return new NpgsqlConnectionStringBuilder(_connectionString) { Database = name }.ConnectionString;
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Postgres";
}
