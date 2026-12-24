using System.Net;
using Game.Api.Health;
using Game.Contracts.Api;
using Game.Contracts.Health;
using Testcontainers.PostgreSql;

namespace Game.Api.Tests;

/// <summary>
/// PostgreSQL goes down while the API keeps running (Testcontainers; needs Docker). Uses its own container,
/// because stopping the shared <see cref="PostgresFixture"/> container would break the other tests.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HealthDatabaseOutageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Health_DatabaseStopsAfterStartup_Returns503()
    {
        Assert.SkipWhen(PostgresFixture.External is not null,
            $"Needs Docker, and {PostgresFixture.ExternalVariable} is set. HealthDatabaseUnreachableTests covers the same without it.");
        await using var container = new PostgreSqlBuilder(PostgresFixture.Image).Build();
        await container.StartAsync(Ct);

        // MigrateOnStartup leaves idle connections in the EF Core / Npgsql pool. Once the server is gone those
        // are dead sockets, and the probe must not mistake them for a reachable database.
        await using var factory = ApiFactory.WithDatabase(container.GetConnectionString(), migrateOnStartup: true);
        using var client = factory.CreateClient();

        using (var before = await client.GetAsync(ApiRoutes.Health, Ct))
        {
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        }

        await container.StopAsync(Ct);
        await Task.Delay(DatabaseProbe.KeptFor + TimeSpan.FromMilliseconds(100), Ct); // the good answer is kept that long

        using var after = await client.GetAsync(ApiRoutes.Health, Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, after.StatusCode);
        var health = await HealthJson.ReadAsync(after, Ct);
        Assert.Equal(HealthStatus.Degraded, health.status);
        Assert.False(health.database);
    }
}
