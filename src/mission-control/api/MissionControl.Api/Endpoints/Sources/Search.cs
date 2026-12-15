// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Sources;

public record SourceRef(int Id, string Name);

/// <summary>
/// A passage as it is read: its source, its number among the source's passages, its text, the offset it starts at in
/// the source's text, and the PDF page or DOCX heading it is on when the source has them.
/// </summary>
public record PassageView(SourceRef Source, int Passage, int Of, string Text, int Offset, int? Page = null, string? Heading = null)
{
    public static PassageView From(Passage p) => new(new SourceRef(p.Source.Id, SourceText.CleanName(p.Source.Name)), p.Number, p.Of, p.Text, p.Offset, p.Page, p.Heading);
}

/// <summary>
/// GET /scenarios/{id}/sources/search?q= — the passages of the scenario's sources that share the most words with q. For
/// the scenario's designers (<see cref="CitationRules.MaySee"/>): a passage is a source's own text.
/// </summary>
public class SearchEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}/sources/search", async (int id, string? q, HttpContext http, BuilderDb db, CancellationToken ct) =>
            {
                if (await db.Scenarios.FindAsync([id], ct) is null)
                    return ScenarioState.Missing(id);
                if (!CitationRules.MaySee(http))
                    return CitationRules.NotADesigner();
                var sources = await db.Sources.Where(s => s.ScenarioId == id).OrderBy(s => s.Id).ToListAsync(ct);
                return Results.Ok(SourceSearch.Search(sources, q ?? "").Select(PassageView.From));
            })
            .Requires(Need.ReadScenario).WithTags(tag);
}

/// <summary>
/// GET /scenarios/{id}/sources/{sourceId}/passages/{passage} — one passage, which is what opening a citation shows.
/// For the scenario's designers (its owners and editors, and Administrators), who are the ones given citations.
/// 404 CITATION_UNKNOWN when the source is gone or has no such passage.
/// </summary>
public class PassageEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}/sources/{sourceId:int}/passages/{passage:int}", async (int id, int sourceId, int passage, HttpContext http, BuilderDb db, CancellationToken ct) =>
            {
                if (await db.Scenarios.FindAsync([id], ct) is null)
                    return ScenarioState.Missing(id);
                if (!CitationRules.MaySee(http))
                    return CitationRules.NotADesigner();
                var source = await db.Sources.FirstOrDefaultAsync(s => s.Id == sourceId && s.ScenarioId == id, ct);
                if (source is null)
                    return ErrorResults.NotFound(Citations.Unknown, $"Scenario {id} has no source {sourceId}. It may have been removed.");
                return SourceSearch.Of(source).FirstOrDefault(p => p.Number == passage) is { } found
                    ? Results.Ok(PassageView.From(found))
                    : ErrorResults.NotFound(Citations.Unknown, $"{source.Name} has no passage {passage}.");
            })
            .Requires(Need.ReadScenario).WithTags(tag);
}

/// <summary>What the endpoints that record and show citations share.</summary>
public static class CitationRules
{
    /// <summary>
    /// Whether the caller is given the scenario's sources and citations: the scenario's designers (an Owner, an Editor or
    /// an Administrator), as for a document's decision ledger (<see cref="AudienceFilter"/>). A source is the designers'
    /// working material, and a passage or a quote is its own text, so nobody else lists, searches or opens one: not a
    /// Deployer or a Participant, and not a Range Operator, who runs executions and has no part in writing the scenario.
    /// The one rule for the list, the search, a passage, and the citations on answers and proposals.
    /// </summary>
    public static bool MaySee(HttpContext http) => Executions.ExecutionRules.Audience(http) >= (int)Audience.Designers;

    /// <summary>What someone who isn't a designer is told on a route that reads sources.</summary>
    public static IResult NotADesigner() =>
        ErrorResults.Forbidden("NOT_A_DESIGNER", "Only the scenario's owners and editors read its sources: they are the designers' working material.");

    /// <summary>The scenario's sources, to read citations against.</summary>
    public static Task<List<Source>> Sources(BuilderDb db, int scenarioId, CancellationToken ct) =>
        db.Sources.Where(s => s.ScenarioId == scenarioId).OrderBy(s => s.Id).ToListAsync(ct);

    /// <summary>
    /// <paramref name="cites"/> as the decision keeps them, or the refusal: 400 CITATION_UNKNOWN for a passage that isn't
    /// in the scenario's sources, 400 CITATION_QUOTE_NOT_FOUND for a quote that isn't in its passage, 400 CITATION_INVALID
    /// for one that names no source or no passage.
    /// </summary>
    public static async Task<(List<Citation> Citations, IResult? Refused)> Resolve(BuilderDb db, int scenarioId, IReadOnlyList<Cite?>? cites, CancellationToken ct)
    {
        if (cites is not { Count: > 0 })
            return ([], null);
        var problem = Citations.Resolve(cites, await Sources(db, scenarioId, ct), out var resolved);
        return (resolved, problem is null ? null : ErrorResults.BadRequest(problem.Code, problem.Message));
    }
}
