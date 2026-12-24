using Game.Contracts.Items;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using static Game.Api.Tests.Persistence.Journal;

namespace Game.Api.Tests.Persistence;

/// <summary>
/// The migration of ADR 034 on a database that is in use: old weapons have no parts and lose nothing, the version of the API
/// from before can go on writing, and parts survive a game server that does not know of them.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class WeaponPartsMigrationTests(PostgresFixture postgres)
{
    private const string Before = "20261218140621_SurvivalNeeds";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The columns the version before knows, as it writes them.</summary>
    private const string OldItem =
        "INSERT INTO item_instances (id, definition_id, character_id, container, slot, quantity, durability, loaded_ammo_id, loaded_rounds, updated_at) VALUES ";

    private static async Task MigrateAsync(TestApi api, string? target) => await api.DbAsync(async db =>
    {
        await db.GetService<IMigrator>().MigrateAsync(target, Ct);
        return 0;
    });

    private static Task<int> SqlAsync(TestApi api, string sql) => api.DbAsync(db => db.Database.ExecuteSqlRawAsync(sql, Ct));

    private static Task<string> OldColumnsAsync(TestApi api) => api.DbAsync(async db => string.Join('\n', await db.Database.SqlQuery<string>(
        $"""
         SELECT concat_ws('|', id, definition_id, character_id, container, slot, quantity, durability, loaded_ammo_id, loaded_rounds, updated_at) AS "Value"
         FROM item_instances
         UNION ALL SELECT concat_ws('|', 'audit', id, item_id, reason, quantity_before, quantity_after, loaded_ammo_before, loaded_ammo_after, loaded_rounds_after)
         FROM item_audit ORDER BY 1
         """).ToListAsync(Ct)));

    [Fact]
    public async Task OldWeapons_KeepEverything_AndTakeParts()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        var (gun, part) = (NewId(), NewId());
        await server.StoreAsync(Item(gun, Rifle, ItemReasons.Pickup, Ground(1, 0, Ammo, 12), Worn(character, 0, 0, Ammo, 12)));

        // Down and up again: the rows are then as the version before left them.
        await MigrateAsync(api, Before);
        await SqlAsync(api, $"{OldItem} ('{Guid.NewGuid()}', '{Rifle}', '{character}', 'backpack', 0, 1, 0, null, 0, now())");
        var before = await OldColumnsAsync(api);
        await MigrateAsync(api, null);
        Assert.Equal(before, await OldColumnsAsync(api));
        Assert.All(await api.ItemsAsync(player, character), i => Assert.Equal("", i.attachments));

        await server.StoreAsync(
            Found(part, Silencer, character, 1),
            Item(part, Silencer, ItemReasons.Fit, Pack(character, 1), None),
            Item(gun, Rifle, ItemReasons.Fit, Worn(character, 0, 0, Ammo, 12).With(""), Worn(character, 0, 0, Ammo, 12).With(Silencer)));
        Assert.Equal(Silencer, Assert.Single(await api.ItemsAsync(player, character), i => i.itemId == gun).attachments);
    }

    /// <summary>What the version before writes: without the new columns.</summary>
    [Fact]
    public async Task OldVersion_CanStillWrite_AndPartsStayWhereTheyAre()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        var (gun, part) = (NewId(), NewId());
        await server.StoreAsync(
            Found(gun, Rifle, character, 0), Found(part, Silencer, character, 1),
            Item(part, Silencer, ItemReasons.Fit, Pack(character, 1), None),
            Item(gun, Rifle, ItemReasons.Fit, Pack(character, 0).With(""), Pack(character, 0).With(Silencer)));

        // An API from before moves it: its row keeps the parts, although that program never heard of them.
        await SqlAsync(api, $"UPDATE item_instances SET slot = 3 WHERE id = '{gun}'");
        await SqlAsync(api, $"{OldItem} ('{Guid.NewGuid()}', '{Rifle}', '{character}', 'backpack', 0, 1, 0, null, 0, now())");

        // A game server from before says nothing of parts: into the stash and out of it, and they are still there.
        await server.StoreAsync(
            Item(gun, Rifle, ItemReasons.Move, Pack(character, 3), InStash(player.AccountId, 0)));
        Assert.Equal(Silencer, Assert.Single(await api.StashAsync(player)).attachments);

        var audit = await api.DbAsync(db => db.ItemAudit.Where(a => a.ItemId == Guid.Parse(gun)).OrderBy(a => a.Id)
            .Select(a => new ValueTuple<string?, string?>(a.AttachmentsBefore, a.AttachmentsAfter)).ToListAsync(Ct));
        Assert.Equal([(null, null), (null, Silencer), (Silencer, Silencer)], audit);
    }

    /// <summary>What lies in the world of a run that ends is gone, and the audit says with which parts.</summary>
    [Fact]
    public async Task AWeaponThatIsGoneWithItsServer_IsInTheAudit_WithItsParts()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, _, character) = await api.PlayingAsync();
        var (gun, part) = (NewId(), NewId());
        await server.StoreAsync(
            Found(gun, Rifle, character, 0), Found(part, Silencer, character, 1),
            Item(part, Silencer, ItemReasons.Fit, Pack(character, 1), None),
            Item(gun, Rifle, ItemReasons.Fit, Pack(character, 0).With(""), Pack(character, 0).With(Silencer)),
            Item(gun, Rifle, ItemReasons.Drop, Pack(character, 0).With(Silencer), Ground().With(Silencer)));

        await api.StartServerAsync();

        await api.AssertAuditTellsAllAsync();
        Assert.Equal((ItemReasons.ServerStopped, Silencer, null), await api.DbAsync(db => db.ItemAudit
            .Where(a => a.ItemId == Guid.Parse(gun)).OrderByDescending(a => a.Id)
            .Select(a => new ValueTuple<string, string?, string?>(a.Reason, a.AttachmentsBefore, a.AttachmentsAfter)).FirstAsync(Ct)));
    }
}
