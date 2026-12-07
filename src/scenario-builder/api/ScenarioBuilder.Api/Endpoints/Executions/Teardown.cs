// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using ScenarioBuilder.Api.Domain;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.Executions;

/// <summary>
/// DELETE /scenarios/{id}/executions/{executionId} — tears the execution's network down: the steps cancel a rollout
/// still going, destroy the instance and the core, and remove the deployment. Asked of one halted on a failure, it
/// carries on from there (a failed destroy is started again). The execution stays, as its record, and its clock is left
/// as it is: end it first. 202, with the execution; asked again, the same. 409 NO_NETWORK for one without a network.
/// </summary>
public class TeardownEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapDelete("/scenarios/{id:int}/executions/{executionId:int}", async (int id, int executionId, HttpContext http, BuilderDb db,
                ChronicleClient chronicle, RunReconciler reconciler, CancellationToken ct) =>
            {
                if (await ExecutionRules.Find(db, id, executionId, ct) is not { } run)
                    return ExecutionRules.Missing(id, executionId);
                if (!run.Network)
                    return ErrorResults.Conflict("NO_NETWORK", $"{run.Name} has no network to tear down.");
                if (run.State != RunState.Removed)
                {
                    if (run.TeardownRequested is null)
                    {
                        run.TeardownRequested = DateTime.UtcNow;
                        run.TeardownBy = Caller.From(http).User;
                    }
                    if (run.Halted)
                    {
                        run.Halted = false;
                        if (run.State >= RunState.TearingDown)
                            run.JobId = null;   // the destroy failed: look again at what is deployed, and destroy it
                    }
                    run.Updated = DateTime.UtcNow;
                    await db.SaveChangesAsync(ct);
                    reconciler.Wake();
                }
                return Results.Json(await ExecutionRules.View(db, chronicle, run, ct), statusCode: StatusCodes.Status202Accepted);
            })
            .Requires(Need.DeployScenario).ChangesExecution().WithTags(tag);
}
