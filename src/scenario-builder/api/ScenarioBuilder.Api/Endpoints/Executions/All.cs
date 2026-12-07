// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using ScenarioBuilder.Api.Domain;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.Executions;

/// <summary>
/// GET /executions — every execution of every scenario the caller can see (all of them for an Administrator or Range
/// Operator), newest first, for the home page. Each whose clock has started carries its progress, read from its record:
/// events and how many have happened, the next, and who carries the events out. <c>?progress=false</c> leaves Chronicle
/// out; an execution whose record doesn't answer has no progress.
/// </summary>
public class AllEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/executions", async (bool? progress, HttpContext http, BuilderDb db, ChronicleClient chronicle, CancellationToken ct) =>
            {
                var caller = Caller.From(http);
                var roles = await Memberships.RolesOf(db, caller.User, ct);
                var scenarios = await db.Scenarios.AsNoTracking().Where(s => caller.SeesAll || roles.Keys.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
                var runs = await db.Runs.AsNoTracking().Where(r => scenarios.Keys.Contains(r.ScenarioId)).OrderByDescending(r => r.Id).ToListAsync(ct);
                var connected = await ExecutionRules.Connected(db, ct);
                var now = DateTime.UtcNow;
                var views = new List<ExecutionView>();
                foreach (var run in runs)
                {
                    var view = ExecutionView.From(run, scenarios[run.ScenarioId], connected, chronicle, now);
                    if (progress != false && run.ChronicleId is { } chronicleId && run.Clock != ClockState.NotStarted)
                    {
                        var audience = ExecutionRules.Audience(caller, roles.TryGetValue(run.ScenarioId, out var role) ? role : null);
                        view = view with { Progress = await Progress(chronicle, chronicleId, run, audience, now, ct) };
                    }
                    views.Add(view);
                }
                return Results.Ok(views);
            })
            .Requires(Need.SignedIn).ReadsExecution().WithTags(tag);

    private static async Task<ExecutionProgress?> Progress(ChronicleClient chronicle, string chronicleId, Run run, int audience, DateTime now, CancellationToken ct)
    {
        try
        {
            if (await chronicle.Get(chronicleId, ct) is not { } record)
                return null;
            var (phases, next, counts, _) = Timeline.ForExecution(record, audience, run.Elapsed(now), run.Clock == ClockState.Running, now);
            var by = phases.SelectMany(p => p.Events).SelectMany(e => e.Assignments).Select(a => a.By).Distinct().Order().ToList();
            return new ExecutionProgress(counts.Events, counts.Happened ?? 0,
                next is null ? null : new ExecutionNext(next.PlannedEventId, next.Title, next.Offset, next.DueAt), by);
        }
        catch (ChronicleException)
        {
            return null;
        }
    }
}
