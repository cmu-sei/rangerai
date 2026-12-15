// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MissionControl.Api.Domain;
using MissionControl.Api.Endpoints;

namespace MissionControl.Api.Infrastructure;

/// <summary>
/// Where a scenario's Chronicle record stands, for a page to say quietly: <c>synced</c> (it holds the scenario as it
/// is), <c>waiting</c> (a change is on its way, or Chronicle hasn't taken it yet: <see cref="Error"/> says why), or
/// <c>off</c> when Mission Control isn't set to keep records up to date by itself.
/// </summary>
public record ChronicleStatus(string State, string ChronicleId, string Url, DateTime? Synced, string? Error)
{
    public static ChronicleStatus Of(Scenario s, ChronicleOptions options) => new(
        !s.ChroniclePending && s.ChronicleSynced is not null ? "synced" : options.Sync ? "waiting" : "off",
        s.Slug, options.UiLink(s.Slug), s.ChronicleSynced, s.ChroniclePending ? s.ChronicleError : null);
}

/// <summary>
/// Writes one scenario's World and Intent to its Chronicle record, as it stands, and keeps the scenario's note of it:
/// pending is cleared before the scenario is read, so a change made while Chronicle is written to marks it again; a
/// write Chronicle refuses leaves it pending with the reason. The caller holds the scenario's turn
/// (<see cref="KeyedLocks.Scenario"/>), as the background sync and making an execution both do.
/// </summary>
public sealed class ScenarioRecord(BuilderDb db, ScenarioTypeCatalog scenarioTypes, ChroniclePublisher publisher)
{
    /// <summary>Null when there is no such scenario. Throws the <see cref="ChronicleException"/> of a write that failed.</summary>
    public async Task<PublishResult?> Write(int scenarioId, CancellationToken ct)
    {
        await db.Scenarios.Where(s => s.Id == scenarioId).ExecuteUpdateAsync(s => s.SetProperty(x => x.ChroniclePending, false), ct);
        if (await ScenarioState.Load(db, scenarioTypes, scenarioId, ct) is not { } state)
            return null;
        var scenario = state.Scenario;
        // The scope may have read it before its turn came, and before the mark was cleared.
        await db.Entry(scenario).ReloadAsync(ct);
        try
        {
            var enclave = await db.Enclaves.AsNoTracking().FirstOrDefaultAsync(e => e.ScenarioId == scenarioId, ct);
            var doc = ScenarioDocument.Build(state.ScenarioType, scenario, state.Decisions, enclave);
            var result = await publisher.Publish(doc, scenario.Slug, scenario.Owner, scenario.Created, scenario.Updated,
                await Memberships.Of(db, scenarioId, ct), ct);
            await db.Scenarios.Where(s => s.Id == scenarioId).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.ChronicleSynced, DateTime.UtcNow).SetProperty(x => x.ChronicleError, (string?)null), CancellationToken.None);
            return result;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            await db.Scenarios.Where(s => s.Id == scenarioId).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.ChroniclePending, true).SetProperty(x => x.ChronicleError, e.Message), CancellationToken.None);
            throw;
        }
        finally
        {
            await db.Entry(scenario).ReloadAsync(CancellationToken.None);
        }
    }

    /// <summary>Marks the scenario as changed since its record was written. It is one small write, and never Chronicle.</summary>
    public static Task Mark(BuilderDb db, int scenarioId, CancellationToken ct) =>
        db.Scenarios.Where(s => s.Id == scenarioId && !s.ChroniclePending).ExecuteUpdateAsync(s => s.SetProperty(x => x.ChroniclePending, true), ct);
}

/// <summary>
/// Keeps every scenario's Chronicle record up to date without anyone asking: a scenario that is made or changed is
/// queued, and written a moment later (<see cref="ChronicleOptions.SyncDebounceMilliseconds"/>), so the request that
/// changed it never waits on Chronicle or fails with it. A write Chronicle doesn't take is tried again, each wait twice
/// the last; at startup every scenario whose record is behind is queued. It takes the scenario's turn, as making an
/// execution does, so an execution copies a record that is whole.
/// </summary>
public sealed class ChronicleSync(IServiceScopeFactory scopes, KeyedLocks locks, IOptions<ChronicleOptions> options, ILogger<ChronicleSync> log) : BackgroundService
{
    /// <summary>Each scenario waiting to be written: when, how many tries have failed, and the request it was last asked by.</summary>
    private readonly Dictionary<int, (DateTime Due, int Failed, long Ask)> queue = [];
    private readonly SemaphoreSlim wake = new(0, 1);
    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long asks;

    public bool Enabled => options.Value.Sync;

    /// <summary>Queues the scenario to be written after the debounce. Nothing when sync is off.</summary>
    public void Request(int scenarioId)
    {
        if (!Enabled)
            return;
        lock (queue)
            queue[scenarioId] = (DateTime.UtcNow.AddMilliseconds(options.Value.SyncDebounceMilliseconds), 0, ++asks);
        Wake();
    }

    /// <summary>
    /// Writes every queued scenario now, whenever it was due, and returns when each has been tried once: after it,
    /// nothing is on its way. One that fails stays queued for its retry.
    /// </summary>
    public async Task Flush(CancellationToken ct = default)
    {
        if (!Enabled)
            return;
        await started.Task.WaitAsync(ct);
        int[] waiting;
        lock (queue)
            waiting = [.. queue.Keys];
        foreach (var id in waiting)
            await Sync(id, ct);
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!Enabled)
            return;
        try
        {
            await CatchUp(stop);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogError(e, "Finding the scenarios whose Chronicle record is behind failed");
        }
        started.TrySetResult();
        while (!stop.IsCancellationRequested)
        {
            int? due = null;
            var wait = Timeout.InfiniteTimeSpan;
            lock (queue)
            {
                if (queue.Count > 0)
                {
                    var (id, entry) = queue.MinBy(q => q.Value.Due);
                    var now = DateTime.UtcNow;
                    if (entry.Due <= now)
                        due = id;
                    else
                        wait = entry.Due - now;
                }
            }
            try
            {
                if (due is { } scenarioId)
                    await Sync(scenarioId, stop);
                else
                    await wake.WaitAsync(wait, stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
        }
    }

    /// <summary>Queues each scenario whose record is behind: changed and not written, or never written.</summary>
    private async Task CatchUp(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BuilderDb>();
        var behind = await db.Scenarios.AsNoTracking().Where(s => s.ChroniclePending || s.ChronicleSynced == null).Select(s => s.Id).ToListAsync(ct);
        lock (queue)
            foreach (var id in behind)
                queue.TryAdd(id, (DateTime.UtcNow, 0, ++asks));
    }

    /// <summary>One try at one scenario, in its turn. It leaves the queue when written, unless it was asked for again meanwhile.</summary>
    private async Task Sync(int scenarioId, CancellationToken ct)
    {
        using var turn = await locks.Hold(KeyedLocks.Scenario(scenarioId), ct);
        (DateTime Due, int Failed, long Ask) entry;
        lock (queue)
            if (!queue.TryGetValue(scenarioId, out entry))
                return;   // written while this waited its turn
        try
        {
            using var scope = scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ScenarioRecord>().Write(scenarioId, ct);
            lock (queue)
                if (queue.TryGetValue(scenarioId, out var now) && now.Ask == entry.Ask)
                    queue.Remove(scenarioId);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var retry = TimeSpan.FromSeconds(Math.Min(options.Value.SyncRetrySeconds * Math.Pow(2, entry.Failed), options.Value.SyncRetryMaxSeconds));
            log.LogWarning("Scenario {Scenario} isn't in Chronicle as it stands; trying again in {Retry}: {Reason}", scenarioId, retry, e.Message);
            lock (queue)
                if (queue.TryGetValue(scenarioId, out var now) && now.Ask == entry.Ask)
                    queue[scenarioId] = (DateTime.UtcNow + retry, entry.Failed + 1, entry.Ask);
            Wake();
        }
    }

    private void Wake()
    {
        try
        {
            wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // Woken already.
        }
    }
}

/// <summary>
/// On a route that changes what a scenario's Chronicle record holds: once it succeeds, the scenario is marked and
/// queued for <see cref="ChronicleSync"/>. Whoever made the change, a person or the assistant.
/// </summary>
public sealed class ChronicleSyncFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var result = await next(context);
        var http = context.HttpContext;
        if (result is IStatusCodeHttpResult { StatusCode: >= 400 } || !int.TryParse(http.Request.RouteValues["id"]?.ToString(), out var id))
            return result;
        await ChronicleSyncFilters.Changed(http, id);
        return result;
    }
}

public static class ChronicleSyncFilters
{
    public static RouteHandlerBuilder SyncsChronicle(this RouteHandlerBuilder builder) => builder.AddEndpointFilter(new ChronicleSyncFilter());

    /// <summary>The scenario changed: mark it, and queue its record to be written.</summary>
    public static async Task Changed(HttpContext http, int scenarioId)
    {
        await ScenarioRecord.Mark(http.RequestServices.GetRequiredService<BuilderDb>(), scenarioId, CancellationToken.None);
        http.RequestServices.GetRequiredService<ChronicleSync>().Request(scenarioId);
    }
}
