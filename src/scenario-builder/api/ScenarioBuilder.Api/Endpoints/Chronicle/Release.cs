// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using ScenarioBuilder.Api.Domain;
using ScenarioBuilder.Api.Endpoints.Enclaves;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.Chronicle;

/// <summary>What a release did: the publish, and the version and time now recorded on the scenario.</summary>
public record ScenarioReleased(string ChronicleId, int Entries, ChroniclePartCounts Parts, int Subscribers, string Url, int Version, DateTime Released,
    string ReleasedBy, string Status);

/// <summary>
/// POST /scenarios/{id}/release — makes the scenario ready to execute: publishes its World and Intent to its Chronicle
/// (as the Finish page's publish does), then records the next version number (1, 2…) and the time on the scenario.
/// Editing afterwards leaves that version in place until the next release; executions are made from the record as
/// released, with the enclave as it stood then for their network. A Chronicle that fails part-way leaves the old version
/// number but marks the release unfinished, so nothing executes the half-written record until a release succeeds.
/// Releases and the executions made from them take turns. The owner or an admin, never the agent.
/// </summary>
public class ReleaseEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/scenarios/{id:int}/release", async (int id, HttpContext http, ScenarioTypeCatalog scenarioTypes, BuilderDb db,
                ChroniclePublisher publisher, KeyedLocks locks, CancellationToken ct) =>
            {
                using var turn = await locks.Hold(KeyedLocks.Scenario(id), ct);
                var state = await ScenarioState.Load(db, scenarioTypes, id, ct);
                if (state is null)
                    return ScenarioState.Missing(id);
                var caller = Caller.From(http);
                if (caller.IsAgent)
                    return ErrorResults.Forbidden("AGENT_CANNOT_RELEASE", "Only a person releases the scenario to execute.");

                var scenario = state.Scenario;
                // The request's filters read it before its turn came: read it again, as whoever went first left it.
                await db.Entry(scenario).ReloadAsync(ct);
                var enclave = await db.Enclaves.FirstOrDefaultAsync(e => e.ScenarioId == id, ct);
                var doc = ScenarioDocument.Build(state.ScenarioType, scenario, state.Decisions, enclave);
                scenario.ReleasePending = true;
                await db.SaveChangesAsync(ct);
                PublishResult result;
                try
                {
                    result = await publisher.Publish(doc, scenario.Slug, scenario.Owner, scenario.Created, scenario.Updated, await Memberships.Of(db, id, ct), ct);
                }
                catch (ChronicleException e)
                {
                    return Results.Json(new ApiError("CHRONICLE_FAILED", e.Message), statusCode: e.Status);
                }
                var now = DateTime.UtcNow;
                scenario.ReleasedVersion = (scenario.ReleasedVersion ?? 0) + 1;
                scenario.Released = now;
                scenario.ReleasedBy = caller.User;
                scenario.ReleasePending = false;
                scenario.ReleasedEnclave = state.ScenarioType.Topology ? (enclave ?? await EnclaveRules.Find(db, id, ct))?.Spec : null;
                // Released after its last change: the release is up to date. Updated isn't moved, so the list's order stays.
                await db.SaveChangesAsync(ct);
                return Results.Ok(new ScenarioReleased(result.ChronicleId, result.Entries, new ChroniclePartCounts(result.World, result.Intent), result.Subscribers,
                    result.Url, scenario.ReleasedVersion.Value, now, caller.User, ScenarioDocument.Status(scenario)));
            })
            .Requires(Need.OwnScenario).WithTags(tag);
}
