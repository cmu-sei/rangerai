// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MissionControl.Api.Domain;

namespace MissionControl.Api.Infrastructure;

/// <summary>How often the run steps look at the runs still on GraySpace. 0 stops them, as the tests do, and steps them by hand.</summary>
public sealed class RunOptions
{
    public const string Section = "Runs";

    public int PollSeconds { get; set; } = 5;
}

/// <summary>The runs table, made at startup in a file EnsureCreated made before it.</summary>
public static class RunTable
{
    /// <summary>The same shape as <see cref="BuilderDb"/>'s mapping of <see cref="Run"/>.</summary>
    public static void Prepare(BuilderDb db)
    {
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "runs" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_runs" PRIMARY KEY AUTOINCREMENT,
                "scenario_id" INTEGER NOT NULL,
                "name" TEXT NOT NULL,
                "deployment" TEXT NOT NULL,
                "spec" TEXT NOT NULL,
                "enclave" TEXT NOT NULL,
                "enclave_version" TEXT NULL,
                "prefix" TEXT NOT NULL,
                "core_version" TEXT NOT NULL,
                "core_scope" TEXT NOT NULL,
                "state" TEXT NOT NULL,
                "job_id" TEXT NULL,
                "problem" TEXT NULL,
                "halted" INTEGER NOT NULL,
                "started_by" TEXT NOT NULL,
                "started" TEXT NOT NULL,
                "updated" TEXT NOT NULL,
                "teardown_by" TEXT NULL,
                "teardown_requested" TEXT NULL,
                "ended" TEXT NULL);
            """);
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_runs_scenario_id" ON "runs" ("scenario_id");""");
        // What executions added to runs, in a table made before them; a fresh one gets them here too.
        foreach (var (column, type) in ExecutionColumns)
            Columns.Add(db, "runs", column, type);
    }

    /// <summary>The columns an execution added to a run, with their SQLite types and defaults.</summary>
    private static readonly (string Column, string Type)[] ExecutionColumns =
    [
        ("chronicle_id", "TEXT NULL"),
        ("scenario_version", "INTEGER NULL"),
        ("scenario_edit", "INTEGER NULL"),
        ("network", "INTEGER NOT NULL DEFAULT 1"),
        ("clock", "TEXT NOT NULL DEFAULT 'NotStarted'"),
        ("clock_started", "TEXT NULL"),
        ("clock_since", "TEXT NULL"),
        ("clock_elapsed_ms", "INTEGER NOT NULL DEFAULT 0"),
        ("clock_ended", "TEXT NULL"),
        ("pauses", "INTEGER NOT NULL DEFAULT 0"),
        ("relayed", "TEXT NULL")
    ];

    public static void Map(ModelBuilder modelBuilder) => modelBuilder.Entity<Run>(r =>
    {
        r.ToTable("runs");
        r.HasKey(x => x.Id).HasName("PK_runs");
        r.HasIndex(x => x.ScenarioId).HasDatabaseName("IX_runs_scenario_id");
        r.Property(x => x.Id).HasColumnName("id");
        r.Property(x => x.ScenarioId).HasColumnName("scenario_id");
        r.Property(x => x.Name).HasColumnName("name");
        r.Property(x => x.Deployment).HasColumnName("deployment");
        r.Property(x => x.Spec).HasColumnName("spec");
        r.Property(x => x.Enclave).HasColumnName("enclave");
        r.Property(x => x.EnclaveVersion).HasColumnName("enclave_version");
        r.Property(x => x.Prefix).HasColumnName("prefix");
        r.Property(x => x.CoreVersion).HasColumnName("core_version");
        r.Property(x => x.CoreScope).HasColumnName("core_scope");
        r.Property(x => x.State).HasColumnName("state").HasConversion<string>();
        r.Property(x => x.JobId).HasColumnName("job_id");
        r.Property(x => x.Problem).HasColumnName("problem");
        r.Property(x => x.Halted).HasColumnName("halted");
        r.Property(x => x.StartedBy).HasColumnName("started_by");
        r.Property(x => x.Started).HasColumnName("started");
        r.Property(x => x.Updated).HasColumnName("updated");
        r.Property(x => x.TeardownBy).HasColumnName("teardown_by");
        r.Property(x => x.TeardownRequested).HasColumnName("teardown_requested");
        r.Property(x => x.Ended).HasColumnName("ended");
        r.Property(x => x.ChronicleId).HasColumnName("chronicle_id");
        r.Property(x => x.ScenarioVersion).HasColumnName("scenario_version");
        r.Property(x => x.ScenarioEdit).HasColumnName("scenario_edit");
        r.Property(x => x.Network).HasColumnName("network");
        r.Property(x => x.Clock).HasColumnName("clock").HasConversion<string>();
        r.Property(x => x.ClockStarted).HasColumnName("clock_started");
        r.Property(x => x.ClockSince).HasColumnName("clock_since");
        r.Property(x => x.ClockElapsedMs).HasColumnName("clock_elapsed_ms");
        r.Property(x => x.ClockEnded).HasColumnName("clock_ended");
        r.Property(x => x.Pauses).HasColumnName("pauses");
        r.Property(x => x.Relayed).HasColumnName("relayed");
    });
}

/// <summary>
/// Moves each run on GraySpace through its states, one call at a time, so a restart or a GraySpace that stops answering
/// only pauses it: Creating makes the run's deployment; Preparing stores the enclave in it and starts a rollout of a
/// core and one instance; Deploying follows the rollout to Live. A teardown destroys the instances and the core
/// (DELETE /core?destroy_instances=true, or /base on a GraySpace before 1.26), then removes the empty deployment. A GraySpace answer that may change (the
/// new deployment's worker still starting, another job running) is kept as the run's problem and tried again; a failed
/// rollout or destroy halts the run until someone retries it or tears it down.
/// </summary>
public sealed class RunSteps(BuilderDb db, GraySpaceClient grayspace, AsBuiltRelay relay, ILogger<RunSteps> log)
{
    /// <summary>How many deployment IDs Creating tries in one step before it reports them taken.</summary>
    public const int IdAttempts = 5;

    /// <summary>How many states one advance moves a run through, at most.</summary>
    private const int StepsPerAdvance = 8;

    private const string IdLetters = "abcdefghijklmnopqrstuvwxyz0123456789";

    /// <summary>
    /// Every run still on GraySpace that isn't halted, as far as each can go now; then the halted and removed ones whose
    /// last state the record hasn't heard (Chronicle didn't answer then), which no step would come back to.
    /// </summary>
    public async Task AdvanceAll(CancellationToken ct)
    {
        var ids = await db.Runs.AsNoTracking().Where(r => r.Network && r.State != RunState.Removed && !r.Halted).Select(r => r.Id).ToListAsync(ct);
        foreach (var id in ids)
            await Advance(id, ct);

        var unheard = await db.Runs.Where(r => r.Network && r.ChronicleId != null
            && ((r.Halted && r.Relayed != "failed" && (r.State == RunState.Creating || r.State == RunState.Preparing || r.State == RunState.Deploying))
                || (r.State == RunState.Removed && r.Relayed != null && r.Relayed != "destroyed"))).ToListAsync(ct);
        foreach (var run in unheard)
            await Relay(run, ct);
    }

    public async Task Advance(int id, CancellationToken ct)
    {
        if (await db.Runs.FindAsync([id], ct) is not { } run || !run.Network)
            return;
        for (var i = 0; i < StepsPerAdvance && !run.Halted && run.State != RunState.Removed; i++)
        {
            var before = (run.State, run.JobId, run.Halted);
            try
            {
                await Step(run, ct);
            }
            catch (GraySpaceException e)
            {
                run.Problem = e.Message;
                log.LogInformation("Run {Run} ({Deployment}) waits in {State}: {Problem}", run.Id, run.Deployment, run.State, e.Message);
            }
            run.Updated = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            if ((run.State, run.JobId, run.Halted) == before)
                break;
        }
        await Relay(run, ct);
    }

    /// <summary>What <see cref="Run.Relayed"/> holds when a first relay was sent and not answered: the record may or may not have it.</summary>
    public const string Unconfirmed = "unconfirmed";

    /// <summary>
    /// What the execution's record should say of its network now: building while it rolls out, ready once live, failed
    /// when the rollout halted, destroyed once removed; nothing while it is being made or torn down.
    /// </summary>

    public static string? RelayState(Run run) => run switch
    {
        { State: RunState.Removed } => run.Relayed is null ? null : "destroyed",
        { Halted: true, State: < RunState.Live } => "failed",
        { State: RunState.Deploying } => "building",
        { State: RunState.Live } => "ready",
        _ => null
    };

    /// <summary>
    /// Relays the network's state to the execution's record when it has moved on since the last relay. A Chronicle or
    /// GraySpace that doesn't answer leaves it to the next step; the run moves on either way.
    /// </summary>
    private async Task Relay(Run run, CancellationToken ct)
    {
        if (run.ChronicleId is null || RelayState(run) is not { } state || state == run.Relayed)
            return;
        try
        {
            var instance = state == "ready" ? await grayspace.In(run.Deployment, HttpMethod.Get, $"instances/{Uri.EscapeDataString(run.Prefix)}", null, ct) : null;
            await relay.Execution(run, state, instance, ct);
            run.Relayed = state;
            await db.SaveChangesAsync(ct);
        }
        catch (Exception e) when (e is ChronicleException or GraySpaceException)
        {
            // The record may have taken it though the answer was lost: remember that something may be said there, so a
            // network removed before the next relay is still said to be destroyed.
            if (run.Relayed is null && e is ChronicleException)
            {
                run.Relayed = Unconfirmed;
                await db.SaveChangesAsync(ct);
            }
            log.LogWarning("Execution {Run}'s network ({State}) not relayed to Chronicle {Chronicle} yet: {Message}", run.Id, state, run.ChronicleId, e.Message);
        }
    }

    private Task Step(Run run, CancellationToken ct)
    {
        if (run.TeardownRequested is not null && run.State < RunState.TearingDown)
            return StartTeardown(run, ct);
        return run.State switch
        {
            RunState.Creating => Create(run, ct),
            RunState.Preparing => Prepare(run, ct),
            RunState.Deploying => Follow(run, ct),
            RunState.TearingDown => TearDown(run, ct),
            RunState.Removing => Remove(run, ct),
            _ => Task.CompletedTask
        };
    }

    /// <summary>The description that marks a deployment as this execution's, so a create whose answer was lost is recognized.</summary>
    public static string Marker(Run run) => $"Mission Control execution {run.Id}";

    /// <summary>The description runs were marked with before Mission Control: a run made then is still recognized.</summary>
    public static string LegacyMarker(Run run) => $"Mission Control run {run.Id}";

    /// <summary>How long a deployment's name may be on GraySpace.</summary>
    private const int NameLength = 80;

    /// <summary>
    /// What GraySpace calls the execution's deployment: the scenario and the execution, "Harbor Blackout - Night shift",
    /// so it can be told from other scenarios' there. A name that already starts with the scenario's is kept as it is;
    /// a long scenario name is the one cut short, so the execution's still shows.
    /// </summary>
    public static string DeploymentName(string? scenario, string execution)
    {
        scenario = scenario?.Trim() ?? "";
        execution = execution.Trim();
        if (scenario.Length == 0 || execution.StartsWith(scenario, StringComparison.OrdinalIgnoreCase))
            return execution;
        if (execution.Length == 0)
            return scenario;
        const string between = " - ";
        var room = NameLength - between.Length - execution.Length;
        if (room < 1)
            return execution;
        return (scenario.Length > room ? scenario[..(room - 1)].TrimEnd() + "…" : scenario) + between + execution;
    }

    private async Task Create(Run run, CancellationToken ct)
    {
        for (var attempt = 0; attempt < IdAttempts; attempt++)
        {
            if (run.Deployment.Length == 0)
            {
                run.Deployment = await NewId(ct);
                await db.SaveChangesAsync(ct);   // recorded before GraySpace has it, so it is never made and forgotten
            }
            try
            {
                var scenario = await db.Scenarios.AsNoTracking().Where(x => x.Id == run.ScenarioId).Select(x => new { x.Name, x.PlayerView }).FirstOrDefaultAsync(ct);
                await grayspace.CreateDeployment(run.Deployment, DeploymentName(scenario?.Name, run.Name), Marker(run), ct, scenario?.PlayerView ?? false);
                Moved(run, RunState.Preparing);
                return;
            }
            catch (GraySpaceException e) when (e.Upstream == StatusCodes.Status409Conflict)
            {
                var existing = await grayspace.AtServer(HttpMethod.Get, $"deployments/{Uri.EscapeDataString(run.Deployment)}", null, ct);
                if ((string?)existing?["description"] is { } description && (description == Marker(run) || description == LegacyMarker(run)))
                {
                    Moved(run, RunState.Preparing);
                    return;
                }
                run.Deployment = "";
            }
        }
        throw new GraySpaceException(StatusCodes.Status409Conflict, "DEPLOYMENT_IDS_TAKEN",
            $"GraySpace had {IdAttempts} deployment IDs taken in a row; trying again.");
    }

    /// <summary>What marks an execution's deployment while the execution has no number yet (<see cref="Make"/>).</summary>
    public static string PendingMarker(int scenarioId) => $"Mission Control execution of scenario {scenarioId}";

    /// <summary>
    /// Makes <paramref name="run"/>'s deployment before the run is stored, so its network can be checked in it and
    /// nowhere else, and waits for its worker. The run starts at Preparing. <see cref="Discard"/> removes it again when
    /// no execution comes of it; <see cref="Mark"/> gives it the run's marker once the run has its number.
    /// </summary>
    public async Task Make(Run run, string name, bool player, CancellationToken ct)
    {
        for (var attempt = 0; attempt < IdAttempts; attempt++)
        {
            var id = await NewId(ct);
            try
            {
                await grayspace.CreateDeployment(id, name, PendingMarker(run.ScenarioId), ct, player);
            }
            catch (GraySpaceException e) when (e.Upstream == StatusCodes.Status409Conflict)
            {
                continue;   // somebody else's: another ID
            }
            run.Deployment = id;
            run.State = RunState.Preparing;
            await grayspace.Ready(id, ct);
            return;
        }
        throw new GraySpaceException(StatusCodes.Status409Conflict, "DEPLOYMENT_IDS_TAKEN",
            $"GraySpace had {IdAttempts} deployment IDs taken in a row. Try again.");
    }

    /// <summary>Removes a deployment <see cref="Make"/> made for an execution that wasn't started: nothing was deployed in it.</summary>
    public async Task Discard(string deployment)
    {
        try
        {
            // Not the request's token: it is removed even when the request was given up on.
            await grayspace.AtServer(HttpMethod.Delete, $"deployments/{Uri.EscapeDataString(deployment)}", null, CancellationToken.None);
        }
        catch (GraySpaceException e)
        {
            log.LogWarning("Deployment {Deployment}, made for an execution that wasn't started, is still on GraySpace: {Message}", deployment, e.Message);
        }
    }

    /// <summary>Marks the deployment <see cref="Make"/> made as the stored run's; GraySpace's own list is the only reader, so a refusal changes nothing.</summary>
    public async Task Mark(Run run, CancellationToken ct)
    {
        try
        {
            await grayspace.AtServer(HttpMethod.Patch, $"deployments/{Uri.EscapeDataString(run.Deployment)}", new JsonObject { ["description"] = Marker(run) }, ct);
        }
        catch (GraySpaceException e)
        {
            log.LogInformation("Deployment {Deployment} keeps its first description: {Message}", run.Deployment, e.Message);
        }
    }

    /// <summary>A deployment ID no run still on GraySpace has: r and three letters or digits.</summary>
    private async Task<string> NewId(CancellationToken ct)
    {
        var taken = (await db.Runs.AsNoTracking().Where(r => r.State != RunState.Removed).Select(r => r.Deployment).ToListAsync(ct)).ToHashSet();
        string id;
        do
            id = "r" + RandomNumberGenerator.GetString(IdLetters, 3);
        while (taken.Contains(id));
        return id;
    }

    private async Task Prepare(Run run, CancellationToken ct)
    {
        // The deployment is the run's alone, so a rollout in it is one this step started and lost the answer to.
        if (await grayspace.In(run.Deployment, HttpMethod.Get, "jobs?kind=rollout&limit=1", null, ct) is JsonArray { Count: > 0 } started)
        {
            run.JobId = (string?)started[0]?["id"];
            Moved(run, RunState.Deploying);
            return;
        }
        var stored = await grayspace.In(run.Deployment, HttpMethod.Put, $"enclaves/{Uri.EscapeDataString(run.Enclave)}", JsonNode.Parse(run.Spec), ct);
        run.EnclaveVersion = (string?)stored?["version"] ?? run.EnclaveVersion;
        var draft = new JsonObject
        {
            // Contract 1.26 names it core and keeps base as a deprecated alias: both, the same, suit any GraySpace.
            ["core"] = new JsonObject { ["version"] = run.CoreVersion, ["scope"] = run.CoreScope },
            ["base"] = new JsonObject { ["version"] = run.CoreVersion, ["scope"] = run.CoreScope },
            ["enclaves"] = new JsonArray(new JsonObject { ["slug"] = run.Enclave, ["version"] = run.EnclaveVersion, ["prefix"] = run.Prefix })
        };
        // The Player view, when the deployment was made with GraySpace's Player option (the scenario wants one, and GraySpace could).
        if (await grayspace.HasPlayer(run.Deployment, ct))
            draft["player"] = GraySpaceClient.PlayerDraft(run.Name, run.Prefix, await grayspace.PlayerVms(run.Deployment, ct));
        await grayspace.In(run.Deployment, HttpMethod.Put, "draft", draft, ct);
        var accepted = await grayspace.In(run.Deployment, HttpMethod.Post, "deploy", null, ct);
        run.JobId = (string?)accepted?["job"]?["id"];
        Moved(run, RunState.Deploying);
    }

    private async Task Follow(Run run, CancellationToken ct)
    {
        if (run.JobId is null)
        {
            Moved(run, RunState.Preparing);
            return;
        }
        var job = await grayspace.In(run.Deployment, HttpMethod.Get, $"jobs/{Uri.EscapeDataString(run.JobId)}", null, ct);
        switch ((string?)job?["state"])
        {
            case "succeeded":
                Moved(run, RunState.Live);
                break;
            case "failed" or "cancelled":
                Halt(run, job, "The rollout");
                break;
            default:
                run.Problem = null;
                break;
        }
    }

    /// <summary>A teardown asked for before the run reached it: cancels a rollout still going, and waits for it in TearingDown.</summary>
    private async Task StartTeardown(Run run, CancellationToken ct)
    {
        if (run.State == RunState.Creating && run.Deployment.Length == 0)
        {
            Ended(run);
            return;
        }
        if (run.State == RunState.Deploying && run.JobId is { } jobId)
        {
            try
            {
                await grayspace.In(run.Deployment, HttpMethod.Post, $"jobs/{Uri.EscapeDataString(jobId)}/cancel", null, ct);
            }
            catch (GraySpaceException e) when (e.Upstream is >= 400 and < 500)
            {
                // It ended already; TearingDown reads how.
            }
        }
        Moved(run, RunState.TearingDown);
    }

    private async Task TearDown(Run run, CancellationToken ct)
    {
        if (run.JobId is { } jobId)
        {
            JsonNode? job;
            try
            {
                job = await grayspace.In(run.Deployment, HttpMethod.Get, $"jobs/{Uri.EscapeDataString(jobId)}", null, ct);
            }
            catch (GraySpaceException e) when (e.Upstream == StatusCodes.Status404NotFound)
            {
                job = null;   // the job, or the whole deployment, is gone
            }
            var state = (string?)job?["state"];
            if (state is "queued" or "running")
            {
                run.Problem = null;
                return;
            }
            if ((string?)job?["kind"] == "destroy_base" && state is "failed" or "cancelled")
            {
                Halt(run, job, "Destroying the core");
                return;
            }
            run.JobId = null;
        }

        JsonNode? core;
        try
        {
            core = await grayspace.CoreIn(run.Deployment, HttpMethod.Get, "", null, ct);
        }
        catch (GraySpaceException e) when (e.Upstream == StatusCodes.Status404NotFound)
        {
            Moved(run, RunState.Removing);   // no such deployment: nothing left to destroy
            return;
        }
        var instances = await grayspace.In(run.Deployment, HttpMethod.Get, "instances", null, ct) as JsonArray ?? [];
        if ((string?)core?["status"] == "not_deployed" && instances.Count == 0)
        {
            Moved(run, RunState.Removing);
            return;
        }
        var jobs = await grayspace.CoreIn(run.Deployment, HttpMethod.Delete, "?destroy_instances=true", null, ct) as JsonArray ?? [];
        run.JobId = (string?)jobs.LastOrDefault()?["id"];
        run.Problem = null;
    }

    private async Task Remove(Run run, CancellationToken ct)
    {
        try
        {
            await grayspace.AtServer(HttpMethod.Delete, $"deployments/{Uri.EscapeDataString(run.Deployment)}", null, ct);
        }
        catch (GraySpaceException e) when (e.Upstream == StatusCodes.Status404NotFound)
        {
            // Removed already.
        }
        catch (GraySpaceException e) when (e.Upstream == StatusCodes.Status409Conflict)
        {
            run.State = RunState.TearingDown;   // something is still deployed: destroy it again
            run.Problem = e.Message;
            return;
        }
        Ended(run);
    }

    private static void Moved(Run run, RunState state)
    {
        run.State = state;
        run.Problem = null;
    }

    private static void Ended(Run run)
    {
        Moved(run, RunState.Removed);
        run.JobId = null;
        run.Ended = DateTime.UtcNow;
    }

    private static void Halt(Run run, JsonNode? job, string what)
    {
        run.Halted = true;
        var stage = (string?)job?["stage"];
        var error = (string?)job?["error"];
        run.Problem = $"{what} {(string?)job?["state"] ?? "ended"}{(stage is null ? "" : $" at {stage}")}{(error is null ? "." : $": {error}")}";
    }
}

/// <summary>Steps every run every <see cref="RunOptions.PollSeconds"/>, and at once when an endpoint wakes it.</summary>
public sealed class RunReconciler(IServiceScopeFactory scopes, IOptions<RunOptions> options, ILogger<RunReconciler> log) : BackgroundService
{
    private readonly SemaphoreSlim wake = new(0, 1);

    public void Wake()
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

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var every = TimeSpan.FromSeconds(options.Value.PollSeconds);
        if (every <= TimeSpan.Zero)
            return;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<RunSteps>().AdvanceAll(stop);
                await scope.ServiceProvider.GetRequiredService<ScenarioReview>().AdvanceAll(stop);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogError(e, "Stepping the runs failed");
            }
            try
            {
                await wake.WaitAsync(every, stop);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
