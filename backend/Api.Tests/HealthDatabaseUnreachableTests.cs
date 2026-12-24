using System.Net;
using Game.Api.Health;
using Game.Contracts.Api;

namespace Game.Api.Tests;

/// <summary>
/// The connection to PostgreSQL breaks while the API keeps running. Like <see cref="HealthDatabaseOutageTests"/>, but the
/// server stays up and a relay in front of it goes away, so it also runs without Docker.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class HealthDatabaseUnreachableTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Health_ConnectionBreaksAfterStartup_Returns503()
    {
        using var relay = new Relay(await postgres.CreateDatabaseAsync(Ct));
        await using var factory = ApiFactory.WithDatabase(relay.ConnectionString, migrateOnStartup: true);
        using var client = factory.CreateClient();
        using (var before = await client.GetAsync(ApiRoutes.Health, Ct))
        {
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        }

        relay.Cut = true;
        await Task.Delay(DatabaseProbe.KeptFor + TimeSpan.FromMilliseconds(100), Ct); // the good answer is kept that long

        using var after = await client.GetAsync(ApiRoutes.Health, Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, after.StatusCode);
        Assert.False((await HealthJson.ReadAsync(after, Ct)).database);
    }
}
