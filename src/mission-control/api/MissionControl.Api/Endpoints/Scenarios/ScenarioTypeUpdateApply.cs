// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Scenarios;

/// <summary>The version the owner reviewed, so a newer publish since then isn't applied unseen.</summary>
public record ApplyScenarioTypeUpdate(string? Version);

/// <summary>
/// POST /scenarios/{id}/scenario-type-update — moves the scenario to the latest published version of its scenario type, as the preview
/// says: answers carry over, dropped ones are logged with their old value, and pending proposals on dropped questions
/// are discarded. The owner's call, as a person.
/// </summary>
public class ScenarioTypeUpdateApplyEndpoint : IEndpoint
{
    /// <summary>The log target that records an update.</summary>
    public const string Target = "scenario type version";   // one of ScenarioType.LogNames

    /// <summary>The question older versions asked about groups of simulated users, answered in a sentence.</summary>
    private const string SimulatedUsers = "simulatedUsers";

    /// <summary>The names in the scenario's organizations answer ("Harrow Port Authority: friendly" is Harrow Port Authority).</summary>
    private static List<string> Organizations(IReadOnlyList<Decision> decisions) =>
        decisions.FirstOrDefault(d => d.QuestionId == "organizations" && !d.NotApplicable) is { } answer && JsonNode.Parse(answer.Value) is JsonArray list
            ? list.Select(i => i is JsonValue v && v.TryGetValue(out string? s) ? s.Split(':')[0].Trim() : null).OfType<string>().Where(s => s.Length > 0).ToList()
            : [];

    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/scenarios/{id:int}/scenario-type-update",
            async (int id, ApplyScenarioTypeUpdate body, HttpContext http, ScenarioTypeCatalog scenarioTypes, BuilderDb db, CancellationToken ct) =>
            {
                var state = await ScenarioState.Load(db, scenarioTypes, id, ct);
                if (state is null)
                    return ScenarioState.Missing(id);
                var caller = Caller.From(http);
                if (caller.IsAgent)
                    return ErrorResults.Forbidden("AGENT_CANNOT_UPDATE", "Only the owner can update the scenario to a new version of its scenario type.");
                var scenario = state.Scenario;
                var latest = scenarioTypes.Find(scenario.ScenarioTypeId)!;
                if (latest.Version == scenario.ScenarioTypeVersion)
                    return ErrorResults.Conflict("UP_TO_DATE", $"The scenario is already on the latest version, {latest.Version}.");
                if (body.Version != latest.Version)
                    return ErrorResults.Conflict("VERSION_CHANGED", $"The latest version is {latest.Version}, not {body.Version}. Review the update again.");

                var plan = ScenarioTypeUpdate.Plan(state.ScenarioType, latest, scenario, state.Decisions);
                var now = DateTime.UtcNow;
                void Log(string target, string? before, string? after) =>
                    db.Edits.Add(new Edit { ScenarioId = id, Target = target, Before = before, After = after ?? "null", By = caller.User, Via = caller.Via, Time = now });

                var dropped = plan.Dropped.Select(d => d.Id).ToHashSet();
                var sentence = state.Decisions.FirstOrDefault(d => d.QuestionId == SimulatedUsers && !d.NotApplicable && dropped.Contains(d.QuestionId));
                var said = sentence is not null && JsonNode.Parse(sentence.Value) is JsonValue text && text.TryGetValue(out string? words) && !string.IsNullOrWhiteSpace(words)
                    ? words.Trim() : null;
                foreach (var decision in state.Decisions)
                {
                    if (dropped.Contains(decision.QuestionId))
                    {
                        Log(decision.QuestionId, decision.Value, null);
                        db.Decisions.Remove(decision);
                    }
                    else
                    {
                        decision.Stage = plan.Carried.Single(c => c.Id == decision.QuestionId).ToStage;
                        // An answer that carries over is stored as the new question takes it: a list of strings becomes
                        // events, each keeping the id it had (E1 for the first).
                        var question = latest.Find(decision.QuestionId)!.Value.Question;
                        var stored = JsonNode.Parse(decision.Value);
                        if (question.Answer == AnswerType.Events && Ledger.ValidateValue(question, stored, out var canonical, stored) is null
                            && canonical!.ToJsonString(Ledger.Storage) is var value && value != decision.Value)
                        {
                            Log(decision.QuestionId, decision.Value, value);
                            decision.Value = value;
                        }
                        // A line for each named person becomes the people answer, each with the id it had and the
                        // organization its line names. What the scenario said of its groups in a sentence, in a
                        // question this version no longer asks, is kept beside them until someone makes groups of it:
                        // also when the named people were said not to apply.
                        else if (question.Answer == AnswerType.People && (stored is JsonArray || (decision.NotApplicable && said is not null)))
                        {
                            var people = People.Read(stored, Organizations(state.Decisions)) with { Unstructured = said };
                            var now_ = People.ToJson(people).ToJsonString(Ledger.Storage);
                            Log(decision.QuestionId, decision.Value, now_);
                            // Said not to apply, it is now the sentence: whose it is and why are the sentence's.
                            if (decision.NotApplicable)
                                (decision.Who, decision.DecidedBy, decision.Via, decision.Reason, decision.Quote, decision.Time) =
                                    (sentence!.Who, sentence.DecidedBy, sentence.Via, sentence.Reason, sentence.Quote, sentence.Time);
                            decision.Value = now_;
                        }
                    }
                }
                // And when the named people were never answered, the sentence is the people answer so far.
                if (said is not null && latest.AllQuestions.FirstOrDefault(q => q.Answer == AnswerType.People) is { } asked
                    && state.Decisions.All(d => d.QuestionId != asked.Id))
                {
                    var value = People.ToJson(PeopleAnswer.None with { Unstructured = said }).ToJsonString(Ledger.Storage);
                    Log(asked.Id, null, value);
                    db.Decisions.Add(new Decision
                    {
                        ScenarioId = id, QuestionId = asked.Id, Stage = latest.Find(asked.Id)!.Value.Stage, Value = value,
                        Who = sentence!.Who, DecidedBy = sentence.DecidedBy, Via = sentence.Via, Reason = sentence.Reason, Quote = sentence.Quote, Time = sentence.Time
                    });
                }
                var stillAsked = latest.AllQuestions.Select(q => q.Id).ToHashSet();
                foreach (var proposal in await db.Proposals.Where(p => p.ScenarioId == id && p.Status == ProposalStatus.Pending).ToListAsync(ct))
                    if (!stillAsked.Contains(proposal.QuestionId) || dropped.Contains(proposal.QuestionId))
                    {
                        proposal.Status = ProposalStatus.Discarded;
                        proposal.Decided = now;
                    }
                var drafts = Ledger.ReadDrafts(scenario);
                foreach (var field in plan.DraftsDropped)
                {
                    Log(field, drafts[field]?.ToJsonString(Ledger.Storage), null);
                    drafts.Remove(field);
                }
                scenario.Drafts = drafts.ToJsonString(Ledger.Storage);
                Log(Target, JsonValue.Create(scenario.ScenarioTypeVersion).ToJsonString(), JsonValue.Create(latest.Version).ToJsonString());
                scenario.ScenarioTypeVersion = latest.Version;
                scenario.Stage = plan.StageTo;
                scenario.Updated = now;
                await db.SaveChangesAsync(ct);
                return Results.Ok(plan);
            }).Requires(Need.OwnScenario).SyncsChronicle().WithTags(tag);
}
