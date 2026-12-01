// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.Auth;

/// <summary>POST /auth/logout — a form post from the top bar: ends the session here (and at Keycloak), then back to the scenario list.</summary>
public class SignOutEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/auth/logout", async (HttpContext http, IOptions<LoginOptions> login) =>
            {
                if (login.Value.CurrentMode == AuthMode.Keycloak)
                    return Results.SignOut(new AuthenticationProperties { RedirectUri = Login.InApp(http.Request, "/") },
                        [CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme]);
                if (login.Value.CurrentMode == AuthMode.Local)
                    await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return Results.LocalRedirect(Login.InApp(http.Request, "/"));
            })
            .Requires(Need.SignedIn).ExcludeFromDescription();
}
