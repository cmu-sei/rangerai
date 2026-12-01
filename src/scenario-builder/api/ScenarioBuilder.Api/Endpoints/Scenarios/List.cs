// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.Scenarios;

/// <summary>
/// GET /scenarios — the caller's scenarios (every scenario for an Administrator or Range Operator), most recently changed
/// first, each with the caller's membership.
/// </summary>
public class ListEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios", async (HttpContext http, BuilderDb db, CancellationToken ct) =>
            {
                var caller = Caller.From(http);
                var roles = await Memberships.RolesOf(db, caller.User, ct);
                var scenarios = caller.SeesAll
                    ? await db.Scenarios.ToListAsync(ct)
                    : await db.Scenarios.Where(s => roles.Keys.Contains(s.Id)).ToListAsync(ct);
                return scenarios.OrderByDescending(s => s.Updated)
                    .Select(s => ScenarioSummary.From(s, roles.TryGetValue(s.Id, out var role) ? role : null));
            })
            .Requires(Need.SignedIn).WithTags(tag);
}
