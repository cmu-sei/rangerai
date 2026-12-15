// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Scenarios;

/// <summary>
/// GET /scenarios/{id}/progress — the open stage, its open questions in order, the gate, every answer so far, and the
/// sources. An answer's citations are given to the scenario's designers only.
/// </summary>
public class ProgressEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}/progress", async (int id, HttpContext http, ScenarioTypeCatalog scenarioTypes, BuilderDb db, CancellationToken ct) =>
            {
                if (await ScenarioState.Load(db, scenarioTypes, id, ct) is not { } state)
                    return ScenarioState.Missing(id);
                // The agent reads the names from here: each as names are kept now, whenever it was stored.
                var sources = (await db.Sources.Where(s => s.ScenarioId == id).OrderBy(s => s.Id)
                    .Select(s => new SourceSummary(s.Id, s.Name, s.Kind, s.Text.Length)).ToListAsync(ct))
                    .Select(s => s with { Name = SourceText.CleanName(s.Name) }).ToList();
                var progress = state.Progress() with { Sources = sources, YourRole = Access.RoleOn(http)?.ToString() };
                // Citations are for the scenario's designers: a quote is a source's own text.
                return Results.Ok(Sources.CitationRules.MaySee(http) ? progress
                    : progress with { Answered = progress.Answered.Select(a => a with { Citations = null }).ToList() });
            })
            .Requires(Need.ReadScenario).WithTags(tag);
}
