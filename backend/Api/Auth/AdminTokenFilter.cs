using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Game.Contracts.Content;
using Microsoft.Extensions.Options;

namespace Game.Api.Auth;

/// <summary>
/// Guards the <c>/api/admin</c> route group with the static admin token (ADR 005 W15): 503 when no usable token is
/// configured, 401 without <c>Authorization: Bearer &lt;token&gt;</c>.
/// <para>
/// Requests from the public HTTPS site get 404 before any of that. The proxy blocks the plain path itself, but it cleans
/// paths differently than Kestrel, so it cannot block every spelling that ends up here (<c>/api/x%2Fy/../admin/...</c>).
/// It therefore marks every request with <see cref="PublicSiteHeader"/> (infra/proxy/Caddyfile), and this filter, which
/// runs after routing, has the last word.
/// </para>
/// <para>
/// Endpoint filters run after parameter binding, so an admin handler must not bind its body as a parameter: it reads
/// the body itself, and an unauthenticated caller gets 401 before anything is read or parsed.
/// </para>
/// </summary>
internal sealed partial class AdminTokenFilter(IOptionsMonitor<AuthOptions> options, ILogger<AdminTokenFilter> logger)
    : IEndpointFilter
{
    /// <summary>Set by the proxy on every request, replacing what the client sent: "true" = the public site, else "false".</summary>
    public const string PublicSiteHeader = "X-Public-Site";

    private const string BearerScheme = "Bearer";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        // Anything but "false" counts as public. No header = no proxy in front (dotnet run, tests).
        if (context.HttpContext.Request.Headers.TryGetValue(PublicSiteHeader, out var publicSite) && publicSite != "false")
        {
            LogAdminFromPublicSite(logger);
            return TypedResults.NotFound();
        }

        var auth = options.CurrentValue;
        if (!auth.ContentAdminEnabled)
        {
            LogAdminDisabled(logger);
            return TypedResults.Json(
                new ContentErrorResponse
                {
                    error = "The admin endpoints are disabled: the server has no usable admin token "
                            + $"(CONTENT_ADMIN_TOKEN in infra/.env, at least {AuthOptions.MinTokenLength} random characters).",
                    problems = [],
                },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        if (!IsAuthorized(context.HttpContext.Request, auth.ContentAdminToken!))
        {
            LogAdminRejected(logger);
            context.HttpContext.Response.Headers.WWWAuthenticate = BearerScheme;
            return TypedResults.Json(
                new ContentErrorResponse { error = "Missing or wrong admin token.", problems = [] },
                statusCode: StatusCodes.Status401Unauthorized);
        }

        return await next(context);
    }

    /// <summary>Compares SHA-256 digests in constant time, so neither the content nor the length of the token leaks.</summary>
    private static bool IsAuthorized(HttpRequest request, string expectedToken)
    {
        if (!AuthenticationHeaderValue.TryParse(request.Headers.Authorization.ToString(), out var header)
            || !string.Equals(header.Scheme, BearerScheme, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrEmpty(header.Parameter))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(header.Parameter)),
            SHA256.HashData(Encoding.UTF8.GetBytes(expectedToken)));
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Admin request refused: Auth:ContentAdminToken is missing, too short or still the placeholder")]
    private static partial void LogAdminDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin request refused: it came through the public site")]
    private static partial void LogAdminFromPublicSite(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin request refused: missing or wrong token")]
    private static partial void LogAdminRejected(ILogger logger);
}
