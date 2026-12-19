// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using MissionControl.Api.Endpoints.GraySpace;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Enclaves;

/// <summary>
/// Whether the scenario's network is on GraySpace for review, apart from any execution's: <c>state</c> is <c>off</c>
/// (the default: nothing of the scenario's is on GraySpace), <c>on</c> (it has a deployment, <c>deployment</c>, to
/// check, plan and try the network in) or <c>removing</c> (it is being taken down; <c>waiting</c> says on what).
/// <c>shared</c> when the connection names one deployment for everything, which is then always on.
/// </summary>
public record ReviewView(string State, string? Deployment, string? Waiting, bool Shared)
{
    public bool Deployed => State == "on";

    public static async Task<ReviewView?> Of(BuilderDb db, GraySpaceClient grayspace, int scenarioId, CancellationToken ct, string? waiting = null)
    {
        var scenario = await db.Scenarios.AsNoTracking().Where(s => s.Id == scenarioId).Select(s => new { s.GraySpaceDeployment, s.GraySpaceRemoving }).FirstOrDefaultAsync(ct);
        if (scenario is null)
            return null;
        if (await grayspace.Shared(ct))
            return new("on", null, null, true);
        return scenario.GraySpaceDeployment is not { Length: > 0 } deployment ? new("off", null, null, false)
            : scenario.GraySpaceRemoving ? new("removing", deployment, waiting, false)
            : new("on", deployment, null, false);
    }
}

/// <summary>What PUT /scenarios/{id}/enclave/review takes: whether the scenario's network is deployed for review.</summary>
public record ReviewSetting(bool Deployed);

/// <summary>GET /scenarios/{id}/enclave/review — whether the scenario has a GraySpace deployment of its own for review.</summary>
public class ReviewEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}/enclave/review", async (int id, BuilderDb db, GraySpaceClient grayspace, CancellationToken ct) =>
                await ReviewView.Of(db, grayspace, id, ct) is { } view ? Results.Ok(view) : ScenarioState.Missing(id))
            .Requires(Need.ReadScenario).WithTags(tag);
}

/// <summary>
/// PUT /scenarios/{id}/enclave/review — a person asks for the scenario's network on GraySpace before any execution
/// (<c>deployed: true</c> makes its deployment, empty until something is deployed in it), or takes it off again
/// (<c>false</c>: whatever was deployed there is destroyed, then the deployment is removed; the answer is
/// <c>removing</c> until GraySpace is done, and GET says when). Executions never need it: each deploys its own.
/// </summary>
public class SetReviewEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPut("/scenarios/{id:int}/enclave/review", async (int id, ReviewSetting body, BuilderDb db, GraySpaceClient grayspace, ScenarioReview review,
                RunReconciler reconciler, KeyedLocks locks, CancellationToken ct) =>
            {
                using var turn = await locks.Hold(KeyedLocks.Scenario(id), ct);
                if (await ReviewView.Of(db, grayspace, id, ct) is not { } now)
                    return ScenarioState.Missing(id);
                if (now.Shared)
                    return Results.Ok(now);
                string? waiting = null;
                if (body.Deployed)
                {
                    if (now.State == "removing")
                        return ErrorResults.Conflict("REVIEW_REMOVING",
                            "This scenario's network is still being taken off GraySpace. Deploy it for review again once that is done.");
                    await grayspace.MakeReview(id, ct);
                }
                else if (await review.Remove(id, ct))
                {
                    waiting = await review.Advance(id, ct);
                    reconciler.Wake();
                }
                return Results.Ok(await ReviewView.Of(db, grayspace, id, ct, waiting));
            })
            .AddEndpointFilter<GraySpaceFilter>().Requires(Need.DeployScenario).WithTags(tag);
}
