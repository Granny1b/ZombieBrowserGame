using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace Game.Api.Auth;

/// <summary>What the static tokens (content admin, game server, dashboard) have in common.</summary>
internal static class StaticTokens
{
    /// <summary>Set by the proxy on every request, replacing what the client sent: "true" = the public site, else "false".</summary>
    public const string PublicSiteHeader = "X-Public-Site";

    public const string BearerScheme = "Bearer";

    /// <summary>Anything but "false" counts as public. No header = no proxy in front (dotnet run, tests, a game server).</summary>
    public static bool IsFromPublicSite(HttpRequest request) =>
        request.Headers.TryGetValue(PublicSiteHeader, out var publicSite) && publicSite != "false";

    /// <summary>The token of <c>Authorization: Bearer ...</c>, or null.</summary>
    public static string? BearerOf(HttpRequest request) =>
        AuthenticationHeaderValue.TryParse(request.Headers.Authorization.ToString(), out var header)
        && string.Equals(header.Scheme, BearerScheme, StringComparison.OrdinalIgnoreCase)
        && !string.IsNullOrEmpty(header.Parameter)
            ? header.Parameter
            : null;

    /// <summary>Compares SHA-256 digests in constant time, so neither the content nor the length of the token leaks.</summary>
    public static bool Matches(HttpRequest request, string expectedToken) =>
        BearerOf(request) is { } token && AreEqual(token, expectedToken);

    /// <summary>The comparison of <see cref="Matches"/>, for two texts.</summary>
    public static bool AreEqual(string sent, string expected) =>
        CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(sent)),
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
}
