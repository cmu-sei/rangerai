// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.RegularExpressions;

namespace MissionControl.Api.Domain;

/// <summary>
/// One passage of a source: its number among the source's passages (from 1), its text, the offset it starts at in the
/// source's text, the PDF page it starts on, and the DOCX heading it is under, when the source has them.
/// </summary>
public record Passage(Source Source, int Number, int Of, string Text, int Offset = 0, int? Page = null, string? Heading = null);

/// <summary>
/// Finds the passages of a scenario's sources that a question is about, by the words they share. No embeddings,
/// so it needs no model or service beyond the API, and gives the same answer every time.
/// </summary>
public static partial class SourceSearch
{
    public const int PassageLength = 1_200;
    public const int MaxResults = 4;

    private static readonly HashSet<string> Stop =
    [
        "the", "and", "for", "with", "that", "this", "from", "are", "was", "were", "what", "which", "who", "how", "why", "when",
        "where", "into", "about", "there", "their", "they", "have", "has", "had", "not", "but", "any", "all", "can", "will",
        "would", "should", "does", "did", "its", "our", "your"
    ];

    /// <summary>The best passages for <paramref name="query"/>, most matching first; none when no passage shares a word with it.</summary>
    public static List<Passage> Search(IEnumerable<Source> sources, string query)
    {
        var terms = Words(query).Where(w => w.Length >= 3 && !Stop.Contains(w)).Select(Stem).Distinct().ToList();
        if (terms.Count == 0)
            return [];
        return sources
            .SelectMany(source => Of(source).Select(passage => (Passage: passage, Score: Score(passage.Text, terms))))
            .Where(p => p.Score > 0)
            .OrderByDescending(p => p.Score)
            .Take(MaxResults)
            .Select(p => p.Passage)
            .ToList();
    }

    /// <summary>Every passage of <paramref name="source"/>, in order. A source is never edited, so a passage keeps its number while its source exists.</summary>
    public static List<Passage> Of(Source source)
    {
        var cut = Cut(source.Text);
        var pages = source.Pages();
        var headings = source.HeadingList();
        return cut.Select((p, i) => new Passage(source, i + 1, cut.Count, p.Text, p.Offset, PageAt(pages, p.Offset), HeadingAt(headings, p.Offset, p.Text.Length))).ToList();
    }

    /// <summary>The page (from 1) that <paramref name="offset"/> is on; null for a source without pages.</summary>
    public static int? PageAt(IReadOnlyList<int>? pageStarts, int offset)
    {
        if (pageStarts is not { Count: > 0 })
            return null;
        var page = 1;
        for (var i = 0; i < pageStarts.Count; i++)
            if (pageStarts[i] <= offset)
                page = i + 1;
        return page;
    }

    /// <summary>
    /// The heading the text at <paramref name="offset"/> is under: the last one at or before it, or, for a passage that
    /// opens before its first heading, the first one inside it. Null for a source without headings.
    /// </summary>
    public static string? HeadingAt(IReadOnlyList<SourceHeading>? headings, int offset, int length = 0) =>
        headings is not { Count: > 0 } ? null
            : (headings.LastOrDefault(h => h.Offset <= offset) ?? headings.FirstOrDefault(h => h.Offset < offset + length))?.Text;

    /// <summary>The passages' texts, as <see cref="Cut"/> makes them.</summary>
    public static List<string> Passages(string text) => Cut(text).Select(p => p.Text).ToList();

    /// <summary>
    /// Paragraphs packed into passages of about 1,200 characters, each with the offset it starts at in
    /// <paramref name="text"/>; a longer paragraph is cut between words.
    /// </summary>
    public static List<(string Text, int Offset)> Cut(string text)
    {
        var passages = new List<(string Text, int Offset)>();
        var current = "";
        var start = 0;
        var at = 0;
        foreach (var paragraph in text.Split("\n\n"))
        {
            foreach (var (piece, offset) in Pieces(paragraph, at))
            {
                if (current.Length > 0 && current.Length + 2 + piece.Length > PassageLength)
                {
                    passages.Add((current, start));
                    current = "";
                }
                if (current.Length == 0)
                    start = offset;
                current = current.Length == 0 ? piece : $"{current}\n\n{piece}";
            }
            at += paragraph.Length + 2;
        }
        if (current.Length > 0)
            passages.Add((current, start));
        return passages;
    }

    /// <summary>A paragraph in pieces no longer than a passage, each with its offset in the text the paragraph starts at <paramref name="at"/> in.</summary>
    private static IEnumerable<(string Text, int Offset)> Pieces(string paragraph, int at)
    {
        var from = 0;
        var to = paragraph.Length;
        while (to > from && char.IsWhiteSpace(paragraph[to - 1]))
            to--;
        while (true)
        {
            while (from < to && char.IsWhiteSpace(paragraph[from]))
                from++;
            if (to - from <= PassageLength)
                break;
            var cut = paragraph.LastIndexOf(' ', from + PassageLength, PassageLength);
            if (cut <= from)
                cut = from + PassageLength;
            yield return (paragraph[from..cut].Trim(), at + from);
            from = cut;
        }
        if (to > from)
            yield return (paragraph[from..to], at + from);
    }

    /// <summary>A passage with more of the query's words beats one that repeats a single word.</summary>
    private static double Score(string passage, List<string> terms)
    {
        var counts = Words(passage).Select(Stem).GroupBy(w => w).ToDictionary(g => g.Key, g => g.Count());
        return terms.Sum(t => counts.TryGetValue(t, out var n) ? 1 + Math.Log(n) : 0);
    }

    private static IEnumerable<string> Words(string text) => Word().Matches(text.ToLowerInvariant()).Select(m => m.Value);

    /// <summary>A plural's "s" dropped, so "cranes" finds "crane".</summary>
    private static string Stem(string word) => word.Length > 3 && word.EndsWith('s') ? word[..^1] : word;

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();
}
