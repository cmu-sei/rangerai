// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using ScenarioBuilder.Api.Domain;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.Executions;

/// <summary>
/// GET /scenarios/{id}/executions/{executionId} — the execution, and what its deployment says now: the job it waits on
/// or last waited on, with its log, and the instance's manifest once it is live. When the deployment doesn't answer, the
/// execution comes back with why, in <c>unavailable</c>. The page polls it while the network is built.
/// </summary>
public class RetrieveEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}/executions/{executionId:int}", async (int id, int executionId, BuilderDb db, GraySpaceClient grayspace,
                ChronicleClient chronicle, CancellationToken ct) =>
            {
                if (await ExecutionRules.Find(db, id, executionId, ct) is not { } run)
                    return ExecutionRules.Missing(id, executionId);
                JsonNode? job = null, instance = null;
                string? log = null, unavailable = null;
                if (run.Network && run.State is not (RunState.Creating or RunState.Removed))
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
                return Results.Ok(new ExecutionDetail(await ExecutionRules.View(db, chronicle, run, ct), job, log, instance, unavailable));
            })
            .Requires(Need.ReadScenario).ReadsExecution().WithTags(tag);
}
