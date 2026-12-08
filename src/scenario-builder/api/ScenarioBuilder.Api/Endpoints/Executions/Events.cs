// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using ScenarioBuilder.Api.Domain;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.Executions;

/// <summary>What a person reports of an event they carried out: how it went, and whom it reached (the event's recipients when left out).</summary>
public record CarryOut(string? Note, List<string>? To);

/// <summary>How exercise control carries an event out, in one plain sentence; "Exercise control carries it out by hand." when left out.</summary>
public record GiveToExcon(string? How);

public static class ExecutionEvents
{
    /// <summary>The execution's record, for a route that changes it: none for an old run, and none once it has ended.</summary>
    public static async Task<(Run? Run, string? ChronicleId, IResult? Refusal)> Open(BuilderDb db, int id, int executionId, bool whileRunning, CancellationToken ct)
    {
        if (await ExecutionRules.Find(db, id, executionId, ct) is not { } run)
            return (null, null, ExecutionRules.Missing(id, executionId));
        if (run.ChronicleId is not { } chronicleId)
            return (run, null, ExecutionRules.NoRecord(run));
        if (run.Clock == ClockState.Ended)
            return (run, null, ErrorResults.Conflict("CLOCK_ENDED", $"{run.Name} has ended; its record is for the review now."));
        if (whileRunning && run.Clock == ClockState.NotStarted)
            return (run, null, ErrorResults.Conflict("CLOCK_NOT_STARTED", $"{run.Name} hasn't started; start it before you carry events out."));
        return (run, chronicleId, null);
    }

    public static Actor ActorOf(HttpContext http)
    {
        var caller = Caller.From(http);
        return new Actor(caller.User, caller.IsAgent);
    }
}

/// <summary>
/// POST /scenarios/{id}/executions/{executionId}/events — adds an event to the execution, in its record's Intent only
/// (the scenario stays as released). The body is one event as the timeline answer takes it: a title, and any of phase,
/// offset, channel, from, to, content, expectedResponse and objectiveIds (the scenario's O1 or the record's obj-o1), plus
/// an optional visibility (excon when left out; never above what the caller sees). Until the execution ends. 201, with
/// the event as the timeline shows it.
/// </summary>
public class AddEventEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/scenarios/{id:int}/executions/{executionId:int}/events", async (int id, int executionId, JsonObject body, HttpContext http, BuilderDb db,
                TimelineActions actions, CancellationToken ct) =>
            {
                var (run, chronicleId, refusal) = await ExecutionEvents.Open(db, id, executionId, false, ct);
                if (refusal is not null)
                    return refusal;
                var visibility = (string?)(body["visibility"] as JsonValue) ?? "excon";
                if (!ScenarioType.Visibilities.Contains(visibility))
                    return ErrorResults.BadRequest("VISIBILITY_INVALID", $"An event's visibility is one of {string.Join(", ", ScenarioType.Visibilities)}.");
                var audience = ExecutionRules.Audience(http);
                if (Timeline.Rank(visibility) > audience)
                    return ErrorResults.BadRequest("VISIBILITY_INVALID", $"You can't add an event only {visibility}s see: you couldn't see it yourself.");
                var given = (JsonObject)body.DeepClone();
                given.Remove("visibility");
                if (TimelineEvents.Validate("event", new JsonArray(given), null, "added-", out var events) is { } invalid)
                    return ErrorResults.BadRequest("EVENT_INVALID", invalid);
                var e = TimelineEvents.Read(events).Single();
                if (body["id"] is null)
                    e = e with { Id = "" };
                var item = await actions.AddEvent(chronicleId!, e, visibility, ExecutionEvents.ActorOf(http), audience, ct);
                var view = Timeline.ForExecution(new JsonObject { ["intent"] = new JsonArray(item.DeepClone()) }, audience, TimeSpan.Zero, false, DateTime.UtcNow)
                    .Phases.Single().Events.Single() with { AddedDuringExecution = true };
                return Results.Json(view, statusCode: StatusCodes.Status201Created);
            })
            .Requires(Need.DeployScenario).ChangesExecution().WithTags(tag);
}

/// <summary>
/// POST /scenarios/{id}/executions/{executionId}/events/{plannedEventId}/carried-out — a person carried the event out by
/// hand: an injectDelivery naming it goes into the record's As Run, to whom it reached and how it went. While the clock
/// runs or is paused. 201, with the item published.
/// </summary>
public class CarryOutEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/scenarios/{id:int}/executions/{executionId:int}/events/{plannedEventId}/carried-out", async (int id, int executionId, string plannedEventId,
                CarryOut? body, HttpContext http, BuilderDb db, TimelineActions actions, CancellationToken ct) =>
            {
                var (_, chronicleId, refusal) = await ExecutionEvents.Open(db, id, executionId, true, ct);
                if (refusal is not null)
                    return refusal;
                var to = body?.To?.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).ToList();
                var item = await actions.CarryOut(chronicleId!, plannedEventId, body?.Note, to, ExecutionEvents.ActorOf(http), ExecutionRules.Audience(http), DateTime.UtcNow, ct);
                return Results.Json(item, statusCode: StatusCodes.Status201Created);
            })
            .Requires(Need.DeployScenario).ChangesExecution().WithTags(tag);
}

/// <summary>
/// POST /scenarios/{id}/executions/{executionId}/events/{plannedEventId}/excon — gives the event to exercise control in
/// this execution's record: an assignment as-excon-{event}, by excon, confirmed. 200, with the assignment.
/// </summary>
public class GiveToExconEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/scenarios/{id:int}/executions/{executionId:int}/events/{plannedEventId}/excon", async (int id, int executionId, string plannedEventId,
                GiveToExcon? body, HttpContext http, BuilderDb db, TimelineActions actions, CancellationToken ct) =>
            {
                var (_, chronicleId, refusal) = await ExecutionEvents.Open(db, id, executionId, false, ct);
                if (refusal is not null)
                    return refusal;
                return Results.Ok(await actions.GiveToExcon(chronicleId!, plannedEventId, body?.How, ExecutionEvents.ActorOf(http), ExecutionRules.Audience(http), ct));
            })
            .Requires(Need.DeployScenario).ChangesExecution().WithTags(tag);
}

/// <summary>
/// POST /scenarios/{id}/executions/{executionId}/assignments/{assignmentId}/confirm — confirms an app's assignment in this
/// execution's record (a proposed one): its state becomes confirmed. One that needs approval is refused, 409 NEEDS_APPROVAL: it is approved in its app. 200, with the assignment.
/// </summary>
public class ConfirmAssignmentEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/scenarios/{id:int}/executions/{executionId:int}/assignments/{assignmentId}/confirm", async (int id, int executionId, string assignmentId,
                HttpContext http, BuilderDb db, TimelineActions actions, CancellationToken ct) =>
            {
                var (_, chronicleId, refusal) = await ExecutionEvents.Open(db, id, executionId, false, ct);
                if (refusal is not null)
                    return refusal;
                return Results.Ok(await actions.Confirm(chronicleId!, assignmentId, ExecutionEvents.ActorOf(http), ExecutionRules.Audience(http), ct));
            })
            .Requires(Need.DeployScenario).ChangesExecution().WithTags(tag);
}
