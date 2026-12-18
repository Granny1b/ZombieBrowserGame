using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using static Game.Api.Tests.Persistence.Journal;

namespace Game.Api.Tests.Persistence;

/// <summary>
/// The migration of ADR 023 S8 on a database that is in use: every character is full and not bleeding, nothing else changes,
/// and the version of the API from before can go on making characters (a rollback takes the program back, never the schema).
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class SurvivalMigrationTests(PostgresFixture postgres)
{
    private const string Before = "20261217184651_SocialAndModeration";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The columns of <c>characters</c> the version before this one knows, as it writes them.</summary>
    private const string OldCharacter =
        "INSERT INTO characters (id, account_id, created_at, deaths, health_centi_hp, kit_due, name, name_key, pos_x, pos_y, pos_z, yaw) VALUES ";

    private static async Task MigrateAsync(TestApi api, string? target) => await api.DbAsync(async db =>
    {
        await db.GetService<IMigrator>().MigrateAsync(target, Ct);
        return 0;
    });

    /// <summary>Every column the version before knows, of every character.</summary>
    private static Task<string> OldColumnsAsync(TestApi api) => api.DbAsync(async db => string.Join('\n', await db.Database.SqlQuery<string>(
        $"""
         SELECT concat_ws('|', id, account_id, created_at, deaths, health_centi_hp, kit_due, name, name_key, pos_x, pos_y, pos_z, yaw,
             state_at, map_id) AS "Value" FROM characters ORDER BY 1
         """).ToListAsync(Ct)));

    private static Task<List<(int Food, int Water, bool Bleeding)>> NeedsAsync(TestApi api) => api.DbAsync(db => db.Characters
        .OrderBy(c => c.Id).Select(c => new ValueTuple<int, int, bool>(c.Food, c.Water, c.Bleeding)).ToListAsync(Ct));

    private static Task<int> SqlAsync(TestApi api, string sql) => api.DbAsync(db => db.Database.ExecuteSqlRawAsync(sql, Ct));

    [Fact]
    public async Task Upgrade_MakesEveryoneFull_AndKeepsTheRest()
    {
        var connection = await postgres.CreateDatabaseAsync(Ct);
        var (ann, bob, character, run) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        string before;
        TestClock clock;
        await using (var old = new TestApi(connection, settings: new() { ["Database:MigrateOnStartup"] = "false" }))
        {
            clock = old.Clock;
            await MigrateAsync(old, Before);
            await SqlAsync(old, $"""
                INSERT INTO accounts (id, created_at, name, name_key, password_hash) VALUES
                    ('{ann}', '2026-12-17Z', 'Annlogin', 'annlogin', 'x'), ('{bob}', '2026-12-17Z', 'Boblogin', 'boblogin', 'x');
                {OldCharacter} ('{character}', '{ann}', '2026-12-17Z', 2, 5000, false, 'Ann', 'ann', 1, 2, 3, 4),
                    ('{Guid.NewGuid()}', '{bob}', '2026-12-17Z', 0, 0, true, 'Bob', 'bob', 0, 0, 0, 0);
                UPDATE characters SET state_at = '2026-12-17Z', map_id = 'alder_vale' WHERE id = '{character}';
                INSERT INTO game_servers (id, created_at) VALUES ('1', '2026-12-17Z');
                INSERT INTO game_server_runs (id, server_id, map_id, build, started_at, last_seen_at, last_journal_seq)
                    VALUES ('{run}', '1', 'alder_vale', 'x', '2026-12-17Z', '2027-01-01 12:00Z', 7);
                INSERT INTO world_sessions (id, account_id, character_id, run_id, started_at) VALUES ('{Guid.NewGuid()}', '{ann}', '{character}', '{run}', '2026-12-17Z');
                """);
            before = await OldColumnsAsync(old);
        }

        await using var api = new TestApi(connection, clock); // migrates at its start, as on the server

        Assert.Equal(before, await OldColumnsAsync(api));
        Assert.Equal([(1000, 1000, false), (1000, 1000, false)], await NeedsAsync(api));

        // Ann still stands in the world of the running server, whose next checkpoint carries her needs.
        var server = new TestServer(api, "1", run.ToString());
        var (_, answer) = await server.SendAsync(8, State(character.ToString(), 120, 990, true));
        Assert.Equal(("", 8L), (answer.code, answer.lastSeq));
        Assert.Equal((120, 990, true), await api.DbAsync(db => db.Characters.Where(c => c.Id == character)
            .Select(c => new ValueTuple<int, int, bool>(c.Food, c.Water, c.Bleeding)).SingleAsync(Ct)));
    }

    /// <summary>What the version before writes: without the new columns, which must therefore have defaults.</summary>
    [Fact]
    public async Task OldVersion_CanStillWrite()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var player = await api.RegisterAsync();
        var id = Guid.NewGuid();
        await SqlAsync(api, $"{OldCharacter} ('{id}', '{player.AccountId}', now(), 0, 0, true, 'Old', 'old', 0, 0, 0, 0)");
        Assert.Equal((1000, 1000, false), await api.DbAsync(db => db.Characters.Where(c => c.Id == id)
            .Select(c => new ValueTuple<int, int, bool>(c.Food, c.Water, c.Bleeding)).SingleAsync(Ct)));

        // And the API of today makes them full too.
        var made = Guid.Parse(await api.CreateCharacterAsync(player));
        Assert.Equal((1000, 1000, false), await api.DbAsync(db => db.Characters.Where(c => c.Id == made)
            .Select(c => new ValueTuple<int, int, bool>(c.Food, c.Water, c.Bleeding)).SingleAsync(Ct)));

        // Whatever is added to this table later: a column the old version does not know has a default or may be empty.
        var strict = await api.DbAsync(db => db.Database.SqlQuery<string>(
            $"""
             SELECT column_name AS "Value" FROM information_schema.columns
             WHERE table_schema = 'public' AND is_nullable = 'NO' AND column_default IS NULL AND table_name = 'characters'
             """).ToListAsync(Ct));
        Assert.Equal(
            ["account_id", "created_at", "deaths", "health_centi_hp", "id", "kit_due", "name", "name_key", "pos_x", "pos_y", "pos_z", "yaw"],
            strict.Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// A rollback and back again: the version before moves the checkpoint without the needs, also after a death of its own, so
    /// what the columns still hold is from before. The join answer then has no needs (the game server starts full), also after
    /// checkpoints without them, until one with them.
    /// </summary>
    [Fact]
    public async Task OldVersionCheckpoint_MakesTheNeedsStale()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        await server.StoreAsync(State(character, 0, 0, true), Left(character));
        Assert.True((await server.JoinAsync(player, character)).state.hasNeeds);
        await server.StoreAsync(Left(character));

        // What the version before writes: a death, then the first checkpoint of the new life.
        await SqlAsync(api, $"UPDATE characters SET state_at = NULL, map_id = NULL, deaths = deaths + 1, kit_due = true WHERE id = '{character}'");
        await SqlAsync(api, $"UPDATE characters SET state_at = now(), map_id = 'alder_vale', pos_x = 7 WHERE id = '{character}'");
        var back = await server.JoinAsync(player, character);
        Assert.Equal((true, 7f, false), (back.hasState, back.state.x, back.state.hasNeeds));

        // The game server from before, under this API again: stale stays stale.
        await server.StoreAsync(State(character, 9), Left(character));
        back = await server.JoinAsync(player, character);
        Assert.Equal((true, 9f, false), (back.hasState, back.state.x, back.state.hasNeeds));

        await server.StoreAsync(State(character, 400, 500, false), Left(character));
        back = await server.JoinAsync(player, character);
        Assert.Equal((true, 400, 500, false), (back.state.hasNeeds, back.state.food, back.state.water, back.state.bleeding));
    }

    /// <summary>EF must write an empty stomach as 0, not leave it out for the database's default of full.</summary>
    [Fact]
    public async Task Empty_IsStoredAsEmpty()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var player = await api.RegisterAsync();
        var id = Guid.NewGuid();
        await api.DbAsync(async db =>
        {
            db.Characters.Add(new Data.Character
            {
                Id = id, AccountId = Guid.Parse(player.AccountId), Name = "Empty", NameKey = "empty", CreatedAt = DateTimeOffset.UtcNow,
                Food = 0, Water = 0, Bleeding = true,
            });
            return await db.SaveChangesAsync(Ct);
        });
        Assert.Equal((0, 0, true), await api.DbAsync(db => db.Characters.Where(c => c.Id == id)
            .Select(c => new ValueTuple<int, int, bool>(c.Food, c.Water, c.Bleeding)).SingleAsync(Ct)));
    }

    /// <summary>Not for the live server, where the needs would be lost. But it must not touch the rest.</summary>
    [Fact]
    public async Task DownAndUp_KeepsTheOldColumns()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, _, character) = await api.PlayingAsync();
        await server.StoreAsync(State(character, 10, 20, true, x: 5));
        var before = await OldColumnsAsync(api);
        await MigrateAsync(api, Before);
        await MigrateAsync(api, null);
        Assert.Equal(before, await OldColumnsAsync(api));
        Assert.Equal([(1000, 1000, false)], await NeedsAsync(api));
    }

    /// <summary>What PostgreSQL itself refuses, whatever the code does.</summary>
    [Theory]
    [InlineData("food = -1")]
    [InlineData("food = 1001")]
    [InlineData("water = -1")]
    [InlineData("water = 1001")]
    public async Task Database_RefusesNeedsOutOfRange(string set)
    {
        await using var api = await TestApi.CreateAsync(postgres);
        await api.PlayingAsync();
        var refused = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => SqlAsync(api, $"UPDATE characters SET {set}"));
        Assert.Equal("ck_characters_needs", refused.ConstraintName);
    }
}
