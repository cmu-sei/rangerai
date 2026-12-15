// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MissionControl.Api.Domain;
using MissionControl.Api.Endpoints.Scenarios;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Executions;

/// <summary>
/// One answer or draft that changed since the previous execution was made (or, before the first, since the scenario
/// was): what it was then, what it is now, and who changed it last, whether as a person or through the agent, and when. Type is answer, draft or update (to a new version of the scenario type).
/// </summary>
public record ExecutionChange(string Target, string Label, string Type, JsonNode? Before, JsonNode? After, string By, Via Via, DateTime Time);

public record PreviousExecution(int Id, string Name, int? ScenarioVersion, DateTime Created);

/// <summary>How much one stage still lacks: its title, and how many of its questions are open and drafts unwritten.</summary>
public record StageLacks(int Stage, string Title, int Questions, int Drafts);

/// <summary>
/// What an execution would be made from, for a person to look at before making one. <see cref="BasedOn"/> names the
/// scenario as it was read (<see cref="ExecutionBasis"/>); it means nothing to a caller, who sends it back with the
/// execution, so one made after anything changed is refused. <see cref="Stops"/> refuse it; <see cref="Lacks"/> (the
/// open questions and missing drafts of every stage, the ones not open yet too, counted by stage in
/// <see cref="LacksByStage"/>) and <see cref="Warnings"/> don't. <see cref="Changes"/> is what changed since
/// <see cref="Previous"/>, answer by answer, or with no execution yet everything recorded since the scenario was made;
/// <see cref="Version"/> is the version the execution would carry, which goes up when there is a change to list or
/// another network (and once after an execution made before its edit was kept).
/// </summary>
public record ExecutionPreviewView(string BasedOn, string Status, int Version, bool CanExecute, IReadOnlyList<Finding> Stops, IReadOnlyList<Finding> Lacks,
    IReadOnlyList<StageLacks> LacksByStage, IReadOnlyList<Finding> Warnings, PreviousExecution? Previous, IReadOnlyList<ExecutionChange> Changes,
    bool NetworkChanged, ChronicleStatus Chronicle);

/// <summary>
/// GET /scenarios/{id}/executions/preview — what an execution made now would be made from. Nothing is asked of
/// GraySpace, and of Chronicle only while the scenario's record is what stops the execution, to see whether it still does. What the checks found (the stops and the warnings) and what changed (each answer as it was and as it
/// is) are given to the scenario's designers and those who may execute it (<see cref="Access.SeesFindings"/>); for
/// anyone else both are empty.
/// </summary>
public class PreviewEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}/executions/preview", async (int id, HttpContext http, ScenarioTypeCatalog scenarioTypes, BuilderDb db,
                IOptions<ChronicleOptions> chronicle, KeyedLocks locks, ScenarioRecord record, CancellationToken ct) =>
            {
                var shown = Access.SeesFindings(http);
                // A stop that comes from the record lasts until the record is read again, and the app that caused it
                // tells nobody when it lets go: so while there is one, the record is read again here, in the scenario's
                // turn as every write of it is. Only if that is quick: when someone has the turn, or Chronicle doesn't
                // answer within a few seconds or can't be asked, the stop stands as it was last found.
                if (shown && RecordNote.Read(await db.Scenarios.AsNoTracking().Where(s => s.Id == id).Select(s => s.ChronicleNotes).FirstOrDefaultAsync(ct))
                        .Any(n => n.Code == RecordNote.NamesRemoved))
                {
                    using var turn = locks.TryHold(KeyedLocks.Scenario(id));
                    using var quick = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    quick.CancelAfter(RecordPatience);
                    try
                    {
                        if (turn is not null)
                            await record.WriteRead(id, quick.Token);
                    }
                    catch (Exception e) when (e is ChronicleException or ScenarioTypeUnpublishedException || (e is OperationCanceledException && !ct.IsCancellationRequested))
                    {
                    }
                }
                if (await ScenarioState.Load(db, scenarioTypes, id, ct) is not { } state)
                    return ScenarioState.Missing(id);
                var scenario = state.Scenario;
                var enclave = await db.Enclaves.AsNoTracking().FirstOrDefaultAsync(e => e.ScenarioId == id, ct);
                // After the scenario was read, so what is shown is never newer than what basedOn names.
                var basis = await ExecutionPreview.Basis(db, scenario, enclave, ct);
                var findings = ExecuteGate.Findings(state.ScenarioType, scenario, state.Decisions, state.Enclave);
                var notes = RecordNote.Read(scenario.ChronicleNotes).ToLookup(n => n.Code == RecordNote.NamesRemoved,
                    n => new Finding(n.Code == RecordNote.NamesRemoved ? Finding.Stop : Finding.Warning, n.Code, n.Message, scenario.Stage));
                // With what the record was last found to hold that Chronicle won't seed an execution from.
                List<Finding> stops = [.. ExecuteGate.Stops(findings), .. notes[true]];
                // What a check found quotes the answer it is about, and what changed carries each answer whole: for the
                // designers and those who may execute, as in /progress. Anyone else is told whether it can be executed,
                // what it lacks and the version it would carry, which quote nothing.
                var lacks = Ledger.Lacks(state.ScenarioType, scenario, state.Decisions);
                var previous = await db.Runs.AsNoTracking().Where(r => r.ScenarioId == id).OrderByDescending(r => r.Id).FirstOrDefaultAsync(ct);
                var changes = ExecutionPreview.Changes(state.ScenarioType, await ExecutionPreview.EditsSince(db, id, previous, basis.Edit, ct));
                var networkChanged = ExecutionPreview.NetworkChanged(previous, state.ScenarioType.Topology, enclave?.Spec);
                return Results.Ok(new ExecutionPreviewView(
                    basis.Token,
                    ScenarioDocument.Status(state.ScenarioType, scenario, state.Decisions, state.Enclave),
                    ExecutionPreview.Version(scenario, previous, changes.Count > 0 || networkChanged),
                    stops.Count == 0, shown ? stops : [], lacks,
                    state.ScenarioType.Stages.Select(s => new StageLacks(s.Number, s.Title,
                            lacks.Count(f => f.Stage == s.Number && f.Code == Finding.QuestionOpen), lacks.Count(f => f.Stage == s.Number && f.Code == Finding.DraftMissing)))
                        .Where(s => s.Questions + s.Drafts > 0).ToList(),
                    // With what the record was last found to keep that the scenario no longer has: only the record shows it.
                    shown ? [.. ExecuteGate.Warnings(findings), .. notes[false]] : [],
                    previous is null ? null : new PreviousExecution(previous.Id, previous.Name, previous.ScenarioVersion, previous.Started),
                    shown ? changes : [], networkChanged, ChronicleStatus.Of(scenario, chronicle.Value)));
            })
            .Requires(Need.ReadScenario).ReadsExecution().WithTags(tag);

    /// <summary>How long the preview waits for Chronicle when it reads a record again to see whether it still stops the execution.</summary>
    private static readonly TimeSpan RecordPatience = TimeSpan.FromSeconds(3);
}

/// <summary>
/// One reading of what an execution is made from, small enough to compare: the scenario's
/// <see cref="Scenario.Revision"/>, which every route that changes an answer, a draft, the enclave, the name, the members
/// or the open stage moves on; its latest edit to an answer or a draft, which is saved with the answer itself; and its
/// name and enclave as they were read; and what its record was last found to keep that the scenario no longer has
/// (<see cref="Scenario.ChronicleNotes"/>), which the preview shows. <see cref="Token"/> is what a caller is given and sends back, as it is: it is
/// compared and never read.
/// </summary>
public sealed record ExecutionBasis(int Revision, int Edit, string Name, string? EnclaveSpec, string? Notes = null)
{
    public string Token
    {
        get
        {
            var content = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{Name}\n{EnclaveSpec}\n{Notes}"));
            return $"{Revision}.{Edit}.{Convert.ToHexString(content, 0, 6).ToLowerInvariant()}";
        }
    }
}

/// <summary>What an execution would be made from, and what changed in a scenario since one was made, read from its <see cref="Edit"/> log.</summary>
public static class ExecutionPreview
{
    /// <summary>The scenario's latest edit to an answer or a draft, or 0 when it has none. Handing decisions over isn't one.</summary>
    public static async Task<int> LatestEdit(BuilderDb db, int scenarioId, CancellationToken ct) =>
        await db.Edits.Where(e => e.ScenarioId == scenarioId && e.Target != DelegationEndpoint.Target).MaxAsync(e => (int?)e.Id, ct) ?? 0;

    /// <summary>
    /// The reading <paramref name="scenario"/> and <paramref name="enclave"/> belong to. Call it after they, and the
    /// answers, were read: the revision and the latest edit are read here, last, so a basis that equals an earlier one
    /// says nothing changed between the two, and what was read before this is what the earlier one named.
    /// </summary>
    public static async Task<ExecutionBasis> Basis(BuilderDb db, Scenario scenario, Enclave? enclave, CancellationToken ct) =>
        new(await ScenarioRecord.Revision(db, scenario.Id, ct) ?? 0, await LatestEdit(db, scenario.Id, ct), scenario.Name, enclave?.Spec, RecordNote.Shown(scenario.ChronicleNotes));

    /// <summary>
    /// The edits to answers and drafts after <paramref name="execution"/> was made, oldest first: those after the edit it
    /// was made on, or, for one from before that was kept, after its time; with no execution, every edit since the
    /// scenario was made. None later than <paramref name="upTo"/>, the edit of the reading asked about. Handing
    /// decisions over isn't one.
    /// </summary>
    public static async Task<List<Edit>> EditsSince(BuilderDb db, int scenarioId, Run? execution, int upTo, CancellationToken ct)
    {
        var edits = db.Edits.AsNoTracking().Where(e => e.ScenarioId == scenarioId && e.Target != DelegationEndpoint.Target && e.Id <= upTo);
        if (execution is not null)
            edits = execution.ScenarioEdit is { } on ? edits.Where(e => e.Id > on) : edits.Where(e => e.Time > execution.Started);
        return await edits.OrderBy(e => e.Id).ToListAsync(ct);
    }

    /// <summary>
    /// Whether an execution with the enclave <paramref name="spec"/> has another network than <paramref name="previous"/>,
    /// the one before it: another enclave, or a network where that one had none. The preview and the execution both ask
    /// here, both with the enclave as it is stored, so the version one promises is the version the other records. What
    /// making an execution repairs in the enclave (a name GraySpace takes, an image a role runs on) is saved as the stored
    /// enclave and isn't counted as another network, then or after.
    /// </summary>
    public static bool NetworkChanged(Run? previous, bool network, string? spec) =>
        previous is not null && network && spec is not null && (!previous.Network || spec != previous.Spec);

    /// <summary>
    /// The version an execution carries: the last one's, or the next when it is the first or is made from something else
    /// (<paramref name="changed"/>: a change the preview lists, or another network). An answer changed and changed back
    /// is no change, here as in the list. After an execution from before the edit it was made on was kept
    /// (<see cref="Run.ScenarioEdit"/>), what changed up to it can't be told, so the version moves on, once.
    /// </summary>
    public static int Version(Scenario scenario, Run? previous, bool changed) =>
        previous is { ScenarioEdit: not null } && scenario.Version is { } last && !changed ? last : (scenario.Version ?? 0) + 1;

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
