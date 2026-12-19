// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Decisions;

/// <param name="NotApplicable">The question doesn't apply to this scenario: no value is given, and the reason says why.</param>
/// <param name="Cites">
/// The passages of the scenario's sources a proposed answer came from. A stated answer cites nothing. For an events
/// answer they are added to what it cites already; an empty list says it cites nothing.
/// </param>
public record PutDecision(JsonNode? Value, Who? Who, string? Reason, string? Quote, bool NotApplicable = false, List<Cite?>? Cites = null);

/// <summary>
/// PUT /scenarios/{id}/decisions/{questionId} — record an answer, or that the question doesn't apply to this scenario
/// (<c>notApplicable</c>, with a reason and no value): it then counts as answered, and the scenario carries nothing for
/// it. A person's answer is always stated. The agent may record a stated answer only with the person's own words as
/// its quote, may never overwrite a stated one, and may not record a placeholder ("None", "N/A", "TBD"): 400 PLACEHOLDER.
/// A proposed answer may cite the passages it came from (<c>cites</c>): 400 CITATION_UNKNOWN for a passage that isn't
/// in the scenario's sources, 400 CITATION_QUOTE_NOT_FOUND for a quote that isn't in its passage, and 400
/// CITATION_ON_STATED for a stated answer that cites, since that is the designer's own words, and 400 CITATION_INVALID
/// for a cite that names no source or no passage.
/// </summary>
public class PutEndpoint : IEndpoint
{
    /// <summary>What the agent is told when it gives a placeholder for an answer.</summary>
    public static string NoPlaceholder(string questionId, string placeholder) =>
        $"“{EnclaveDrafter.OneLine(placeholder, 60)}” is a placeholder, not an answer to '{questionId}'. If the question doesn't apply to this scenario, " +
        "call mark_not_applicable with the reason. Otherwise give the real answer.";

    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPut("/scenarios/{id:int}/decisions/{questionId}",
            async (int id, string questionId, PutDecision body, HttpContext http, ScenarioTypeCatalog scenarioTypes, BuilderDb db, CancellationToken ct) =>
            {
                var state = await ScenarioState.Load(db, scenarioTypes, id, ct);
                if (state is null)
                    return ScenarioState.Missing(id);
                if (state.ScenarioType.Find(questionId) is not var (question, stage))
                    return ErrorResults.NotFound("QUESTION_UNKNOWN", $"There is no question '{questionId}' in this scenario type.");
                if (stage > state.Scenario.Stage)
                    return ErrorResults.Conflict("STAGE_NOT_OPEN",
                        $"'{questionId}' belongs to stage {stage}, which isn't open yet. Finish stage {state.Scenario.Stage} first.");

                var caller = Caller.From(http);
                var existing = state.Decisions.FirstOrDefault(d => d.QuestionId == questionId);
                var who = caller.IsAgent ? body.Who ?? Who.Proposed : Who.Stated;
                if (caller.IsAgent)
                {
                    if (existing?.Who == Who.Stated)
                        return ErrorResults.Conflict("STATED",
                            $"'{questionId}' was stated by {existing.DecidedBy}. Use propose_change to suggest a different value.");
                    if (who == Who.Stated && string.IsNullOrWhiteSpace(body.Quote))
                        return ErrorResults.BadRequest("QUOTE_REQUIRED",
                            $"Recording '{questionId}' as stated needs the designer's own words as the quote.");
                    if (who == Who.Proposed && string.IsNullOrWhiteSpace(body.Reason))
                        return ErrorResults.BadRequest("REASON_REQUIRED",
                            $"Recording '{questionId}' as proposed needs a one-sentence reason.");
                }

                if (body.Cites is { Count: > 0 } && who == Who.Stated)
                    return ErrorResults.BadRequest(Citations.OnStated, Citations.StatedCannotCite(questionId));
                var (citations, uncited) = await Sources.CitationRules.Resolve(db, id, body.Cites, ct);
                if (uncited is not null)
                    return uncited;

                string value;
                if (body.NotApplicable)
                {
                    if (body.Value is not null)
                        return ErrorResults.BadRequest("VALUE_INVALID", $"'{questionId}' either has a value or doesn't apply, not both.");
                    if (string.IsNullOrWhiteSpace(body.Reason))
                        return ErrorResults.BadRequest("REASON_REQUIRED", $"Recording that '{questionId}' doesn't apply needs a one-sentence reason.");
                    value = Decision.NoValue;
                }
                else if (Ledger.ValidateValue(question, body.Value, out var canonical, existing is null ? null : JsonNode.Parse(existing.Value)) is { } invalid)
                    return ErrorResults.BadRequest("VALUE_INVALID", invalid);
                // The agent writes no placeholder: a question with nothing to say is recorded as not applying, with why.
                else if (caller.IsAgent && ScenarioChecks.PlaceholderIn(question, canonical) is { } placeholder)
                    return ErrorResults.BadRequest("PLACEHOLDER", PutEndpoint.NoPlaceholder(questionId, placeholder));
                else
                    value = canonical!.ToJsonString(Ledger.Storage);

                var now = DateTime.UtcNow;
                db.Edits.Add(new Edit
                {
                    ScenarioId = id, Target = questionId, Before = existing?.Value, After = value,
                    By = caller.User, Via = caller.Via, Time = now
                });
                var decision = existing ?? new Decision { ScenarioId = id, QuestionId = questionId, Stage = stage };
                decision.Value = value;
                decision.Who = who;
                decision.DecidedBy = caller.User;
                decision.Via = caller.Via;
                decision.Reason = string.IsNullOrWhiteSpace(body.Reason) ? null : body.Reason.Trim();
                decision.Quote = caller.IsAgent && who == Who.Stated ? body.Quote : null;
                // A stated answer cites nothing. An events answer is built an event at a time, and a people answer a group or
                // person at a time, each with its own passages:
                // recorded again with no word of cites, or with more, it keeps what it cited before of the sources still
                // there, and lets go of what it cited of a source since removed. An empty list of cites says the answer
                // cites nothing. Any other answer cites what this call gives.
                if (who == Who.Stated)
                    decision.Citations = null;
                else if (question.Answer is AnswerType.Events or AnswerType.People && existing?.Who == Who.Proposed && body.Cites is not { Count: 0 })
                    decision.Citations = Citations.Write(Citations.Read(existing.Citations).Where(c => !c.Removed).Union(citations).ToList());
                else
                    decision.Citations = Citations.Write(citations);
                decision.Time = now;
                if (existing is null)
                    db.Decisions.Add(decision);
                state.Scenario.Updated = now;
                await db.SaveChangesAsync(ct);
                return Results.Ok(AnsweredView.From(decision));
            }).Requires(Need.EditScenario).SyncsChronicle().WithTags(tag);
}
