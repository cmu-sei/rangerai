// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Executions;

/// <summary>
/// GET /scenarios/{id}/executions/{executionId}/timeline — the execution's timeline, read from its record: each event
/// with who carries it out, whether it has happened and its results, when it is due on a running clock, and whether it
/// was added during the execution; the next event; counts; and the feed of what apps and people reported, newest
/// first. Until the clock starts, <c>readiness</c> lists what stands between the execution and its start
/// (<see cref="ExecutionReadiness"/>), for those who may start it (<see cref="Need.DeployScenario"/>); anyone else gets none. Each caller sees what their audience may: a Participant what participants see, a Deployer what exercise
/// control sees. With Chronicle not answering, it comes back empty, with why in <c>unavailable</c>.
/// </summary>
public class TimelineEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}/executions/{executionId:int}/timeline", async (int id, int executionId, HttpContext http, BuilderDb db,
                ChronicleClient chronicle, AppNames apps, CancellationToken ct) =>
            {
                if (await ExecutionRules.Find(db, id, executionId, ct) is not { } run)
                    return ExecutionRules.Missing(id, executionId);
                var now = DateTime.UtcNow;
                var clock = ClockView.From(run, now);
                var empty = new ExecutionTimeline(run.Id, run.ChronicleId, clock, null, [], null, new TimelineCounts(0, 0, 0, 0, 0) { Happened = 0, Remaining = 0 }, []);
                if (run.ChronicleId is not { } chronicleId)
                    return Results.Ok(empty with { Unavailable = $"{run.Name} was made before executions had their own record." });
                try
                {
                    if (await chronicle.Get(chronicleId, ct) is not { } record)
                        return Results.Ok(empty with { Unavailable = $"Chronicle has no record {chronicleId}." });
                    var (phases, next, counts, feed) = Timeline.ForExecution(record, ExecutionRules.Audience(http), run.Elapsed(now), run.Clock == ClockState.Running, now);
                    return Results.Ok(new ExecutionTimeline(run.Id, chronicleId, clock, null, phases, next, counts, feed)
                    {
                        // Readiness is about starting, so it is for those who may start the clock; to anyone else it
                        // would only say how much they can't see.
                        Readiness = run.Clock == ClockState.NotStarted && Access.Deploys(http) ? ExecutionReadiness.Check(record, ExecutionRules.Audience(http), apps.Of) : []
                    });
                }
                catch (ChronicleException e)
                {
                    return Results.Ok(empty with { Unavailable = e.Message });
                }
            })
            .Requires(Need.ReadScenario).ReadsExecution().WithTags(tag);
}
