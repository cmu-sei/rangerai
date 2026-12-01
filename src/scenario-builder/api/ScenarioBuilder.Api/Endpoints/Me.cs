// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.Extensions.Options;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints;

/// <summary>
/// Admin: the caller may use Admin (the Administer permission, kept for older UIs). SignedIn: through a sign-in (Local or
/// Keycloak), so the UI offers Sign out. Mode: None, Local or Keycloak, so the UI knows which sign-in to show. Roles: the
/// caller's Crucible roles (every caller is an Administrator in None mode). Permissions: what they may do app-wide; what
/// they may do on a scenario comes with it, as yourRole.
/// </summary>
public record MeView(string User, bool Admin, bool SignedIn, string Mode, IReadOnlyList<string> Roles, IReadOnlyList<string> Permissions);

/// <summary>GET /me — who is calling, whether they're an admin and signed in, so the UI knows whether to offer Admin and Sign out.</summary>
public class MeEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/me", (HttpContext http, IOptions<LoginOptions> login) =>
            {
                var caller = Caller.From(http);
                var mode = login.Value.CurrentMode;
                return new MeView(caller.User, caller.IsAdmin, login.Value.Active, mode.ToString(), caller.Roles, Permissions.Of(caller, mode));
            })
            .Requires(Need.SignedIn).WithTags("Me");
}
