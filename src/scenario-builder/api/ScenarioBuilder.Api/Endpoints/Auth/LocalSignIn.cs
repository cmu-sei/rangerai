// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Options;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.Auth;

/// <summary>Local mode's sign-in form.</summary>
public record SignInBody(string? Username, string? Password);

/// <summary>
/// POST /auth/login — Local mode's sign-in: a username and password for the same session cookie Keycloak mode gives. Every
/// refusal reads the same, so it doesn't say whether the username exists.
/// </summary>
public class LocalSignInEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/auth/login", async (SignInBody body, HttpContext http, IOptions<LoginOptions> login, LocalUsers users) =>
            {
                if (login.Value.CurrentMode != AuthMode.Local)
                    return NotLocal();
                var user = users.SignIn(body.Username ?? "", body.Password ?? "");
                if (user is null)
                    return ErrorResults.Unauthorized("SIGN_IN_FAILED",
                        "That username and password didn't sign in. Check them and try again; after too many tries, wait a while first.");
                await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, Login.LocalPrincipal(user, login.Value));
                return Results.NoContent();
            })
            .AllowAnonymous()
            .ExcludeFromDescription();

    public static IResult NotLocal() =>
        ErrorResults.NotFound("NOT_LOCAL", "Signing in with a password is for Local mode (Authorization:Mode).");
}

/// <summary>A Local mode user changing their own password.</summary>
public record PasswordBody(string? CurrentPassword, string? NewPassword);

/// <summary>POST /auth/password — a Local mode user changes their own password.</summary>
public class ChangePasswordEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/auth/password", async (PasswordBody body, HttpContext http, IOptions<LoginOptions> login, LocalUsers users) =>
            {
                if (login.Value.CurrentMode != AuthMode.Local)
                    return LocalSignInEndpoint.NotLocal();
                if (!Login.IsLocalSession(http.User) || login.Value.UserOf(http.User) is not { } user)
                    return ErrorResults.Forbidden("NOT_A_LOCAL_USER", "Only a user signed in with a password can change it.");
                var result = users.ChangePassword(user, body.CurrentPassword ?? "", body.NewPassword ?? "");
                // The new stamp ends every other session; this one is signed in again with it.
                if (result == PasswordChange.Changed && users.Find(user) is { } changed)
                    await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, Login.LocalPrincipal(changed, login.Value));
                return result switch
                {
                    PasswordChange.Changed => Results.NoContent(),
                    PasswordChange.TooShort => ErrorResults.BadRequest("PASSWORD_TOO_SHORT",
                        $"A password needs at least {login.Value.Local.MinPasswordLength} characters."),
                    _ => ErrorResults.BadRequest("WRONG_PASSWORD", "The current password isn't right.")
                };
            })
            .Requires(Need.SignedIn).ExcludeFromDescription();
}
