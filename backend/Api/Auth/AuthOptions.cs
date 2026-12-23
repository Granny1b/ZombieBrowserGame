namespace Game.Api.Auth;

/// <summary>Settings from the "Auth" configuration section (env: <c>Auth__*</c>). Secrets: never log a value.</summary>
public sealed class AuthOptions
{
    public const string SectionName = "Auth";

    /// <summary>Shortest secret that is accepted.</summary>
    public const int MinTokenLength = 32;

    /// <summary>Start of every placeholder in infra/.env.example. The repo is public, so such a token is no secret.</summary>
    public const string PlaceholderPrefix = "change-me";

    /// <summary>
    /// Static token for <c>/api/admin/*</c> (ADR 005 W15). Environment variable <c>Auth__ContentAdminToken</c>, from
    /// <c>CONTENT_ADMIN_TOKEN</c> in infra/.env.
    /// </summary>
    public string? ContentAdminToken { get; set; }

    /// <summary>Signs the players' access tokens (ADR 010 P2). <c>Auth__JwtSecret</c>, from <c>JWT_SECRET</c>.</summary>
    public string? JwtSecret { get; set; }

    /// <summary>
    /// The token of our game servers for <c>/api/gameserver/*</c> (ADR 010 P1). <c>Auth__GameServerServiceToken</c>, from
    /// <c>GAMESERVER_SERVICE_TOKEN</c>.
    /// </summary>
    public string? GameServerServiceToken { get; set; }

    /// <summary>
    /// The key of the developer dashboard for <c>/api/admin/ops/data/*</c> (ADR 022). <c>Auth__OpsToken</c>, from
    /// <c>OPS_TOKEN</c>. Optional: without a usable one the dashboard's data answers 503.
    /// </summary>
    public string? OpsToken { get; set; }

    /// <summary>May anyone make an account? <c>REGISTRATION_OPEN</c>.</summary>
    public bool RegistrationOpen { get; set; } = true;

    /// <summary>
    /// The invite code a new account needs (ADR 036). <c>Auth__RegistrationCode</c>, from <c>REGISTRATION_CODE</c>. Empty = none
    /// is needed. Logging in never needs it.
    /// </summary>
    public string? RegistrationCode { get; set; }

    public bool InviteNeeded => !string.IsNullOrWhiteSpace(RegistrationCode);

    /// <summary>In constant time. Spaces around it do not count. A placeholder is public, so nothing matches it.</summary>
    public bool IsInvite(string sent) =>
        InviteNeeded
        && !RegistrationCode!.Trim().StartsWith(PlaceholderPrefix, StringComparison.OrdinalIgnoreCase)
        && StaticTokens.AreEqual(sent.Trim(), RegistrationCode.Trim());

    /// <summary>
    /// False when the token is missing, too short, still the public placeholder, or the same as another secret. The admin
    /// endpoints are then switched off (503), whatever the caller sends. The three below work the same way.
    /// </summary>
    public bool ContentAdminEnabled => IsUsable(ContentAdminToken, JwtSecret, GameServerServiceToken, OpsToken);

    public bool PlayersEnabled => IsUsable(JwtSecret, ContentAdminToken, GameServerServiceToken, OpsToken);

    public bool GameServersEnabled => IsUsable(GameServerServiceToken, ContentAdminToken, JwtSecret, OpsToken);

    public bool OpsEnabled => IsUsable(OpsToken, ContentAdminToken, JwtSecret, GameServerServiceToken);

    private static bool IsUsable(string? secret, string? other1, string? other2, string? other3) =>
        secret is { Length: >= MinTokenLength }
        && !secret.StartsWith(PlaceholderPrefix, StringComparison.OrdinalIgnoreCase)
        && secret != other1
        && secret != other2
        && secret != other3;
}
