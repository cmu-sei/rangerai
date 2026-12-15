// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Scenarios;

public record PutName(string? Name);

/// <summary>PUT /scenarios/{id}/name — the owner renames a scenario. Its slug stays, so exports and consumers keep finding it.</summary>
public class RenameEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPut("/scenarios/{id:int}/name", async (int id, PutName body, HttpContext http, BuilderDb db, ScenarioTypeCatalog scenarioTypes,
                Microsoft.Extensions.Options.IOptions<ChronicleOptions> chronicle, CancellationToken ct) =>
            {
                if (await db.Scenarios.FindAsync([id], ct) is not { } scenario)
                    return ScenarioState.Missing(id);
                var caller = Caller.From(http);
                if (caller.IsAgent)
                    return ErrorResults.Forbidden("AGENT_CANNOT_DECIDE", "Only the owner renames a scenario.");
                var name = body.Name?.Trim();
                if (string.IsNullOrEmpty(name))
                    return ErrorResults.BadRequest("NAME_REQUIRED", "Give the scenario a name.");
                scenario.Name = name;
                scenario.Updated = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                return Results.Ok(await ScenarioSummary.Of(db, scenarioTypes, chronicle.Value, scenario, ct));
            })
            .Requires(Need.OwnScenario).SyncsChronicle().WithTags(tag);
}
