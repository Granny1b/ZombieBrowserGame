using Game.Api.Accounts;
using Game.Api.Auth;
using Game.Api.Data;
using Game.Api.GameServers;
using Game.Api.Http;
using Game.Api.Moderation;
using Game.Api.Parties;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.Social;

namespace Game.Api.Social;

/// <summary>Friends, blocks and the party (ADR 019). Every good answer is the whole <see cref="SocialResponse"/>.</summary>
internal static class SocialEndpoints
{
    /// <summary>Everything of ADR 019, also what the game servers use.</summary>
    public static IServiceCollection AddSocial(this IServiceCollection services)
    {
        services.AddSingleton<Presence>();
        services.AddSingleton<PartyCalls>();
        services.AddScoped<StandingService>();
        services.AddScoped<SocialReader>();
        services.AddScoped<FriendService>();
        services.AddScoped<PartyService>();
        services.AddScoped<ModerationService>();
        services.AddScoped<RunAdmin>();
        return services;
    }

    /// <param name="player">Routes behind <see cref="PlayerFilter"/>.</param>
    public static void MapSocialEndpoints(this RouteGroupBuilder player)
    {
        player.MapGet(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.Social), GetAsync).WithName("Social");
        Post(ApiRoutes.SocialFriendRequest, RequestFriendAsync);
        Post(ApiRoutes.SocialFriendAnswer, (HttpContext http, FriendService friends, CancellationToken stop) =>
            WithAccountAsync(http, (me, other, accept) => friends.AnswerAsync(me, other, accept, stop), stop));
        Post(ApiRoutes.SocialFriendRemove, (HttpContext http, FriendService friends, CancellationToken stop) =>
            WithAccountAsync(http, (me, other, _) => friends.EndAsync(me, other, isBlock: false, stop), stop));
        Post(ApiRoutes.SocialBlock, (HttpContext http, FriendService friends, CancellationToken stop) =>
            WithAccountAsync(http, (me, other, _) => friends.EndAsync(me, other, isBlock: true, stop), stop));
        Post(ApiRoutes.SocialUnblock, (HttpContext http, FriendService friends, CancellationToken stop) =>
            WithAccountAsync(http, (me, other, _) => friends.UnblockAsync(me, other, stop), stop));

        Post(ApiRoutes.PartyInvite, (HttpContext http, PartyService parties, CancellationToken stop) =>
            WithAccountAsync(http, (me, other, _) => parties.InviteAsync(me, other, stop), stop));
        Post(ApiRoutes.PartyAnswer, AnswerInviteAsync);
        Post(ApiRoutes.PartyLeave, async (HttpContext http, PartyService parties, CancellationToken stop) =>
            await ResultAsync(http, await parties.LeaveAsync(PlayerFilter.PlayerOf(http).AccountId, stop), stop));
        Post(ApiRoutes.PartyKick, (HttpContext http, PartyService parties, CancellationToken stop) =>
            WithAccountAsync(http, (me, other, _) => parties.KickAsync(me, other, stop), stop));
        Post(ApiRoutes.PartyLeader, (HttpContext http, PartyService parties, CancellationToken stop) =>
            WithAccountAsync(http, (me, other, _) => parties.MakeLeaderAsync(me, other, stop), stop));
        Post(ApiRoutes.PartyReady, ReadyAsync);
        Post(ApiRoutes.PartyStart, StartAsync);

        void Post(string route, Delegate handler) => player.MapPost(ApiRouteGroupExtensions.RelativeToPrefix(route), handler);
    }

    private static async Task<IResult> GetAsync(HttpContext http, SocialReader reader, CancellationToken cancellationToken) =>
        TypedResults.Json(await reader.ReadAsync(PlayerFilter.PlayerOf(http).AccountId, cancellationToken));

    private static async Task<IResult> RequestFriendAsync(
        HttpContext http, FriendService friends, RateLimits limits, CancellationToken cancellationToken)
    {
        var (request, problem) = await JsonBody.ReadAsync<SocialNameRequest>(http.Request, cancellationToken);
        if (request is null)
        {
            return ApiErrors.Invalid(problem!);
        }

        var me = PlayerFilter.PlayerOf(http).AccountId;
        if (RateLimits.Check(limits.FriendRequest, me.ToString(), http) is { } tooMany)
        {
            return tooMany;
        }

        return Names.IsValid(request.characterName)
            ? await ResultAsync(http, await friends.RequestAsync(me, request.characterName, cancellationToken), cancellationToken)
            : ApiErrors.Social(ApiErrorCodes.UnknownPlayer); // nobody can have such a name
    }

    private static async Task<IResult> AnswerInviteAsync(HttpContext http, PartyService parties, CancellationToken cancellationToken)
    {
        var (request, problem) = await JsonBody.ReadAsync<PartyAnswerRequest>(http.Request, cancellationToken);
        if (request is null)
        {
            return ApiErrors.Invalid(problem!);
        }

        return Guid.TryParse(request.partyId, out var partyId)
            ? await ResultAsync(http, await parties.AnswerAsync(
                PlayerFilter.PlayerOf(http).AccountId, partyId, request.accept, cancellationToken), cancellationToken)
            : ApiErrors.Invalid("partyId must be a UUID.");
    }

    private static async Task<IResult> ReadyAsync(HttpContext http, PartyService parties, CancellationToken cancellationToken)
    {
        var (request, problem) = await JsonBody.ReadAsync<PartyReadyRequest>(http.Request, cancellationToken);
        return request is null
            ? ApiErrors.Invalid(problem!)
            : await ResultAsync(http, await parties.SetReadyAsync(
                PlayerFilter.PlayerOf(http).AccountId, request.ready, cancellationToken), cancellationToken);
    }

    private static async Task<IResult> StartAsync(HttpContext http, PartyService parties, CancellationToken cancellationToken)
    {
        var (request, problem) = await JsonBody.ReadAsync<PartyStartRequest>(http.Request, cancellationToken);
        if (request is null)
        {
            return ApiErrors.Invalid(problem!);
        }

        return GameServerEndpoints.IsServerId(request.serverId)
            ? await ResultAsync(http, await parties.StartAsync(
                PlayerFilter.PlayerOf(http).AccountId, request.serverId, cancellationToken), cancellationToken)
            : ApiErrors.Invalid("serverId is not a server id.");
    }

    /// <summary>The routes about one other account.</summary>
    private static async Task<IResult> WithAccountAsync(
        HttpContext http, Func<Guid, Guid, bool, Task<string?>> change, CancellationToken cancellationToken)
    {
        var (request, problem) = await JsonBody.ReadAsync<SocialAccountRequest>(http.Request, cancellationToken);
        if (request is null)
        {
            return ApiErrors.Invalid(problem!);
        }

        return Guid.TryParse(request.accountId, out var other)
            ? await ResultAsync(http, await change(PlayerFilter.PlayerOf(http).AccountId, other, request.accept), cancellationToken)
            : ApiErrors.Invalid("accountId must be a UUID.");
    }

    private static async Task<IResult> ResultAsync(HttpContext http, string? code, CancellationToken cancellationToken) =>
        code is null
            ? await GetAsync(http, http.RequestServices.GetRequiredService<SocialReader>(), cancellationToken)
            : ApiErrors.Social(code);
}
