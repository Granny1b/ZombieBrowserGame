using System.Net;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.Items;
using Game.Contracts.Stash;
using static Game.Api.Tests.Persistence.Journal;

namespace Game.Api.Tests.Persistence;

/// <summary>The stash from the main menu (ADR 010 P8) against a real PostgreSQL.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class StashTests(PostgresFixture postgres)
{
    private static async Task<ItemDto> MoveAsync(TestApi api, string route, Player player, string character, string item) =>
        (await api.OkAsync<StashMoveResponse>(
            HttpMethod.Post, route, new StashMoveRequest { characterId = character, itemId = item }, player.Access)).item;

    private static Task RefusedAsync(
        TestApi api, string route, Player player, string character, string item, string code, HttpStatusCode status = HttpStatusCode.Conflict) =>
        api.RefusedAsync(status, code, HttpMethod.Post, route, new StashMoveRequest { characterId = character, itemId = item }, player.Access);

    /// <summary>A player back in the menu with these things on the character.</summary>
    private static async Task<(TestServer Server, Player Player, string Character)> WithItemsAsync(
        TestApi api, Func<string, IEnumerable<(string Id, string Definition, ItemStateDto At)>> items)
    {
        var (server, player, character) = await api.PlayingAsync();
        await server.StoreAsync([.. items(character).Select(i =>
            Item(i.Id, i.Definition, ItemReasons.Pickup, Ground(i.At.quantity, i.At.durability), i.At)), Left(character)]);
        return (server, player, character);
    }

    [Fact]
    public async Task DepositAndWithdraw_MoveTheWholeItem_AndMayBeRepeated()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (ammo, vest) = (NewId(), NewId());
        var (server, player, character) = await WithItemsAsync(api, c => [(ammo, Ammo, Pack(c, 0, 30)), (vest, Vest, Worn(c, 4, 80))]);

        var stored = await MoveAsync(api, ApiRoutes.StashDeposit, player, character, ammo);
        Assert.Equal((ammo, 0, 30), (stored.itemId, stored.slot, stored.quantity));
        var after = await api.SnapshotAsync();
        Assert.Equal(0, (await MoveAsync(api, ApiRoutes.StashDeposit, player, character, ammo)).slot); // the answer got lost
        Assert.Equal(after, await api.SnapshotAsync());
        Assert.Equal(1, (await MoveAsync(api, ApiRoutes.StashDeposit, player, character, vest)).slot);

        Assert.Equal([ammo, vest], (await api.StashAsync(player)).Select(i => i.itemId));
        Assert.Empty(await api.ItemsAsync(player, character));

        // Another character of the same account takes the vest: not worn, in the backpack.
        var other = await api.CreateCharacterAsync(player);
        var taken = await MoveAsync(api, ApiRoutes.StashWithdraw, player, other, vest);
        Assert.Equal(("backpack", 0, 80), (taken.container, taken.slot, taken.durability));
        Assert.Equal(vest, Assert.Single((await server.JoinAsync(player, other)).items).itemId);
        await api.AssertAuditTellsAllAsync();
    }

    [Fact]
    public async Task InTheWorld_TheMenuMayNotTouchAnything()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (ammo, vest) = (NewId(), NewId());
        var (server, player, character) = await WithItemsAsync(api, c => [(ammo, Ammo, Pack(c, 0, 30)), (vest, Vest, Pack(c, 1, 1, 80))]);
        await MoveAsync(api, ApiRoutes.StashDeposit, player, character, vest);
        var other = await api.CreateCharacterAsync(player);
        await server.JoinAsync(player, other); // another character, the same stash

        var before = await api.SnapshotAsync();
        await RefusedAsync(api, ApiRoutes.StashDeposit, player, character, ammo, ApiErrorCodes.InWorld);
        await RefusedAsync(api, ApiRoutes.StashWithdraw, player, character, vest, ApiErrorCodes.InWorld);
        Assert.Equal(before, await api.SnapshotAsync());

        await server.StoreAsync(Left(other));
        await MoveAsync(api, ApiRoutes.StashDeposit, player, character, ammo);
    }

    /// <summary>G4: every mix of my and somebody else's character and item.</summary>
    [Fact]
    public async Task SomebodyElsesThings_AreNotThere()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (carried, stashed) = (NewId(), NewId());
        var (server, owner, character) = await WithItemsAsync(api, c => [(carried, Ammo, Pack(c, 0, 30)), (stashed, Ammo, Pack(c, 1, 30))]);
        await MoveAsync(api, ApiRoutes.StashDeposit, owner, character, stashed);
        var thief = await api.RegisterAsync();
        var mine = await api.CreateCharacterAsync(thief);
        var onTheGround = NewId();
        await server.JoinAsync(owner, character);
        await server.StoreAsync(Found(onTheGround, Ammo, character, 5), Item(onTheGround, Ammo, ItemReasons.Drop, Pack(character, 5), Ground()), Left(character));

        var before = await api.SnapshotAsync();
        foreach (var route in new[] { ApiRoutes.StashDeposit, ApiRoutes.StashWithdraw })
        {
            foreach (var item in new[] { carried, stashed, onTheGround, NewId() })
            {
                await RefusedAsync(api, route, thief, mine, item, ApiErrorCodes.ItemGone);
                await RefusedAsync(api, route, thief, character, item, ApiErrorCodes.UnknownCharacter, HttpStatusCode.NotFound);
            }

            await RefusedAsync(api, route, owner, character, onTheGround, ApiErrorCodes.ItemGone);
            await RefusedAsync(api, route, owner, character, "nonsense", ApiErrorCodes.InvalidRequest, HttpStatusCode.BadRequest);
        }

        Assert.Equal(before, await api.SnapshotAsync());
        Assert.Empty(await api.StashAsync(thief));
    }

    [Fact]
    public async Task Full_IsRefused()
    {
        await using var api = await TestApi.CreateAsync(postgres, new() { ["Persistence:StashSlots"] = "2" });
        var ids = Enumerable.Range(0, 10).Select(_ => NewId()).ToArray();
        var (_, player, character) = await WithItemsAsync(api, c => ids.Select((id, slot) => (id, Ammo, Pack(c, slot, 5))));

        await MoveAsync(api, ApiRoutes.StashDeposit, player, character, ids[0]);
        await MoveAsync(api, ApiRoutes.StashDeposit, player, character, ids[1]);
        await RefusedAsync(api, ApiRoutes.StashDeposit, player, character, ids[2], ApiErrorCodes.NoSpace);

        // Slots 2 to 9 are used; 0 and 1 are free again, and the two above 7 belong to a worn backpack.
        Assert.Equal(0, (await MoveAsync(api, ApiRoutes.StashWithdraw, player, character, ids[1])).slot);
        Assert.Equal(1, (await MoveAsync(api, ApiRoutes.StashWithdraw, player, character, ids[0])).slot);
        await MoveAsync(api, ApiRoutes.StashDeposit, player, character, ids[9]);
        await RefusedAsync(api, ApiRoutes.StashWithdraw, player, character, ids[9], ApiErrorCodes.NoSpace); // slot 9 is free, but not for the menu
        var other = await api.CreateCharacterAsync(player);
        Assert.Equal(0, (await MoveAsync(api, ApiRoutes.StashWithdraw, player, other, ids[9])).slot);
        await api.AssertAuditTellsAllAsync();
    }

    [Fact]
    public async Task WornBackpack_StaysOnWhileItsSlotsAreUsed()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (pack, extra) = (NewId(), NewId());
        var (_, player, character) = await WithItemsAsync(api, c => [(pack, "backpack.small", Worn(c, 6)), (extra, Ammo, Pack(c, 8, 5))]);

        await RefusedAsync(api, ApiRoutes.StashDeposit, player, character, pack, ApiErrorCodes.BackpackInUse);
        await MoveAsync(api, ApiRoutes.StashDeposit, player, character, extra);
        await MoveAsync(api, ApiRoutes.StashDeposit, player, character, pack);
    }
}
