// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MissionControl.Api.Domain;

/// <summary>What a caller gives to cite a passage: the source's id, the passage's number in it, and optionally the words it quotes.</summary>
public record Cite(int? Source, int? Passage, string? Quote = null);

/// <summary>
/// A passage an answer came from, as the decision keeps it: the source's id and name, the passage's number among the
/// source's passages and the offset it starts at in the source's text, the PDF page or the DOCX heading it is on, the
/// words quoted, and whether the source has since been removed. It holds none of the passage's text but the quote.
/// </summary>
public record Citation(int Source, string Name, int Passage, int Of, int Offset, int? Page = null, string? Heading = null, string? Quote = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Removed = false);

/// <summary>A citation that can't be kept: <see cref="Citations.Unknown"/> or <see cref="Citations.QuoteNotFound"/>, and what to do.</summary>
public record CitationProblem(string Code, string Message);

/// <summary>
/// The rules of citing: a citation names a passage that exists in the scenario's sources, and a quote appears in that
/// passage. Sources are added and removed but never edited, so a passage's number stays right while its source exists.
/// </summary>
public static partial class Citations
{
    public const string Unknown = "CITATION_UNKNOWN";
    public const string QuoteNotFound = "CITATION_QUOTE_NOT_FOUND";
    public const string OnStated = "CITATION_ON_STATED";

    /// <summary>How citations and heading starts are stored: camelCase, readable text, nothing for what isn't there.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault
    };

    /// <summary>What a stated answer that cites is told: a stated answer is the designer's own words.</summary>
    public static string StatedCannotCite(string questionId) =>
        $"'{questionId}' can't be recorded as stated with cites: a stated answer is the designer's own words. An answer taken from a source is proposed.";

    /// <summary>
    /// Each of <paramref name="cites"/> as the decision keeps it, read against the scenario's <paramref name="sources"/>;
    /// or why one can't be kept. The same passage and quote given twice is kept once.
    /// </summary>
    public static CitationProblem? Resolve(IReadOnlyList<Cite>? cites, IReadOnlyList<Source> sources, out List<Citation> resolved)
    {
        resolved = [];
        foreach (var cite in cites ?? [])
        {
            if (sources.FirstOrDefault(s => s.Id == cite.Source) is not { } source)
                return new CitationProblem(Unknown, sources.Count == 0
                    ? "The scenario has no sources, so there is nothing to cite. Leave cites out."
                    : $"There is no source {cite.Source} on this scenario. Its sources are: {string.Join(", ", sources.Select(s => $"{s.Id} ({s.Name})"))}. Cite a passage search_sources returned, by its source id and passage number.");
            var passages = SourceSearch.Of(source);
            if (passages.FirstOrDefault(p => p.Number == cite.Passage) is not { } passage)
                return new CitationProblem(Unknown,
                    $"{source.Name} (source {source.Id}) has no passage {cite.Passage}: it has {passages.Count}. Cite a passage search_sources returned, by its source id and passage number.");
            var quote = string.IsNullOrWhiteSpace(cite.Quote) ? null : Spaces().Replace(cite.Quote, " ").Trim();
            var at = 0;
            if (quote is not null)
            {
                if (Find(passage.Text, quote) is not { } found)
                    return new CitationProblem(QuoteNotFound,
                        $"The quote “{EnclaveDrafter.OneLine(quote, 80)}” isn't in passage {passage.Number} of {source.Name}. Copy the words exactly as the passage has them, or leave the quote out.");
                at = found;
            }
            // The page and the heading are those of the quoted words, when there are any: a passage may run over a page's end.
            var citation = new Citation(source.Id, source.Name, passage.Number, passage.Of, passage.Offset,
                SourceSearch.PageAt(source.Pages(), passage.Offset + at),
                quote is null ? passage.Heading : SourceSearch.HeadingAt(source.HeadingList(), passage.Offset + at) ?? passage.Heading,
                quote);
            if (!resolved.Contains(citation))
                resolved.Add(citation);
        }
        return null;
    }

    /// <summary>Where <paramref name="quote"/> starts in <paramref name="text"/>, with any run of whitespace in either counting as one space; null when it isn't there.</summary>
    public static int? Find(string text, string quote)
    {
        var words = quote.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
            return null;
        var match = Regex.Match(text, string.Join(@"\s+", words.Select(Regex.Escape)), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        return match.Success ? match.Index : null;
    }

    public static List<Citation> Read(string? stored) =>
        string.IsNullOrEmpty(stored) ? [] : JsonSerializer.Deserialize<List<Citation>>(stored, Json) ?? [];

    /// <summary>The list as it is stored; null for none, so an answer that cites nothing keeps nothing.</summary>
    public static string? Write(IReadOnlyCollection<Citation> citations) => citations.Count == 0 ? null : JsonSerializer.Serialize(citations, Json);

    /// <summary>The stored list for a view; null for none, so the view carries nothing.</summary>
    public static List<Citation>? View(string? stored) => Read(stored) is { Count: > 0 } list ? list : null;

    /// <summary><paramref name="stored"/> with every citation of <paramref name="sourceId"/> marked removed; the same string when it cites nothing of it.</summary>
    public static string? MarkRemoved(string? stored, int sourceId)
    {
        var citations = Read(stored);
        if (!citations.Any(c => c.Source == sourceId && !c.Removed))
            return stored;
        return Write(citations.Select(c => c.Source == sourceId ? c with { Removed = true } : c).ToList());
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
