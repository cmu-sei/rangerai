// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.GraySpace;

/// <summary>
/// GET /grayspace/calls — as an administrator: the calls Mission Control made to GraySpace, newest first, each with
/// what it sent and what GraySpace answered (secrets blanked). With <c>?scenario=</c>, those the scenario's requests
/// made and those that went to its deployment or one of its executions'; without, all of them. They are the last
/// 500, kept in memory: a restart empties them.
/// </summary>
public class CallsEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/grayspace/calls", async (int? scenario, int? limit, BuilderDb db, GraySpaceCallLog log, CancellationToken ct) =>
            {
                List<string>? deployments = null;
                if (scenario is { } id)
                {
                    deployments = await db.Runs.AsNoTracking().Where(r => r.ScenarioId == id && r.Deployment != "").Select(r => r.Deployment).ToListAsync(ct);
                    if (await db.Scenarios.AsNoTracking().Where(s => s.Id == id).Select(s => s.GraySpaceDeployment).FirstOrDefaultAsync(ct) is { Length: > 0 } own)
                        deployments.Add(own);
                }
                return Results.Ok(log.Read(scenario, deployments, Math.Clamp(limit ?? 200, 1, GraySpaceCallLog.Capacity)));
            })
            .Requires(Need.Administrator).WithTags(tag);
}
