using Game.Api.Auth;
using Game.Api.Http;
using Microsoft.Extensions.Options;

namespace Game.Api.Ops;

/// <summary>
/// The dashboard page and its files (ADR 022): 404 for every request the proxy marked as coming through the public HTTPS
/// site. The page holds no data and no key, so it needs no token; the browser cannot send one when it opens a page anyway.
/// </summary>
internal sealed partial class OpsPageFilter(ILogger<OpsPageFilter> logger) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (StaticTokens.IsFromPublicSite(context.HttpContext.Request))
        {
            LogFromPublicSite(logger);
            return TypedResults.NotFound();
        }

        return await next(context);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dashboard page refused: it came through the public site")]
    private static partial void LogFromPublicSite(ILogger logger);
}

/// <summary>
/// Guards the dashboard's data (ADR 022), like <see cref="AdminTokenFilter"/> guards content publishing: 404 through the public
/// site, 503 without a usable <see cref="AuthOptions.OpsToken"/>, 401 without <c>Authorization: Bearer &lt;key&gt;</c>.
/// Every answer of the data group is <c>no-store</c>: account names and items stay out of caches.
/// </summary>
internal sealed partial class OpsTokenFilter(IOptionsMonitor<AuthOptions> options, ILogger<OpsTokenFilter> logger) : IEndpointFilter
{
    public const string Disabled = "ops_disabled";
    public const string WrongKey = "ops_key";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        http.Response.Headers.CacheControl = "no-store";
        if (StaticTokens.IsFromPublicSite(http.Request))
        {
            LogFromPublicSite(logger);
            return TypedResults.NotFound();
        }

        var auth = options.CurrentValue;
        if (!auth.OpsEnabled)
        {
            LogDisabled(logger);
            return ApiErrors.Result(
                StatusCodes.Status503ServiceUnavailable,
                Disabled,
                "The dashboard is switched off: the server has no usable key "
                + $"(OPS_TOKEN in infra/.env, at least {AuthOptions.MinTokenLength} random characters, not used for anything else).");
        }

        if (!StaticTokens.Matches(http.Request, auth.OpsToken!))
        {
            LogRejected(logger);
            http.Response.Headers.WWWAuthenticate = StaticTokens.BearerScheme;
            return ApiErrors.Result(StatusCodes.Status401Unauthorized, WrongKey, "Missing or wrong dashboard key.");
        }

        return await next(context);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dashboard request refused: it came through the public site")]
    private static partial void LogFromPublicSite(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Dashboard request refused: Auth:OpsToken is missing, too short, still the placeholder or used for another secret")]
    private static partial void LogDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dashboard request refused: missing or wrong key")]
    private static partial void LogRejected(ILogger logger);
}
