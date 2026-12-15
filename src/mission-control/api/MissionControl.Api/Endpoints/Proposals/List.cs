// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Proposals;

/// <summary>GET /scenarios/{id}/proposals[?status=pending] — the scenario's proposals, oldest first.</summary>
public class ListEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}/proposals", async (int id, string? status, HttpContext http, BuilderDb db, CancellationToken ct) =>
        {
            if (!await db.Scenarios.AnyAsync(s => s.Id == id, ct))
                return ScenarioState.Missing(id);
            ProposalStatus? wanted = null;
            if (!string.IsNullOrEmpty(status))
            {
                if (!Enum.TryParse<ProposalStatus>(status, ignoreCase: true, out var parsed))
                    return ErrorResults.BadRequest("STATUS_UNKNOWN", "Status is one of: pending, applied, discarded.");
                wanted = parsed;
            }
            var proposals = await db.Proposals
                .Where(p => p.ScenarioId == id && (wanted == null || p.Status == wanted))
                .OrderBy(p => p.Id)
                .ToListAsync(ct);
            // Citations are for the scenario's designers, as an answer's are.
            var citations = Sources.CitationRules.MaySee(http);
            return Results.Ok(proposals.Select(ProposalView.From).Select(p => citations ? p : p with { Citations = null }));
        }).Requires(Need.ReadScenario).WithTags(tag);
}
