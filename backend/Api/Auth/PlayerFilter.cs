using Game.Api.Data;
using Game.Api.Http;
using Game.Contracts.Common;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Game.Api.Auth;

/// <summary>503 on the player routes when <c>JWT_SECRET</c> is not usable (ADR 010 P1), before anything else.</summary>
internal sealed class PlayersEnabledFilter(IOptionsMonitor<AuthOptions> options) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        options.CurrentValue.PlayersEnabled
            ? await next(context)
            : ApiErrors.Result(StatusCodes.Status503ServiceUnavailable, ApiErrorCodes.Disabled,
                "Accounts are switched off: JWT_SECRET is missing, too short, a placeholder, or used twice.");
}

/// <summary>
/// Lets a request through only with a valid access token of a login that still exists, on an account that is not banned and
/// not sending too fast (ADR 010 P2). Handlers get the player with <see cref="PlayerOf"/>.
/// </summary>
internal sealed class PlayerFilter(PlayerTokens tokens, AppDbContext db, RateLimits limits, Presence presence, TimeProvider time) : IEndpointFilter
{
    private static readonly object Key = new();

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (StaticTokens.BearerOf(http.Request) is not { } token || await tokens.ReadAccessAsync(token) is not { } player)
        {
            return Unauthorized(http);
        }

        if (RateLimits.Check(limits.Player, player.AccountId.ToString(), http) is { } tooMany)
        {
            return tooMany;
        }

        var now = time.GetUtcNow();
        var login = await (
            from session in db.LoginSessions
            join account in db.Accounts on session.AccountId equals account.Id
            where session.Id == player.LoginId && session.AccountId == player.AccountId && session.ExpiresAt > now
            select new { account.BannedUntil }).SingleOrDefaultAsync(http.RequestAborted);
        if (login is null)
        {
            return Unauthorized(http);
        }

        if (login.BannedUntil > now)
        {
            return ApiErrors.Banned();
        }

        presence.Seen(player.AccountId);
        http.Items[Key] = player;
        return await next(context);
    }

    /// <summary>The player of a request that passed this filter.</summary>
    public static PlayerIdentity PlayerOf(HttpContext http) =>
        http.Items[Key] as PlayerIdentity ?? throw new InvalidOperationException("This route is mapped without PlayerFilter.");

    private static JsonHttpResult<ApiErrorResponse> Unauthorized(HttpContext http)
    {
        http.Response.Headers.WWWAuthenticate = StaticTokens.BearerScheme;
        return ApiErrors.Result(StatusCodes.Status401Unauthorized, ApiErrorCodes.Unauthorized, "Log in first.");
    }
}
