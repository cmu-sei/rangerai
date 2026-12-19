// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Scenarios;

/// <summary>
/// GET /scenarios/{id}/progress — the open stage, its open questions in order, the gate, every answer so far, and the
/// sources. The sources, and an answer's citations, are given to the scenario's designers only
/// (<see cref="Sources.CitationRules.MaySee"/>). The gate's findings quote answers, so they are given to the designers
/// and those who may execute the scenario (<see cref="Access.SeesFindings"/>); a Participant gets whether the gate
/// passes, no findings, and of the answers those participants read (<see cref="Access.ReadsAs"/>).
/// </summary>
public class ProgressEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}/progress", async (int id, HttpContext http, ScenarioTypeCatalog scenarioTypes, BuilderDb db, CancellationToken ct) =>
            {
                if (await ScenarioState.Load(db, scenarioTypes, id, ct) is not { } state)
                    return ScenarioState.Missing(id);
                var progress = state.Progress() with { YourRole = Access.RoleOn(http)?.ToString() };
                if (!Access.SeesFindings(http))
                    progress = progress with { Gate = progress.Gate with { Findings = [] } };
                // And of the answers, a Participant gets those participants read.
                var audience = Access.ReadsAs(http);
                if (audience != Audience.Designers)
                {
                    var read = state.ScenarioType.AllQuestions.Where(q => AudienceFilter.Sees(audience, q.Visibility)).Select(q => q.Id).ToHashSet();
                    // Of the people, a Participant gets those the story names, and not why: the reason is about the whole answer.
                    var people = AudienceFilter.SeesGroups(audience) ? [] : state.ScenarioType.AllQuestions.Where(q => q.Answer == AnswerType.People).Select(q => q.Id).ToHashSet();
                    progress = progress with
                    {
                        Answered = progress.Answered.Where(a => read.Contains(a.Id))
                            .Select(a => people.Contains(a.Id) ? a with { Value = People.ForParticipants(a.Value), Reason = null } : a).ToList()
                    };
                }
                // Sources and citations are for the scenario's designers: a quote is a source's own text.
                if (!Sources.CitationRules.MaySee(http))
                    return Results.Ok(progress with { Answered = progress.Answered.Select(a => a with { Citations = null }).ToList() });
                // The agent reads the names from here: each as names are kept now, whenever it was stored.
                var sources = (await db.Sources.Where(s => s.ScenarioId == id).OrderBy(s => s.Id)
                    .Select(s => new SourceSummary(s.Id, s.Name, s.Kind, s.Text.Length)).ToListAsync(ct))
                    .Select(s => s with { Name = SourceText.CleanName(s.Name) }).ToList();
                return Results.Ok(progress with { Sources = sources });
            })
            .Requires(Need.ReadScenario).WithTags(tag);
}
