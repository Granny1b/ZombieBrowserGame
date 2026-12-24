using System.Globalization;
using Game.Contracts.Common;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Game.Api.Http;

/// <summary>Error answers of the ADR 010 routes, all with an <see cref="ApiErrorResponse"/>.</summary>
internal static class ApiErrors
{
    public static JsonHttpResult<ApiErrorResponse> Result(int statusCode, string code, string error) =>
        TypedResults.Json(new ApiErrorResponse { code = code, error = error }, statusCode: statusCode);

    public static JsonHttpResult<ApiErrorResponse> Invalid(string error) =>
        Result(StatusCodes.Status400BadRequest, ApiErrorCodes.InvalidRequest, error);

    public static JsonHttpResult<ApiErrorResponse> Conflict(string code, string error) =>
        Result(StatusCodes.Status409Conflict, code, error);

    public static JsonHttpResult<ApiErrorResponse> UnknownCharacter() =>
        Result(StatusCodes.Status404NotFound, ApiErrorCodes.UnknownCharacter, "There is no such character on this account.");

    public static JsonHttpResult<ApiErrorResponse> InWorld() =>
        Conflict(ApiErrorCodes.InWorld, "A character of this account is in the world.");

    public static JsonHttpResult<ApiErrorResponse> Banned() =>
        Result(StatusCodes.Status403Forbidden, ApiErrorCodes.Banned, "This account is banned.");

    public static JsonHttpResult<ApiErrorResponse> RunEnded() => Conflict(ApiErrorCodes.RunEnded, "This run has ended.");

    /// <summary>What can go wrong between players: friends, party and moderation (ADR 019).</summary>
    public static JsonHttpResult<ApiErrorResponse> Social(string code) => code switch
    {
        ApiErrorCodes.UnknownPlayer => Result(StatusCodes.Status404NotFound, code, "There is no such player."),
        ApiErrorCodes.UnknownCharacter => Result(StatusCodes.Status404NotFound, code, "Make a character first."),
        ApiErrorCodes.NotLeader => Result(StatusCodes.Status403Forbidden, code, "Only the leader of a party may do this."),
        ApiErrorCodes.Blocked => Conflict(code, "There is a block between this account and the other one, or somebody in that party."),
        ApiErrorCodes.PartyFull => Conflict(code, "The party is full."),
        ApiErrorCodes.NotReady => Conflict(code, "Somebody who waits in the menu is not ready."),
        ApiErrorCodes.ServerOffline => Conflict(code, "This game server is not running."),
        _ => Result(StatusCodes.Status403Forbidden, code, "This account may not do this, or not now."),
    };

    /// <summary>The answer of every rate limit. <paramref name="retryAfter"/> goes in the body and in the Retry-After header.</summary>
    public static JsonHttpResult<ApiErrorResponse> TooMany(HttpContext http, TimeSpan retryAfter)
    {
        var seconds = (int)Math.Ceiling(Math.Max(1, retryAfter.TotalSeconds));
        http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        return TypedResults.Json(
            new ApiErrorResponse
            {
                code = ApiErrorCodes.TooManyRequests, error = "Too many requests; try again later.", retryAfterSeconds = seconds,
            },
            statusCode: StatusCodes.Status429TooManyRequests);
    }
}
