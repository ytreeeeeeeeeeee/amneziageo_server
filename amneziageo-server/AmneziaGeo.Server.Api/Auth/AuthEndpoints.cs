using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Dal;

namespace AmneziaGeo.Server.Api.Auth;

/// <summary>
/// The routes an account signs in, refreshes and signs out through.
/// </summary>
public static class AuthEndpoints
{
    /// <summary>
    /// Maps the login routes.
    /// </summary>
    public static IEndpointRouteBuilder MapAuth(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/auth");

        group.MapPost("/login", LoginAsync);
        group.MapPost("/refresh", RefreshAsync);
        var temporary = new TemporaryLogin();
        group.MapPost("/logout", LogoutAsync).WithMetadata(temporary).RequireCaller();
        group.MapGet("/me", MeAsync).RequireCaller();
        group.MapPost("/password", PasswordAsync).WithMetadata(temporary).RequireScope(Scopes.ChangePassword);

        return routes;
    }

    private static async Task<IResult> LoginAsync(
        LoginRequest request,
        HttpContext http,
        LoginService login,
        AccountManager accounts,
        AuthOptions options,
        CancellationToken ct)
    {
        if (string.IsNullOrEmpty(request.User) || string.IsNullOrEmpty(request.Password))
        {
            return Refuse(StatusCodes.Status400BadRequest, "incomplete", "a login needs a name and a password");
        }

        var result = await login
            .PasswordAsync(request.User, request.Password, http.Address(), Agent(http), ct)
            .ConfigureAwait(false);

        return await AnswerAsync(result, accounts, options, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> RefreshAsync(
        RefreshRequest request,
        LoginService login,
        AccountManager accounts,
        AuthOptions options,
        CancellationToken ct)
    {
        if (string.IsNullOrEmpty(request.Refresh))
        {
            return Refuse(StatusCodes.Status400BadRequest, "incomplete", "a refresh needs a token");
        }

        var result = await login.RefreshAsync(request.Refresh, ct).ConfigureAwait(false);

        return await AnswerAsync(result, accounts, options, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> LogoutAsync(
        HttpContext http,
        LoginService login,
        AccountManager accounts,
        PasswordChangeTokens confirmations,
        CancellationToken ct)
    {
        var caller = http.Caller()!;
        if (caller.PasswordChangeId is { } changeId)
        {
            var view = await accounts.FindAsync(caller.Name, ct).ConfigureAwait(false);
            if (view is not null && view.Record.Id == caller.Id)
            {
                await confirmations.RevokeAsync(changeId, view.Record, ct).ConfigureAwait(false);
            }
        }

        if (caller.SessionId > 0)
        {
            await login.EndAsync(caller.SessionId, ct).ConfigureAwait(false);
        }

        return Results.NoContent();
    }

    private static async Task<IResult> MeAsync(HttpContext http, AccountManager accounts, CancellationToken ct)
    {
        var caller = http.Caller()!;
        if (caller.Scheme == AuthScheme.ApiToken)
        {
            return Results.Ok(AuthAnswers.Token(caller));
        }

        var view = await accounts.FindAsync(caller.Name, ct).ConfigureAwait(false);
        if (view is null || !view.Record.IsEnabled)
        {
            return Refuse(StatusCodes.Status401Unauthorized, "unauthorized", "the account is gone or switched off");
        }

        return Results.Ok(AuthAnswers.Account(view, caller.Scheme, caller.Scopes));
    }

    private static async Task<IResult> PasswordAsync(
        PasswordRequest request,
        HttpContext http,
        LoginService login,
        AccountManager accounts,
        PasswordChangeTokens confirmations,
        AuthOptions options,
        CancellationToken ct)
    {
        var caller = http.Caller()!;
        var changeId = caller.PasswordChangeId;
        if (string.IsNullOrEmpty(request.Next) || (changeId is null && string.IsNullOrEmpty(request.Current)))
        {
            return Refuse(StatusCodes.Status400BadRequest, "incomplete", "the password change is incomplete");
        }

        var view = await accounts.FindAsync(caller.Name, ct).ConfigureAwait(false);
        if (view is null || !view.Record.IsEnabled || view.Record.Id != caller.Id)
        {
            return Refuse(StatusCodes.Status401Unauthorized, "unauthorized", "the account is gone or switched off");
        }

        if (view.Record.MustChangePassword != (changeId is not null)
            || (changeId is not null && !await confirmations.IsPendingAsync(changeId, view.Record, ct).ConfigureAwait(false)))
        {
            return Refuse(StatusCodes.Status401Unauthorized, "session-ended", "sign in again to change the password");
        }

        var changed = changeId is null
            ? await accounts.ChangePasswordAsync(caller.Id, request.Current!, request.Next, ct).ConfigureAwait(false)
            : await accounts.ReplaceTemporaryPasswordAsync(view.Record, changeId, request.Next).ConfigureAwait(false);
        if (!changed.IsOk)
        {
            return changed.Outcome switch
            {
                AccountOutcome.Weak => Refuse(StatusCodes.Status400BadRequest, "weak", changed.Message),
                AccountOutcome.PasswordReused => Refuse(StatusCodes.Status400BadRequest, "password-reused", changed.Message),
                _ when changeId is not null => Refuse(StatusCodes.Status401Unauthorized, "session-ended", "sign in again to change the password"),
                _ => Refuse(StatusCodes.Status401Unauthorized, "wrong-password", "the current password does not hold"),
            };
        }

        if (caller.SessionId > 0)
        {
            await login.EndAsync(caller.SessionId, ct).ConfigureAwait(false);
        }

        var address = http.Address();
        var agent = Agent(http);
        var result = await login
            .PasswordAsync(caller.Name, request.Next, address, agent, ct)
            .ConfigureAwait(false);

        return await AnswerAsync(result, accounts, options, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> AnswerAsync(
        LoginResult result,
        AccountManager accounts,
        AuthOptions options,
        CancellationToken ct)
    {
        if (!result.IsOk || result.Principal is null)
        {
            return Explain(result.Outcome);
        }

        var view = await accounts.FindAsync(result.Principal.Name, ct).ConfigureAwait(false);

        return view is null
            ? Refuse(StatusCodes.Status401Unauthorized, "unauthorized", "the account is gone")
            : Results.Ok(AuthAnswers.Session(result, view, options));
    }

    private static IResult Explain(LoginOutcome outcome) => outcome switch
    {
        LoginOutcome.Locked => Refuse(StatusCodes.Status423Locked, "locked", "too many wrong passwords, the account is locked for a while"),
        LoginOutcome.Disabled => Refuse(StatusCodes.Status403Forbidden, "disabled", "the account is switched off"),
        LoginOutcome.NoPassword => Refuse(StatusCodes.Status401Unauthorized, "no-password", "the account carries no password"),
        LoginOutcome.RefreshExpired => Refuse(StatusCodes.Status401Unauthorized, "refresh-expired", "the refresh token ran out"),
        LoginOutcome.RefreshReplayed => Refuse(StatusCodes.Status401Unauthorized, "refresh-replayed", "the refresh token was already spent, the session is closed"),
        LoginOutcome.SessionEnded => Refuse(StatusCodes.Status401Unauthorized, "session-ended", "the session is closed"),
        LoginOutcome.RefreshUnknown => Refuse(StatusCodes.Status401Unauthorized, "refresh-unknown", "the refresh token is not one of ours"),
        _ => Refuse(StatusCodes.Status401Unauthorized, "wrong-credentials", "the name or the password does not hold"),
    };

    private static IResult Refuse(int status, string error, string message) =>
        Results.Json(new Failure(error, message), statusCode: status);

    private static string? Agent(HttpContext http) =>
        http.Request.Headers.UserAgent.ToString() is { Length: > 0 } agent ? agent : null;
}
