using System.Globalization;
using Game.Api.Accounts;
using Game.Api.Data;
using Game.Api.Moderation;
using Game.Contracts.GameServer;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Game.Api.Auth;

/// <summary>
/// Commands for whoever has the machine (ADR 019): <c>dotnet Api.dll role|ban|unban|mute|unmute …</c>. They are the only way
/// to make an admin, on purpose: no route does it and no token carries it. And the way to ban or mute, or to forgive, who is
/// not in the game, or was not in it since the game server started.
/// </summary>
internal static class AccountCommands
{
    private const string Role = "role";
    private const string Ban = "ban";
    private const string Unban = "unban";
    private const string Mute = "mute";
    private const string Unmute = "unmute";
    private const string AccountPrefix = "account:";
    private const string CharacterPrefix = "character:";

    private static readonly string Usage = $"""
        Use: {Role} <account name> {AccountRoles.Admin}|{AccountRoles.Player}
             {Ban} <account or character> <minutes, 1 to {ModerationService.MaxMinutes}> <reason>
             {Unban} <account or character>
             {Mute} <account or character> <minutes, 1 to {ModerationService.MaxMinutes}> <reason>
             {Unmute} <account or character>
        """;

    public static bool IsCommand(string[] args) => args is [Role or Ban or Unban or Mute or Unmute, ..];

    /// <param name="services">The API's services.</param>
    /// <param name="args">The whole command line, see <see cref="IsCommand"/>.</param>
    /// <param name="output">Gets a line about what happened.</param>
    /// <returns>The exit code: 0 = it is now as asked, 1 = it is not, 2 = wrongly called.</returns>
    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter output)
    {
        var reason = args is [Ban or Mute, _, _, .. var words] ? string.Join(' ', words).Trim() : "";
        Func<AppDbContext, DateTimeOffset, Account, string?>? change = args switch
        {
            [Role, _, AccountRoles.Admin or AccountRoles.Player] => (db, now, account) => SetRole(db, now, account, args[2]),
            [Ban or Mute, _, var text, ..] when int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
                && minutes is > 0 and <= ModerationService.MaxMinutes && reason.Length > 0 && ModerationService.IsReason(reason)
                => (db, now, account) => Moderate(db, now, account, ActionOf(args[0]), minutes, reason),
            [Unban or Unmute, _] => (db, now, account) => Moderate(db, now, account, ActionOf(args[0]), 0, $"{args[0]} command"),
            _ => null,
        };
        if (change is null)
        {
            await output.WriteLineAsync(Usage);
            return 2;
        }

        var isCertain = true;
        try
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var (id, problem) = await FindAsync(db, args[1], isAccountOnly: args[0] == Role);
            if (id is null)
            {
                await output.WriteLineAsync(problem);
                return 1;
            }

            // Locked, so that it does not cross with a mute or ban from the game.
            await using var transaction = await db.Database.BeginTransactionAsync();
            var account = (await db.Accounts.FromSql($"SELECT * FROM accounts WHERE id = {id.Value} FOR NO KEY UPDATE").ToListAsync()).Single();
            var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
            problem = change(db, now, account);
            if (problem is not null)
            {
                await output.WriteLineAsync($"Nothing changed: {problem}");
                return 1;
            }

            // To say who it was: a name is typed wrong easily.
            var characters = await db.Characters.Where(c => c.AccountId == id).OrderBy(c => c.CreatedAt).Select(c => c.Name).ToListAsync();
            await db.SaveChangesAsync();
            isCertain = false;
            await transaction.CommitAsync();
            await output.WriteLineAsync(
                $"Account '{account.Name}' (characters: {(characters.Count == 0 ? "none" : string.Join(", ", characters))}) is now: {account.Role}, {StandingText(account, now)}.");
            return 0;
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
        {
            await output.WriteLineAsync((isCertain ? "Nothing changed" : "Not certain whether it was changed, so do it again")
                + $". The database did not answer as it should: {ex.GetBaseException().Message}");
            return 1;
        }
    }

    private static string StandingText(Account account, DateTimeOffset now) =>
        Until("banned", account.BannedUntil, now) + ", " + Until("muted", account.MutedUntil, now);

    private static string Until(string what, DateTimeOffset? until, DateTimeOffset now) => until > now
        ? string.Create(CultureInfo.InvariantCulture, $"{what} until {until.Value.UtcDateTime:yyyy-MM-dd HH:mm} UTC")
        : $"not {what}";

    private static string ActionOf(string command) => command is Ban or Unban ? ModerationActions.Ban : ModerationActions.Mute;

    private static string? SetRole(AppDbContext db, DateTimeOffset now, Account account, string role)
    {
        if (account.Role != role)
        {
            account.Role = role;
            db.ModerationLog.Add(new ModerationLogEntry { At = now, TargetAccountId = account.Id, Action = $"role_{role}", Reason = "role command" });
        }

        return null;
    }

    /// <summary>A ban or a mute (<see cref="ModerationActions"/>), or with 0 minutes its end. Written down like one from the game.</summary>
    private static string? Moderate(AppDbContext db, DateTimeOffset now, Account account, string action, int minutes, string reason)
    {
        if (minutes > 0 && account.Role == AccountRoles.Admin)
        {
            return $"'{account.Name}' is an admin. Take the role away first.";
        }

        var until = action == ModerationActions.Ban ? account.BannedUntil : account.MutedUntil;
        if (minutes > 0 || until > now)
        {
            ModerationService.Set(db, account, action, minutes, actorId: null, reason, now);
        }

        return null;
    }

    /// <summary>
    /// The account with this name, or with this character. Anybody can register an account under the name of somebody else's
    /// character, so a name that means two people is refused: else the stranger would be made the admin.
    /// </summary>
    private static async Task<(Guid? Id, string? Problem)> FindAsync(AppDbContext db, string text, bool isAccountOnly)
    {
        var (isAccount, isCharacter) = (text.StartsWith(AccountPrefix, StringComparison.Ordinal), text.StartsWith(CharacterPrefix, StringComparison.Ordinal));
        var name = text[(isAccount ? AccountPrefix.Length : isCharacter ? CharacterPrefix.Length : 0)..];
        var key = Names.KeyOf(name);
        var account = isCharacter ? null : await db.Accounts.Where(a => a.NameKey == key).Select(a => (Guid?)a.Id).SingleOrDefaultAsync();
        var character = isAccount ? null : await db.Characters.Where(c => c.NameKey == key).Select(c => (Guid?)c.AccountId).SingleOrDefaultAsync();
        if (account is not null && character is not null && account != character)
        {
            return (null, $"Nothing changed: '{name}' is an account, and also the character of another account. Write {AccountPrefix}{name}"
                + (isAccountOnly ? ", or the name that the owner of the character logs in with." : $" or {CharacterPrefix}{name}."));
        }

        return (account, character) switch
        {
            ({ } id, _) => (id, null),
            (null, { } id) when !isAccountOnly => (id, null),
            (null, not null) => (null, $"There is no account '{name}'. That is a character; this needs the name its owner logs in with."),
            _ => (null, $"There is no account '{name}'" + (isAccountOnly ? "." : ", and no character.")),
        };
    }
}
