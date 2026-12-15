namespace Game.Api.Auth;

/// <summary>Settings from the "Auth" configuration section (env: <c>Auth__*</c>). Secrets: never log a value.</summary>
public sealed class AuthOptions
{
    public const string SectionName = "Auth";

    /// <summary>Shortest admin token that is accepted.</summary>
    public const int MinTokenLength = 32;

    /// <summary>Start of every placeholder in infra/.env.example. The repo is public, so such a token is no secret.</summary>
    public const string PlaceholderPrefix = "change-me";

    /// <summary>
    /// Interim static token for <c>/api/admin/*</c> until the admin JWT of Phase 5 (ADR 005 W15). Environment
    /// variable <c>Auth__ContentAdminToken</c>, from <c>CONTENT_ADMIN_TOKEN</c> in infra/.env.
    /// </summary>
    public string? ContentAdminToken { get; set; }

    /// <summary>
    /// False when the token is missing, too short or still the public placeholder. The admin endpoints are then
    /// switched off (503), whatever the caller sends.
    /// </summary>
    public bool ContentAdminEnabled =>
        ContentAdminToken is { Length: >= MinTokenLength } token
        && !token.StartsWith(PlaceholderPrefix, StringComparison.OrdinalIgnoreCase);
}
