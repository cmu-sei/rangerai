// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Sources;

/// <summary>
/// DELETE /scenarios/{id}/sources/{sourceId} — the source is gone; answers already drawn from it stay, and their
/// citations of it stay too, marked removed (the CITATION_SOURCE_REMOVED check then names them).
/// </summary>
public class RemoveEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapDelete("/scenarios/{id:int}/sources/{sourceId:int}", async (int id, int sourceId, HttpContext http, BuilderDb db, CancellationToken ct) =>
            {
                if (SourceRules.AgentRefused(Caller.From(http)) is { } refused)
                    return refused;
                var source = await db.Sources.FirstOrDefaultAsync(s => s.Id == sourceId && s.ScenarioId == id, ct);
                if (source is null)
                    return ErrorResults.NotFound("SOURCE_UNKNOWN", $"Scenario {id} has no source {sourceId}.");
                // What cited it keeps its citation, marked removed; the checks then name those answers.
                foreach (var decision in await db.Decisions.Where(d => d.ScenarioId == id && d.Citations != null).ToListAsync(ct))
                    decision.Citations = Citations.MarkRemoved(decision.Citations, sourceId);
                foreach (var proposal in await db.Proposals.Where(p => p.ScenarioId == id && p.Citations != null).ToListAsync(ct))
                    proposal.Citations = Citations.MarkRemoved(proposal.Citations, sourceId);
                db.Sources.Remove(source);
                await db.SaveChangesAsync(ct);
                return Results.NoContent();
            })
            .Requires(Need.EditScenario).WithTags(tag);
}
