using Game.Api.Http;
using Game.Contracts.Common;
using Microsoft.Extensions.Options;

namespace Game.Api.Auth;

/// <summary>
/// Guards the <c>/api/gameserver</c> route group with the service token (ADR 010 P1), in the same way as
/// <see cref="AdminTokenFilter"/>: 404 through the public site, 503 without a usable token, 401 without the right one. A
/// player's token is never accepted here: the service token is compared as text, not parsed.
/// </summary>
internal sealed partial class GameServerTokenFilter(IOptionsMonitor<AuthOptions> options, ILogger<GameServerTokenFilter> logger)
    : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var request = context.HttpContext.Request;
        if (StaticTokens.IsFromPublicSite(request))
        {
            LogFromPublicSite(logger);
            return TypedResults.NotFound();
        }

        var auth = options.CurrentValue;
        if (!auth.GameServersEnabled)
        {
            LogDisabled(logger);
            return ApiErrors.Result(StatusCodes.Status503ServiceUnavailable, ApiErrorCodes.Disabled,
                "The game-server routes are switched off: GAMESERVER_SERVICE_TOKEN is missing, too short, a placeholder, or used twice.");
        }

        if (!StaticTokens.Matches(request, auth.GameServerServiceToken!))
        {
            LogRejected(logger);
            context.HttpContext.Response.Headers.WWWAuthenticate = StaticTokens.BearerScheme;
            return ApiErrors.Result(StatusCodes.Status401Unauthorized, ApiErrorCodes.Unauthorized, "Missing or wrong service token.");
        }

        return await next(context);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Game-server request refused: it came through the public site")]
    private static partial void LogFromPublicSite(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Game-server request refused: Auth:GameServerServiceToken is not usable")]
    private static partial void LogDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Game-server request refused: missing or wrong token")]
    private static partial void LogRejected(ILogger logger);
}
