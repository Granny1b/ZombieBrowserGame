namespace Game.Api.Data;

/// <summary>A player's account. Table <c>accounts</c> (ADR 010 P2, P3). No e-mail address or other personal data.</summary>
public sealed class Account
{
    public const int NameMaxLength = 32;
    public const int PasswordHashMaxLength = 256;

    public Guid Id { get; set; }

    /// <summary>The name as it was typed at registration.</summary>
    public required string Name { get; set; }

    /// <summary>The name in lower case, unique.</summary>
    public required string NameKey { get; set; }

    /// <summary>Argon2id in the usual text form, parameters included (<see cref="Auth.PasswordHasher"/>).</summary>
    public required string PasswordHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>No log in, no play before this time; null = not banned.</summary>
    public DateTimeOffset? BannedUntil { get; set; }

    /// <summary>One of <see cref="AccountRoles"/>. Only the role command changes it (<c>Auth.AccountCommands</c>), no route does.</summary>
    public string Role { get; set; } = AccountRoles.Player;

    /// <summary>Cannot write in the chat before this time; null = not muted.</summary>
    public DateTimeOffset? MutedUntil { get; set; }

    /// <summary>What the menu shows first.</summary>
    public Guid? SelectedCharacterId { get; set; }
}

/// <summary>Values of <see cref="Account.Role"/>.</summary>
public static class AccountRoles
{
    public const int MaxLength = 16;

    public const string Player = "player";
    public const string Admin = "admin";
}

/// <summary>One login on one device. Table <c>login_sessions</c>. Deleting the row ends the login at once.</summary>
public sealed class LoginSession
{
    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    /// <summary>SHA-256 of the only refresh token that works now.</summary>
    public required byte[] RefreshHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }
}
