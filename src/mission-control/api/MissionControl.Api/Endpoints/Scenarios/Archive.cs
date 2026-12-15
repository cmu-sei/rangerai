// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Scenarios;

public record PutArchive(bool Archived);

/// <summary>PUT /scenarios/{id}/archive — the owner hides a scenario from the list, or brings it back. Nothing else changes.</summary>
public class ArchiveEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPut("/scenarios/{id:int}/archive", async (int id, PutArchive body, HttpContext http, BuilderDb db, ScenarioTypeCatalog scenarioTypes,
                Microsoft.Extensions.Options.IOptions<ChronicleOptions> chronicle, CancellationToken ct) =>
            {
                if (await db.Scenarios.FindAsync([id], ct) is not { } scenario)
                    return ScenarioState.Missing(id);
                var caller = Caller.From(http);
                if (caller.IsAgent)
                    return ErrorResults.Forbidden("AGENT_CANNOT_DECIDE", "Only the owner archives a scenario.");
                scenario.Archived = body.Archived;
                await db.SaveChangesAsync(ct);
                return Results.Ok(await ScenarioSummary.Of(db, scenarioTypes, chronicle.Value, scenario, ct));
            })
            .Requires(Need.OwnScenario).WithTags(tag);
}
