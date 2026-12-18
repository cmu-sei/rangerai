// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using MissionControl.Api.Domain;

namespace MissionControl.Api.Infrastructure;

/// <summary>
/// Takes a scenario's review deployment off GraySpace once someone unticked it (or archived the scenario), one call at
/// a time as <see cref="RunSteps"/> tears an execution's down: whatever is deployed in it is destroyed
/// (DELETE /core?destroy_instances=true), then the empty deployment is removed and the scenario has none. A GraySpace
/// that doesn't answer, or is still destroying, only makes it wait for the next step.
/// </summary>
public sealed class ScenarioReview(BuilderDb db, GraySpaceClient grayspace, ILogger<ScenarioReview> log)
{
    /// <summary>Every scenario whose review deployment is being removed, one step further.</summary>
    public async Task AdvanceAll(CancellationToken ct)
    {
        var ids = await db.Scenarios.AsNoTracking().Where(s => s.GraySpaceRemoving).Select(s => s.Id).ToListAsync(ct);
        foreach (var id in ids)
            await Advance(id, ct);
    }

    /// <summary>One step of the removal; what it is waiting on when it isn't done, null when the deployment is gone (or was never being removed).</summary>
    public async Task<string?> Advance(int scenarioId, CancellationToken ct)
    {
        var scenario = await db.Scenarios.AsNoTracking().Where(s => s.Id == scenarioId).Select(s => new { s.GraySpaceDeployment, s.GraySpaceRemoving }).FirstOrDefaultAsync(ct);
        if (scenario is not { GraySpaceRemoving: true })
            return null;
        try
        {
            if (scenario.GraySpaceDeployment is not { Length: > 0 } deployment || await Step(deployment, ct))
            {
                await Gone(scenarioId, scenario.GraySpaceDeployment, ct);
                return null;
            }
            return "GraySpace is destroying what was deployed there.";
        }
        catch (GraySpaceException e)
        {
            log.LogInformation("Scenario {Scenario}'s review deployment {Deployment} is not removed yet: {Problem}", scenarioId, scenario.GraySpaceDeployment, e.Message);
            return e.Message;
        }
    }

    /// <summary>Whether the deployment is gone after this step: removed now, or not there to begin with.</summary>
    private async Task<bool> Step(string deployment, CancellationToken ct)
    {
        JsonNode? core;
        try
        {
            core = await grayspace.CoreIn(deployment, HttpMethod.Get, "", null, ct);
        }
        catch (GraySpaceException e) when (e.Upstream == StatusCodes.Status404NotFound)
        {
            return true;   // no such deployment
        }
        var instances = await grayspace.In(deployment, HttpMethod.Get, "instances", null, ct) as JsonArray ?? [];
        if ((string?)core?["status"] != "not_deployed" || instances.Count > 0)
        {
            // Answers 409 while a job is still going, the destroy it started last time among them: tried again then.
            await grayspace.CoreIn(deployment, HttpMethod.Delete, "?destroy_instances=true", null, ct);
            return false;
        }
        try
        {
            await grayspace.AtServer(HttpMethod.Delete, $"deployments/{Uri.EscapeDataString(deployment)}", null, ct);
        }
        catch (GraySpaceException e) when (e.Upstream == StatusCodes.Status404NotFound)
        {
            // Removed already.
        }
        return true;
    }

    /// <summary>
    /// The scenario has no deployment, and its enclave no trial instance or job: they were in it. Only while the scenario
    /// still names <paramref name="deployment"/> as being removed: another step may have finished first and a person
    /// ticked review again since, and that new deployment is not this one.
    /// </summary>
    private async Task Gone(int scenarioId, string? deployment, CancellationToken ct)
    {
        if (await db.Scenarios.Where(s => s.Id == scenarioId && s.GraySpaceRemoving && s.GraySpaceDeployment == deployment)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.GraySpaceDeployment, (string?)null).SetProperty(x => x.GraySpaceRemoving, false), ct) == 0)
            return;
        await db.Enclaves.Where(e => e.ScenarioId == scenarioId)
            .ExecuteUpdateAsync(e => e.SetProperty(x => x.InstanceId, (string?)null).SetProperty(x => x.JobId, (string?)null), ct);
    }

    /// <summary>Starts the removal: nothing more goes to the deployment, and the steps take it down. False when the scenario has none.</summary>
    public async Task<bool> Remove(int scenarioId, CancellationToken ct) =>
        await db.Scenarios.Where(s => s.Id == scenarioId && s.GraySpaceDeployment != null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.GraySpaceRemoving, true), ct) > 0;
}
