// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using ScenarioBuilder.Api.Domain;
using ScenarioBuilder.Api.Endpoints.GraySpace;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.Runs;

/// <summary>
/// DELETE /scenarios/{id}/runs/{runId} — tears the run down: the run steps cancel a rollout still going, destroy the
/// instance and the core, and remove the deployment. Asked of a run halted on a failure, it carries on from there (a
/// failed destroy is started again). The run stays, as its record. 202, with the run; asked again, the same.
/// </summary>
public class TeardownEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapDelete("/scenarios/{id:int}/runs/{runId:int}", async (int id, int runId, HttpContext http, BuilderDb db, RunReconciler reconciler, CancellationToken ct) =>
            {
                if (await RunRules.Find(db, id, runId, ct) is not { } run)
                    return RunRules.Missing(id, runId);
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
                return Results.Json(RunView.From(run, await RunRules.Connected(db, ct)), statusCode: StatusCodes.Status202Accepted);
            })
            .AddEndpointFilter<GraySpaceFilter>().Requires(Need.DeployScenario).WithTags(tag);
}
