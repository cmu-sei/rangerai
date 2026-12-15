// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Proposals;

/// <param name="NotApplicable">The proposal is that the question doesn't apply to this scenario: no value is given.</param>
/// <param name="Cites">The passages of the scenario's sources the proposed value came from.</param>
public record CreateProposal(string? QuestionId, JsonNode? Value, string? Reason, bool NotApplicable = false, List<Cite?>? Cites = null);

/// <summary>
/// POST /scenarios/{id}/proposals — suggest a change to a stated answer, or that its question doesn't apply
/// (<c>notApplicable</c>). Nothing changes until the owner applies it. It may cite the passages it came from
/// (<c>cites</c>), checked as an answer's are; they go to the answer when the proposal is applied.
/// </summary>
public class CreateEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/scenarios/{id:int}/proposals",
            async (int id, CreateProposal body, HttpContext http, ScenarioTypeCatalog scenarioTypes, BuilderDb db, CancellationToken ct) =>
            {
                var state = await ScenarioState.Load(db, scenarioTypes, id, ct);
                if (state is null)
                    return ScenarioState.Missing(id);
                if (state.ScenarioType.Find(body.QuestionId ?? string.Empty) is not var (question, _))
                    return ErrorResults.NotFound("QUESTION_UNKNOWN", $"There is no question '{body.QuestionId}' in this scenario type.");
                var existing = state.Decisions.FirstOrDefault(d => d.QuestionId == question.Id);
                if (existing?.Who != Who.Stated)
                    return ErrorResults.Conflict("NOT_STATED", $"'{question.Id}' isn't stated. Record it with record_answer instead.");
                if (string.IsNullOrWhiteSpace(body.Reason))
                    return ErrorResults.BadRequest("REASON_REQUIRED", $"A proposal to change '{question.Id}' needs a one-sentence reason.");
                JsonNode? canonical = null;
                if (body.NotApplicable && body.Value is not null)
                    return ErrorResults.BadRequest("VALUE_INVALID", $"'{question.Id}' either has a value or doesn't apply, not both.");
                if (!body.NotApplicable && Ledger.ValidateValue(question, body.Value, out canonical, JsonNode.Parse(existing.Value)) is { } invalid)
                    return ErrorResults.BadRequest("VALUE_INVALID", invalid);

                var caller = Caller.From(http);
                if (caller.IsAgent && !body.NotApplicable && ScenarioChecks.PlaceholderIn(question, canonical) is { } placeholder)
                    return ErrorResults.BadRequest("PLACEHOLDER", Decisions.PutEndpoint.NoPlaceholder(question.Id, placeholder));
                var (citations, uncited) = await Sources.CitationRules.Resolve(db, id, body.Cites, ct);
                if (uncited is not null)
                    return uncited;
                var proposal = new Proposal
                {
                    ScenarioId = id,
                    QuestionId = question.Id,
                    Before = existing.Value,
                    After = canonical?.ToJsonString(Ledger.Storage) ?? Decision.NoValue,
                    Reason = body.Reason.Trim(),
                    Citations = Citations.Write(citations),
                    ProposedBy = caller.User,
                    Via = caller.Via,
                    Status = ProposalStatus.Pending,
                    Created = DateTime.UtcNow
                };
                db.Proposals.Add(proposal);
                await db.SaveChangesAsync(ct);
                return Results.Created($"/api/scenarios/{id}/proposals/{proposal.Id}", ProposalView.From(proposal));
            }).Requires(Need.EditScenario).WithTags(tag);
}
