// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Scenarios;

/// <summary>
/// One model's calls and the tokens its provider counted. Input is everything the model read; CacheRead and CacheWrite
/// are the parts of it read from and written to a cache. Missing is how many of the calls came with no counts, so
/// the totals are known to be short by those.
/// </summary>
public record ModelUseByModel(string Model, int Calls, long Input, long Output, long CacheRead, long CacheWrite, int Missing);

/// <summary>How many calls ended this way: the model's finish_reason, or error, timeout, cancelled or none.</summary>
public record StopReasonCount(string Reason, int Calls);

/// <summary>What the model was used for: calls, how many were made again after a busy provider, tokens by model, and how calls ended.</summary>
public record ModelUseView(int Calls, int Retries, IReadOnlyList<ModelUseByModel> ByModel, IReadOnlyList<StopReasonCount> StopReasons)
{
    public static ModelUseView Of(IReadOnlyCollection<ModelCall> calls) => new(
        calls.Count,
        calls.Sum(c => Math.Max(0, c.Attempts - 1)),
        [.. calls.GroupBy(c => c.Model).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => new ModelUseByModel(
            g.Key, g.Count(),
            g.Sum(c => (long)(c.InputTokens ?? 0)), g.Sum(c => (long)(c.OutputTokens ?? 0)),
            g.Sum(c => (long)(c.CacheReadTokens ?? 0)), g.Sum(c => (long)(c.CacheWriteTokens ?? 0)),
            g.Count(c => c.InputTokens is null && c.OutputTokens is null)))],
        [.. calls.GroupBy(c => c.StopReason).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => new StopReasonCount(g.Key, g.Count()))]);
}

/// <summary>GET /scenarios/{id}/model-use — the scenario's model calls, added up, for anyone who can read the scenario.</summary>
public class ModelUseEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}/model-use", async (int id, BuilderDb db, CancellationToken ct) =>
        {
            if (!await db.Scenarios.AnyAsync(s => s.Id == id, ct))
                return ScenarioState.Missing(id);
            return Results.Ok(ModelUseView.Of(await db.ModelCalls.AsNoTracking().Where(c => c.ScenarioId == id).ToListAsync(ct)));
        }).Requires(Need.ReadScenario).WithTags(tag);
}

/// <summary>GET /admin/model-use — every model call added up: all scenarios' and those made for none, such as a scenario type's draft.</summary>
public class AllModelUseEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/admin/model-use", async (BuilderDb db, CancellationToken ct) =>
            Results.Ok(ModelUseView.Of(await db.ModelCalls.AsNoTracking().ToListAsync(ct))))
            .Requires(Need.Administrator).WithTags(tag);
}
