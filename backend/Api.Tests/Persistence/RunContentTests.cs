using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.Content;
using Game.Contracts.GameServer;
using Microsoft.EntityFrameworkCore;
using static Game.Api.Tests.Persistence.Journal;
using static Game.Api.Tests.Persistence.ModerationTests;

namespace Game.Api.Tests.Persistence;

/// <summary>Weapons that an admin publishes from inside the game (ADR 045), against a real PostgreSQL.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class RunContentTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string RouteOf(string run) => ApiRoutes.WithId(ApiRoutes.GameServerContentWeapons, run);

    /// <summary>The starter weapons under another hash (the API does not compute hashes), with words that must not get out.</summary>
    private static RunPublishRequest Request(string? actor, long baseVersionId = 0, string hash = "00000001")
    {
        var content = ContentTestClient.StarterCatalog();
        (content.baseVersionId, content.contentHash) = (baseVersionId, hash);
        (content.publishedBy, content.notes) = ("secret publisher", "secret notes");
        return new RunPublishRequest { actorAccountId = actor!, content = content };
    }

    private static async Task<(HttpStatusCode Status, ContentVersionDto Version)> PublishAsync(TestApi api, TestServer server, RunPublishRequest request)
    {
        using var response = await api.SendAsync(HttpMethod.Post, RouteOf(server.RunId), request, TestApi.ServiceToken);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (response.StatusCode, (await response.ReadAsync<PublishContentResponse>(Ct)).version);
    }

    private static Task RefusedAsync(TestApi api, string run, object request, HttpStatusCode status, string code) =>
        api.RefusedAsync(status, code, HttpMethod.Post, RouteOf(run), request, TestApi.ServiceToken);

    /// <summary>Versions, their weapons and the log as text: equal before and after means that nothing happened.</summary>
    private static Task<string> SnapshotAsync(TestApi api) => api.DbAsync(async db => string.Join('\n', await db.Database.SqlQuery<string>(
        $"SELECT t::text AS \"Value\" FROM content_versions t UNION ALL SELECT t::text FROM item_definitions t UNION ALL SELECT t::text FROM moderation_log t ORDER BY 1")
        .ToListAsync(Ct)));

    [Fact]
    public async Task Publish_ByAnAdmin_IsANewVersion_AndIsWrittenDown()
    {
        var (api, server, admin, _) = await InTheWorldAsync(postgres);
        await using var _ = api;
        var request = Request(admin.Id);
        request.content.weapons[0].damageCentiHp = 1234;

        var (status, version) = await PublishAsync(api, server, request);

        Assert.Equal((HttpStatusCode.Created, "00000001", "in the game", ""), (status, version.contentHash, version.publishedBy, version.notes));
        var latest = await api.OkAsync<ContentSnapshotResponse>(HttpMethod.Get, ApiRoutes.ContentVersionsLatest, null, null);
        Assert.Equal((version.id, 1234), (latest.version.id, latest.weapons[0].damageCentiHp));
        Assert.Equal(request.content.weapons.Select(w => w.id), latest.weapons.Select(w => w.id));
        var log = Assert.Single(await api.DbAsync(db => db.ModerationLog.AsNoTracking().Where(l => l.Action == "publish_weapons").ToListAsync(Ct)));
        Assert.Equal((Guid.Parse(admin.Id), Guid.Parse(admin.Id), $"content version {version.id}", null),
            (log.ActorAccountId!.Value, log.TargetAccountId, log.Reason, log.Until));

        // Its answer got lost: the same again is no new version and no new line.
        var before = await SnapshotAsync(api);
        var (again, same) = await PublishAsync(api, server, request);
        Assert.Equal((HttpStatusCode.OK, version.id), (again, same.id));
        Assert.Equal(before, await SnapshotAsync(api));

        var (_, second) = await PublishAsync(api, server, Request(admin.Id, version.id, "00000002"));
        Assert.True(second.id > version.id);
    }

    /// <summary>Everybody on the internet can read the versions: nothing in them may tell who the admin is.</summary>
    [Fact]
    public async Task Publish_TellsThePublicNothingAboutTheAdmin()
    {
        var (api, server, admin, _) = await InTheWorldAsync(postgres);
        await using var _ = api;
        var (_, version) = await PublishAsync(api, server, Request(admin.Id));

        foreach (var route in new[] { ApiRoutes.ContentVersions, ApiRoutes.ContentVersionsLatest, ApiRoutes.ContentVersionWeaponsFor(version.id) })
        {
            using var response = await api.SendAsync(HttpMethod.Get, route);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.Contains("in the game", text, StringComparison.Ordinal);
            foreach (var secret in new[]
                     {
                         "login_", admin.Player.Name, admin.Name, admin.Id, admin.Character, server.RunId, TestApi.ServiceToken, "secret",
                     })
            {
                Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task Publish_ByAnybodyElse_IsRefused()
    {
        var (api, server, admin, target) = await InTheWorldAsync(postgres);
        await using var _ = api;
        var (elsewhere, offline) = (await api.PersonAsync(), await api.PersonAsync());
        await MakeAdminAsync(api, elsewhere);
        await MakeAdminAsync(api, offline);
        await (await api.StartServerAsync("2")).JoinAsync(elsewhere.Player, elsewhere.Character);
        var (_, version) = await PublishAsync(api, server, Request(admin.Id));
        var before = await SnapshotAsync(api);

        foreach (var actor in new[] { target.Id, elsewhere.Id, offline.Id, NewId() })
        {
            await RefusedAsync(api, server.RunId, Request(actor, version.id, "00000002"), HttpStatusCode.Forbidden, ApiErrorCodes.NotAllowed);
            await RefusedAsync(api, server.RunId, Request(actor), HttpStatusCode.Forbidden, ApiErrorCodes.NotAllowed); // not even "it is there already"
        }

        await RefusedAsync(api, NewId(), Request(admin.Id, version.id, "00000002"), HttpStatusCode.NotFound, ApiErrorCodes.RunEnded);
        Assert.Equal(before, await SnapshotAsync(api));

        await server.StoreAsync(Left(admin.Character));
        await RefusedAsync(api, server.RunId, Request(admin.Id, version.id, "00000002"), HttpStatusCode.Forbidden, ApiErrorCodes.NotAllowed);
        await server.JoinAsync(admin.Player, admin.Character);
        await RoleAsync(api, admin.Player.Name, "player");
        await RefusedAsync(api, server.RunId, Request(admin.Id, version.id, "00000002"), HttpStatusCode.Forbidden, ApiErrorCodes.NotAllowed);
        await api.StartServerAsync("1");
        await RefusedAsync(api, server.RunId, Request(admin.Id, version.id, "00000002"), HttpStatusCode.Conflict, ApiErrorCodes.RunEnded);
        Assert.Single(await api.DbAsync(db => db.ContentVersions.AsNoTracking().ToListAsync(Ct)));
    }

    /// <summary>Its own code: the other 409 of this route means that the server must stop.</summary>
    [Fact]
    public async Task Publish_StaleBase_HasItsOwnCode()
    {
        var (api, server, admin, _) = await InTheWorldAsync(postgres);
        await using var _ = api;
        await RefusedAsync(api, server.RunId, Request(admin.Id, 5), HttpStatusCode.Conflict, ApiErrorCodes.ContentOutdated);

        // The Weapon Creator was faster.
        var (_, first) = await PublishAsync(api, server, Request(admin.Id));
        var creator = Request(null, first.id, "00000002").content;
        using (var response = await api.Http.PublishAsync(creator, Ct))
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            Assert.Equal("secret publisher", (await response.ReadAsync<PublishContentResponse>(Ct)).version.publishedBy); // that route keeps its words
        }

        var before = await SnapshotAsync(api);
        await RefusedAsync(api, server.RunId, Request(admin.Id, first.id, "00000003"), HttpStatusCode.Conflict, ApiErrorCodes.ContentOutdated);
        Assert.Equal(before, await SnapshotAsync(api));
    }

    [Fact]
    public async Task Publish_TwoAtOnce_OneWins_AndOnlyThatOneIsWrittenDown()
    {
        var (api, server, admin, _) = await InTheWorldAsync(postgres);
        await using var _ = api;
        var answers = await Task.WhenAll(Enumerable.Range(1, 6).Select(async i =>
        {
            using var response = await api.SendAsync(HttpMethod.Post, RouteOf(server.RunId), Request(admin.Id, 0, $"0000000{i}"), TestApi.ServiceToken);
            return response.StatusCode;
        }));
        Assert.Equal((1, 5), (answers.Count(s => s == HttpStatusCode.Created), answers.Count(s => s == HttpStatusCode.Conflict)));
        Assert.Single(await api.DbAsync(db => db.ContentVersions.AsNoTracking().ToListAsync(Ct)));
        Assert.Single(await api.DbAsync(db => db.ModerationLog.AsNoTracking().Where(l => l.Action == "publish_weapons").ToListAsync(Ct)));
    }

    [Fact]
    public async Task Publish_BadRequest_Is400_AndTellsTheFirstProblems()
    {
        var (api, server, admin, _) = await InTheWorldAsync(postgres);
        await using var _ = api;
        var before = await SnapshotAsync(api);

        var unknown = JsonNode.Parse(JsonSerializer.Serialize(Request(admin.Id), HealthJson.ContractJson))!;
        unknown["content"]!["weapons"]![0]!["newField"] = 1;
        foreach (var bad in new object[] { Request(null), Request("x"), new RunPublishRequest { actorAccountId = admin.Id }, "{", unknown.ToJsonString() })
        {
            await RefusedAsync(api, server.RunId, bad, HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest);
        }

        var wrong = Request(admin.Id);
        foreach (var weapon in wrong.content.weapons)
        {
            weapon.damageCentiHp = -1;
        }

        using var response = await api.SendAsync(HttpMethod.Post, RouteOf(server.RunId), wrong, TestApi.ServiceToken);
        var answer = await response.ReadAsync<ApiErrorResponse>(Ct);
        Assert.Equal((HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest), (response.StatusCode, answer.code));
        Assert.Contains(wrong.content.weapons[0].id, answer.error, StringComparison.Ordinal);
        Assert.Contains($"... and {wrong.content.weapons.Length - 3} more.", answer.error, StringComparison.Ordinal);
        Assert.Equal(before, await SnapshotAsync(api));
    }
}
