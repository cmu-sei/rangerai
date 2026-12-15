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
    /// <summary>
    /// Adds <paramref name="calls"/> up in the database, a row for each model and for each way of ending, so the
    /// calls themselves are never read: there can be very many.
    /// </summary>
    public static async Task<ModelUseView> Of(IQueryable<ModelCall> calls, CancellationToken ct)
    {
        var models = await calls.GroupBy(c => c.Model).Select(g => new
        {
            Model = g.Key,
            Calls = g.Count(),
            Retries = g.Sum(c => c.Attempts > 1 ? c.Attempts - 1 : 0),
            Input = g.Sum(c => (long)(c.InputTokens ?? 0)),
            Output = g.Sum(c => (long)(c.OutputTokens ?? 0)),
            CacheRead = g.Sum(c => (long)(c.CacheReadTokens ?? 0)),
            CacheWrite = g.Sum(c => (long)(c.CacheWriteTokens ?? 0)),
            Missing = g.Count(c => c.InputTokens == null && c.OutputTokens == null)
        }).ToListAsync(ct);
        var reasons = await calls.GroupBy(c => c.StopReason).Select(g => new { Reason = g.Key, Calls = g.Count() }).ToListAsync(ct);
        return new(
            models.Sum(m => m.Calls),
            models.Sum(m => m.Retries),
            [.. models.OrderByDescending(m => m.Calls).ThenBy(m => m.Model)
                .Select(m => new ModelUseByModel(m.Model, m.Calls, m.Input, m.Output, m.CacheRead, m.CacheWrite, m.Missing))],
            [.. reasons.OrderByDescending(r => r.Calls).ThenBy(r => r.Reason).Select(r => new StopReasonCount(r.Reason, r.Calls))]);
    }
}

/// <summary>GET /scenarios/{id}/model-use — the scenario's model calls, added up, for anyone who can read the scenario.</summary>
public class ModelUseEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}/model-use", async (int id, BuilderDb db, CancellationToken ct) =>
        {
            if (!await db.Scenarios.AnyAsync(s => s.Id == id, ct))
                return ScenarioState.Missing(id);
            return Results.Ok(await ModelUseView.Of(db.ModelCalls.AsNoTracking().Where(c => c.ScenarioId == id), ct));
        }).Requires(Need.ReadScenario).WithTags(tag);
}

/// <summary>GET /admin/model-use — every model call added up: all scenarios' and those made for none, such as a scenario type's draft.</summary>
public class AllModelUseEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/admin/model-use", async (BuilderDb db, CancellationToken ct) =>
            Results.Ok(await ModelUseView.Of(db.ModelCalls.AsNoTracking(), ct)))
            .Requires(Need.Administrator).WithTags(tag);
}
