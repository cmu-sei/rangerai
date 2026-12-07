// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using ScenarioBuilder.Api.Domain;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.Chronicle;

public record ChroniclePartCounts(int World, int Intent);

/// <summary>What the Finish page shows after a publish. <see cref="ReleasedVersion"/> is the scenario's released version after it, if it has one.</summary>
public record ChroniclePublished(string ChronicleId, int Entries, ChroniclePartCounts Parts, int Subscribers, string Url)
{
    public int? ReleasedVersion { get; init; }
}

/// <summary>
/// POST /scenarios/{id}/chronicle — publishes the scenario's World and Intent to its Chronicle (id: the scenario's
/// slug). The first publish creates it; each one after publishes only what changed. The owner or an admin, never the agent.
/// Executions copy the scenario's record as it stands when they are made, so a publish that changes the record of a
/// released scenario is a release too: it records the next version, as Release does, and the version an execution
/// says it runs is the one its record holds.
/// </summary>
public class PublishEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/scenarios/{id:int}/chronicle", async (int id, HttpContext http, ScenarioTypeCatalog scenarioTypes, BuilderDb db,
                ChroniclePublisher publisher, CancellationToken ct) =>
            {
                var state = await ScenarioState.Load(db, scenarioTypes, id, ct);
                if (state is null)
                    return ScenarioState.Missing(id);
                var caller = Caller.From(http);
                if (caller.IsAgent)
                    return ErrorResults.Forbidden("AGENT_CANNOT_PUBLISH", "Only a person publishes the scenario to its Chronicle, on the Finish page.");

                var doc = ScenarioDocument.Build(state.ScenarioType, state.Scenario, state.Decisions, await db.Enclaves.FirstOrDefaultAsync(e => e.ScenarioId == id, ct));
                try
                {
                    var scenario = state.Scenario;
                    var result = await publisher.Publish(doc, scenario.Slug, scenario.Owner, scenario.Created, scenario.Updated,
                        await Memberships.Of(db, id, ct), ct);
                    if (scenario.ReleasedVersion is { } released && result.Published > 0)
                    {
                        scenario.ReleasedVersion = released + 1;
                        scenario.Released = DateTime.UtcNow;
                        scenario.ReleasedBy = caller.User;
                        await db.SaveChangesAsync(ct);
                    }
                    return Results.Ok(new ChroniclePublished(result.ChronicleId, result.Entries, new ChroniclePartCounts(result.World, result.Intent), result.Subscribers, result.Url)
                    {
                        ReleasedVersion = scenario.ReleasedVersion
                    });
                }
                catch (ChronicleException e)
                {
                    return Results.Json(new ApiError("CHRONICLE_FAILED", e.Message), statusCode: e.Status);
                }
            })
            .Requires(Need.OwnScenario).WithTags(tag);
}
