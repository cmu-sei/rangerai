// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ScenarioBuilder.Api.Domain;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.Runs;

/// <summary>
/// A run of the scenario: its GraySpace deployment and that deployment's base URL (what GHOSTS and others take as their
/// GraySpace address), what it deploys, where it is, and why it hasn't moved on, if it hasn't.
/// </summary>
public record RunView(int Id, string Name, string Deployment, string? Url, string Enclave, string? EnclaveVersion, string Prefix,
    string CoreVersion, string CoreScope, RunState State, string? JobId, string? Problem, bool Halted,
    string StartedBy, DateTime Started, DateTime Updated, string? TeardownBy, DateTime? TeardownRequested, DateTime? Ended)
{
    /// <param name="connected">The connection's address, for the deployment's URL; none while GraySpace isn't connected.</param>
    public static RunView From(Run r, string? connected) =>
        new(r.Id, r.Name, r.Deployment, connected is null || r.Deployment.Length == 0 ? null : GraySpaceClient.DeploymentUrl(connected, r.Deployment),
            r.Enclave, r.EnclaveVersion, r.Prefix, r.CoreVersion, r.CoreScope, r.State, r.JobId, r.Problem, r.Halted,
            r.StartedBy, r.Started, r.Updated, r.TeardownBy, r.TeardownRequested, r.Ended);
}

/// <summary>A run, and what its deployment says now: the job it waits on (and its log so far), and its instance once it is live.</summary>
public record RunDetail(RunView Run, JsonNode? Job, string? Log, JsonNode? Instance, string? Unavailable);

public static class RunRules
{
    public static async Task<Run?> Find(BuilderDb db, int scenarioId, int runId, CancellationToken ct) =>
        await db.Runs.FirstOrDefaultAsync(r => r.Id == runId && r.ScenarioId == scenarioId, ct);

    public static IResult Missing(int scenarioId, int runId) =>
        ErrorResults.NotFound("RUN_UNKNOWN", $"Scenario {scenarioId} has no run {runId}.");

    /// <summary>The connection's address, or null while GraySpace isn't connected.</summary>
    public static async Task<string?> Connected(BuilderDb db, CancellationToken ct) =>
        (await db.GraySpaceConnections.AsNoTracking().FirstOrDefaultAsync(ct))?.Url;

    /// <summary>Runs still on GraySpace, anywhere: the connection can't move or go while there are any.</summary>
    public static async Task<List<Run>> Active(BuilderDb db, CancellationToken ct) =>
        await db.Runs.AsNoTracking().Where(r => r.State != RunState.Removed).OrderBy(r => r.Id).ToListAsync(ct);

    public static IResult ActiveRuns(List<Run> active, string doing) =>
        ErrorResults.Conflict("RUNS_ON_GRAYSPACE",
            $"{active.Count} run(s) still have a deployment on GraySpace ({string.Join(", ", active.Select(r => $"{r.Name}: {r.Deployment}"))}). " +
            $"Tear them down before you {doing}, or they can't be.");
}
