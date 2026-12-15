using System.Globalization;
using System.Net;
using System.Text.Json;
using Game.Api.Data;
using Game.Contracts.Api;
using Game.Contracts.Health;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Game.Api.Tests;

/// <summary>Health and migration behaviour against a real PostgreSQL (Testcontainers; needs Docker).</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class HealthEndpointTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Health_WithMigratedDatabase_Returns200AndDatabaseTrue()
    {
        var connectionString = await postgres.CreateDatabaseAsync(Ct);
        await using var factory = ApiFactory.WithDatabase(connectionString, migrateOnStartup: true);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(ApiRoutes.Health, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var health = await ReadHealthAsync(response);
        Assert.Equal(HealthStatus.Ok, health.status);
        Assert.True(health.database);
        Assert.Equal("api", health.service);
        Assert.False(string.IsNullOrWhiteSpace(health.version));
        var serverTime = DateTime.Parse(health.serverTimeUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        Assert.Equal(DateTimeKind.Utc, serverTime.Kind);

        // MigrateOnStartup=true applied every migration, and the content_versions table exists with snake_case columns.
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(Ct));
        Assert.Contains(await db.Database.GetAppliedMigrationsAsync(Ct), m => m.EndsWith("_InitialCreate", StringComparison.Ordinal));

        var columns = await db.Database
            .SqlQuery<string>($"SELECT column_name AS \"Value\" FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'content_versions' ORDER BY ordinal_position")
            .ToListAsync(Ct);
        Assert.Equal(["id", "published_at", "published_by", "notes", "base_version_id", "content_hash", "schema_version"], columns);

        // And the mapping round-trips through it.
        db.ContentVersions.Add(new ContentVersion { PublishedAt = DateTimeOffset.UtcNow, PublishedBy = "tests", Notes = "phase 0", ContentHash = "0a1b2c3d" });
        await db.SaveChangesAsync(Ct);
        Assert.Equal(1, await db.ContentVersions.CountAsync(Ct));
    }

    [Fact]
    public async Task Health_WireFormat_MatchesContractFieldNames()
    {
        var connectionString = await postgres.CreateDatabaseAsync(Ct);
        await using var factory = ApiFactory.WithDatabase(connectionString, migrateOnStartup: true);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(ApiRoutes.Health, Ct);

        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var names = json.RootElement.EnumerateObject().Select(p => p.Name).ToArray();
        // Exactly the camelCase field names Unity's JsonUtility expects (an empty {} would mean IncludeFields is off).
        Assert.Equal(["status", "service", "version", "database", "serverTimeUtc"], names);
        Assert.Equal(JsonValueKind.True, json.RootElement.GetProperty("database").ValueKind);
    }

    [Fact]
    public async Task MigrateOnStartup_DefaultsToFalse()
    {
        var connectionString = await postgres.CreateDatabaseAsync(Ct);
        await using var factory = ApiFactory.WithDatabase(connectionString, migrateOnStartup: null);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(ApiRoutes.Health, Ct);

        // The database is reachable (health is OK) but nothing was migrated.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Empty(await db.Database.GetAppliedMigrationsAsync(Ct));
        Assert.NotEmpty(await db.Database.GetPendingMigrationsAsync(Ct));
    }

    private static Task<HealthResponse> ReadHealthAsync(HttpResponseMessage response) =>
        HealthJson.ReadAsync(response, Ct);
}
