// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MissionControl.Api.Domain;
using MissionControl.Api.Endpoints.GraySpace;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Executions;

/// <summary>
/// An execution's clock: not started, running, paused or ended. <see cref="ElapsedSeconds"/> is the time on it, pauses
/// excluded; <see cref="RunningSince"/> is when it last started or resumed, while it runs, so a page can keep counting.
/// </summary>
public record ClockView(ClockState State, DateTime? StartedAt, DateTime? EndedAt, double ElapsedSeconds, DateTime? RunningSince, int Pauses)
{
    public static ClockView From(Run r, DateTime now) =>
        new(r.Clock, r.ClockStarted, r.ClockEnded, Math.Round(r.Elapsed(now).TotalSeconds, 1), r.Clock == ClockState.Running ? r.ClockSince : null, r.Pauses);
}

/// <summary>
/// An execution's network: its own GraySpace deployment and that deployment's base URL (what GHOSTS and others take as
/// their GraySpace address), what it deploys, where it is, and why it hasn't moved on, if it hasn't.
/// </summary>
public record NetworkView(string Deployment, string? Url, string Enclave, string? EnclaveVersion, string Prefix, string CoreVersion, string CoreScope,
    RunState State, string? JobId, string? Problem, bool Halted, string? TeardownBy, DateTime? TeardownRequested, DateTime? Removed);

/// <summary>How far an execution has got: events in its record, how many have happened, the next, and who carries the events out.</summary>
public record ExecutionProgress(int Events, int Happened, ExecutionNext? Next, IReadOnlyList<string> CarriedOutBy);

public record ExecutionNext(string PlannedEventId, string Title, string? Offset, DateTime? DueAt);

/// <summary>
/// One execution of a scenario: its own Chronicle record (<see cref="ChronicleId"/>), the scenario's version it was made
/// from, its clock, and its network (none for a scenario type without one). <see cref="Status"/> sums it up: deploying,
/// failed (the network halted before it was live), ready (to start), running, paused, ended, or removed (torn down
/// before it ended).
/// </summary>
public record ExecutionView(int Id, int ScenarioId, string ScenarioSlug, string ScenarioName, string Name, string? ChronicleId, string? ChronicleUrl,
    int? ScenarioVersion, string Status, ClockView Clock, NetworkView? Network, string CreatedBy, DateTime Created, DateTime Updated)
{
    /// <summary>Filled by the list of every execution, for those whose clock has started; null when not asked for or Chronicle didn't answer.</summary>
    public ExecutionProgress? Progress { get; init; }

    public static string StatusOf(Run r) => r.Clock switch
    {
        ClockState.Running => "running",
        ClockState.Paused => "paused",
        ClockState.Ended => "ended",
        _ when !r.Network => "ready",
        _ when r.TeardownRequested is not null || r.State >= RunState.TearingDown => "removed",
        _ when r.Halted => "failed",
        _ when r.State == RunState.Live => "ready",
        _ => "deploying"
    };

    /// <param name="connected">GraySpace's address, for the deployment's URL; none while it isn't connected.</param>
    public static ExecutionView From(Run r, Scenario s, string? connected, ChronicleClient chronicle, DateTime now) =>
        new(r.Id, r.ScenarioId, s.Slug, s.Name, r.Name, r.ChronicleId, r.ChronicleId is null ? null : chronicle.UiLink(r.ChronicleId), r.ScenarioVersion,
            StatusOf(r), ClockView.From(r, now),
            r.Network
                ? new NetworkView(r.Deployment, connected is null || r.Deployment.Length == 0 ? null : GraySpaceClient.DeploymentUrl(connected, r.Deployment),
                    r.Enclave, r.EnclaveVersion, r.Prefix, r.CoreVersion, r.CoreScope, r.State, r.JobId, r.Problem, r.Halted, r.TeardownBy, r.TeardownRequested, r.Ended)
                : null,
            r.StartedBy, r.Started, r.Updated);
}

/// <summary>An execution, and what its deployment says now: the job it waits on (and its log so far), and its instance once it is live.</summary>
public record ExecutionDetail(ExecutionView Execution, JsonNode? Job, string? Log, JsonNode? Instance, string? Unavailable);

/// <summary>An execution's timeline, read from its record, and its clock. <see cref="Unavailable"/> says why it is empty when Chronicle didn't answer.</summary>
public record ExecutionTimeline(int ExecutionId, string? ChronicleId, ClockView Clock, string? Unavailable, IReadOnlyList<PhaseView> Phases,
    TimelineEventView? Next, TimelineCounts Counts, IReadOnlyList<FeedItem> Feed)
{
    /// <summary>What stands between the execution and its start (<see cref="ExecutionReadiness"/>), stops first; empty once the clock has started.</summary>
    public IReadOnlyList<ReadinessFinding> Readiness { get; init; } = [];
}

/// <summary>
/// A note for a milestone, such as why the execution paused. For Start, <paramref name="Anyway"/> is why the person
/// starts while a readiness finding stops it.
/// </summary>
public record ClockAction(string? Note, string? Anyway = null);

/// <summary>Why Start was refused, with the readiness findings that stop it.</summary>
public record NotReady(string Code, string Message, IReadOnlyList<ReadinessFinding> Findings);

public static class ExecutionRules
{
    public static async Task<Run?> Find(BuilderDb db, int scenarioId, int executionId, CancellationToken ct) =>
        await db.Runs.FirstOrDefaultAsync(r => r.Id == executionId && r.ScenarioId == scenarioId, ct);

    public static IResult Missing(int scenarioId, int executionId) =>
        ErrorResults.NotFound("EXECUTION_UNKNOWN", $"Scenario {scenarioId} has no execution {executionId}.");

    /// <summary>The connection's address, or null while GraySpace isn't connected.</summary>
    public static async Task<string?> Connected(BuilderDb db, CancellationToken ct) =>
        (await db.GraySpaceConnections.AsNoTracking().FirstOrDefaultAsync(ct))?.Url;

    /// <summary>Executions still on GraySpace, anywhere: the connection can't move or go while there are any.</summary>
    public static async Task<List<Run>> Active(BuilderDb db, CancellationToken ct) =>
        await db.Runs.AsNoTracking().Where(r => r.Network && r.State != RunState.Removed).OrderBy(r => r.Id).ToListAsync(ct);

    public static IResult ActiveRuns(List<Run> active, string doing) =>
        ErrorResults.Conflict("RUNS_ON_GRAYSPACE",
            $"{active.Count} execution(s) still have a deployment on GraySpace ({string.Join(", ", active.Select(r => $"{r.Name}: {r.Deployment}"))}). " +
            $"Tear them down before you {doing}, or they can't be.");

    public static async Task<ExecutionView> View(BuilderDb db, ChronicleClient chronicle, Run run, CancellationToken ct) =>
        ExecutionView.From(run, (await db.Scenarios.AsNoTracking().FirstAsync(s => s.Id == run.ScenarioId, ct)), await Connected(db, ct), chronicle, DateTime.UtcNow);

    /// <summary>
    /// The audience the caller reads a timeline as, the highest their role and membership give: designers (an Owner, an
    /// Editor or an Administrator) see everything, a Deployer or a Range Operator what exercise control sees, a
    /// Participant what participants see. Chronicle gives each the same rung.
    /// </summary>
    public static int Audience(HttpContext http) => Audience(Caller.From(http), Access.RoleOn(http));

    public static int Audience(Caller caller, MembershipRole? role) =>
        Math.Max(
            caller.Has(AppRoles.Administrator) ? 2 : caller.Has(AppRoles.RangeOperator) ? 1 : 0,
            role switch
            {
                MembershipRole.Owner or MembershipRole.Editor => 2,
                MembershipRole.Deployer => 1,
                _ => 0
            });

    /// <summary>An execution made before executions had their own record can't be run on a clock or have events: there is nowhere to say so.</summary>
    public static IResult NoRecord(Run run) =>
        ErrorResults.Conflict("NO_RECORD", $"{run.Name} was made before executions had their own Chronicle record, so it can only be torn down. Make a new execution.");
}

/// <summary>
/// On every execution route: a failed GraySpace call answers as a <see cref="GraySpaceError"/>, a Chronicle call as
/// CHRONICLE_FAILED with Chronicle's status, a refused timeline action as its own error; and, for the routes that change
/// something, only a person does it. The assistant reads executions; it never runs one.
/// </summary>
public sealed class ExecutionFilter(bool change) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (change && Caller.From(context.HttpContext).IsAgent)
            return ErrorResults.Forbidden("AGENT_CANNOT_EXECUTE", "Only a person runs an execution. Propose what to do; a person applies it.");
        try
        {
            return await next(context);
        }
        catch (GraySpaceException e)
        {
            return Results.Json(new GraySpaceError(e.Code, e.Message, e.Detail), statusCode: e.Status);
        }
        catch (ChronicleException e)
        {
            return Results.Json(new ApiError("CHRONICLE_FAILED", e.Message), statusCode: e.Status);
        }
        catch (TimelineException e)
        {
            return Results.Json(new ApiError(e.Code, e.Message), statusCode: e.Status);
        }
    }
}

public static class ExecutionFilters
{
    /// <summary>A route that reads an execution: the agent may.</summary>
    public static RouteHandlerBuilder ReadsExecution(this RouteHandlerBuilder builder) => builder.AddEndpointFilter(new ExecutionFilter(false));

    /// <summary>A route that changes an execution: a person only.</summary>
    public static RouteHandlerBuilder ChangesExecution(this RouteHandlerBuilder builder) => builder.AddEndpointFilter(new ExecutionFilter(true));
}
