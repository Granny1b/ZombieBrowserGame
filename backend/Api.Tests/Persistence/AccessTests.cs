using System.Net;
using System.Text.RegularExpressions;
using Game.Api.Auth;
using Game.Contracts.Accounts;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Game.Api.Tests.Persistence;

/// <summary>
/// Who gets past the door (ADR 010 P1, V5). Everything here is decided before the database is used: there is none, so a
/// request that gets through fails with a 500.
/// </summary>
public sealed class AccessTests
{
    private static readonly (HttpMethod Method, string Route)[] PlayerRoutes =
    [
        (HttpMethod.Post, ApiRoutes.AuthLogout), (HttpMethod.Get, ApiRoutes.Characters), (HttpMethod.Post, ApiRoutes.Characters),
        (HttpMethod.Get, ApiRoutes.WithId(ApiRoutes.Character, Journal.NewId())),
        (HttpMethod.Post, ApiRoutes.WithId(ApiRoutes.CharacterSelect, Journal.NewId())),
        (HttpMethod.Post, ApiRoutes.WithId(ApiRoutes.CharacterJoin, Journal.NewId())),
        (HttpMethod.Get, ApiRoutes.Stash), (HttpMethod.Post, ApiRoutes.StashDeposit), (HttpMethod.Post, ApiRoutes.StashWithdraw),
        (HttpMethod.Get, ApiRoutes.Social), (HttpMethod.Post, ApiRoutes.SocialFriendRequest), (HttpMethod.Post, ApiRoutes.SocialFriendAnswer),
        (HttpMethod.Post, ApiRoutes.SocialFriendRemove), (HttpMethod.Post, ApiRoutes.SocialBlock), (HttpMethod.Post, ApiRoutes.SocialUnblock),
        (HttpMethod.Post, ApiRoutes.PartyInvite), (HttpMethod.Post, ApiRoutes.PartyAnswer), (HttpMethod.Post, ApiRoutes.PartyLeave),
        (HttpMethod.Post, ApiRoutes.PartyKick), (HttpMethod.Post, ApiRoutes.PartyLeader), (HttpMethod.Post, ApiRoutes.PartyReady),
        (HttpMethod.Post, ApiRoutes.PartyStart), (HttpMethod.Get, ApiRoutes.Servers),
    ];

    private static readonly (HttpMethod Method, string Route)[] ServerRoutes =
    [
        (HttpMethod.Post, ApiRoutes.GameServerRuns),
        (HttpMethod.Post, ApiRoutes.WithId(ApiRoutes.GameServerJoins, Journal.NewId())),
        (HttpMethod.Post, ApiRoutes.WithId(ApiRoutes.GameServerJournal, Journal.NewId())),
        (HttpMethod.Post, ApiRoutes.WithId(ApiRoutes.GameServerModeration, Journal.NewId())),
        (HttpMethod.Post, ApiRoutes.WithId(ApiRoutes.GameServerStatus, Journal.NewId())),
        (HttpMethod.Post, ApiRoutes.WithId(ApiRoutes.GameServerBans, Journal.NewId())),
        (HttpMethod.Post, ApiRoutes.WithId(ApiRoutes.GameServerContentWeapons, Journal.NewId())),
    ];

    /// <summary>Has no body, so it cannot be in the list above.</summary>
    private static readonly string PlayersRoute = ApiRoutes.WithId(ApiRoutes.GameServerPlayers, Journal.NewId());

    private static TestApi Api(Dictionary<string, string?>? settings = null) => new(ContentTestClient.NoDatabase, settings: settings);

    [Fact]
    public async Task PlayerRoutes_WithoutAPlayersToken_Are401()
    {
        await using var api = Api();
        foreach (var token in new[] { null, "", "nonsense", "a.b.c", TestApi.ServiceToken, ContentTestClient.AdminToken, TestApi.JwtSecret })
        {
            foreach (var (method, route) in PlayerRoutes)
            {
                await api.RefusedAsync(HttpStatusCode.Unauthorized, ApiErrorCodes.Unauthorized, method, route, method == HttpMethod.Post ? "{}" : null, token);
            }
        }
    }

    [Fact]
    public async Task ServerRoutes_WithoutTheServiceToken_Are401()
    {
        await using var api = Api();
        var player = api.Factory.Services.GetRequiredService<PlayerTokens>().CreateAccess(Guid.NewGuid(), Guid.NewGuid()).Token;
        foreach (var token in new[] { null, "nonsense", player, ContentTestClient.AdminToken, TestApi.JwtSecret, TestApi.ServiceToken + "x" })
        {
            foreach (var (method, route) in ServerRoutes)
            {
                await api.RefusedAsync(HttpStatusCode.Unauthorized, ApiErrorCodes.Unauthorized, method, route, "not even json", token);
            }

            await api.RefusedAsync(HttpStatusCode.Unauthorized, ApiErrorCodes.Unauthorized, HttpMethod.Get, PlayersRoute, null, token);
        }
    }

    [Fact]
    public async Task AdminRoute_WithTheOtherTokens_Is401()
    {
        await using var api = Api();
        using var response = await api.SendAsync(HttpMethod.Post, ApiRoutes.AdminContentWeapons, "{}", TestApi.ServiceToken);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("true", HttpStatusCode.NotFound)]
    [InlineData("TRUE", HttpStatusCode.NotFound)]
    [InlineData("false", HttpStatusCode.BadRequest)] // got to the handler, which wants a body
    public async Task ServerRoutes_ThroughThePublicSite_Are404(string publicSite, HttpStatusCode expected)
    {
        await using var api = Api();
        foreach (var (method, route) in ServerRoutes)
        {
            using var response = await api.SendAsync(method, route, "{", TestApi.ServiceToken, (StaticTokens.PublicSiteHeader, publicSite));
            Assert.Equal(expected, response.StatusCode);
        }

        if (expected == HttpStatusCode.NotFound)
        {
            using var response = await api.SendAsync(HttpMethod.Get, PlayersRoute, null, TestApi.ServiceToken, (StaticTokens.PublicSiteHeader, publicSite));
            Assert.Equal(expected, response.StatusCode);
        }
    }

    /// <summary>
    /// Every route there is, whoever maps it: without a token it answers 401, except the few that are meant for
    /// everybody. A new one that forgets its group fails here.
    /// </summary>
    [Fact]
    public async Task EveryRoute_ExceptTheOpenOnes_WantsAToken()
    {
        await using var api = Api();
        string[] open =
        [
            ApiRoutes.Health, ApiRoutes.HealthLive, ApiRoutes.ContentVersions, ApiRoutes.ContentVersionsLatest, ApiRoutes.ContentVersionWeapons,
            ApiRoutes.Accounts, ApiRoutes.AuthLogin, ApiRoutes.AuthRefresh,

            // The dashboard's page and files hold no data (ADR 022); its data routes want the dashboard key like any other.
            ApiRoutes.Ops, ApiRoutes.Ops + "/ops.js", ApiRoutes.Ops + "/ops.css",
        ];
        var routes = api.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => (Route: Regex.Replace("/" + e.RoutePattern.RawText!.TrimStart('/'), "{id[^}]*}", "{id}"),
                e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods,
                Id: e.RoutePattern.RawText!.Contains("{id:long}", StringComparison.Ordinal) ? "1" : Journal.NewId())).ToList();
        Assert.All(open, o => Assert.Contains(routes, r => r.Route == o));
        Assert.Contains(routes, r => r.Route == ApiRoutes.GameServerModeration);
        foreach (var (route, methods, id) in routes.Where(r => !open.Contains(r.Route)))
        {
            foreach (var method in methods)
            {
                using var response = await api.SendAsync(
                    new HttpMethod(method), ApiRoutes.WithId(route, id), method == "POST" ? "{}" : null);
                Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{method} {route}: {response.StatusCode}");
            }
        }
    }

    /// <summary>The same claims in every token; only one thing is wrong in each.</summary>
    [Theory]
    [InlineData("good", true)]
    [InlineData("expired", false)]
    [InlineData("no expiry", false)]
    [InlineData("other key", false)]
    [InlineData("other issuer", false)]
    [InlineData("other audience", false)]
    [InlineData("other type", false)]
    [InlineData("other algorithm", false)]
    [InlineData("unsigned", false)]
    [InlineData("changed", false)]
    [InlineData("no account", false)]
    public async Task AccessToken_OnlyOursCounts(string what, bool accepted)
    {
        await using var api = Api();
        var tokens = api.Factory.Services.GetRequiredService<PlayerTokens>();
        var (account, login) = (Guid.NewGuid(), Guid.NewGuid());
        var key = what == "other key" ? "unit-test-other-secret-0123456789abcdef" : TestApi.JwtSecret;
        var now = api.Clock.GetUtcNow().UtcDateTime;
        var token = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = what == "other issuer" ? "somebody" : PlayerTokens.Issuer,
            Audience = what == "other audience" ? "somebody" : PlayerTokens.Audience,
            TokenType = what == "other type" ? "JWT" : PlayerTokens.TokenType,
            IssuedAt = now.AddMinutes(-20),
            Expires = what == "no expiry" ? null : now.AddSeconds(what == "expired" ? 0 : 1),
            Claims = new Dictionary<string, object>
            {
                [JwtRegisteredClaimNames.Sub] = what == "no account" ? "me" : account.ToString(),
                [JwtRegisteredClaimNames.Sid] = login.ToString(),
            },
            SigningCredentials = what == "unsigned" ? null : new SigningCredentials(
                new SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(key.PadRight(64, '0')[..(what == "other algorithm" ? 64 : key.Length)])),
                what == "other algorithm" ? SecurityAlgorithms.HmacSha512 : SecurityAlgorithms.HmacSha256),
        });
        if (what == "changed")
        {
            var parts = token.Split('.');
            var payload = Base64UrlEncoder.Decode(parts[1]).Replace(account.ToString(), Guid.NewGuid().ToString(), StringComparison.Ordinal);
            token = $"{parts[0]}.{Base64UrlEncoder.Encode(payload)}.{parts[2]}";
        }

        Assert.Equal(accepted ? new PlayerIdentity(account, login) : null, await tokens.ReadAccessAsync(token));
        if (!accepted)
        {
            await api.RefusedAsync(HttpStatusCode.Unauthorized, ApiErrorCodes.Unauthorized, HttpMethod.Get, ApiRoutes.Characters, null, token);
        }
    }

    [Fact]
    public async Task AccessToken_IsGoodFor15Minutes()
    {
        await using var api = Api();
        var tokens = api.Factory.Services.GetRequiredService<PlayerTokens>();
        var player = new PlayerIdentity(Guid.NewGuid(), Guid.NewGuid());
        var (token, expires) = tokens.CreateAccess(player.AccountId, player.LoginId);
        Assert.Equal(api.Clock.GetUtcNow().AddMinutes(15), expires);

        api.Clock.Advance((15 * 60) - 1);
        Assert.Equal(player, await tokens.ReadAccessAsync(token));
        api.Clock.Advance(1);
        Assert.Null(await tokens.ReadAccessAsync(token));
    }

    [Theory]
    [InlineData("Auth:JwtSecret", null)]
    [InlineData("Auth:JwtSecret", "change-me-jwt-secret-that-is-long-enough")]
    [InlineData("Auth:JwtSecret", "too short")]
    [InlineData("Auth:JwtSecret", TestApi.ServiceToken)]
    [InlineData("Auth:GameServerServiceToken", null)]
    [InlineData("Auth:GameServerServiceToken", "change-me-gameserver-token-long-enough")]
    [InlineData("Auth:GameServerServiceToken", ContentTestClient.AdminToken)]
    public async Task UnusableSecret_SwitchesItsRoutesOff(string setting, string? value)
    {
        await using var api = Api(new() { [setting] = value });
        var auth = api.Factory.Services.GetRequiredService<IOptions<AuthOptions>>().Value;
        var twice = value is TestApi.ServiceToken or ContentTestClient.AdminToken;
        if (setting == "Auth:JwtSecret")
        {
            Assert.Equal((false, !twice, true), (auth.PlayersEnabled, auth.GameServersEnabled, auth.ContentAdminEnabled));
            await api.RefusedAsync(HttpStatusCode.ServiceUnavailable, ApiErrorCodes.Disabled, HttpMethod.Post, ApiRoutes.Accounts, "{}", null);
            await api.RefusedAsync(HttpStatusCode.ServiceUnavailable, ApiErrorCodes.Disabled, HttpMethod.Get, ApiRoutes.Characters, null, "x");
        }
        else
        {
            Assert.Equal((true, false, !twice), (auth.PlayersEnabled, auth.GameServersEnabled, auth.ContentAdminEnabled));
            await api.RefusedAsync(HttpStatusCode.ServiceUnavailable, ApiErrorCodes.Disabled, HttpMethod.Post, ApiRoutes.GameServerRuns, "{}", value);
        }
    }

    [Theory]
    [InlineData("ab", "correct horse")]
    [InlineData("abcdefghijklmnopqrstu", "correct horse")]
    [InlineData("1abc", "correct horse")]
    [InlineData("ab cd", "correct horse")]
    [InlineData("аdmin", "correct horse")] // the first letter is Cyrillic
    [InlineData("admin\n", "correct horse")]
    [InlineData(null, "correct horse")]
    [InlineData("somebody", "too short")]
    [InlineData("somebody", null)]
    public async Task Register_BadNameOrPassword_Is400(string? name, string? password)
    {
        await using var api = Api();
        await api.RefusedAsync(HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest, HttpMethod.Post, ApiRoutes.Accounts,
            new CredentialsRequest { name = name!, password = password! }, null);
    }

    [Fact]
    public async Task Register_WhenClosed_Is403()
    {
        await using var api = Api(new() { ["Auth:RegistrationOpen"] = "false" });
        await api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.RegistrationClosed, HttpMethod.Post, ApiRoutes.Accounts,
            new CredentialsRequest { name = "somebody", password = "correct horse" }, null);
    }

    private const string Code = "a-code-only-for-this-test";

    /// <summary>ADR 036. The invite is asked for first, so that the menu can show the field.</summary>
    [Theory]
    [InlineData(null, ApiErrorCodes.InviteNeeded)]
    [InlineData("", ApiErrorCodes.InviteNeeded)]
    [InlineData("   ", ApiErrorCodes.InviteNeeded)]
    [InlineData("A-CODE-ONLY-FOR-THIS-TEST", ApiErrorCodes.InviteWrong)]
    [InlineData("a-code-only-for-this-tes", ApiErrorCodes.InviteWrong)]
    public async Task Register_WithoutTheInviteCode_Is403(string? invite, string code)
    {
        await using var api = Api(new() { ["Auth:RegistrationCode"] = Code });
        await api.RefusedAsync(HttpStatusCode.Forbidden, code, HttpMethod.Post, ApiRoutes.Accounts,
            new CredentialsRequest { name = "somebody", password = "correct horse", invite = invite! }, null);
        await api.RefusedAsync(HttpStatusCode.Forbidden, code, HttpMethod.Post, ApiRoutes.Accounts,
            new CredentialsRequest { invite = invite! }, null);
    }

    [Fact]
    public async Task Register_WithTheInviteCode_IsJudgedLikeAnyOther()
    {
        await using var api = Api(new() { ["Auth:RegistrationCode"] = " " + Code + " " });
        await api.RefusedAsync(HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest, HttpMethod.Post, ApiRoutes.Accounts,
            new CredentialsRequest { name = "no", password = "short", invite = Code + "\n" }, null);
    }

    /// <summary>The placeholders of infra/.env.example are public: they let nobody in, instead of everybody.</summary>
    [Fact]
    public async Task Register_WithAPlaceholderAsCode_IsRefused()
    {
        await using var api = Api(new() { ["Auth:RegistrationCode"] = "change-me-code" });
        await api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.InviteWrong, HttpMethod.Post, ApiRoutes.Accounts,
            new CredentialsRequest { name = "somebody", password = "correct horse", invite = "change-me-code" }, null);
    }

    [Fact]
    public async Task InviteCodes_CannotBeTriedForEver()
    {
        await using var api = Api(new() { ["Auth:RegistrationCode"] = Code, ["RateLimits:InvitePerHour"] = "3" });
        for (var i = 0; i < 3; i++)
        {
            await api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.InviteWrong, HttpMethod.Post, ApiRoutes.Accounts,
                new CredentialsRequest { name = "somebody", password = "correct horse", invite = "guess" + i }, null);
        }

        // Also the right one: the answer must not tell that it was.
        await api.RefusedAsync(HttpStatusCode.TooManyRequests, ApiErrorCodes.TooManyRequests, HttpMethod.Post, ApiRoutes.Accounts,
            new CredentialsRequest { name = "somebody", password = "correct horse", invite = Code }, null);
    }

    [Fact]
    public async Task InviteCodes_ThatAreRight_DoNotCount()
    {
        await using var api = Api(new() { ["Auth:RegistrationCode"] = Code, ["RateLimits:InvitePerHour"] = "2" });
        for (var i = 0; i < 5; i++)
        {
            await api.RefusedAsync(HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest, HttpMethod.Post, ApiRoutes.Accounts,
                new CredentialsRequest { name = "somebody", password = "short", invite = Code }, null);
        }
    }

    [Fact]
    public async Task Bodies_NotJson_Are400()
    {
        await using var api = Api();
        foreach (var body in new[] { "", "null", "[]", "{", "{\"name\":5}" })
        {
            await api.RefusedAsync(HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest, HttpMethod.Post, ApiRoutes.Accounts, body, null);
        }
    }

    [Fact]
    public async Task Body_InAnUnknownCharset_Is400()
    {
        await using var api = Api();
        using var content = new ByteArrayContent("{}"u8.ToArray());
        content.Headers.TryAddWithoutValidation("Content-Type", "application/json; charset=foo");
        using var response = await api.Http.PostAsync(new Uri(ApiRoutes.Accounts, UriKind.Relative), content, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ServerRoutes_WithAMalformedRunId_Are404WithACode()
    {
        await using var api = Api();
        foreach (var route in new[]
                 {
                     ApiRoutes.GameServerJoins, ApiRoutes.GameServerJournal, ApiRoutes.GameServerModeration, ApiRoutes.GameServerStatus,
                     ApiRoutes.GameServerBans, ApiRoutes.GameServerContentWeapons,
                 })
        {
            await api.RefusedAsync(HttpStatusCode.NotFound, ApiErrorCodes.RunEnded, HttpMethod.Post, ApiRoutes.WithId(route, "nonsense"), "{}", TestApi.ServiceToken);
        }

        await api.RefusedAsync(HttpStatusCode.NotFound, ApiErrorCodes.RunEnded, HttpMethod.Get, ApiRoutes.WithId(ApiRoutes.GameServerPlayers, "nonsense"), null, TestApi.ServiceToken);
    }

    /// <summary>While the database cannot be reached, no server can be heard, so none can be lost.</summary>
    [Fact]
    public async Task UnreachableDatabase_StartsTheClockOfLostServersAgain()
    {
        await using var api = Api();
        var watch = api.Factory.Services.GetRequiredService<GameServers.DatabaseWatch>();
        var before = watch.Since;
        api.Clock.Advance(500);
        Assert.Equal(before, watch.Since);
        await Assert.ThrowsAnyAsync<Exception>(() => api.SendAsync(
            HttpMethod.Post, ApiRoutes.WithId(ApiRoutes.GameServerJournal, Journal.NewId()), """{"firstSeq":1,"entries":[]}""", TestApi.ServiceToken));
        Assert.Equal(before.AddSeconds(500), watch.Since);
    }

    /// <summary>
    /// On the real web server: the in-memory one knows no body limits. The server answers without reading a body that is too
    /// large and hangs up, so a client that is still sending may see a broken connection instead of the answer. The client here
    /// asks first (Expect: 100-continue) and sends the body only when the server wants it.
    /// </summary>
    [Fact]
    public async Task Bodies_TooLarge_Are400OnEveryRoute()
    {
        await using var factory = new ApiFactory(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = ContentTestClient.NoDatabase,
            ["Auth:JwtSecret"] = TestApi.JwtSecret,
            ["Auth:GameServerServiceToken"] = TestApi.ServiceToken,
        });
        factory.UseKestrel(0);
        factory.StartServer();
        using var handler = new SocketsHttpHandler { Expect100ContinueTimeout = TimeSpan.FromMinutes(1) };
        using var http = new HttpClient(handler) { BaseAddress = factory.ClientOptions.BaseAddress };
        http.DefaultRequestHeaders.ExpectContinue = true;
        http.DefaultRequestHeaders.Authorization = new("Bearer", TestApi.ServiceToken);
        foreach (var (route, bytes, refused) in new[]
                 {
                     (ApiRoutes.Accounts, 5_000, true), (ApiRoutes.AuthRefresh, 5_000, true), (ApiRoutes.GameServerRuns, 5_000, true),
                     (ServerRoutes[1].Route, 5_000, true), (ServerRoutes[3].Route, 5_000, true), (ServerRoutes[2].Route, 5 * 1024 * 1024, true), (ServerRoutes[2].Route, 2 * 1024 * 1024, false),
                     (ServerRoutes[5].Route, 5_000, true), (ServerRoutes[6].Route, 5 * 1024 * 1024, true), (ServerRoutes[6].Route, 2 * 1024 * 1024, false),
                 })
        {
            using var body = new StringContent(new string(' ', bytes) + "{\"name\":", System.Text.Encoding.UTF8, "application/json");
            using var response = await http.PostAsync(route, body, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Equal(refused, text.Contains("too large", StringComparison.Ordinal));
        }
    }

    /// <summary>The limits count before the database is asked, so a burst does not reach it.</summary>
    [Fact]
    public async Task Login_TooOftenFromOneAddress_Is429()
    {
        await using var api = Api(new() { ["RateLimits:LoginPerMinute"] = "2" });
        async Task<HttpResponseMessage> LoginFrom(string address) => await api.SendAsync(
            HttpMethod.Post, ApiRoutes.AuthLogin, new CredentialsRequest { name = "x", password = "y" }, null, ("X-Forwarded-For", address));

        foreach (var expected in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests })
        {
            // Only the last entry is the proxy's: whatever the client writes before it changes nothing.
            using var response = await LoginFrom($"198.51.100.{Random.Shared.Next(200)}, 203.0.113.7");
            Assert.Equal(expected, response.StatusCode);
            Assert.Equal(expected == HttpStatusCode.TooManyRequests, response.Headers.RetryAfter is not null);
        }

        using var other = await LoginFrom("203.0.113.8");
        Assert.Equal(HttpStatusCode.Unauthorized, other.StatusCode);
    }
}
