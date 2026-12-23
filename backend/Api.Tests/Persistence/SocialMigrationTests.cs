using Game.Api.Auth;
using Game.Api.Data;
using Game.Contracts.Accounts;
using Game.Contracts.Api;
using Game.Contracts.Social;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Game.Api.Tests.Persistence;

/// <summary>
/// The migration of ADR 019 on a database that is in use: what is there stays, and the version of the API from before can go on
/// working with the result (a rollback takes the program back, never the schema).
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class SocialMigrationTests(PostgresFixture postgres)
{
    private const string Before = "20261216211415_Persistence";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The columns the version before this one knows, as it writes them.</summary>
    private const string OldAccount = "INSERT INTO accounts (id, banned_until, created_at, name, name_key, password_hash, selected_character_id) VALUES ";

    private static async Task MigrateAsync(TestApi api, string? target) => await api.DbAsync(async db =>
    {
        await db.GetService<IMigrator>().MigrateAsync(target, Ct);
        return 0;
    });

    /// <summary>Of the characters only the columns of that time: later migrations add their own (ADR 023).</summary>
    private static Task<string> AllAsync(TestApi api) => api.DbAsync(async db => string.Join('\n', await db.Database.SqlQuery<string>(
        $"""
         SELECT concat_ws('|', 'a', id, banned_until, created_at, name, name_key, password_hash, selected_character_id) AS "Value" FROM accounts
         UNION ALL SELECT concat_ws('|', 'c', id, account_id, created_at, deaths, health_centi_hp, kit_due, name, name_key, pos_x, pos_y, pos_z,
             yaw, state_at, map_id) FROM characters
         UNION ALL SELECT 'i' || (to_jsonb(t) - 'attachments')::text FROM item_instances t
         UNION ALL SELECT 'w' || t::text FROM world_sessions t UNION ALL SELECT 'l' || t::text FROM login_sessions t
         UNION ALL SELECT 'r' || (to_jsonb(t) - 'content_version')::text FROM game_server_runs t ORDER BY 1
         """).ToListAsync(Ct)));

    private static Task<int> SqlAsync(TestApi api, string sql) => api.DbAsync(db => db.Database.ExecuteSqlRawAsync(sql, Ct));

    [Fact]
    public async Task Upgrade_KeepsWhatIsThere_AndEverybodyIsAnOrdinaryPlayer()
    {
        var connection = await postgres.CreateDatabaseAsync(Ct);
        var (ann, bob, banned, character, run, item) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        string before;
        TestClock clock;
        await using (var old = new TestApi(connection, settings: new() { ["Database:MigrateOnStartup"] = "false" }))
        {
            clock = old.Clock;
            await MigrateAsync(old, Before);
            var hash = await old.Factory.Services.GetRequiredService<PasswordHasher>().HashAsync("correct horse", Ct);
            await SqlAsync(old, $"""
                {OldAccount} ('{ann}', NULL, '2026-12-17Z', 'Annlogin', 'annlogin', '{hash}', NULL), ('{bob}', NULL, '2026-12-17Z', 'Boblogin', 'boblogin', '{hash}', NULL),
                    ('{banned}', '2027-02-01Z', '2026-12-17Z', 'Badlogin', 'badlogin', '{hash}', NULL);
                INSERT INTO characters (id, account_id, created_at, deaths, health_centi_hp, kit_due, name, name_key, pos_x, pos_y, pos_z, yaw)
                    VALUES ('{character}', '{ann}', '2026-12-17Z', 2, 5000, false, 'Ann', 'ann', 1, 2, 3, 4),
                        ('{Guid.NewGuid()}', '{bob}', '2026-12-17Z', 0, 0, true, 'Bob', 'bob', 0, 0, 0, 0);
                UPDATE accounts SET selected_character_id = (SELECT id FROM characters WHERE account_id = accounts.id);
                INSERT INTO game_servers (id, created_at) VALUES ('1', '2026-12-17Z');
                INSERT INTO game_server_runs (id, server_id, map_id, build, started_at, last_seen_at, last_journal_seq)
                    VALUES ('{run}', '1', 'alder_vale', 'x', '2026-12-17Z', '2027-01-01 12:00Z', 7);
                INSERT INTO world_sessions (id, account_id, character_id, run_id, started_at) VALUES ('{Guid.NewGuid()}', '{ann}', '{character}', '{run}', '2026-12-17Z');
                INSERT INTO item_instances (id, definition_id, character_id, container, slot, quantity, durability, loaded_rounds, updated_at)
                    VALUES ('{item}', 'ammo.556', '{character}', 'backpack', 0, 30, 0, 0, '2026-12-17Z');
                """);
            before = await AllAsync(old);
        }

        await using var api = new TestApi(connection, clock); // migrates at its start, as on the server

        Assert.Equal(before, await AllAsync(api));
        Assert.Equal(3, await api.DbAsync(db => db.Accounts.CountAsync(a => a.Role == AccountRoles.Player && a.MutedUntil == null, Ct)));
        var people = new List<Person>();
        foreach (var name in new[] { "Ann", "Bob" })
        {
            var login = await api.OkAsync<AuthResponse>(
                HttpMethod.Post, ApiRoutes.AuthLogin, new CredentialsRequest { name = name + "login", password = "correct horse" }, null);
            people.Add(new Person(new Player(login.accountId, login.name, login.accessToken, login.refreshToken), "", name));
        }

        // Ann still stands in the world of the running server, and both can do the new things.
        Assert.Equal(5, (await api.SocialAsync(people[0])).pollSeconds);
        await api.BefriendAsync(people[0], people[1]);
        await api.SocialAsync(people[0], ApiRoutes.PartyInvite, people[1].Account);
        Assert.Equal("Ann", (await api.SocialAsync(people[1])).invites.Single().fromName);
        var answer = await new TestServer(api, "1", run.ToString()).SendAsync(8);
        Assert.Equal("", answer.Answer.code);
    }

    /// <summary>What the version before writes: without the new columns, which must therefore have defaults or be empty.</summary>
    [Fact]
    public async Task OldVersion_CanStillWrite()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var id = Guid.NewGuid();
        await SqlAsync(api, $"{OldAccount} ('{id}', NULL, now(), 'Newlogin', 'newlogin', 'x', NULL)");
        Assert.Equal((AccountRoles.Player, null), await api.DbAsync(async db =>
        {
            var account = await db.Accounts.SingleAsync(a => a.Id == id, Ct);
            return (account.Role, account.MutedUntil);
        }));

        // And for whatever is added to these tables later: a column the old version does not know has a default or may be empty.
        var strict = await api.DbAsync(db => db.Database.SqlQuery<string>(
            $"""
             SELECT table_name || '.' || column_name AS "Value" FROM information_schema.columns
             WHERE table_schema = 'public' AND is_nullable = 'NO' AND column_default IS NULL AND table_name = 'accounts'
             """).ToListAsync(Ct));
        Assert.Equal(["accounts.created_at", "accounts.id", "accounts.name", "accounts.name_key", "accounts.password_hash"], strict.Order(StringComparer.Ordinal));
    }

    /// <summary>Not for the live server, where the new tables would lose what is in them. But it must not touch the rest.</summary>
    [Fact]
    public async Task DownAndUp_KeepsTheOldTables()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        await api.PartyAsync(2);
        var before = await AllAsync(api);
        await MigrateAsync(api, Before);
        await MigrateAsync(api, null);
        Assert.Equal(before, await AllAsync(api));
        Assert.Equal(0, await api.DbAsync(db => db.Parties.CountAsync(Ct)));
    }

    /// <summary>What PostgreSQL itself refuses, whatever the code does.</summary>
    [Fact]
    public async Task Database_RefusesWhatMustNeverBe()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var people = await api.PartyAsync(2);
        var (ann, bob) = (people[0].Id, people[1].Id);
        foreach (var (constraint, sql) in new[]
                 {
                     ("ck_accounts_role", "UPDATE accounts SET role = 'owner'"),
                     ("ck_account_relations_kind", "UPDATE account_relations SET kind = 'foe'"),
                     ("ck_account_relations_other", $"INSERT INTO account_relations VALUES ('{ann}', '{ann}', 'friend', now())"),
                     ("pk_account_relations", $"INSERT INTO account_relations VALUES ('{ann}', '{bob}', 'blocked', now())"),
                     ("pk_party_members", $"INSERT INTO party_members (account_id, party_id, joined_at) SELECT '{ann}', id, now() FROM parties"),
                     ("fk_party_members_parties_party_id", "UPDATE party_members SET party_id = gen_random_uuid()"),
                     ("fk_parties_accounts_leader_account_id", "UPDATE parties SET leader_account_id = gen_random_uuid()"),
                 })
        {
            Assert.Equal(constraint, (await Assert.ThrowsAsync<Npgsql.PostgresException>(() => SqlAsync(api, sql))).ConstraintName);
        }
    }
}
