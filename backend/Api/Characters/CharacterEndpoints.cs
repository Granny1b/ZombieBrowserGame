using Game.Api.Accounts;
using Game.Api.Auth;
using Game.Api.GameServers;
using Game.Api.Http;
using Game.Contracts.Api;
using Game.Contracts.Characters;
using Game.Contracts.Common;

namespace Game.Api.Characters;

/// <summary>List, look at, make and select characters, and get a ticket to play one (ADR 010 P5).</summary>
internal static class CharacterEndpoints
{
    /// <param name="player">Routes behind <see cref="PlayerFilter"/>.</param>
    public static void MapCharacterEndpoints(this RouteGroupBuilder player)
    {
        player.MapGet(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.Characters), ListAsync).WithName("Characters");
        player.MapPost(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.Characters), CreateAsync).WithName("CreateCharacter");
        player.MapGet(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.Character), GetAsync).WithName("Character");
        player.MapPost(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.CharacterSelect), SelectAsync).WithName("SelectCharacter");
        player.MapPost(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.CharacterJoin), JoinAsync).WithName("JoinTicket");
    }

    private static async Task<IResult> ListAsync(HttpContext http, CharacterService characters, CancellationToken cancellationToken) =>
        TypedResults.Json(await characters.ListAsync(PlayerFilter.PlayerOf(http).AccountId, cancellationToken));

    private static async Task<IResult> GetAsync(
        string id, HttpContext http, CharacterService characters, CancellationToken cancellationToken) =>
        Guid.TryParse(id, out var characterId)
        && await characters.GetAsync(PlayerFilter.PlayerOf(http).AccountId, characterId, cancellationToken) is { } answer
            ? TypedResults.Json(answer)
            : ApiErrors.UnknownCharacter();

    private static async Task<IResult> CreateAsync(HttpContext http, CharacterService characters, CancellationToken cancellationToken)
    {
        var (request, problem) = await JsonBody.ReadAsync<CreateCharacterRequest>(http.Request, cancellationToken);
        if (request is null)
        {
            return ApiErrors.Invalid(problem!);
        }

        if (!Names.IsValid(request.name))
        {
            return ApiErrors.Invalid(Names.Rule);
        }

        if (Names.IsReserved(request.name))
        {
            return ApiErrors.Conflict(ApiErrorCodes.NameTaken, "This name belongs to the game.");
        }

        var accountId = PlayerFilter.PlayerOf(http).AccountId;
        return await characters.CreateAsync(accountId, request.name, cancellationToken) switch
        {
            null => TypedResults.Json(await characters.ListAsync(accountId, cancellationToken), statusCode: StatusCodes.Status201Created),
            ApiErrorCodes.NameTaken => ApiErrors.Conflict(ApiErrorCodes.NameTaken, "This name is taken."),
            var code => ApiErrors.Conflict(code, "This account has as many characters as it may have."),
        };
    }

    private static async Task<IResult> SelectAsync(
        string id, HttpContext http, CharacterService characters, CancellationToken cancellationToken)
    {
        var accountId = PlayerFilter.PlayerOf(http).AccountId;
        return Guid.TryParse(id, out var characterId) && await characters.SelectAsync(accountId, characterId, cancellationToken)
            ? TypedResults.Json(await characters.ListAsync(accountId, cancellationToken))
            : ApiErrors.UnknownCharacter();
    }

    private static async Task<IResult> JoinAsync(
        string id, HttpContext http, JoinService joins, CancellationToken cancellationToken)
    {
        var (request, problem) = await JsonBody.ReadAsync<JoinTicketRequest>(http.Request, cancellationToken);
        if (request is null)
        {
            return ApiErrors.Invalid(problem!);
        }

        if (!Guid.TryParse(id, out var characterId))
        {
            return ApiErrors.UnknownCharacter();
        }

        if (!GameServerEndpoints.IsServerId(request.serverId))
        {
            return ApiErrors.Invalid("serverId is not a server id.");
        }

        var result = await joins.IssueTicketAsync(
            PlayerFilter.PlayerOf(http).AccountId, characterId, request.serverId, cancellationToken);
        return result switch
        {
            { Answer: { } ticket } => TypedResults.Json(ticket),
            { Code: ApiErrorCodes.UnknownCharacter } => ApiErrors.UnknownCharacter(),
            { Code: ApiErrorCodes.InWorld } => ApiErrors.InWorld(),
            _ => ApiErrors.Conflict(result.Code!, "This game server is not running."),
        };
    }
}
