// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using ScenarioBuilder.Api.Endpoints.GraySpace;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.Runs;

/// <summary>GET /scenarios/{id}/runs — the scenario's runs, newest first, removed ones included as their record. Nothing is asked of GraySpace.</summary>
public class ListEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}/runs", async (int id, BuilderDb db, CancellationToken ct) =>
            {
                if (await db.Scenarios.FindAsync([id], ct) is null)
                    return ScenarioState.Missing(id);
                var connected = await RunRules.Connected(db, ct);
                var runs = await db.Runs.AsNoTracking().Where(r => r.ScenarioId == id).OrderByDescending(r => r.Id).ToListAsync(ct);
                return Results.Ok(runs.Select(r => RunView.From(r, connected)).ToList());
            })
            .AddEndpointFilter<GraySpaceFilter>().Requires(Need.ReadScenario).WithTags(tag);
}
