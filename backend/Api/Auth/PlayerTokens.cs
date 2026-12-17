using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Game.Api.Auth;

/// <summary>Makes and reads the players' access tokens, and the random secrets (refresh tokens, join tickets) (ADR 010 P2).</summary>
internal sealed class PlayerTokens(IOptionsMonitor<AuthOptions> options, TimeProvider time)
{
    public const string Issuer = "zgz-api";
    public const string Audience = "zgz-player";

    /// <summary>The token type in the header, so that no other JWT signed with this key could pass for one.</summary>
    public const string TokenType = "at+jwt";

    public static readonly TimeSpan AccessLifetime = TimeSpan.FromMinutes(15);

    private static readonly JsonWebTokenHandler Handler = new() { SetDefaultTimesOnTokenCreation = false, MapInboundClaims = false };

    public (string Token, DateTimeOffset ExpiresAt) CreateAccess(Guid accountId, Guid loginId)
    {
        var now = time.GetUtcNow();
        var expires = now + AccessLifetime;
        var token = Handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = Audience,
            TokenType = TokenType,
            IssuedAt = now.UtcDateTime,
            Expires = expires.UtcDateTime,
            Claims = new Dictionary<string, object>
            {
                [JwtRegisteredClaimNames.Sub] = accountId.ToString(),
                [JwtRegisteredClaimNames.Sid] = loginId.ToString(),
            },
            SigningCredentials = new SigningCredentials(Key(), SecurityAlgorithms.HmacSha256),
        });
        return (token, expires);
    }

    /// <summary>Who the token is for, or null when anything about it is wrong.</summary>
    public async Task<PlayerIdentity?> ReadAccessAsync(string token)
    {
        var result = await Handler.ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = Issuer,
            ValidAudience = Audience,
            ValidTypes = [TokenType],
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            IssuerSigningKey = Key(),
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            LifetimeValidator = (_, expires, _, _) => expires is { } at && at > time.GetUtcNow().UtcDateTime,
        });
        return result.IsValid
            && Guid.TryParse(Text(result.Claims, JwtRegisteredClaimNames.Sub), CultureInfo.InvariantCulture, out var account)
            && Guid.TryParse(Text(result.Claims, JwtRegisteredClaimNames.Sid), CultureInfo.InvariantCulture, out var login)
                ? new PlayerIdentity(account, login)
                : null;
    }

    private static string? Text(IDictionary<string, object> claims, string name) =>
        claims.TryGetValue(name, out var value) ? value as string : null;

    /// <summary>
    /// A secret that names its row: the id and 32 random bytes, as text. The database gets <see cref="HashOf"/>; a fast hash
    /// is enough, because nobody can guess 256 random bits.
    /// </summary>
    public static string NewSecret(Guid id) => Base64UrlEncoder.Encode([.. id.ToByteArray(), .. RandomNumberGenerator.GetBytes(32)]);

    /// <summary>
    /// The refresh token that follows on this one. Always the same for the same token, so that asking again after a lost
    /// answer, or from a second tab, gives no second token; and nobody without the key can work it out.
    /// </summary>
    public string NextRefresh(Guid loginId, string token) => Base64UrlEncoder.Encode([
        .. loginId.ToByteArray(),
        .. HMACSHA256.HashData(Encoding.UTF8.GetBytes(options.CurrentValue.JwtSecret!), Encoding.UTF8.GetBytes("zgz-next-refresh\n" + token)),
    ]);

    /// <summary>The id in <see cref="NewSecret"/>, or null when the text is something else.</summary>
    public static Guid? IdOf(string? secret)
    {
        if (secret is not { Length: 64 })
        {
            return null;
        }

        try
        {
            var bytes = Base64UrlEncoder.DecodeBytes(secret);
            return bytes.Length == 48 ? new Guid(bytes.AsSpan(0, 16)) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public static byte[] HashOf(string secret) => SHA256.HashData(Encoding.UTF8.GetBytes(secret));

    private SymmetricSecurityKey Key() => new(Encoding.UTF8.GetBytes(options.CurrentValue.JwtSecret!));
}

/// <summary>The account and the login behind a request.</summary>
internal sealed record PlayerIdentity(Guid AccountId, Guid LoginId);
