// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MissionControl.Api.Domain;
using MissionControl.Api.Endpoints.Scenarios;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Executions;

/// <summary>
/// One answer or draft that changed since the previous execution was made: what it was then, what it is now, and who
/// changed it last, and when. Type is answer, draft or update (to a new version of the scenario type).
/// </summary>
public record ExecutionChange(string Target, string Label, string Type, JsonNode? Before, JsonNode? After, string By, Via Via, DateTime Time);

public record PreviousExecution(int Id, string Name, int? ScenarioVersion, DateTime Created);

/// <summary>
/// What an execution would be made from, for a person to look at before making one. <see cref="BasedOn"/> is the
/// scenario's latest edit (0 for none), sent back with the execution so one made after a later edit is refused.
/// <see cref="Stops"/> refuse it; <see cref="Lacks"/> (open questions, missing drafts) and <see cref="Warnings"/> don't.
/// <see cref="Changes"/> is what changed since <see cref="Previous"/>, answer by answer; <see cref="Version"/> is the
/// version the execution would carry.
/// </summary>
public record ExecutionPreviewView(int BasedOn, string Status, int Version, bool CanExecute, IReadOnlyList<Finding> Stops, IReadOnlyList<Finding> Lacks,
    IReadOnlyList<Finding> Warnings, PreviousExecution? Previous, IReadOnlyList<ExecutionChange> Changes, bool NetworkChanged, ChronicleStatus Chronicle);

/// <summary>GET /scenarios/{id}/executions/preview — what an execution made now would be made from. Nothing is asked of Chronicle or GraySpace.</summary>
public class PreviewEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}/executions/preview", async (int id, ScenarioTypeCatalog scenarioTypes, BuilderDb db, ExecuteChecks checks,
                IOptions<ChronicleOptions> chronicle, CancellationToken ct) =>
            {
                if (await ScenarioState.Load(db, scenarioTypes, id, ct) is not { } state)
                    return ScenarioState.Missing(id);
                var scenario = state.Scenario;
                var findings = checks.Findings(state.ScenarioType, scenario, state.Decisions, state.Enclave);
                var stops = ExecuteGate.Stops(findings);
                var previous = await db.Runs.AsNoTracking().Where(r => r.ScenarioId == id).OrderByDescending(r => r.Id).FirstOrDefaultAsync(ct);
                var edits = previous is null ? [] : await ExecutionPreview.EditsSince(db, previous, ct);
                var networkChanged = previous is { Network: true } && state.ScenarioType.Topology
                    && (await db.Enclaves.AsNoTracking().FirstOrDefaultAsync(e => e.ScenarioId == id, ct))?.Spec is { } spec && spec != previous.Spec;
                var changed = edits.Count > 0 || networkChanged;
                return Results.Ok(new ExecutionPreviewView(
                    await ExecutionPreview.LatestEdit(db, id, ct),
                    ScenarioDocument.Status(state.ScenarioType, scenario, state.Decisions),
                    previous is not null && scenario.Version is { } last && !changed ? last : (scenario.Version ?? 0) + 1,
                    stops.Count == 0, stops, ExecuteGate.Lacks(findings), ExecuteGate.Warnings(findings),
                    previous is null ? null : new PreviousExecution(previous.Id, previous.Name, previous.ScenarioVersion, previous.Started),
                    ExecutionPreview.Changes(state.ScenarioType, edits), networkChanged, ChronicleStatus.Of(scenario, chronicle.Value)));
            })
            .Requires(Need.ReadScenario).ReadsExecution().WithTags(tag);
}

/// <summary>What changed in a scenario since an execution was made, read from its <see cref="Edit"/> log.</summary>
public static class ExecutionPreview
{
    /// <summary>The scenario's latest edit, or 0 when it has none.</summary>
    public static async Task<int> LatestEdit(BuilderDb db, int scenarioId, CancellationToken ct) =>
        await db.Edits.Where(e => e.ScenarioId == scenarioId).MaxAsync(e => (int?)e.Id, ct) ?? 0;

    /// <summary>
    /// The edits to answers and drafts after <paramref name="execution"/> was made, oldest first: those after the edit it
    /// was made on, or, for one from before that was kept, after its time. Handing decisions over isn't one.
    /// </summary>
    public static async Task<List<Edit>> EditsSince(BuilderDb db, Run execution, CancellationToken ct)
    {
        var edits = db.Edits.AsNoTracking().Where(e => e.ScenarioId == execution.ScenarioId && e.Target != DelegationEndpoint.Target);
        edits = execution.ScenarioEdit is { } on ? edits.Where(e => e.Id > on) : edits.Where(e => e.Time > execution.Started);
        return await edits.OrderBy(e => e.Id).ToListAsync(ct);
    }

    /// <summary>Whether <paramref name="next"/> would be made from something else than <paramref name="previous"/> was: an edit since, or another network.</summary>
    public static async Task<bool> Changed(BuilderDb db, Run previous, Run next, CancellationToken ct) =>
        (next.Network && next.Spec != previous.Spec) || (await EditsSince(db, previous, ct)).Count > 0;

    /// <summary>One change for each answer or draft: from what it was before the first edit to what the last left, leaving out any that ended as it began.</summary>
    public static List<ExecutionChange> Changes(ScenarioType scenarioType, IReadOnlyList<Edit> edits)
    {
        var drafts = scenarioType.Drafts.Select(d => d.Field).ToHashSet();
        return edits.GroupBy(e => e.Target)
            .Select(g => (First: g.First(), Last: g.Last()))
            .Where(c => c.First.Before != c.Last.After)
            .OrderBy(c => c.Last.Id)
            .Select(c => new ExecutionChange(
                c.Last.Target,
                scenarioType.Find(c.Last.Target)?.Question.Label ?? c.Last.Target,
                c.Last.Target == ScenarioTypeUpdateApplyEndpoint.Target ? "update" : drafts.Contains(c.Last.Target) ? "draft" : "answer",
                Parse(c.First.Before), Parse(c.Last.After), c.Last.By, c.Last.Via, c.Last.Time))
            .ToList();
    }

    private static JsonNode? Parse(string? json) => json is null ? null : JsonNode.Parse(json);
}
