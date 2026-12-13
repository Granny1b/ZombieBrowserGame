using System.Net;
using Game.Contracts.Api;
using Game.Contracts.Health;

namespace Game.Api.Tests;

/// <summary>
/// Behaviour when PostgreSQL is unreachable or not configured. Needs no Docker: the connection string points
/// at a closed loopback port, so every connection attempt is refused immediately.
/// </summary>
public sealed class HealthWithoutDatabaseTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Health_DatabaseUnreachable_Returns503AndDatabaseFalse()
    {
        await using var factory = ApiFactory.WithDatabase(ApiFactory.UnreachableConnectionString(), migrateOnStartup: false);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(ApiRoutes.Health, Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var health = await ReadHealthAsync(response);
        Assert.Equal(HealthStatus.Degraded, health.status);
        Assert.False(health.database);
        Assert.Equal("api", health.service);
    }

    [Fact]
    public async Task Health_ConnectionStringMissing_Returns503()
    {
        await using var factory = new ApiFactory(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = "" });
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(ApiRoutes.Health, Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.False((await ReadHealthAsync(response)).database);
    }

    [Fact]
    public async Task Liveness_Returns200_EvenWhenDatabaseUnreachable()
    {
        await using var factory = ApiFactory.WithDatabase(ApiFactory.UnreachableConnectionString(), migrateOnStartup: false);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(ApiRoutes.HealthLive, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("ok", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task MigrateOnStartup_DatabaseUnreachable_StartupFails()
    {
        await using var factory = new ApiFactory(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = ApiFactory.UnreachableConnectionString(),
            ["Database:MigrateOnStartup"] = "true",
            ["Database:MigrateMaxAttempts"] = "2",
            ["Database:MigrateRetryDelaySeconds"] = "0",
        });

        Assert.ThrowsAny<Exception>(() => factory.CreateClient());
    }

    [Fact]
    public async Task MigrateOnStartup_ConnectionStringMissing_FailsWithoutRetrying()
    {
        // Retries are configured to take far longer than the assertion allows, so passing proves no retry happened.
        await using var factory = new ApiFactory(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = "",
            ["Database:MigrateOnStartup"] = "true",
            ["Database:MigrateMaxAttempts"] = "5",
            ["Database:MigrateRetryDelaySeconds"] = "30",
        });

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var ex = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        stopwatch.Stop();

        Assert.Contains("ConnectionStrings__Default", ex.ToString(), StringComparison.Ordinal);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(20), $"Startup took {stopwatch.Elapsed}; it should not retry.");
    }

    private static Task<HealthResponse> ReadHealthAsync(HttpResponseMessage response) =>
        HealthJson.ReadAsync(response, Ct);
}
