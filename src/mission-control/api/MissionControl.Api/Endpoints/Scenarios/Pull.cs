// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.EntityFrameworkCore;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Scenarios;

/// <summary>
/// GET /scenarios/{id} — the pull API: the full scenario JSON (schema/exercise-document.v0.schema.json), with its
/// status (building, or ready once its last stage's gate passes), the version its last execution was made from, how
/// many executions it has had, where its Chronicle record stands, and open findings. Every consumer decides for itself
/// whether it accepts a draft. A decision's citations are given to the scenario's designers only, and the findings to
/// the designers and those who may execute the scenario (<see cref="Access.SeesFindings"/>). A Participant gets the
/// document as participants read it (<see cref="AudienceFilter"/>): no answer or draft for exercise control or the
/// designers, and its decisions and findings empty.
/// </summary>
public class PullEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}", async (int id, HttpContext http, ScenarioTypeCatalog scenarioTypes, BuilderDb db, IOptions<ChronicleOptions> chronicle,
                IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json, CancellationToken ct) =>
            {
                if (await ScenarioState.Load(db, scenarioTypes, id, ct) is not { } s)
                    return ScenarioState.Missing(id);
                var doc = ScenarioDocument.Build(s.ScenarioType, s.Scenario, s.Decisions, await db.Enclaves.FirstOrDefaultAsync(e => e.ScenarioId == id, ct),
                    await db.Runs.CountAsync(r => r.ScenarioId == id, ct), citations: Sources.CitationRules.MaySee(http));
                // A Participant gets what participants read, with no findings and no ledger: both quote every answer.
                doc = AudienceFilter.Pulled(doc, s.ScenarioType, Access.ReadsAs(http));
                // Said here only, not in what is written to Chronicle: whether the record holds the scenario as it stands.
                doc["chronicle"] = JsonSerializer.SerializeToNode(ChronicleStatus.Of(s.Scenario, chronicle.Value), json.Value.SerializerOptions);
                return Results.Ok(doc);
            })
            .Requires(Need.ReadScenario).WithTags(tag);
}
