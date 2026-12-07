// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using ScenarioBuilder.Api.Domain;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.Executions;

/// <summary>
/// GET /executions — every execution of every scenario the caller can see (all of them for an Administrator or Range
/// Operator), newest first, for the home page. Each whose clock has started carries its progress, read from its record (an ended one's is kept for ten minutes):
/// events and how many have happened, the next, and who carries the events out. An execution whose record doesn't answer
/// has no progress.
/// </summary>
public class AllEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/executions", async (HttpContext http, BuilderDb db, ChronicleClient chronicle, ILogger<AllEndpoint> log, IMemoryCache cache, CancellationToken ct) =>
            {
                var caller = Caller.From(http);
                var roles = await Memberships.RolesOf(db, caller.User, ct);
                var scenarios = await db.Scenarios.AsNoTracking().Where(s => caller.SeesAll || roles.Keys.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
                var runs = await db.Runs.AsNoTracking().Where(r => scenarios.Keys.Contains(r.ScenarioId)).OrderByDescending(r => r.Id).ToListAsync(ct);
                var connected = await ExecutionRules.Connected(db, ct);
                var now = DateTime.UtcNow;
                // Records are read together, a few at a time; an ended execution's is kept a while, since it has all but stopped changing.
                var audiences = runs.Where(r => r.ChronicleId is not null && r.Clock != ClockState.NotStarted)
                    .ToDictionary(r => r.Id, r => ExecutionRules.Audience(caller, roles.TryGetValue(r.ScenarioId, out var role) ? role : null));
                var progress = new System.Collections.Concurrent.ConcurrentDictionary<int, ExecutionProgress?>();
                await Parallel.ForEachAsync(runs.Where(r => audiences.ContainsKey(r.Id)), new ParallelOptions { MaxDegreeOfParallelism = RecordsAtOnce, CancellationToken = ct },
                    async (run, token) =>
                    {
                        var key = (typeof(AllEndpoint), run.Id, audiences[run.Id]);
                        if (run.Clock == ClockState.Ended && cache.TryGetValue(key, out ExecutionProgress? kept))
                        {
                            progress[run.Id] = kept;
                            return;
                        }
                        var read = await Progress(chronicle, log, run, audiences[run.Id], now, token);
                        progress[run.Id] = read;
                        if (run.Clock == ClockState.Ended && read is not null)
                            cache.Set(key, read, EndedKeptFor);
                    });
                var views = runs.Select(run => ExecutionView.From(run, scenarios[run.ScenarioId], connected, chronicle, now) with
                {
                    Progress = progress.GetValueOrDefault(run.Id)
                }).ToList();
                return Results.Ok(views);
            })
            .Requires(Need.SignedIn).ReadsExecution().WithTags(tag);

    /// <summary>How many records are read from Chronicle at once.</summary>
    private const int RecordsAtOnce = 6;

    /// <summary>How long an ended execution's progress is kept before its record is read again.</summary>
    private static readonly TimeSpan EndedKeptFor = TimeSpan.FromMinutes(10);

    private static async Task<ExecutionProgress?> Progress(ChronicleClient chronicle, ILogger log, Run run, int audience, DateTime now, CancellationToken ct)
    {
        try
        {
            if (await chronicle.Get(run.ChronicleId!, ct) is not { } record)
                return null;
            var (phases, next, counts, _) = Timeline.ForExecution(record, audience, run.Elapsed(now), run.Clock == ClockState.Running, now);
            var by = phases.SelectMany(p => p.Events).SelectMany(e => e.Assignments).Select(a => a.By).Distinct().Order().ToList();
            return new ExecutionProgress(counts.Events, counts.Happened ?? 0,
                next is null ? null : new ExecutionNext(next.PlannedEventId, next.Title, next.Offset, next.DueAt), by);
        }
        catch (ChronicleException e)
        {
            log.LogWarning("Execution {Run}'s progress wasn't read from Chronicle {Chronicle}: {Message}", run.Id, run.ChronicleId, e.Message);
            return null;
        }
    }
}
