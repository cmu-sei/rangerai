// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.Auth;

/// <summary>
/// GET /auth/login?returnUrl= — a browser navigation, not a call: off to Keycloak, or to the UI's sign-in form in Local
/// mode, then back to returnUrl signed in. Without a login configured, straight back.
/// </summary>
public class SignInEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/auth/login", async (string? returnUrl, HttpContext http, IOptions<LoginOptions> login) =>
            {
                var target = Login.LocalPath(returnUrl);
                if (login.Value.CurrentMode == AuthMode.Keycloak && !await Login.KeycloakReachable(http))
                    return Results.Json(new ApiError("KEYCLOAK_UNAVAILABLE", "Keycloak can't be reached to sign you in. Try again in a moment."),
                        statusCode: StatusCodes.Status503ServiceUnavailable);
                return login.Value.CurrentMode switch
                {
                    AuthMode.Keycloak => Results.Challenge(new AuthenticationProperties { RedirectUri = Login.InApp(http.Request, target) }, [OpenIdConnectDefaults.AuthenticationScheme]),
                    AuthMode.Local => Results.LocalRedirect(Login.InApp(http.Request, $"/login?returnUrl={Uri.EscapeDataString(target)}")),
                    _ => Results.LocalRedirect(Login.InApp(http.Request, target))
                };
            })
            .AllowAnonymous()
            .ExcludeFromDescription();
}
