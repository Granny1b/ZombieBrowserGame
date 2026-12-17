using Game.Contracts.Items;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Game.Api.Tests.Persistence.Journal;

namespace Game.Api.Tests.Persistence;

/// <summary>
/// What PostgreSQL itself refuses, whatever the code does (ADR 010 G2, P3, V6): written with SQL, past every check of the API.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class ConstraintTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Database_RefusesWhatMustNeverBe()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        var (a, b, gone) = (NewId(), NewId(), NewId());
        await server.StoreAsync(Found(a, Ammo, character, 0, 30), Found(b, Ammo, character, 1, 30), Found(gone, Ammo, character, 2),
            Item(gone, Ammo, ItemReasons.Used, Pack(character, 2), None));
        var stranger = await api.RegisterAsync();
        var values = new Dictionary<string, string>
        {
            ["@account"] = player.AccountId, ["@a"] = a, ["@b"] = b, ["@gone"] = gone, ["@character"] = character,
            ["@stranger"] = stranger.AccountId, ["@run"] = server.RunId, ["@new"] = NewId(),
        };

        async Task RefusedAsync(string constraint, string sql)
        {
            var before = await api.SnapshotAsync();
            foreach (var (name, value) in values)
            {
                sql = sql.Replace(name, $"'{value}'", StringComparison.Ordinal);
            }

            var error = await Assert.ThrowsAsync<PostgresException>(() => api.DbAsync(async db =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync(Ct);
                await db.Database.ExecuteSqlRawAsync(sql, Ct);
                await transaction.CommitAsync(Ct);
                return 0;
            }));
            Assert.Equal(constraint, error.ConstraintName);
            Assert.Equal(before, await api.SnapshotAsync());
        }

        // Two owners, or none.
        await RefusedAsync("ck_item_instances_one_owner", "UPDATE item_instances SET stash_account_id = @account WHERE id = @a");
        await RefusedAsync("ck_item_instances_one_owner", "UPDATE item_instances SET world_run_id = @run WHERE id = @a");
        await RefusedAsync("ck_item_instances_one_owner", "UPDATE item_instances SET character_id = NULL, container = NULL WHERE id = @a");

        // An owner that does not exist, and one that goes while it still owns something.
        await RefusedAsync("fk_item_instances_characters_character_id", "UPDATE item_instances SET character_id = @new WHERE id = @a");
        await RefusedAsync("fk_item_instances_characters_character_id",
            "DELETE FROM join_tickets; DELETE FROM world_sessions; DELETE FROM characters WHERE id = @character");

        // The same item twice, also when the first one no longer exists.
        await RefusedAsync("pk_item_instances", "INSERT INTO item_instances SELECT * FROM item_instances WHERE id = @a");
        await RefusedAsync("ix_item_audit_first",
            "INSERT INTO item_audit (item_id, definition_id, reason, from_owner, to_owner, quantity_before, quantity_after, durability_before, "
            + "durability_after, loaded_rounds_before, loaded_rounds_after, first, at) "
            + "VALUES (@gone, 'ammo.556', 'pickup', 'none', 'world', 0, 1, 0, 0, 0, 0, true, now())");

        // Two things in one place.
        await RefusedAsync("uq_item_instances_character_slot", "UPDATE item_instances SET slot = 0 WHERE id = @b");
        await RefusedAsync("uq_item_instances_stash_slot",
            "UPDATE item_instances SET character_id = NULL, container = NULL, stash_account_id = @account, slot = 0 WHERE id IN (@a, @b)");

        // Places and amounts that make no sense.
        await RefusedAsync("ck_item_instances_place", "UPDATE item_instances SET slot = NULL WHERE id = @a");
        await RefusedAsync("ck_item_instances_container", "UPDATE item_instances SET container = 'pocket' WHERE id = @a");
        await RefusedAsync("ck_item_instances_container", "UPDATE item_instances SET container = 'equipment', slot = 7 WHERE id = @a");
        await RefusedAsync("ck_item_instances_amounts", "UPDATE item_instances SET quantity = 0 WHERE id = @a");
        await RefusedAsync("ck_item_instances_amounts", "UPDATE item_instances SET loaded_rounds = 5 WHERE id = @a");

        // One account in two worlds, somebody else's character, two current runs of one server, one name twice.
        await RefusedAsync("ix_world_sessions_open_account",
            "INSERT INTO world_sessions (id, account_id, character_id, run_id, started_at) VALUES (@new, @account, @character, @run, now())");
        await RefusedAsync("fk_world_sessions_characters_character_id_account_id",
            "INSERT INTO world_sessions (id, account_id, character_id, run_id, started_at) VALUES (@new, @stranger, @character, @run, now())");
        await RefusedAsync("ix_game_server_runs_current",
            "INSERT INTO game_server_runs (id, server_id, map_id, build, started_at, last_seen_at, last_journal_seq) "
            + "SELECT @new, server_id, map_id, build, started_at, last_seen_at, 0 FROM game_server_runs");
        await RefusedAsync("ix_accounts_name_key", "UPDATE accounts SET name_key = 'same'");
    }

    /// <summary>A swap passes through a moment with two things in one slot: only the end counts.</summary>
    [Fact]
    public async Task Swap_IsAllowed()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        var (a, b) = (NewId(), NewId());
        await server.StoreAsync(Found(a, Ammo, character, 0, 30), Found(b, Ammo, character, 1, 20));
        await server.StoreAsync(Item(a, Ammo, ItemReasons.Move, Pack(character, 0, 30), Pack(character, 1, 30)),
            Item(b, Ammo, ItemReasons.Move, Pack(character, 1, 20), Pack(character, 0, 20)));

        Assert.Equal([(b, 0), (a, 1)], (await api.ItemsAsync(player, character)).Select(i => (i.itemId, i.slot)));
    }
}
