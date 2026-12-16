using System.Globalization;
using Game.Api.Auth;
using Game.Api.Data;
using Game.Contracts.Accounts;
using Game.Contracts.Common;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Game.Api.Accounts;

/// <summary>What a register, log in or refresh came to.</summary>
internal enum AccountOutcome
{
    Ok,
    NameTaken,
    WrongLogin,
    Banned,

    /// <summary>The refresh token is unknown, expired or was used before.</summary>
    Ended,

    /// <summary>Too many password hashes at once.</summary>
    Busy,
}

/// <summary>Accounts and logins (ADR 010 P2).</summary>
internal sealed partial class AccountService(
    AppDbContext db, PasswordHasher passwords, PlayerTokens tokens, TimeProvider time, ILogger<AccountService> logger)
{
    public static readonly TimeSpan RefreshLifetime = TimeSpan.FromDays(30);

    /// <summary>Most logins one account keeps; the oldest go first.</summary>
    private const int MaxLogins = 10;

    /// <summary><paramref name="name"/> and <paramref name="password"/> were checked by the caller.</summary>
    public async Task<(AccountOutcome Outcome, AuthResponse? Answer)> RegisterAsync(
        string name, string password, CancellationToken cancellationToken)
    {
        var key = Names.KeyOf(name);
        if (await db.Accounts.AnyAsync(a => a.NameKey == key, cancellationToken))
        {
            return (AccountOutcome.NameTaken, null);
        }

        if (await passwords.HashAsync(password, cancellationToken) is not { } hash)
        {
            return (AccountOutcome.Busy, null);
        }

        var account = new Account
        {
            Id = Guid.NewGuid(),
            Name = name,
            NameKey = key,
            PasswordHash = hash,
            CreatedAt = time.GetUtcNow(),
        };
        db.Accounts.Add(account);
        var answer = AddLogin(account);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return (AccountOutcome.NameTaken, null); // two at the same moment
        }

        LogRegistered(logger, account.Id);
        return (AccountOutcome.Ok, answer);
    }

    public async Task<(AccountOutcome Outcome, AuthResponse? Answer)> LoginAsync(
        string name, string password, CancellationToken cancellationToken)
    {
        var key = Names.KeyOf(name);
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.NameKey == key, cancellationToken);
        switch (await passwords.VerifyAsync(password, account?.PasswordHash, cancellationToken))
        {
            case null:
                return (AccountOutcome.Busy, null);
            case false:
                return (AccountOutcome.WrongLogin, null);
        }

        // Only whoever knows the password learns that the account is banned.
        var now = time.GetUtcNow();
        if (account!.BannedUntil > now)
        {
            return (AccountOutcome.Banned, null);
        }

        if (PasswordHasher.NeedsRehash(account.PasswordHash)
            && await passwords.HashAsync(password, cancellationToken) is { } renewed)
        {
            account.PasswordHash = renewed;
        }

        var logins = await db.LoginSessions.Where(s => s.AccountId == account.Id)
            .OrderByDescending(s => s.ExpiresAt).ToListAsync(cancellationToken);
        var stale = logins.Where((s, i) => i >= MaxLogins - 1 || s.ExpiresAt <= now).Select(s => s.Id).ToArray();
        if (stale.Length > 0)
        {
            // Not through the change tracker: somebody else may be deleting the same ones.
            await db.LoginSessions.Where(s => stale.Contains(s.Id)).ExecuteDeleteAsync(cancellationToken);
        }

        var answer = AddLogin(account);
        await db.SaveChangesAsync(cancellationToken);
        return (AccountOutcome.Ok, answer);
    }

    /// <summary>
    /// New tokens for a refresh token, which is used up by it. A token that was used before ends the login: one of the two
    /// who have it is not the player (ADR 010 P2).
    /// </summary>
    public async Task<(AccountOutcome Outcome, AuthResponse? Answer)> RefreshAsync(
        string? refreshToken, CancellationToken cancellationToken)
    {
        if (PlayerTokens.IdOf(refreshToken) is not { } loginId)
        {
            return (AccountOutcome.Ended, null);
        }

        var now = time.GetUtcNow();
        var oldHash = PlayerTokens.HashOf(refreshToken!);
        var next = PlayerTokens.NewSecret(loginId);
        var nextHash = PlayerTokens.HashOf(next);
        var expires = now + RefreshLifetime;

        // Looked at first: a ban must not use up the token, or the player is logged out as well when it ends.
        var account = await (
            from session in db.LoginSessions
            join a in db.Accounts on session.AccountId equals a.Id
            where session.Id == loginId && session.RefreshHash == oldHash && session.ExpiresAt > now
            select a).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (account?.BannedUntil > now)
        {
            return (AccountOutcome.Banned, null);
        }

        // One statement, so of two requests with the same token only one can win.
        var renewed = account is null ? 0 : await db.LoginSessions
            .Where(s => s.Id == loginId && s.RefreshHash == oldHash && s.ExpiresAt > now)
            .ExecuteUpdateAsync(
                set => set.SetProperty(s => s.RefreshHash, nextHash).SetProperty(s => s.ExpiresAt, expires), cancellationToken);
        if (renewed == 0)
        {
            if (await db.LoginSessions.Where(s => s.Id == loginId).ExecuteDeleteAsync(cancellationToken) > 0)
            {
                LogRefreshReused(logger, loginId);
            }

            return (AccountOutcome.Ended, null);
        }

        return (AccountOutcome.Ok, Answer(account!, loginId, next, expires));
    }

    public Task LogoutAsync(PlayerIdentity player, CancellationToken cancellationToken) =>
        db.LoginSessions.Where(s => s.Id == player.LoginId && s.AccountId == player.AccountId).ExecuteDeleteAsync(cancellationToken);

    private AuthResponse AddLogin(Account account)
    {
        var now = time.GetUtcNow();
        var id = Guid.NewGuid();
        var refresh = PlayerTokens.NewSecret(id);
        db.LoginSessions.Add(new LoginSession
        {
            Id = id,
            AccountId = account.Id,
            RefreshHash = PlayerTokens.HashOf(refresh),
            CreatedAt = now,
            ExpiresAt = now + RefreshLifetime,
        });
        return Answer(account, id, refresh, now + RefreshLifetime);
    }

    private AuthResponse Answer(Account account, Guid loginId, string refreshToken, DateTimeOffset refreshExpires)
    {
        var (access, accessExpires) = tokens.CreateAccess(account.Id, loginId);
        return new AuthResponse
        {
            accountId = account.Id.ToString(),
            name = account.Name,
            accessToken = access,
            accessTokenExpiresAt = accessExpires.UtcDateTime.ToString(ContractFormats.DateTimeUtc, CultureInfo.InvariantCulture),
            refreshToken = refreshToken,
            refreshTokenExpiresAt = refreshExpires.UtcDateTime.ToString(ContractFormats.DateTimeUtc, CultureInfo.InvariantCulture),
        };
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "New account {AccountId}")]
    private static partial void LogRegistered(ILogger logger, Guid accountId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Login {LoginId} ended: an old refresh token was used")]
    private static partial void LogRefreshReused(ILogger logger, Guid loginId);
}
