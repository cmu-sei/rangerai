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
    public const string Invalid = "CITATION_INVALID";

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
    /// or why one can't be kept. The same passage and quote given twice is kept once. A quote is kept as the passage has
    /// it. A source's name is put in a message cleaned and in quotes: it is whatever a page's author called the page.
    /// </summary>
    public static CitationProblem? Resolve(IReadOnlyList<Cite?>? cites, IReadOnlyList<Source> sources, out List<Citation> resolved)
    {
        resolved = [];
        foreach (var cite in cites ?? [])
        {
            if (cite?.Source is null || cite.Passage is null)
                return new CitationProblem(Invalid,
                    "Each citation needs the source's id and the passage's number, as search_sources shows them: { \"source\": 12, \"passage\": 3 }.");
            if (sources.FirstOrDefault(s => s.Id == cite.Source) is not { } source)
                return new CitationProblem(Unknown, sources.Count == 0
                    ? "The scenario has no sources, so there is nothing to cite. Leave cites out."
                    : $"There is no source {cite.Source} on this scenario. Its sources are: {string.Join(", ", sources.Select(s => $"{s.Id} {Named(s.Name)}"))}. Cite a passage search_sources returned, by its source id and passage number.");
            var passages = SourceSearch.Of(source);
            if (passages.FirstOrDefault(p => p.Number == cite.Passage) is not { } passage)
                return new CitationProblem(Unknown,
                    $"Source {source.Id} ({Named(source.Name)}) has no passage {cite.Passage}: it has {passages.Count}. Cite a passage search_sources returned, by its source id and passage number.");
            var quote = string.IsNullOrWhiteSpace(cite.Quote) ? null : Spaces().Replace(cite.Quote, " ").Trim();
            var at = 0;
            if (quote is not null)
            {
                if (Match(passage.Text, quote) is not var (found, words))
                    return new CitationProblem(QuoteNotFound,
                        $"The quote “{EnclaveDrafter.OneLine(quote, 80)}” isn't in passage {passage.Number} of source {source.Id} ({Named(source.Name)}). Copy the words exactly as the passage has them, or leave the quote out.");
                at = found;
                quote = words;
            }
            // The page and the heading are those of the quoted words, when there are any: a passage may run over a page's end.
            var citation = new Citation(source.Id, SourceText.CleanName(source.Name), passage.Number, passage.Of, passage.Offset,
                SourceSearch.PageAt(source.Pages(), passage.Offset + at),
                quote is null ? passage.Heading : SourceSearch.HeadingAt(source.HeadingList(), passage.Offset + at) ?? passage.Heading,
                quote);
            if (!resolved.Contains(citation))
                resolved.Add(citation);
        }
        return null;
    }

    /// <summary>A source's name as a message gives it: cleaned (<see cref="SourceText.CleanName"/>) and in quotes, so it reads as a name and nothing else.</summary>
    public static string Named(string name) => $"“{SourceText.CleanName(name)}”";

    /// <summary>Where <paramref name="quote"/> starts in <paramref name="text"/>, with any run of whitespace in either counting as one space; null when it isn't there.</summary>
    public static int? Find(string text, string quote) => Match(text, quote)?.Start;

    /// <summary>
    /// Where <paramref name="quote"/> starts in <paramref name="text"/>, and the words there as the text has them (each
    /// run of whitespace one space); null when it isn't there. The quote is compared as the model was shown the
    /// passage: the agent's fence takes out the characters nobody sees, shows every look-alike of an angle bracket as
    /// the bracket, and escapes "&amp;", "&lt;" and "&gt;", so a quote copied from it may carry those escapes. Any run
    /// of whitespace in either counts as one space.
    /// </summary>
    public static (int Start, string Words)? Match(string text, string quote)
    {
        var (seen, at) = SourceText.Seen(text);
        // As the fence escaped it, then as it is: a passage may itself say "&lt;".
        foreach (var candidate in new[] { Unescaped().Replace(quote, m => Escapes[m.Groups[1].Value.ToLowerInvariant()]), quote }.Distinct())
        {
            var words = SourceText.Seen(candidate).Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0)
                continue;
            var match = Regex.Match(seen, string.Join(@"\s+", words.Select(Regex.Escape)), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
            if (!match.Success)
                continue;
            var start = at[match.Index];
            var last = at[match.Index + match.Length - 1];
            var end = last + (char.IsHighSurrogate(text[last]) ? 2 : 1);
            return (start, Spaces().Replace(text[start..end], " ").Trim());
        }
        return null;
    }

    /// <summary>What the agent's fence escapes, and what each escape stands for.</summary>
    private static readonly Dictionary<string, string> Escapes = new() { ["amp"] = "&", ["lt"] = "<", ["gt"] = ">", ["quot"] = "\"" };

    /// <summary>The stored list, each source named as names are kept now (<see cref="SourceText.CleanName"/>).</summary>
    public static List<Citation> Read(string? stored) =>
        string.IsNullOrEmpty(stored) ? [] : (JsonSerializer.Deserialize<List<Citation>>(stored, Json) ?? []).Select(c => c with { Name = SourceText.CleanName(c.Name) }).ToList();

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

    [GeneratedRegex(@"&(amp|lt|gt|quot);", RegexOptions.IgnoreCase)]
    private static partial Regex Unescaped();
}
