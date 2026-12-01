// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using ScenarioBuilder.Api.Domain;
using ScenarioBuilder.Api.Endpoints.GraySpace;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.Runs;

/// <summary>
/// GET /scenarios/{id}/runs/{runId} — the run, and what its deployment says now: the job it waits on or last waited on,
/// with its log, and the instance's manifest once it is live. When the deployment doesn't answer, the run comes back
/// with why, in <c>unavailable</c>. The page polls it while the run moves.
/// </summary>
public class RetrieveEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}/runs/{runId:int}", async (int id, int runId, BuilderDb db, GraySpaceClient grayspace, CancellationToken ct) =>
            {
                if (await RunRules.Find(db, id, runId, ct) is not { } run)
                    return RunRules.Missing(id, runId);
                JsonNode? job = null, instance = null;
                string? log = null, unavailable = null;
                if (run.State is not (RunState.Creating or RunState.Removed))
                {
                    try
                    {
                        if (run.JobId is { } jobId)
                        {
                            job = await grayspace.In(run.Deployment, HttpMethod.Get, $"jobs/{Uri.EscapeDataString(jobId)}", null, ct);
                            log = await grayspace.TextIn(run.Deployment, HttpMethod.Get, $"jobs/{Uri.EscapeDataString(jobId)}/log?follow=false", null, ct);
                        }
                        if (run.State == RunState.Live)
                            instance = await grayspace.In(run.Deployment, HttpMethod.Get, $"instances/{Uri.EscapeDataString(run.Prefix)}", null, ct);
                    }
                    catch (GraySpaceException e)
                    {
                        unavailable = e.Message;
                    }
                }
                return Results.Ok(new RunDetail(RunView.From(run, await RunRules.Connected(db, ct)), job, log, instance, unavailable));
            })
            .AddEndpointFilter<GraySpaceFilter>().Requires(Need.ReadScenario).WithTags(tag);
}
