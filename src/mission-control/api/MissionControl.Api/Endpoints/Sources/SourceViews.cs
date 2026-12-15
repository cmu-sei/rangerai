// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Sources;

/// <param name="Pages">How many pages a PDF source has; absent for a source without pages.</param>
public record SourceView(int Id, SourceKind Kind, string Name, string? Origin, int Characters, string AddedBy, DateTime Added, int? Pages = null)
{
    public static SourceView From(Source s) => new(s.Id, s.Kind, SourceText.CleanName(s.Name), s.Origin, s.Text.Length, s.AddedBy, s.Added, s.Pages()?.Count);
}

/// <summary>
/// What adding any kind of source shares: only a person adds one, it must hold some text, but not too much, and its
/// name is cleaned (<see cref="SourceText.CleanName"/>) before it is kept.
/// </summary>
public static class SourceRules
{
    public static IResult? AgentRefused(Caller caller) => caller.IsAgent
        ? ErrorResults.Forbidden("AGENT_CANNOT_CHANGE_SOURCES", "Only a person adds or removes context. Read it with search_sources.")
        : null;

    public static Task<IResult> Save(BuilderDb db, Scenario scenario, Caller caller, SourceKind kind, string name, string? origin, string text, CancellationToken ct) =>
        Save(db, scenario, caller, kind, name, origin, new SourceContent(text), ct);

    /// <param name="content">The text as read, with where a PDF's pages and a DOCX's headings start; they are kept with the text.</param>
    public static async Task<IResult> Save(BuilderDb db, Scenario scenario, Caller caller, SourceKind kind, string name, string? origin, SourceContent content, CancellationToken ct)
    {
        // Whatever the page or the file was called, the name kept is one short line of plain words.
        name = SourceText.CleanName(name) is { Length: > 0 } clean ? clean : kind == SourceKind.File ? "Uploaded file" : "Untitled";
        content = SourceText.Settle(content);
        var text = content.Text;
        if (text.Length == 0)
            return ErrorResults.Unprocessable("SOURCE_EMPTY", $"No text was found in {name}. A scanned PDF has none: paste its text instead.");
        if (text.Length > SourceText.MaxCharacters)
            return ErrorResults.TooLarge("SOURCE_TOO_LARGE",
                $"{name} has {text.Length:N0} characters of text; a source holds up to {SourceText.MaxCharacters:N0}. Split it, or add the parts that matter.");

        var now = DateTime.UtcNow;
        var source = new Source
        {
            ScenarioId = scenario.Id, Kind = kind, Name = name, Origin = origin, Text = text, AddedBy = caller.User, Added = now,
            PageStarts = content.PageStarts is { Count: > 0 } pages ? JsonSerializer.Serialize(pages) : null,
            HeadingStarts = content.Headings is { Count: > 0 } headings ? JsonSerializer.Serialize(headings, Citations.Json) : null
        };
        db.Sources.Add(source);
        scenario.Updated = now;
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/scenarios/{scenario.Id}/sources/{source.Id}", SourceView.From(source));
    }
}
