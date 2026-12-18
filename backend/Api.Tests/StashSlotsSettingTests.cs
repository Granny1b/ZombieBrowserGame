using System.Net;
using Game.Contracts.Api;

namespace Game.Api.Tests;

/// <summary>
/// <c>STASH_SLOTS</c> above what the game server can show (254 slots in one byte) stops the API at start, with the reason,
/// instead of a stash that looks different in the menu and at the chest. Needs no database.
/// </summary>
public sealed class StashSlotsSettingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ApiFactory WithStashSlots(string slots) => new(new Dictionary<string, string?>
    {
        ["ConnectionStrings:Default"] = ApiFactory.UnreachableConnectionString(),
        ["Database:MigrateOnStartup"] = "false",
        ["Persistence:StashSlots"] = slots,
    });

    [Theory]
    [InlineData("300")]
    [InlineData("255")]
    [InlineData("0")]
    public async Task TooManyOrNoStashSlots_StopTheApiAtStart_AndSayWhy(string slots)
    {
        await using var factory = WithStashSlots(slots);

        var error = Record.Exception(() => factory.CreateClient());

        Assert.NotNull(error);
        Assert.Contains("STASH_SLOTS must be between 1 and 254", error.ToString());
    }

    [Theory]
    [InlineData("254")]
    [InlineData("1")]
    public async Task StashSlotsTheGameCanShow_Start(string slots)
    {
        await using var factory = WithStashSlots(slots);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(ApiRoutes.HealthLive, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
