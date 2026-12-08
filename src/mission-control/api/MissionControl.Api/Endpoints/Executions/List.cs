// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.Executions;

/// <summary>GET /scenarios/{id}/executions — the scenario's executions, newest first, removed ones included as their record. Nothing is asked of GraySpace or Chronicle.</summary>
public class ListEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}/executions", async (int id, BuilderDb db, ChronicleClient chronicle, CancellationToken ct) =>
            {
                if (await db.Scenarios.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) is not { } scenario)
                    return ScenarioState.Missing(id);
                var connected = await ExecutionRules.Connected(db, ct);
                var now = DateTime.UtcNow;
                var runs = await db.Runs.AsNoTracking().Where(r => r.ScenarioId == id).OrderByDescending(r => r.Id).ToListAsync(ct);
                return Results.Ok(runs.Select(r => ExecutionView.From(r, scenario, connected, chronicle, now)).ToList());
            })
            .Requires(Need.ReadScenario).ReadsExecution().WithTags(tag);
}
