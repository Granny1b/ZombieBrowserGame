using System.Net;
using Game.Contracts.Accounts;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Microsoft.EntityFrameworkCore;

namespace Game.Api.Tests.Persistence;

/// <summary>Accounts and logins against a real PostgreSQL (ADR 010 P2).</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class AccountTests(PostgresFixture postgres)
{
    private const string Password = "correct horse";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<AuthResponse> LoginAsync(TestApi api, string name, string password = Password) =>
        api.OkAsync<AuthResponse>(HttpMethod.Post, ApiRoutes.AuthLogin, new CredentialsRequest { name = name, password = password }, null);

    private static Task<AuthResponse> RefreshAsync(TestApi api, string token) =>
        api.OkAsync<AuthResponse>(HttpMethod.Post, ApiRoutes.AuthRefresh, new RefreshRequest { refreshToken = token }, null);

    private static Task RefusedRefreshAsync(TestApi api, string? token) => api.RefusedAsync(
        HttpStatusCode.Unauthorized, ApiErrorCodes.Unauthorized, HttpMethod.Post, ApiRoutes.AuthRefresh, new RefreshRequest { refreshToken = token! }, null);

    private static Task LoggedOutAsync(TestApi api, string access) =>
        api.RefusedAsync(HttpStatusCode.Unauthorized, ApiErrorCodes.Unauthorized, HttpMethod.Get, ApiRoutes.Characters, null, access);

    [Fact]
    public async Task Register_ThenLogIn_IsTheSameAccount()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var player = await api.RegisterAsync("Some-Body_1");

        var login = await LoginAsync(api, "sOME-body_1");

        Assert.Equal((player.AccountId, "Some-Body_1"), (login.accountId, login.name));
        Assert.Equal(api.Clock.GetUtcNow().AddMinutes(15), DateTimeOffset.Parse(login.accessTokenExpiresAt, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Empty((await api.CharactersAsync(player)).characters);
        Assert.Empty((await api.CharactersAsync(player with { Access = login.accessToken })).characters);
    }

    /// <summary>ADR 036: a code that is set later locks nobody out, and it is stored nowhere.</summary>
    [Fact]
    public async Task InviteCode_IsForNewAccountsOnly()
    {
        const string code = "a-code-only-for-this-test";
        await using var api = await TestApi.CreateAsync(postgres, new() { ["Auth:RegistrationCode"] = code });
        var body = new CredentialsRequest { name = "Invited", password = Password, invite = code };
        var made = await api.OkAsync<AuthResponse>(HttpMethod.Post, ApiRoutes.Accounts, body, null);

        Assert.Equal(made.accountId, (await LoginAsync(api, "Invited")).accountId);
        await RefreshAsync(api, made.refreshToken);
        var rows = await api.DbAsync(db => db.Database.SqlQuery<string>(
            $"SELECT t::text AS \"Value\" FROM accounts t UNION ALL SELECT t::text FROM login_sessions t").ToListAsync(Ct));
        Assert.DoesNotContain(rows, row => row.Contains(code, StringComparison.Ordinal));
    }

    /// <summary>G5: what somebody who reads the database finds.</summary>
    [Fact]
    public async Task Database_HoldsNoPasswordAndNoToken()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        await using var _ = api;
        await api.StartServerAsync();
        var player = await api.RegisterAsync();
        var ticket = await api.TicketAsync(player, await api.CreateCharacterAsync(player));

        var rows = string.Join('\n', await api.DbAsync(db => db.Database.SqlQuery<string>(
            $"""
             SELECT t::text AS "Value" FROM accounts t UNION ALL SELECT t::text FROM login_sessions t
             UNION ALL SELECT encode(refresh_hash, 'escape') FROM login_sessions
             UNION ALL SELECT t::text FROM join_tickets t UNION ALL SELECT encode(hash, 'escape') FROM join_tickets
             """).ToListAsync(Ct)));

        Assert.Contains("$argon2id$", rows, StringComparison.Ordinal);
        foreach (var secret in new[] { Password, player.Refresh, player.Access, ticket })
        {
            Assert.DoesNotContain(secret, rows, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task LogIn_WrongPasswordAndUnknownName_LookTheSame()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var player = await api.RegisterAsync();
        foreach (var (name, password) in new[] { (player.Name, "wrong horse"), (player.Name, Password + " "), ("nobody", Password), (player.Name, "") })
        {
            await api.RefusedAsync(HttpStatusCode.Unauthorized, ApiErrorCodes.WrongLogin, HttpMethod.Post, ApiRoutes.AuthLogin,
                new CredentialsRequest { name = name, password = password }, null);
        }
    }

    [Fact]
    public async Task Register_SameNameManyTimesAtOnce_MakesOneAccount()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var tries = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => api.SendAsync(
            HttpMethod.Post, ApiRoutes.Accounts, new CredentialsRequest { name = i % 2 == 0 ? "Twice" : "tWICE", password = Password })));

        Assert.Equal(1, tries.Count(t => t.StatusCode == HttpStatusCode.Created));
        Assert.Equal(7, tries.Count(t => t.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(1, await api.DbAsync(db => db.Accounts.CountAsync(Ct)));
        Assert.Equal(1, await api.DbAsync(db => db.LoginSessions.CountAsync(Ct)));
    }

    [Fact]
    public async Task Refresh_GivesNewTokens_AndAUsedOneEndsTheLogin()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var player = await api.RegisterAsync();
        var otherDevice = await LoginAsync(api, player.Name);

        api.Clock.Advance(20 * 60);
        await LoggedOutAsync(api, player.Access); // expired
        var second = await RefreshAsync(api, player.Refresh);
        Assert.Equal(player.AccountId, second.accountId);
        await api.CharactersAsync(player with { Access = second.accessToken });

        // Somebody uses the old one, much later: whoever has the new one is out as well.
        api.Clock.Advance(61);
        await RefusedRefreshAsync(api, player.Refresh);
        await LoggedOutAsync(api, second.accessToken);
        await RefusedRefreshAsync(api, second.refreshToken);

        // The other device is not.
        await RefreshAsync(api, otherDevice.refreshToken);
    }

    [Fact]
    public async Task Refresh_SameTokenAtOnce_GivesEverybodyTheSameNewOne()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        for (var round = 0; round < 10; round++)
        {
            var player = await api.RegisterAsync();
            var tries = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => api.SendAsync(
                HttpMethod.Post, ApiRoutes.AuthRefresh, new RefreshRequest { refreshToken = player.Refresh })));
            Assert.All(tries, t => Assert.Equal(HttpStatusCode.OK, t.StatusCode));
        }

        var one = await api.RegisterAsync();
        var first = await RefreshAsync(api, one.Refresh);
        api.Clock.Advance(59);
        var again = await RefreshAsync(api, one.Refresh); // its answer was lost
        Assert.Equal((first.refreshToken, first.refreshTokenExpiresAt), (again.refreshToken, again.refreshTokenExpiresAt));
        await api.CharactersAsync(one with { Access = first.accessToken });
        await api.CharactersAsync(one with { Access = again.accessToken });

        // Once the new one was used, the one before it is too old at once.
        await RefreshAsync(api, again.refreshToken);
        await RefusedRefreshAsync(api, one.Refresh);
        await LoggedOutAsync(api, again.accessToken);
    }

    [Fact]
    public async Task Refresh_NonsenseOrTooOld_Is401()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var player = await api.RegisterAsync();
        foreach (var token in new[] { null, "", "x", new string('A', 64), new string('=', 64), player.Access })
        {
            await RefusedRefreshAsync(api, token);
        }

        api.Clock.Advance(30 * 24 * 3600);
        await RefusedRefreshAsync(api, player.Refresh);
    }

    [Fact]
    public async Task LogOut_EndsThatLoginAtOnce()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var player = await api.RegisterAsync();
        var otherDevice = await LoginAsync(api, player.Name);

        using (var answer = await api.SendAsync(HttpMethod.Post, ApiRoutes.AuthLogout, null, player.Access))
        {
            Assert.Equal(HttpStatusCode.NoContent, answer.StatusCode);
        }

        await LoggedOutAsync(api, player.Access); // although it has 15 minutes left
        await RefusedRefreshAsync(api, player.Refresh);
        await api.CharactersAsync(player with { Access = otherDevice.accessToken });
    }

    [Fact]
    public async Task Ban_WorksAtOnce_UntilItEnds()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var server = await api.StartServerAsync();
        var player = await api.RegisterAsync();
        var character = await api.CreateCharacterAsync(player);
        var ticket = await api.TicketAsync(player, character);
        var until = api.Clock.GetUtcNow().AddMinutes(1);
        await api.DbAsync(db => db.Accounts.ExecuteUpdateAsync(s => s.SetProperty(a => a.BannedUntil, until), Ct));

        await api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.Banned, HttpMethod.Get, ApiRoutes.Characters, null, player.Access);
        await api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.Banned, HttpMethod.Post, ApiRoutes.AuthRefresh,
            new RefreshRequest { refreshToken = player.Refresh }, null);
        await api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.Banned, HttpMethod.Post, ApiRoutes.AuthLogin,
            new CredentialsRequest { name = player.Name, password = Password }, null);
        await api.RefusedAsync(HttpStatusCode.Unauthorized, ApiErrorCodes.WrongLogin, HttpMethod.Post, ApiRoutes.AuthLogin,
            new CredentialsRequest { name = player.Name, password = "wrong horse" }, null);
        using (var join = await server.RedeemAsync(ticket))
        {
            Assert.Equal((HttpStatusCode.Forbidden, ApiErrorCodes.Banned), (join.StatusCode, (await join.ReadAsync<ApiErrorResponse>(Ct)).code));
        }

        api.Clock.Advance(60);
        await api.CharactersAsync(player);
        await api.OkAsync<AuthResponse>(HttpMethod.Post, ApiRoutes.AuthRefresh, new RefreshRequest { refreshToken = player.Refresh }, null);
    }

    [Fact]
    public async Task LogIn_KeepsTenLogins_TheOldestGo()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var player = await api.RegisterAsync();
        for (var i = 0; i < 10; i++)
        {
            api.Clock.Advance(1);
            await LoginAsync(api, player.Name);
        }

        Assert.Equal(10, await api.DbAsync(db => db.LoginSessions.CountAsync(Ct)));
        await LoggedOutAsync(api, player.Access);
    }

    /// <summary>A name that is taken costs no account, the wait is the real one, and names still cannot be listed for ever.</summary>
    [Fact]
    public async Task OnlyAccountsReallyMade_CountAgainstTheHour()
    {
        await using var api = await TestApi.CreateAsync(postgres, new()
        {
            ["RateLimits:RegisterPerHour"] = "2", ["RateLimits:RegisterFailedPerHour"] = "4",
        });
        async Task WaitsAsync(string name, int seconds)
        {
            using var response = await api.SendAsync(
                HttpMethod.Post, ApiRoutes.Accounts, new CredentialsRequest { name = name, password = Password });
            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
            Assert.Equal(TimeSpan.FromSeconds(seconds), response.Headers.RetryAfter!.Delta);
            var error = await response.ReadAsync<ApiErrorResponse>(Ct);
            Assert.Equal((ApiErrorCodes.TooManyRequests, seconds), (error.code, error.retryAfterSeconds));
        }

        Task TakenAsync(string name) => api.RefusedAsync(HttpStatusCode.Conflict, ApiErrorCodes.NameTaken, HttpMethod.Post,
            ApiRoutes.Accounts, new CredentialsRequest { name = name, password = Password }, null);

        var one = await api.RegisterAsync();
        api.Clock.Advance(600);
        for (var i = 0; i < 3; i++)
        {
            await TakenAsync(one.Name);
        }

        await api.RegisterAsync(); // the second account, after three names that were taken
        await WaitsAsync(TestApi.NewName(), 3000);
        await WaitsAsync(one.Name, 3000); // and does not tell any more whether a name is taken

        api.Clock.Advance(3000);
        for (var i = 0; i < 6; i++)
        {
            await TakenAsync(one.Name);
        }

        await WaitsAsync(TestApi.NewName(), 3600);
        Assert.Equal(2, await api.DbAsync(db => db.Accounts.CountAsync(Ct)));
    }

    [Fact]
    public async Task ManySignUpsAtOnce_MakeNoMoreThanTheLimit()
    {
        await using var api = await TestApi.CreateAsync(postgres, new() { ["RateLimits:RegisterPerHour"] = "2" });
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => api.SendAsync(
            HttpMethod.Post, ApiRoutes.Accounts, new CredentialsRequest { name = TestApi.NewName(), password = Password })));
        Assert.All(answers, a => Assert.True(a.StatusCode is HttpStatusCode.Created or HttpStatusCode.TooManyRequests));
        Assert.InRange(await api.DbAsync(db => db.Accounts.CountAsync(Ct)), 1, 2);
    }

    [Fact]
    public async Task RateLimits_PerNameAndPerAccount()
    {
        await using var api = await TestApi.CreateAsync(postgres, new()
        {
            ["RateLimits:LoginPerNameAndAddressPerQuarter"] = "3", ["RateLimits:PlayerPerMinute"] = "2",
        });
        var (one, two) = (await api.RegisterAsync(), await api.RegisterAsync());
        for (var i = 0; i < 3; i++)
        {
            await api.RefusedAsync(HttpStatusCode.Unauthorized, ApiErrorCodes.WrongLogin, HttpMethod.Post, ApiRoutes.AuthLogin,
                new CredentialsRequest { name = one.Name, password = "wrong horse" }, null);
        }

        await api.RefusedAsync(HttpStatusCode.TooManyRequests, ApiErrorCodes.TooManyRequests, HttpMethod.Post, ApiRoutes.AuthLogin,
            new CredentialsRequest { name = one.Name, password = Password }, null);
        await LoginAsync(api, two.Name);

        await api.CharactersAsync(one);
        await api.CharactersAsync(one);
        await api.RefusedAsync(HttpStatusCode.TooManyRequests, ApiErrorCodes.TooManyRequests, HttpMethod.Get, ApiRoutes.Characters, null, one.Access);
        await api.CharactersAsync(two);
    }
}
