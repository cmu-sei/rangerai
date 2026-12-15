// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using MissionControl.Api.Endpoints.GraySpace;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Enclaves;

/// <summary>The enclave, its last instance and last job as GraySpace reports them, and the job's log so far.</summary>
public record FollowView(EnclaveView Enclave, JsonNode? Instance, JsonNode? Job, string? Log);

/// <summary>GET /scenarios/{id}/enclave/instance — what GraySpace says of the scenario's last instance and job; the page polls it while a job runs. A Participant is refused, as for the enclave.</summary>
public class FollowEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}/enclave/instance", async (int id, HttpContext http, BuilderDb db, GraySpaceClient grayspace, AsBuiltRelay relay, CancellationToken ct) =>
            {
                if (await EnclaveRules.Find(db, id, ct) is not { } enclave)
                    return ScenarioState.Missing(id);
                if (!Access.SeesFindings(http))
                    return Access.NotForParticipants("The enclave's instance");
                JsonNode? instance = null;
                if (enclave.InstanceId is { } instanceId)
                    try
                    {
                        instance = await grayspace.Get($"instances/{Uri.EscapeDataString(instanceId)}", ct);
                    }
                    catch (GraySpaceException e) when (e.Upstream == StatusCodes.Status404NotFound)
                    {
                        // A rollout names its instance before it builds it: the core comes first.
                    }
                JsonNode? job = null;
                string? log = null;
                if (enclave.JobId is { } jobId)
                {
                    job = await grayspace.Get($"jobs/{Uri.EscapeDataString(jobId)}", ct);
                    log = await grayspace.Text(HttpMethod.Get, $"jobs/{Uri.EscapeDataString(jobId)}/log?follow=false", null, ct);
                }
                if (await db.Scenarios.FindAsync([id], ct) is { } scenario)
                    await relay.Followed(scenario.Slug, EnclaveRules.Spec(enclave), enclave.Version, instance, job, ct);
                return Results.Ok(new FollowView(EnclaveView.From(enclave), instance, job, log));
            })
            .AddEndpointFilter<GraySpaceFilter>().Requires(Need.ReadScenario).WithTags(tag);
}
