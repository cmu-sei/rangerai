// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Sources;

/// <summary>
/// GET /scenarios/{id}/sources — the context given for a scenario, in the order it was added, without its text. For the
/// scenario's designers (<see cref="CitationRules.MaySee"/>).
/// </summary>
public class ListEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}/sources", async (int id, HttpContext http, BuilderDb db, CancellationToken ct) =>
                await db.Scenarios.FindAsync([id], ct) is null
                    ? ScenarioState.Missing(id)
                    : !CitationRules.MaySee(http) ? CitationRules.NotADesigner()
                    : Results.Ok((await db.Sources.Where(s => s.ScenarioId == id).OrderBy(s => s.Id).ToListAsync(ct)).Select(SourceView.From)))
            .Requires(Need.ReadScenario).WithTags(tag);
}
