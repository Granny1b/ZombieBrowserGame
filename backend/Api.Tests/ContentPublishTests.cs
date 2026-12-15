using System.Net;
using System.Text.Json.Nodes;
using Game.Api.Data;
using Game.Contracts.Api;
using Game.Contracts.Content;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Game.Api.Tests;

/// <summary>Publishing and reading content versions against a real PostgreSQL (Testcontainers; needs Docker).</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class ContentPublishTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task BeforeTheFirstPublish_ListIsEmptyAndSnapshotsAre404()
    {
        await using var factory = ContentTestClient.CreateFactory(await postgres.CreateDatabaseAsync(Ct));
        using var client = factory.CreateClient();

        using (var list = await client.GetAsync(ApiRoutes.ContentVersions, Ct))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            Assert.Equal("{\"versions\":[]}", await list.Content.ReadAsStringAsync(Ct));
        }

        foreach (var route in new[]
                 {
                     ApiRoutes.ContentVersionsLatest, ApiRoutes.ContentVersionWeaponsFor(1), ApiRoutes.ContentVersionWeaponsFor(long.MaxValue),
                 })
        {
            using var response = await client.GetAsync(route, Ct);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.False(string.IsNullOrEmpty((await response.ReadAsync<ContentErrorResponse>(Ct)).error));
        }
    }

    [Fact]
    public async Task Publish_StarterCatalog_ReadsBackByValueInCatalogOrder()
    {
        await using var factory = ContentTestClient.CreateFactory(await postgres.CreateDatabaseAsync(Ct));
        using var client = factory.CreateClient();

        using var response = await client.PublishAsync(ContentTestClient.StarterCatalogJson, Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var version = (await response.ReadAsync<PublishContentResponse>(Ct)).version;
        Assert.True(version.id > 0);
        Assert.Equal("88c76ead", version.contentHash);
        Assert.Equal("tests", version.publishedBy);
        Assert.Equal("Starter weapons", version.notes);
        Assert.Equal(ApiRoutes.ContentVersionWeaponsFor(version.id), response.Headers.Location?.ToString());

        // Compared as JSON values (jsonb reorders keys), so a field that got lost or changed anywhere fails. The arrays
        // are compared in order, and the catalog order is not the id order.
        var sent = JsonNode.Parse(ContentTestClient.StarterCatalogJson)!;
        var published = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
        foreach (var route in new[] { ApiRoutes.ContentVersionsLatest, ApiRoutes.ContentVersionWeaponsFor(version.id) })
        {
            var snapshot = JsonNode.Parse(await client.GetStringAsync(route, Ct))!;
            Assert.True(JsonNode.DeepEquals(published["version"], snapshot["version"]), route);
            Assert.True(JsonNode.DeepEquals(sent["schemaVersion"], snapshot["schemaVersion"]), route);
            Assert.True(JsonNode.DeepEquals(sent["weapons"], snapshot["weapons"]), route);
            Assert.True(JsonNode.DeepEquals(sent["ammo"], snapshot["ammo"]), route);
            Assert.True(JsonNode.DeepEquals(sent["rules"], snapshot["rules"]), route);
        }
    }

    [Fact]
    public async Task Publish_SameContentAsLatest_ReturnsTheExistingVersion()
    {
        await using var factory = ContentTestClient.CreateFactory(await postgres.CreateDatabaseAsync(Ct));
        using var client = factory.CreateClient();
        var request = ContentTestClient.StarterCatalog();
        var first = await PublishOkAsync(client, request, HttpStatusCode.Created);

        // The same request again (its answer got lost: the base is stale by now), and from the current base.
        var repeated = await PublishOkAsync(client, request, HttpStatusCode.OK);
        request.baseVersionId = first.id;
        var current = await PublishOkAsync(client, request, HttpStatusCode.OK);

        Assert.Equal((first.id, first.publishedAt), (repeated.id, repeated.publishedAt));
        Assert.Equal(first.id, current.id);
        Assert.Single(await ListAsync(client));
    }

    /// <summary>The client's hash leaves these out, so such an edit arrives with the hash of the latest version.</summary>
    [Theory]
    [InlineData("name")]
    [InlineData("model")]
    [InlineData("ammo name")]
    [InlineData("order")]
    public async Task Publish_SameHashButOtherNamesOrOrder_IsStoredAsANewVersion(string edit)
    {
        await using var factory = ContentTestClient.CreateFactory(await postgres.CreateDatabaseAsync(Ct));
        using var client = factory.CreateClient();
        var request = ContentTestClient.StarterCatalog();
        var first = await PublishOkAsync(client, request, HttpStatusCode.Created);
        switch (edit)
        {
            case "name": request.weapons[0].displayName += " II"; break;
            case "model": request.weapons[0].modelId = "weapon.other_model"; break;
            case "ammo name": request.ammo[0].displayName += " II"; break;
            default: (request.weapons[1], request.weapons[2]) = (request.weapons[2], request.weapons[1]); break;
        }

        // From a stale base it is a conflict, not "already published".
        await AssertConflictAsync(client, request, first.id);
        request.baseVersionId = first.id;
        var second = await PublishOkAsync(client, request, HttpStatusCode.Created);
        var repeated = await PublishOkAsync(client, request, HttpStatusCode.OK);

        Assert.NotEqual(first.id, second.id);
        Assert.Equal(first.contentHash, second.contentHash);
        Assert.Equal(second.id, repeated.id);
        var latest = await SnapshotAsync(client, ApiRoutes.ContentVersionsLatest);
        Assert.Equal(request.weapons.Select(w => (w.id, w.displayName, w.modelId)), latest.weapons.Select(w => (w.id, w.displayName, w.modelId)));
        Assert.Equal(request.ammo.Select(a => a.displayName), latest.ammo.Select(a => a.displayName));
    }

    [Fact]
    public async Task VersionWithoutContent_IsListed_ReadsAs404_AndCanBeBuiltOn()
    {
        await using var factory = ContentTestClient.CreateFactory(await postgres.CreateDatabaseAsync(Ct));
        using var client = factory.CreateClient();
        var empty = new ContentVersion { PublishedAt = DateTimeOffset.UtcNow, PublishedBy = "tests", ContentHash = "" };
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.ContentVersions.Add(empty);
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(empty.Id, Assert.Single(await ListAsync(client)).id);
        foreach (var route in new[] { ApiRoutes.ContentVersionsLatest, ApiRoutes.ContentVersionWeaponsFor(empty.Id) })
        {
            using var response = await client.GetAsync(route, Ct);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.False(string.IsNullOrEmpty((await response.ReadAsync<ContentErrorResponse>(Ct)).error));
        }

        var request = ContentTestClient.StarterCatalog();
        request.baseVersionId = empty.Id;
        var published = await PublishOkAsync(client, request, HttpStatusCode.Created);
        Assert.Equal(published.id, (await SnapshotAsync(client, ApiRoutes.ContentVersionsLatest)).version.id);
    }

    [Fact]
    public async Task Publish_StaleBase_Returns409AndStoresNothing()
    {
        await using var factory = ContentTestClient.CreateFactory(await postgres.CreateDatabaseAsync(Ct));
        using var client = factory.CreateClient();

        await AssertConflictAsync(client, Changed(5, "00000001"), latest: 0);
        var first = await PublishOkAsync(client, Changed(0, "00000001"), HttpStatusCode.Created);
        var second = await PublishOkAsync(client, Changed(first.id, "00000002"), HttpStatusCode.Created);
        await AssertConflictAsync(client, Changed(0, "00000003"), second.id);
        await AssertConflictAsync(client, Changed(first.id, "00000003"), second.id);
        await AssertConflictAsync(client, Changed(long.MaxValue, "00000003"), second.id);

        Assert.Equal([second.id, first.id], (await ListAsync(client)).Select(v => v.id));
    }

    [Fact]
    public async Task Publish_NewVersion_KeepsTheOldOneAndItsContentCanBePublishedAgain()
    {
        await using var factory = ContentTestClient.CreateFactory(await postgres.CreateDatabaseAsync(Ct));
        using var client = factory.CreateClient();
        var original = ContentTestClient.StarterCatalog();
        var first = await PublishOkAsync(client, original, HttpStatusCode.Created);
        var changed = Changed(first.id, "00000002");
        changed.weapons = changed.weapons[1..];
        changed.weapons[0].damageCentiHp = 1234;
        var second = await PublishOkAsync(client, changed, HttpStatusCode.Created);

        var oldSnapshot = await SnapshotAsync(client, ApiRoutes.ContentVersionWeaponsFor(first.id));
        var newSnapshot = await SnapshotAsync(client, ApiRoutes.ContentVersionsLatest);
        Assert.Equal(original.weapons.Length, oldSnapshot.weapons.Length);
        Assert.Equal(original.weapons[1].damageCentiHp, oldSnapshot.weapons[1].damageCentiHp);
        Assert.Equal(second.id, newSnapshot.version.id);
        Assert.Equal(original.weapons.Length - 1, newSnapshot.weapons.Length);
        Assert.Equal(1234, newSnapshot.weapons[0].damageCentiHp);

        // Going back to the first content is a new version: only the latest version's content counts as "already published".
        original.baseVersionId = second.id;
        var third = await PublishOkAsync(client, original, HttpStatusCode.Created);
        Assert.Equal(first.contentHash, third.contentHash);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var bases = await db.ContentVersions.OrderBy(v => v.Id).Select(v => v.BaseVersionId).ToListAsync(Ct);
        Assert.Equal([null, (int)first.id, (int)second.id], bases);
        var columnType = await db.Database
            .SqlQuery<string>($"SELECT data_type AS \"Value\" FROM information_schema.columns WHERE table_name = 'item_definitions' AND column_name = 'data'")
            .SingleAsync(Ct);
        Assert.Equal("jsonb", columnType);
    }

    [Fact]
    public async Task Publish_Concurrently_OneWins()
    {
        await using var factory = ContentTestClient.CreateFactory(await postgres.CreateDatabaseAsync(Ct));
        using var client = factory.CreateClient();

        var different = await Task.WhenAll(Enumerable.Range(1, 8).Select(i => StatusAsync(client, Changed(0, $"0000000{i}"))));
        Assert.Equal(1, different.Count(s => s == HttpStatusCode.Created));
        Assert.Equal(7, different.Count(s => s == HttpStatusCode.Conflict));

        var latest = Assert.Single(await ListAsync(client)).id;
        var same = await Task.WhenAll(Enumerable.Range(1, 8).Select(_ => StatusAsync(client, Changed(latest, "abcdef00"))));
        Assert.Equal(1, same.Count(s => s == HttpStatusCode.Created));
        Assert.Equal(7, same.Count(s => s == HttpStatusCode.OK));
        Assert.Equal(2, (await ListAsync(client)).Length);
    }

    /// <summary>The starter catalog under another hash (the API does not compute hashes).</summary>
    private static PublishContentRequest Changed(long baseVersionId, string hash)
    {
        var request = ContentTestClient.StarterCatalog();
        request.baseVersionId = baseVersionId;
        request.contentHash = hash;
        return request;
    }

    private static async Task<ContentVersionDto> PublishOkAsync(HttpClient client, PublishContentRequest request, HttpStatusCode expected)
    {
        using var response = await client.PublishAsync(request, Ct);
        Assert.Equal(expected, response.StatusCode);
        return (await response.ReadAsync<PublishContentResponse>(Ct)).version;
    }

    private static async Task AssertConflictAsync(HttpClient client, PublishContentRequest request, long latest)
    {
        using var response = await client.PublishAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(latest, (await response.ReadAsync<ContentErrorResponse>(Ct)).latestVersionId);
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, PublishContentRequest request)
    {
        using var response = await client.PublishAsync(request, Ct);
        return response.StatusCode;
    }

    private static async Task<ContentVersionDto[]> ListAsync(HttpClient client)
    {
        using var response = await client.GetAsync(ApiRoutes.ContentVersions, Ct);
        return (await response.ReadAsync<ContentVersionListResponse>(Ct)).versions;
    }

    private static async Task<ContentSnapshotResponse> SnapshotAsync(HttpClient client, string route)
    {
        using var response = await client.GetAsync(route, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.ReadAsync<ContentSnapshotResponse>(Ct);
    }
}
