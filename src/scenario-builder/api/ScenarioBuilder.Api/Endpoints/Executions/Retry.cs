// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using ScenarioBuilder.Api.Domain;
using ScenarioBuilder.Api.Endpoints.Enclaves;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.Executions;

/// <summary>
/// POST /scenarios/{id}/executions/{executionId}/retry — an execution whose network halted on a failure carries on: a
/// failed rollout is retried from the stage it failed at, a failed destroy started again. 409 NOT_HALTED for one that isn't stopped.
/// </summary>
public class RetryEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/scenarios/{id:int}/executions/{executionId:int}/retry", async (int id, int executionId, BuilderDb db, GraySpaceClient grayspace,
                ChronicleClient chronicle, RunReconciler reconciler, CancellationToken ct) =>
            {
                if (await ExecutionRules.Find(db, id, executionId, ct) is not { } run)
                    return ExecutionRules.Missing(id, executionId);
                if (!run.Halted)
                    return ErrorResults.Conflict("NOT_HALTED", $"{run.Name}'s network isn't stopped on a failure, so there is nothing to retry.");
                if (run.State == RunState.Deploying && run.JobId is { } jobId)
                    run.JobId = EnclaveRules.JobOf(await grayspace.In(run.Deployment, HttpMethod.Post, $"jobs/{Uri.EscapeDataString(jobId)}/retry", null, ct)) ?? jobId;
                else
                    run.JobId = null;
                run.Halted = false;
                run.Problem = null;
                run.Updated = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                reconciler.Wake();
                return Results.Ok(await ExecutionRules.View(db, chronicle, run, ct));
            })
            .Requires(Need.DeployScenario).ChangesExecution().WithTags(tag);
}
