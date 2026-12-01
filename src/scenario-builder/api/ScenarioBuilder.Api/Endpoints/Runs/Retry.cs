// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using ScenarioBuilder.Api.Domain;
using ScenarioBuilder.Api.Endpoints.Enclaves;
using ScenarioBuilder.Api.Endpoints.GraySpace;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.Runs;

/// <summary>
/// POST /scenarios/{id}/runs/{runId}/retry — a run halted on a failure carries on: a failed rollout is retried from the
/// stage it failed at, a failed destroy started again. 409 NOT_HALTED for a run that isn't stopped.
/// </summary>
public class RetryEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/scenarios/{id:int}/runs/{runId:int}/retry", async (int id, int runId, BuilderDb db, GraySpaceClient grayspace, RunReconciler reconciler, CancellationToken ct) =>
            {
                if (await RunRules.Find(db, id, runId, ct) is not { } run)
                    return RunRules.Missing(id, runId);
                if (!run.Halted)
                    return ErrorResults.Conflict("NOT_HALTED", $"{run.Name} isn't stopped on a failure, so there is nothing to retry.");
                if (run.State == RunState.Deploying && run.JobId is { } jobId)
                    run.JobId = EnclaveRules.JobOf(await grayspace.In(run.Deployment, HttpMethod.Post, $"jobs/{Uri.EscapeDataString(jobId)}/retry", null, ct)) ?? jobId;
                else
                    run.JobId = null;
                run.Halted = false;
                run.Problem = null;
                run.Updated = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                reconciler.Wake();
                return Results.Ok(RunView.From(run, await RunRules.Connected(db, ct)));
            })
            .AddEndpointFilter<GraySpaceFilter>().Requires(Need.DeployScenario).WithTags(tag);
}
