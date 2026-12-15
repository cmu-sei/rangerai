// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Executions;

/// <summary>
/// The execution's clock, moved by Start, Pause, Resume and End. Each publishes its milestone to the execution's record
/// first (ms-start, ms-pause-{n}, ms-resume-{n}, ms-end), so the record and the clock never disagree: a Chronicle that
/// doesn't answer leaves the clock where it was. Time paused doesn't count. Moves of one execution take turns, so two
/// asked at once can't both pass on the same state; a milestone the record already holds (from a move that couldn't
/// save the clock) moves the clock at the time the record gives it.
///
/// Start is refused, NOT_READY with the findings, while a readiness finding stops it (<see cref="ExecutionReadiness"/>),
/// unless the person gives a reason to start anyway. The start milestone, which participants read, says only that the
/// execution started; the reason, and how many events weren't ready, are kept in the record as an observation only
/// exercise control reads (<see cref="TimelineActions.StartedAnyway"/>). A warning refuses nothing, and no other move asks.
/// </summary>
public static class ExecutionClock
{
    public enum Move { Start, Pause, Resume, End }

    public static RouteHandlerBuilder Map(RouteGroupBuilder group, string tag, Move move) =>
        group.MapPost($"/scenarios/{{id:int}}/executions/{{executionId:int}}/{move.ToString().ToLowerInvariant()}",
                async (int id, int executionId, ClockAction? body, HttpContext http, BuilderDb db, TimelineActions actions, ChronicleClient chronicle, KeyedLocks locks, AppNames apps, CancellationToken ct) =>
                {
                    using var turn = await locks.Hold(KeyedLocks.Execution(executionId), ct);
                    if (await ExecutionRules.Find(db, id, executionId, ct) is not { } run)
                        return ExecutionRules.Missing(id, executionId);
                    // The request's filters read it before its turn came: read it again, as whoever went first left it.
                    await db.Entry(run).ReloadAsync(ct);
                    if (run.ChronicleId is not { } chronicleId)
                        return ExecutionRules.NoRecord(run);
                    if (Refusal(run, move) is { } refused)
                        return refused;

                    var note = body?.Note;
                    (int Events, string Reason)? anywayOver = null;
                    if (move == Move.Start)
                    {
                        // Starting anyway is never silent: it takes a reason, which the record keeps for exercise control.
                        if (body?.Anyway is { } anyway && string.IsNullOrWhiteSpace(anyway))
                            return ErrorResults.BadRequest("REASON_REQUIRED", "Starting anyway needs a reason: say why in a sentence.");
                        if (await chronicle.Get(chronicleId, ct) is { } record
                            && ExecutionReadiness.Check(record, ExecutionRules.Audience(http), apps.Of).Where(f => f.Severity == ExecutionReadiness.Stop).ToList() is { Count: > 0 } stops)
                        {
                            if (body?.Anyway is null)
                                return Results.Json(new NotReady("NOT_READY",
                                    $"{run.Name} isn't ready to start: {string.Join(" ", stops.Select(f => f.Message))} Settle {(stops.Count == 1 ? "it" : "them")}, or start anyway with a reason.",
                                    stops), statusCode: StatusCodes.Status409Conflict);
                            anywayOver = (ExecutionReadiness.StoppedEvents(record), body.Anyway.Trim());
                        }
                    }

                    var caller = Caller.From(http);
                    var (type, milestone) = move switch
                    {
                        Move.Start => ("start", "ms-start"),
                        Move.Pause => ("pause", $"ms-pause-{run.Pauses + 1}"),
                        Move.Resume => ("resume", $"ms-resume-{run.Pauses}"),
                        _ => ("end", "ms-end")
                    };
                    var now = await actions.Milestone(chronicleId, type, milestone, note, DateTime.UtcNow, new Actor(caller.User, caller.IsAgent), ct);
                    // After the milestone, so the record never says an execution started anyway that didn't start; before
                    // the clock is saved, so a start whose reason Chronicle didn't take is asked again, and writes it then.
                    if (anywayOver is { } over)
                        await actions.StartedAnyway(chronicleId, milestone, over.Events, over.Reason, now, new Actor(caller.User, caller.IsAgent), ct);

                    switch (move)
                    {
                        case Move.Start:
                            run.Clock = ClockState.Running;
                            run.ClockStarted = now;
                            run.ClockSince = now;
                            run.ClockElapsedMs = 0;
                            break;
                        case Move.Pause:
                            run.ClockElapsedMs = (long)run.Elapsed(now).TotalMilliseconds;
                            run.Clock = ClockState.Paused;
                            run.ClockSince = null;
                            run.Pauses++;
                            break;
                        case Move.Resume:
                            run.Clock = ClockState.Running;
                            run.ClockSince = now;
                            break;
                        case Move.End:
                            run.ClockElapsedMs = (long)run.Elapsed(now).TotalMilliseconds;
                            run.Clock = ClockState.Ended;
                            run.ClockSince = null;
                            run.ClockEnded = now;
                            break;
                    }
                    run.Updated = DateTime.UtcNow;
                    await db.SaveChangesAsync(ct);
                    return Results.Ok(await ExecutionRules.View(db, chronicle, run, ct));
                })
            .Requires(Need.DeployScenario).ChangesExecution().WithTags(tag);

    /// <summary>Why the clock can't make <paramref name="move"/> now; null when it can.</summary>
    private static IResult? Refusal(Run run, Move move) => (move, run.Clock) switch
    {
        (_, ClockState.Ended) => ErrorResults.Conflict("CLOCK_ENDED", $"{run.Name} has ended."),
        (Move.Start, ClockState.NotStarted) when run.Network && (run.State != RunState.Live || run.Halted || run.TeardownRequested is not null) =>
            ErrorResults.Conflict("NETWORK_NOT_LIVE", $"{run.Name}'s network isn't live yet ({StateName(run)}); the clock starts once it is."),
        (Move.Start, ClockState.NotStarted) => null,
        (Move.Start, _) => ErrorResults.Conflict("CLOCK_STARTED", $"{run.Name} has started already."),
        (Move.Pause, ClockState.Running) => null,
        (Move.Pause, _) => ErrorResults.Conflict("CLOCK_NOT_RUNNING", $"{run.Name} isn't running, so it can't be paused."),
        (Move.Resume, ClockState.Paused) => null,
        (Move.Resume, _) => ErrorResults.Conflict("CLOCK_NOT_PAUSED", $"{run.Name} isn't paused, so there is nothing to resume."),
        (Move.End, ClockState.Running or ClockState.Paused) => null,
        _ => ErrorResults.Conflict("CLOCK_NOT_STARTED", $"{run.Name} hasn't started, so it can't end.")
    };

    private static string StateName(Run run) =>
        run.Halted ? "it stopped on a failure" : run.TeardownRequested is not null ? "it is being torn down" : $"it is {run.State.ToString().ToLowerInvariant()}";
}

/// <summary>POST /scenarios/{id}/executions/{executionId}/start — starts the clock, publishing the start milestone. With a network, only once it is live. 409 NOT_READY, with the findings, while a readiness finding stops it. Body: an optional note, which everyone reads, and <c>anyway</c>, the reason to start all the same, which only exercise control reads.</summary>
public class StartEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) => ExecutionClock.Map(group, tag, ExecutionClock.Move.Start);
}

/// <summary>POST /scenarios/{id}/executions/{executionId}/pause — pauses a running clock, publishing a pause milestone with the note, such as why.</summary>
public class PauseEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) => ExecutionClock.Map(group, tag, ExecutionClock.Move.Pause);
}

/// <summary>POST /scenarios/{id}/executions/{executionId}/resume — resumes a paused clock, publishing a resume milestone.</summary>
public class ResumeEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) => ExecutionClock.Map(group, tag, ExecutionClock.Move.Resume);
}

/// <summary>POST /scenarios/{id}/executions/{executionId}/end — ends a running or paused clock for good, publishing the end milestone.</summary>
public class EndEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) => ExecutionClock.Map(group, tag, ExecutionClock.Move.End);
}
