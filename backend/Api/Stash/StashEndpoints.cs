using Game.Api.Auth;
using Game.Api.Http;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.Stash;

namespace Game.Api.Stash;

/// <summary>Look in the stash, put in and take out, from the main menu (ADR 010 P8).</summary>
internal static class StashEndpoints
{
    /// <param name="player">Routes behind <see cref="PlayerFilter"/>.</param>
    public static void MapStashEndpoints(this RouteGroupBuilder player)
    {
        player.MapGet(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.Stash), GetAsync).WithName("Stash");
        player.MapPost(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.StashDeposit), DepositAsync).WithName("StashDeposit");
        player.MapPost(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.StashWithdraw), WithdrawAsync).WithName("StashWithdraw");
    }

    private static async Task<IResult> GetAsync(HttpContext http, StashService stash, CancellationToken cancellationToken) =>
        TypedResults.Json(await stash.GetAsync(PlayerFilter.PlayerOf(http).AccountId, cancellationToken));

    private static Task<IResult> DepositAsync(HttpContext http, StashService stash, CancellationToken cancellationToken) =>
        MoveAsync(http, stash, deposit: true, cancellationToken);

    private static Task<IResult> WithdrawAsync(HttpContext http, StashService stash, CancellationToken cancellationToken) =>
        MoveAsync(http, stash, deposit: false, cancellationToken);

    private static async Task<IResult> MoveAsync(HttpContext http, StashService stash, bool deposit, CancellationToken cancellationToken)
    {
        var (request, problem) = await JsonBody.ReadAsync<StashMoveRequest>(http.Request, cancellationToken);
        if (request is null)
        {
            return ApiErrors.Invalid(problem!);
        }

        if (!Guid.TryParse(request.characterId, out var characterId) || !Guid.TryParse(request.itemId, out var itemId))
        {
            return ApiErrors.Invalid("characterId and itemId must be UUIDs.");
        }

        var (item, error) = await stash.MoveAsync(
            PlayerFilter.PlayerOf(http).AccountId, characterId, itemId, deposit, cancellationToken);
        return error switch
        {
            null => TypedResults.Json(new StashMoveResponse { item = item }),
            ApiErrorCodes.UnknownCharacter => ApiErrors.UnknownCharacter(),
            ApiErrorCodes.InWorld => ApiErrors.InWorld(),
            ApiErrorCodes.NoSpace => ApiErrors.Conflict(error, "There is no free slot."),
            ApiErrorCodes.BackpackInUse => ApiErrors.Conflict(error, "Empty the backpack's extra slots first."),
            _ => ApiErrors.Conflict(error, "The item is not there."),
        };
    }
}
