// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MissionControl.Api.Domain;
using MissionControl.Api.Endpoints;

namespace MissionControl.Api.Infrastructure;

/// <summary>
/// Where a scenario's Chronicle record stands, for a page to say: <c>synced</c> (it holds the scenario as it is),
/// <c>waiting</c> (a change is on its way, or Chronicle couldn't be reached: <see cref="Error"/> says why),
/// <c>refused</c> (Chronicle answered and would not take the record, or the scenario's type isn't published here so
/// there is none to offer: <see cref="Error"/> is the reason, and waiting won't mend it), or <c>off</c> when Mission
/// Control isn't set to keep records up to date by itself. <see cref="Note"/> is what a write that succeeded could not
/// do: the record's name, kind, scenario type and description stay as they were on a Chronicle too old to change them.
/// </summary>
public record ChronicleStatus(string State, string ChronicleId, string Url, DateTime? Synced, string? Error, string? Note = null)
{
    public const string Refused = "refused";

    public static ChronicleStatus Of(Scenario s, ChronicleOptions options) => new(
        !s.ChroniclePending && s.ChronicleSynced is not null ? "synced"
            : s.ChroniclePending && s.ChronicleRefused && s.ChronicleError is not null ? Refused
            : options.Sync ? "waiting" : "off",
        s.Slug, options.UiLink(s.Slug), s.ChronicleSynced, s.ChroniclePending ? s.ChronicleError : null,
        RecordNote.Read(s.ChronicleNotes).FirstOrDefault(n => n.Code == RecordNote.HeaderNotUpdated)?.Message);
}

/// <summary>What a write to a scenario's record did, the reading of the scenario it was written from, and the record's notes after it, as a reading names them (<see cref="RecordNote.Shown"/>).</summary>
public sealed record ScenarioWritten(PublishResult Result, Endpoints.Executions.ExecutionBasis Basis, string? Notes);

/// <summary>
/// Writes one scenario's World and Intent to its Chronicle record, as it stands, and keeps the scenario's note of it.
/// The scenario stays marked as behind until the write has succeeded: only then is the mark cleared, and only if the
/// scenario's <see cref="Scenario.Revision"/> is still the one read before the scenario was, so a change that lands
/// while Chronicle is written to isn't lost, and neither is a write that was cancelled or whose process was killed. A
/// write that fails leaves it marked, with the reason, and whether Chronicle refused it (a 4xx) or couldn't be reached.
/// The caller holds the scenario's turn (<see cref="KeyedLocks.Scenario"/>), as the background sync and making an
/// execution both do.
/// </summary>
public sealed class ScenarioRecord(BuilderDb db, ScenarioTypeCatalog scenarioTypes, ChroniclePublisher publisher, ILogger<ScenarioRecord> log)
{
    /// <summary>Null when there is no such scenario. Throws the <see cref="ChronicleException"/> of a write that failed.</summary>
    public async Task<PublishResult?> Write(int scenarioId, CancellationToken ct) => (await WriteRead(scenarioId, ct))?.Result;

    /// <summary>As <see cref="Write"/>, and says which reading of the scenario the record was written from.</summary>
    public async Task<ScenarioWritten?> WriteRead(int scenarioId, CancellationToken ct)
    {
        // Before the scenario is read: a change after this either is in what is written or moves the revision on.
        var before = await Revision(scenarioId, ct);
        if (before is null)
            return null;
        Scenario? scenario = null;
        try
        {
            // In here, so a scenario that can't be read (its scenario type isn't published here) says so, as a failed write does.
            if (await ScenarioState.Load(db, scenarioTypes, scenarioId, ct) is not { } state)
                return null;
            scenario = state.Scenario;
            // The scope may have read it before its turn came.
            await db.Entry(scenario).ReloadAsync(ct);
            var enclave = await db.Enclaves.AsNoTracking().FirstOrDefaultAsync(e => e.ScenarioId == scenarioId, ct);
            // After everything was read: if this is still what a person was shown, so is what was read before it.
            var basis = await Endpoints.Executions.ExecutionPreview.Basis(db, scenario, enclave, ct);
            var doc = ScenarioDocument.Build(state.ScenarioType, scenario, state.Decisions, enclave);
            var result = await publisher.Publish(doc, scenario.Slug, scenario.Owner, scenario.Created, scenario.Updated,
                await Memberships.Of(db, scenarioId, ct), state.ScenarioType, ct);
            var now = DateTime.UtcNow;
            var notes = RecordNote.Write(result.Notes);
            // Said once for the scenario, when a write first finds it so, not with every write after.
            if (result.Notes.FirstOrDefault(n => n.Code == RecordNote.HeaderNotUpdated) is { } kept
                && RecordNote.Read(scenario.ChronicleNotes).All(n => n.Code != RecordNote.HeaderNotUpdated))
                log.LogWarning("Scenario {Scenario}'s record was written, but not all of it: {Note}", scenarioId, kept.Message);
            var cleared = await db.Scenarios.Where(s => s.Id == scenarioId && s.Revision == before).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.ChroniclePending, false).SetProperty(x => x.ChronicleSynced, now).SetProperty(x => x.ChronicleNotes, notes)
                .SetProperty(x => x.ChronicleError, (string?)null).SetProperty(x => x.ChronicleRefused, false), CancellationToken.None);
            if (cleared == 0)
                // It changed while Chronicle was written to: written, and still behind.
                await db.Scenarios.Where(s => s.Id == scenarioId).ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.ChronicleSynced, now).SetProperty(x => x.ChronicleNotes, notes).SetProperty(x => x.ChronicleError, (string?)null)
                    .SetProperty(x => x.ChronicleRefused, false), CancellationToken.None);
            return new ScenarioWritten(result, basis, RecordNote.Shown(notes));
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            await db.Scenarios.Where(s => s.Id == scenarioId).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.ChroniclePending, true).SetProperty(x => x.ChronicleError, e.Message)
                .SetProperty(x => x.ChronicleRefused, Refused(e)), CancellationToken.None);
            throw;
        }
        finally
        {
            if (scenario is not null)
                await db.Entry(scenario).ReloadAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// Whether Chronicle answered and refused the record, rather than not answering: a 4xx that isn't a timeout or "too
    /// many requests". The same record will be refused again until the scenario, or Chronicle, changes. A scenario whose
    /// scenario type isn't published here counts too: there is no record to offer until it is.
    /// </summary>
    public static bool Refused(Exception e) =>
        e is ScenarioTypeUnpublishedException or ChronicleException { Status: >= 400 and < 500 and not StatusCodes.Status408RequestTimeout and not StatusCodes.Status429TooManyRequests };

    public static Task<int?> Revision(BuilderDb db, int scenarioId, CancellationToken ct) =>
        db.Scenarios.AsNoTracking().Where(s => s.Id == scenarioId).Select(s => (int?)s.Revision).FirstOrDefaultAsync(ct);

    private Task<int?> Revision(int scenarioId, CancellationToken ct) => Revision(db, scenarioId, ct);

    /// <summary>
    /// The scenario changed: its revision moves on, and it is marked as changed since its record was written. It is one
    /// small write, and never Chronicle.
    /// </summary>
    public static Task Changed(BuilderDb db, int scenarioId, CancellationToken ct) =>
        db.Scenarios.Where(s => s.Id == scenarioId).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.ChroniclePending, true).SetProperty(x => x.Revision, x => x.Revision + 1), ct);

    /// <summary>Marks the record as behind without the scenario having changed: Chronicle lost it.</summary>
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

    /// <summary>
    /// Queues each scenario whose record is behind: changed and not written, or never written, or written before what
    /// the record keeps was noted (<see cref="Scenario.ChronicleNotes"/>), so the preview has it before anyone executes.
    /// </summary>
    private async Task CatchUp(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BuilderDb>();
        var behind = await db.Scenarios.AsNoTracking().Where(s => s.ChroniclePending || s.ChronicleSynced == null || s.ChronicleNotes == null).Select(s => s.Id).ToListAsync(ct);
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
            // Chronicle refusing the record isn't Chronicle being down: the same record is refused again, so it waits the
            // longest wait at once, and the log says which it was.
            var refused = ScenarioRecord.Refused(e);
            var retry = TimeSpan.FromSeconds(refused
                ? options.Value.SyncRefusedRetrySeconds
                : Math.Min(options.Value.SyncRetrySeconds * Math.Pow(2, entry.Failed), options.Value.SyncRetryMaxSeconds));
            if (refused)
                log.LogWarning("Chronicle refused scenario {Scenario}'s record; it stays as it was there. Trying again in {Retry}: {Reason}", scenarioId, retry, e.Message);
            else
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
/// On a route that changes what a scenario's Chronicle record holds, which is also everything an execution is made
/// from: the scenario's revision moves on and it is marked with each thing the route saves, in the same transaction
/// (<see cref="BuilderDb.Changing"/>), and it is queued for <see cref="ChronicleSync"/>. Whoever made the change, a
/// person or the assistant; and whether or not the route then succeeds, since what it saved is saved.
/// </summary>
public sealed class ChronicleSyncFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (!int.TryParse(http.Request.RouteValues["id"]?.ToString(), out var id))
            return await next(context);
        var db = http.RequestServices.GetRequiredService<BuilderDb>();
        db.Changing = id;
        object? result;
        try
        {
            result = await next(context);
        }
        finally
        {
            db.Changing = null;
            if (db.Marked)
                http.RequestServices.GetRequiredService<ChronicleSync>().Request(id);
        }
        // A route that succeeded and saved nothing through the request's own database still counts as a change.
        if (result is not IStatusCodeHttpResult { StatusCode: >= 400 } && !db.Marked)
            await ChronicleSyncFilters.Changed(http, id);
        return result;
    }
}

public static class ChronicleSyncFilters
{
    public static RouteHandlerBuilder SyncsChronicle(this RouteHandlerBuilder builder) => builder.AddEndpointFilter(new ChronicleSyncFilter());

    /// <summary>The scenario changed: its revision moves on, it is marked, and its record is queued to be written.</summary>
    public static async Task Changed(HttpContext http, int scenarioId)
    {
        await ScenarioRecord.Changed(http.RequestServices.GetRequiredService<BuilderDb>(), scenarioId, CancellationToken.None);
        http.RequestServices.GetRequiredService<ChronicleSync>().Request(scenarioId);
    }
}
