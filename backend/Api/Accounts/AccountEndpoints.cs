using Game.Api.Auth;
using Game.Api.Http;
using Game.Contracts.Accounts;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace Game.Api.Accounts;

/// <summary>Register, log in, refresh, log out (ADR 010 P2). The first three are anonymous and limited per address.</summary>
internal static class AccountEndpoints
{
    /// <param name="open">Player routes that need no login.</param>
    /// <param name="player">Player routes behind <see cref="PlayerFilter"/>.</param>
    public static void MapAccountEndpoints(this RouteGroupBuilder open, RouteGroupBuilder player)
    {
        open.MapPost(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.Accounts), RegisterAsync).WithName("Register");
        open.MapPost(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.AuthLogin), LoginAsync).WithName("Login");
        open.MapPost(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.AuthRefresh), RefreshAsync).WithName("Refresh");
        player.MapPost(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.AuthLogout), LogoutAsync).WithName("Logout");
    }

    private static async Task<IResult> RegisterAsync(
        HttpContext http, AccountService accounts, RateLimits limits, IOptionsMonitor<AuthOptions> options, CancellationToken cancellationToken)
    {
        if (!options.CurrentValue.RegistrationOpen)
        {
            return ApiErrors.Result(StatusCodes.Status403Forbidden, ApiErrorCodes.RegistrationClosed, "New accounts are switched off.");
        }

        var (request, problem) = await JsonBody.ReadAsync<CredentialsRequest>(http.Request, cancellationToken);
        if (request is null)
        {
            return ApiErrors.Invalid(problem!);
        }

        if (CheckInvite(http, limits, options.CurrentValue, request.invite) is { } refused)
        {
            return refused;
        }

        if (!Names.IsValid(request.name))
        {
            return ApiErrors.Invalid(Names.Rule);
        }

        if (request.password is not { Length: >= AccountRules.PasswordMinLength and <= AccountRules.PasswordMaxLength })
        {
            return ApiErrors.Invalid(
                $"A password has {AccountRules.PasswordMinLength} to {AccountRules.PasswordMaxLength} characters.");
        }

        // After the checks, so that a typo does not use up a try. A try that makes no account does not count as one.
        var address = ClientAddress.KeyOf(http);
        if ((RateLimits.Peek(limits.Register, address, http) ?? RateLimits.Check(limits.RegisterTry, address, http)) is { } tooMany)
        {
            return tooMany;
        }

        IResult? full = null;
        var (outcome, answer) = await accounts.RegisterAsync(
            request.name, request.password, () => (full = RateLimits.Check(limits.Register, address, http)) is null, cancellationToken);
        return outcome == AccountOutcome.Ok
            ? TypedResults.Json(answer, statusCode: StatusCodes.Status201Created)
            : full ?? Error(outcome, http);
    }

    // Looked at before the code is compared, so that nobody can try codes for ever. Only wrong ones count: friends in one room
    // who have the code are held by the limits of new accounts alone.
    private static IResult? CheckInvite(HttpContext http, RateLimits limits, AuthOptions options, string? invite)
    {
        if (!options.InviteNeeded)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(invite))
        {
            return ApiErrors.Result(StatusCodes.Status403Forbidden, ApiErrorCodes.InviteNeeded, "A new account needs an invite code.");
        }

        var address = ClientAddress.KeyOf(http);
        if (RateLimits.Peek(limits.Invite, address, http) is { } tooMany)
        {
            return tooMany;
        }

        return options.IsInvite(invite)
            ? null
            : RateLimits.Check(limits.Invite, address, http)
              ?? ApiErrors.Result(StatusCodes.Status403Forbidden, ApiErrorCodes.InviteWrong, "This invite code is wrong.");
    }

    private static async Task<IResult> LoginAsync(
        HttpContext http, AccountService accounts, RateLimits limits, CancellationToken cancellationToken)
    {
        if (RateLimits.Check(limits.Login, ClientAddress.KeyOf(http), http) is { } tooMany)
        {
            return tooMany;
        }

        var (request, problem) = await JsonBody.ReadAsync<CredentialsRequest>(http.Request, cancellationToken);
        if (request is null)
        {
            return ApiErrors.Invalid(problem!);
        }

        // Cannot be an account: no need to look, and nothing the caller does not know.
        if (!Names.IsValid(request.name) || request.password is not { Length: > 0 and <= AccountRules.PasswordMaxLength })
        {
            return Error(AccountOutcome.WrongLogin, http);
        }

        // The address first: what is refused there does not count against the name.
        var name = Names.KeyOf(request.name);
        if ((RateLimits.Check(limits.LoginNameAndAddress, $"{name} {ClientAddress.KeyOf(http)}", http)
             ?? RateLimits.Check(limits.LoginName, name, http)) is { } tooManyForName)
        {
            return tooManyForName;
        }

        var (outcome, answer) = await accounts.LoginAsync(request.name, request.password, cancellationToken);
        return outcome == AccountOutcome.Ok ? TypedResults.Json(answer) : Error(outcome, http);
    }

    private static async Task<IResult> RefreshAsync(
        HttpContext http, AccountService accounts, RateLimits limits, CancellationToken cancellationToken)
    {
        if (RateLimits.Check(limits.Refresh, ClientAddress.KeyOf(http), http) is { } tooMany)
        {
            return tooMany;
        }

        var (request, problem) = await JsonBody.ReadAsync<RefreshRequest>(http.Request, cancellationToken);
        if (request is null)
        {
            return ApiErrors.Invalid(problem!);
        }

        var (outcome, answer) = await accounts.RefreshAsync(request.refreshToken, cancellationToken);
        return outcome == AccountOutcome.Ok ? TypedResults.Json(answer) : Error(outcome, http);
    }

    private static async Task<IResult> LogoutAsync(HttpContext http, AccountService accounts, CancellationToken cancellationToken)
    {
        await accounts.LogoutAsync(PlayerFilter.PlayerOf(http), cancellationToken);
        return TypedResults.NoContent();
    }

    private static JsonHttpResult<ApiErrorResponse> Error(AccountOutcome outcome, HttpContext http) => outcome switch
    {
        AccountOutcome.NameTaken => ApiErrors.Conflict(ApiErrorCodes.NameTaken, "This name is taken."),
        AccountOutcome.WrongLogin => ApiErrors.Result(
            StatusCodes.Status401Unauthorized, ApiErrorCodes.WrongLogin, "Wrong name or password."),
        AccountOutcome.Banned => ApiErrors.Banned(),
        AccountOutcome.Busy => ApiErrors.TooMany(http, TimeSpan.FromSeconds(5)),
        _ => ApiErrors.Result(StatusCodes.Status401Unauthorized, ApiErrorCodes.Unauthorized, "Log in again."),
    };
}
