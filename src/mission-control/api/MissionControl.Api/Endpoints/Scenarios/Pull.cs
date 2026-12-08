// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ScenarioBuilder.Api.Domain;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.Scenarios;

/// <summary>
/// GET /scenarios/{id} — the pull API: the full scenario JSON (schema/exercise-document.v0.schema.json), with its
/// status (building, or ready once released), its last release (marked incomplete when it stopped part-way), how many executions it has had, and open findings. Every consumer decides for itself whether it accepts a draft.
/// </summary>
public class PullEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}", async (int id, ScenarioTypeCatalog scenarioTypes, BuilderDb db, CancellationToken ct) =>
            {
                if (await ScenarioState.Load(db, scenarioTypes, id, ct) is not { } s)
                    return ScenarioState.Missing(id);
                var doc = ScenarioDocument.Build(s.ScenarioType, s.Scenario, s.Decisions, await db.Enclaves.FirstOrDefaultAsync(e => e.ScenarioId == id, ct),
                    await db.Runs.CountAsync(r => r.ScenarioId == id, ct));
                // Said here only, not in what is published: a release that stopped part-way, so executions wait.
                if (s.Scenario.ReleasePending && doc["release"] is JsonObject release)
                    release["incomplete"] = true;
                return Results.Ok(doc);
            })
            .Requires(Need.ReadScenario).WithTags(tag);
}
