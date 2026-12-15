// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Scenarios;

/// <summary>
/// GET /scenarios — the caller's scenarios (every scenario for an Administrator or Range Operator), most recently changed
/// first, each with the caller's membership, its status (building or ready), its version and its executions' count.
/// </summary>
public class ListEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios", async (HttpContext http, BuilderDb db, ScenarioTypeCatalog scenarioTypes,
                Microsoft.Extensions.Options.IOptions<ChronicleOptions> chronicle, CancellationToken ct) =>
            {
                var caller = Caller.From(http);
                var roles = await Memberships.RolesOf(db, caller.User, ct);
                var scenarios = caller.SeesAll
                    ? await db.Scenarios.ToListAsync(ct)
                    : await db.Scenarios.Where(s => roles.Keys.Contains(s.Id)).ToListAsync(ct);
                var executions = await db.Runs.AsNoTracking().GroupBy(r => r.ScenarioId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
                // Each one's answers, for its status.
                var ids = scenarios.Select(s => s.Id).ToList();
                var decisions = (await db.Decisions.AsNoTracking().Where(d => ids.Contains(d.ScenarioId)).ToListAsync(ct)).ToLookup(d => d.ScenarioId);
                // And its enclave, where its scenario type has a network: a check may compare the answers with it.
                var networked = scenarios.Where(s => scenarioTypes.Find(s.ScenarioTypeId, s.ScenarioTypeVersion) is { Topology: true }).Select(s => s.Id).ToList();
                var enclaves = await db.Enclaves.AsNoTracking().Where(e => networked.Contains(e.ScenarioId)).ToDictionaryAsync(e => e.ScenarioId, ct);
                return scenarios.OrderByDescending(s => s.Updated)
                    .Select(s => ScenarioSummary.From(s, ScenarioSummary.StatusOf(scenarioTypes, s, decisions[s.Id].ToList(), enclaves.GetValueOrDefault(s.Id)), chronicle.Value,
                        roles.TryGetValue(s.Id, out var role) ? role : null, executions.GetValueOrDefault(s.Id)));
            })
            .Requires(Need.SignedIn).WithTags(tag);
}
