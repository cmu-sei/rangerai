// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json;
using Chronicle.Api.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Chronicle.Api.Controllers.Api;

/// <summary>
/// Who is signed in: the user's name, whether there's a sign-in (so the UI offers Sign out), the mode (None, Local or
/// Keycloak, so the UI knows which sign-in to show), the caller's Crucible roles, and what they may do (empty for now).
/// </summary>
public sealed record MeView(string? User, bool SignedIn, string Mode, IReadOnlyList<string> Roles, IReadOnlyList<string> Permissions);

/// <summary>Local mode's sign-in form.</summary>
public sealed record SignInBody(string? Username = null, string? Password = null);

/// <summary>A Local mode user changing their own password.</summary>
public sealed record PasswordBody(string? CurrentPassword = null, string? NewPassword = null);

/// <summary>Signing in and out, with Keycloak or Local mode's own users, and who is signed in.</summary>
[Route("api")]
[ApiExplorerSettings(IgnoreApi = true)]
public sealed class AuthController(IOptions<LoginOptions> login, LocalUsers users, Access access) : ApiControllerBase
{
    private AuthMode Mode => login.Value.CurrentMode;

    /// <summary>Plain web JSON, so that empty roles and permissions are still there (Chronicle's own JSON leaves empty lists out).</summary>
    private static readonly JsonSerializerOptions MeJson = new(JsonSerializerDefaults.Web);

    /// <summary>GET /api/me — who is signed in. Without a login configured, nobody, and that's fine.</summary>
    [HttpGet("me")]
    [Requires(Need.SignedIn)]
    public JsonResult Me()
    {
        var caller = Caller;
        // In None mode there's no user to name (null, as before), but the caller is an Administrator.
        return new(new MeView(login.Value.UserOf(User), login.Value.Active, Mode.ToString(), caller.Roles, access.PermissionsOf(caller)), MeJson);
    }

    /// <summary>
    /// GET /api/auth/login?returnUrl= — a browser navigation, not a call: off to Keycloak, or to the UI's sign-in form in
    /// Local mode, then back to returnUrl signed in. Without a login configured, straight back.
    /// </summary>
    [HttpGet("auth/login")]
    [AllowAnonymous]
    public async Task<IActionResult> SignIn(string? returnUrl)
    {
        var target = Login.LocalPath(returnUrl);
        if (Mode == AuthMode.Keycloak && !await Login.KeycloakReachable(HttpContext))
            return Problem(StatusCodes.Status503ServiceUnavailable, "KEYCLOAK_UNAVAILABLE",
                "Keycloak can't be reached to sign you in. Try again in a moment.");
        return Mode switch
        {
            AuthMode.Keycloak => Challenge(new AuthenticationProperties { RedirectUri = Login.InApp(Request, target) }, OpenIdConnectDefaults.AuthenticationScheme),
            AuthMode.Local => LocalRedirect(Login.InApp(Request, $"/login?returnUrl={Uri.EscapeDataString(target)}")),
            _ => LocalRedirect(Login.InApp(Request, target))
        };
    }

    /// <summary>
    /// POST /api/auth/login — Local mode's sign-in: a username and password for the same session cookie Keycloak mode
    /// gives. Every refusal reads the same, so it doesn't say whether the username exists.
    /// </summary>
    [HttpPost("auth/login")]
    [AllowAnonymous]
    public async Task<IActionResult> LocalSignIn([FromBody] SignInBody body)
    {
        if (Mode != AuthMode.Local)
            return NotLocal();
        var user = users.SignIn(body.Username ?? "", body.Password ?? "");
        if (user is null)
            return Problem(StatusCodes.Status401Unauthorized, "SIGN_IN_FAILED",
                "That username and password didn't sign in. Check them and try again; after too many tries, wait a while first.");
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, Login.LocalPrincipal(user, login.Value));
        return NoContent();
    }

    /// <summary>POST /api/auth/password — a Local mode user changes their own password.</summary>
    [HttpPost("auth/password")]
    [Requires(Need.SignedIn)]
    public async Task<IActionResult> ChangePassword([FromBody] PasswordBody body)
    {
        if (Mode != AuthMode.Local)
            return NotLocal();
        if (!Login.IsLocalSession(User) || login.Value.UserOf(User) is not { } user)
            return Problem(StatusCodes.Status403Forbidden, "NOT_A_LOCAL_USER", "Only a user signed in with a password can change it.");
        var result = users.ChangePassword(user, body.CurrentPassword ?? "", body.NewPassword ?? "");
        // The new stamp ends every other session; this one is signed in again with it.
        if (result == PasswordChange.Changed && users.Find(user) is { } changed)
            await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, Login.LocalPrincipal(changed, login.Value));
        return result switch
        {
            PasswordChange.Changed => NoContent(),
            PasswordChange.TooShort => Problem(StatusCodes.Status400BadRequest, "PASSWORD_TOO_SHORT",
                $"A password needs at least {login.Value.Local.MinPasswordLength} characters."),
            _ => Problem(StatusCodes.Status400BadRequest, "WRONG_PASSWORD", "The current password isn't right.")
        };
    }

    /// <summary>POST /api/auth/logout — a form post from the top bar: ends the session here (and at Keycloak), then back to the list.</summary>
    [HttpPost("auth/logout")]
    [Requires(Need.SignedIn)]
    public async Task<IActionResult> Logout()
    {
        if (Mode == AuthMode.Keycloak)
            return SignOut(new AuthenticationProperties { RedirectUri = Login.InApp(Request, "/") },
                CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme);
        if (Mode == AuthMode.Local)
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return LocalRedirect(Login.InApp(Request, "/"));
    }

    private ObjectResult NotLocal() =>
        Problem(StatusCodes.Status404NotFound, "NOT_LOCAL", "Signing in with a password is for Local mode (Authorization:Mode).");
}
