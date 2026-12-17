using Game.Api.Accounts;
using Game.Api.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Game.Api.Auth;

/// <summary>
/// <c>dotnet Api.dll role &lt;account&gt; admin|player</c>: the only way to make an admin (ADR 019). On purpose no route does it
/// and no token carries it: whoever can run this has the machine anyway.
/// </summary>
internal static class RoleCommand
{
    public const string Word = "role";

    /// <param name="services">The API's services.</param>
    /// <param name="args">What came after the word <c>role</c>.</param>
    /// <param name="output">Gets one line about what happened.</param>
    /// <returns>The exit code: 0 = the account has that role now, 1 = it has not, 2 = wrongly called.</returns>
    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter output)
    {
        if (args is not [var name, AccountRoles.Player or AccountRoles.Admin] || !Names.IsValid(name))
        {
            await output.WriteLineAsync($"Use: {Word} <account name> {AccountRoles.Admin}|{AccountRoles.Player}");
            return 2;
        }

        try
        {
            await using var scope = services.CreateAsyncScope();
            var changed = await SetAsync(
                scope.ServiceProvider.GetRequiredService<AppDbContext>(), scope.ServiceProvider.GetRequiredService<TimeProvider>(), name, args[1]);
            await output.WriteLineAsync(changed switch
            {
                null => $"There is no account '{name}'. This is the name somebody logs in with, not the name of a character.",
                true => $"Account '{name}' is now: {args[1]}.",
                false => $"Account '{name}' already was: {args[1]}. Nothing changed.",
            });
            return changed is null ? 1 : 0;
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
        {
            await output.WriteLineAsync($"Nothing changed, the database did not answer as it should: {ex.Message}");
            return 1;
        }
    }

    /// <summary>Null = there is no such account; false = it had the role already.</summary>
    private static async Task<bool?> SetAsync(AppDbContext db, TimeProvider time, string name, string role)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var key = Names.KeyOf(name);

        // Locked, so that it does not cross with a mute or ban of the same account.
        var account = (await db.Accounts.FromSql($"SELECT * FROM accounts WHERE name_key = {key} FOR NO KEY UPDATE").ToListAsync())
            .SingleOrDefault();
        if (account is null || account.Role == role)
        {
            return account is null ? null : false;
        }

        account.Role = role;
        db.ModerationLog.Add(new ModerationLogEntry
        {
            At = time.GetUtcNow(), TargetAccountId = account.Id, Action = $"role_{role}", Reason = "role command",
        });
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return true;
    }
}
