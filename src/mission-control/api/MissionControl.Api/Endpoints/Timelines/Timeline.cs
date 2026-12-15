// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using MissionControl.Api.Domain;
using MissionControl.Api.Endpoints.Executions;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Timelines;

/// <summary>
/// A scenario's timeline: its events as answered, grouped by phase, each with the planned event it is in the record
/// (<see cref="TimelineEventView.PlannedEventId"/>), whether the record has it yet, and its assignments there.
/// <see cref="Published"/> says whether the scenario has a record; <see cref="Unavailable"/> why the assignments are
/// missing when Chronicle didn't answer.
/// </summary>
public record ScenarioTimeline(int ScenarioId, string ChronicleId, bool Published, string? Unavailable, IReadOnlyList<PhaseView> Phases, TimelineCounts Counts);

/// <summary>
/// GET /scenarios/{id}/timeline — the scenario's timeline: its events with who carries each out, read from the scenario's
/// Chronicle record. Each caller sees what their audience may (see the execution timeline).
/// </summary>
public class ScenarioTimelineEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}/timeline", async (int id, HttpContext http, ScenarioTypeCatalog scenarioTypes, BuilderDb db, ChronicleClient chronicle,
                CancellationToken ct) =>
            {
                if (await ScenarioState.Load(db, scenarioTypes, id, ct) is not { } state)
                    return ScenarioState.Missing(id);
                var slug = state.Scenario.Slug;
                System.Text.Json.Nodes.JsonObject? record = null;
                string? unavailable = null;
                try
                {
                    record = await chronicle.Get(slug, ct);
                }
                catch (ChronicleException e)
                {
                    unavailable = e.Message;
                }
                var (phases, counts) = Timeline.ForScenario(state.ScenarioType, state.Decisions, record, ExecutionRules.Audience(http));
                return Results.Ok(new ScenarioTimeline(id, slug, record is not null, unavailable, phases, counts));
            })
            .Requires(Need.ReadScenario).ReadsExecution().WithTags(tag);
}

/// <summary>
/// POST /scenarios/{id}/timeline/{plannedEventId}/excon — gives the event to exercise control in the scenario's record:
/// an assignment as-excon-{event}, by excon, confirmed, which each execution made after it copies. Body: an optional how.
/// The record is brought up to date first when it is behind, so an event just added can be given at once. 200, with the
/// assignment; 404 EVENT_UNKNOWN when the timeline has no such event.
/// </summary>
public class GiveToExconEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/scenarios/{id:int}/timeline/{plannedEventId}/excon", async (int id, string plannedEventId, GiveToExcon? body, HttpContext http, BuilderDb db,
                TimelineActions actions, ScenarioRecord record, KeyedLocks locks, CancellationToken ct) =>
            {
                using var turn = await locks.Hold(KeyedLocks.Scenario(id), ct);
                if (await db.Scenarios.FindAsync([id], ct) is not { } scenario)
                    return ScenarioState.Missing(id);
                await db.Entry(scenario).ReloadAsync(ct);
                if (scenario.ChroniclePending || scenario.ChronicleSynced is null)
                    await record.Write(id, ct);
                return Results.Ok(await actions.GiveToExcon(scenario.Slug, plannedEventId, body?.How, ExecutionEvents.ActorOf(http), ExecutionRules.Audience(http), ct));
            })
            .Requires(Need.EditScenario).ChangesExecution().WithTags(tag);
}

/// <summary>
/// POST /scenarios/{id}/assignments/{assignmentId}/confirm — confirms an app's proposed assignment in the scenario's
/// record: its state becomes confirmed. 200, with the assignment; 404 ASSIGNMENT_UNKNOWN; 409 NEEDS_APPROVAL for one
/// that needs approval, which is approved in its app.
/// </summary>
public class ConfirmAssignmentEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/scenarios/{id:int}/assignments/{assignmentId}/confirm", async (int id, string assignmentId, HttpContext http, BuilderDb db,
                TimelineActions actions, CancellationToken ct) =>
            {
                if (await db.Scenarios.FindAsync([id], ct) is not { } scenario)
                    return ScenarioState.Missing(id);
                return Results.Ok(await actions.Confirm(scenario.Slug, assignmentId, ExecutionEvents.ActorOf(http), ExecutionRules.Audience(http), ct));
            })
            .Requires(Need.EditScenario).ChangesExecution().WithTags(tag);
}
