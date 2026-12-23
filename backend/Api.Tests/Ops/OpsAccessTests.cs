using System.Net;
using Game.Api.Auth;
using Game.Api.Ops;
using Game.Api.Tests.Persistence;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Game.Api.Tests.Ops;

/// <summary>
/// Who may see the developer dashboard (ADR 022). No database: every refusal here comes before any query, and the page needs
/// none.
/// </summary>
public sealed class OpsAccessTests
{
    // Made up, used only by these in-memory hosts.
    public const string OpsKey = "unit-test-ops-key-0123456789abcdef0123";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ApiFactory Api(string? opsKey = OpsKey) => new(new Dictionary<string, string?>
    {
        ["ConnectionStrings:Default"] = ContentTestClient.NoDatabase,
        ["Database:MigrateOnStartup"] = "false",
        ["Auth:ContentAdminToken"] = ContentTestClient.AdminToken,
        ["Auth:JwtSecret"] = TestApi.JwtSecret,
        ["Auth:GameServerServiceToken"] = TestApi.ServiceToken,
        ["Auth:OpsToken"] = opsKey,
    });

    private static async Task<HttpResponseMessage> GetAsync(ApiFactory api, string route, string? key = null, bool fromPublicSite = false)
    {
        using var client = api.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, route);
        if (!string.IsNullOrEmpty(key))
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
        }

        request.Headers.Add(StaticTokens.PublicSiteHeader, fromPublicSite ? "true" : "false");
        return await client.SendAsync(request, Ct);
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await response.ReadAsync<ApiErrorResponse>(Ct)).code;

    public static TheoryData<string> DataRoutes =>
    [
        ApiRoutes.OpsOverview,
        ApiRoutes.OpsRuns,
        ApiRoutes.OpsRun.Replace("{id:guid}", Guid.NewGuid().ToString(), StringComparison.Ordinal),
        ApiRoutes.OpsRefusals,
        ApiRoutes.OpsRefusal.Replace("{id:long}", "1", StringComparison.Ordinal),
        ApiRoutes.OpsPlayers + "?q=a",
        ApiRoutes.OpsAccount.Replace("{id:guid}", Guid.NewGuid().ToString(), StringComparison.Ordinal),
        ApiRoutes.OpsItems + "?owner=stash&id=" + Guid.NewGuid(),
        ApiRoutes.OpsItem.Replace("{id:guid}", Guid.NewGuid().ToString(), StringComparison.Ordinal),
        ApiRoutes.OpsModeration,
        ApiRoutes.OpsHost,
        ApiRoutes.OpsReports,
        ApiRoutes.OpsReport.Replace("{id:guid}", Guid.NewGuid().ToString(), StringComparison.Ordinal),
        ApiRoutes.OpsReportPicture.Replace("{id:guid}", Guid.NewGuid().ToString(), StringComparison.Ordinal),
        OpsEndpoints.ItemChanges + "?character=" + Guid.NewGuid(),
    ];

    [Fact]
    public async Task ThePage_IsServed_WithAStrictPolicy()
    {
        await using var api = Api();
        foreach (var (file, type) in new[]
                 {
                     ("", "text/html"),
                     ("/ops.js", "text/javascript"),
                     ("/ops.css", "text/css"),
                 })
        {
            using var response = await GetAsync(api, ApiRoutes.Ops + file);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(type, response.Content.Headers.ContentType?.MediaType);
            Assert.Equal(OpsPage.ContentSecurityPolicy, response.Headers.GetValues("Content-Security-Policy").Single());
            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
            Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        }

        // The page names its files with absolute paths: they are the routes above.
        using var page = await GetAsync(api, ApiRoutes.Ops);
        var html = await page.Content.ReadAsStringAsync(Ct);
        Assert.Contains($"src=\"{ApiRoutes.Ops}/ops.js\"", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"{ApiRoutes.Ops}/ops.css\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", html, StringComparison.Ordinal); // nothing inline: the policy would block it

        // The script calls the data routes under this prefix.
        using var script = await GetAsync(api, ApiRoutes.Ops + "/ops.js");
        Assert.Contains($"\"{ApiRoutes.OpsData}\"", await script.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.DoesNotContain("innerHTML", await script.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ThePage_IsNotThere_ThroughThePublicSite()
    {
        await using var api = Api();
        foreach (var file in new[] { "", "/ops.js", "/ops.css" })
        {
            using var response = await GetAsync(api, ApiRoutes.Ops + file, fromPublicSite: true);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Theory]
    [MemberData(nameof(DataRoutes))]
    public async Task TheData_IsNotThere_ThroughThePublicSite_EvenWithTheKey(string route)
    {
        await using var api = Api();
        using var response = await GetAsync(api, route, OpsKey, fromPublicSite: true);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(DataRoutes))]
    public async Task TheData_NeedsTheKey(string route)
    {
        await using var api = Api();
        foreach (var key in new[] { null, "", "wrong-key-0123456789abcdef0123456789", ContentTestClient.AdminToken, TestApi.ServiceToken })
        {
            using var response = await GetAsync(api, route, key);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(OpsTokenFilter.WrongKey, await CodeAsync(response));
            Assert.Equal("Bearer", response.Headers.WwwAuthenticate.Single().Scheme);
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short-key")]
    [InlineData("change-me-ops-token-0123456789abcdef0123")]
    [InlineData(TestApi.JwtSecret)] // the same as another secret: both are switched off
    public async Task WithoutAUsableKey_TheDataIsSwitchedOff(string? configured)
    {
        await using var api = Api(configured);
        using var response = await GetAsync(api, ApiRoutes.OpsOverview, configured);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(OpsTokenFilter.Disabled, await CodeAsync(response));
    }

    [Fact]
    public void TheKey_MustDifferFromTheOtherSecrets()
    {
        var options = new AuthOptions
        {
            ContentAdminToken = ContentTestClient.AdminToken,
            JwtSecret = TestApi.JwtSecret,
            GameServerServiceToken = TestApi.ServiceToken,
            OpsToken = OpsKey,
        };
        Assert.True(options.OpsEnabled && options.PlayersEnabled && options.GameServersEnabled && options.ContentAdminEnabled);

        options.OpsToken = TestApi.ServiceToken;
        Assert.False(options.OpsEnabled);
        Assert.False(options.GameServersEnabled);
    }

    [Fact]
    public async Task TheDashboard_OnlyReads()
    {
        await using var api = Api();
        using var client = api.CreateClient();
        foreach (var method in new[] { HttpMethod.Post, HttpMethod.Put, HttpMethod.Delete, HttpMethod.Patch })
        {
            using var request = new HttpRequestMessage(method, ApiRoutes.OpsOverview);
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", OpsKey);
            using var response = await client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        }

        // Every route under the dashboard's address, also one that somebody adds later.
        var routes = api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => ("/" + e.RoutePattern.RawText!.TrimStart('/')).StartsWith(ApiRoutes.Ops, StringComparison.Ordinal))
            .ToList();
        Assert.True(routes.Count >= DataRoutes.Count, $"{routes.Count} routes");
        Assert.All(routes, r => Assert.Equal(["GET"], r.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods));
    }

    /// <summary>Players write names and reports. The page has no way to turn a text into a part of itself.</summary>
    [Fact]
    public async Task ThePage_NeverMakesHtmlFromData()
    {
        await using var api = Api();
        using var script = await GetAsync(api, ApiRoutes.Ops + "/ops.js");
        var text = await script.Content.ReadAsStringAsync(Ct);
        foreach (var way in new[]
                 {
                     "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "createContextualFragment", "DOMParser", "setHTML", "srcdoc", "eval(", "new Function",
                     "blob:", "createObjectURL",
                 })
        {
            Assert.DoesNotContain(way, text, StringComparison.Ordinal);
        }

        // One picture on the whole page, and its address starts with a fixed type.
        Assert.Equal(1, text.Split("src:").Length - 1);
        Assert.Contains("return \"data:image/jpeg;base64,\" + btoa(text);", text, StringComparison.Ordinal);
    }
}
