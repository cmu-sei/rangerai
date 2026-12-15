// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using UglyToad.PdfPig;

namespace MissionControl.Api.Domain;

/// <summary>
/// The text of what a person gives as context: a file, or a fetched page. As in GHOSTS: PDF through PdfPig,
/// DOCX through OpenXml, HTML stripped of its tags, and plain text as it is.
/// </summary>
public static partial class SourceText
{
    /// <summary>The named HttpClient that fetches URL sources.</summary>
    public const string WebClient = "sources";

    /// <summary>How the API names itself to the sites it fetches URL sources from.</summary>
    public const string UserAgent = "MissionControl/1.0 (scenario context fetch)";

    public const int MaxCharacters = 1_000_000;
    public const long MaxFileBytes = 20 * 1024 * 1024;
    public const int MaxPageBytes = 5 * 1024 * 1024;

    public static readonly string[] FileTypes = [".pdf", ".docx", ".txt", ".md", ".csv", ".json", ".html", ".htm"];

    /// <summary>The longest name a source is kept under.</summary>
    public const int MaxNameLength = 120;

    // "<" and ">" and the characters that pass for them. The agent's fence (agent/src/core/sources.ts) has the same lists.
    private const string LeftBrackets = "\u003C\uFF1C\uFE64\u2039\u3008\u2329\u27E8\u02C2\u1438\u276C\u276E\u2770\u00AB\u300A\u27EA\u226A\u227A\u29FC";
    private const string RightBrackets = "\u003E\uFF1E\uFE65\u203A\u3009\u232A\u27E9\u02C3\u1433\u276D\u276F\u2771\u00BB\u300B\u27EB\u226B\u227B\u29FD";

    /// <summary>
    /// Whether a character is one nobody sees: a format character (zero-width space and joiners, soft hyphen, direction
    /// marks, tag characters), a control character other than a line end or a tab, a filler, or a variation selector.
    /// </summary>
    private static bool Invisible(Rune rune) => Rune.GetUnicodeCategory(rune) switch
    {
        System.Globalization.UnicodeCategory.Format => true,
        System.Globalization.UnicodeCategory.Control => rune.Value is not ('\n' or '\r' or '\t'),
        System.Globalization.UnicodeCategory.Surrogate or System.Globalization.UnicodeCategory.PrivateUse => true,
        _ => rune.Value is 0x034F or 0x115F or 0x1160 or 0x17B4 or 0x17B5 or 0x3164 or 0xFFA0 or 0xFFFD or (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF)
    };

    /// <summary>
    /// A source's name as it is kept and shown: one line of plain words, no longer than <see cref="MaxNameLength"/>.
    /// A page's title or a file's name is whatever its author wrote, and a name is read by the model, so it holds no
    /// line ends, no characters nobody sees, no angle brackets or their look-alikes, no entities and no double quotes:
    /// nothing in it can pass for a tag, end the quotes it is put in, or start a line of its own. Empty when nothing is left.
    /// </summary>
    public static string CleanName(string? name)
    {
        var decoded = name ?? "";
        // "&amp;lt;" is "<" to whoever decodes it twice.
        for (var i = 0; i < 5 && WebUtility.HtmlDecode(decoded) is var once && once != decoded; i++)
            decoded = once;
        var text = new StringBuilder(decoded.Length);
        foreach (var rune in decoded.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || LeftBrackets.Contains(rune.ToString()) || RightBrackets.Contains(rune.ToString()))
                text.Append(' ');
            else if (rune.Value is '"' or 0x201C or 0x201D or 0x201E or 0x201F or 0x2033 or 0x2036 or 0xFF02)
                text.Append('\'');
            else if (!Invisible(rune))
                text.Append(rune.ToString());
        }
        var clean = AnySpace().Replace(text.ToString(), " ").Trim();
        if (clean.Length <= MaxNameLength)
            return clean;
        var cut = MaxNameLength - 1;
        if (char.IsHighSurrogate(clean[cut - 1]))
            cut--;
        return clean[..cut].TrimEnd() + "…";
    }

    /// <summary>
    /// Text as the agent's fence shows it to the model, before its escaping: without the characters nobody sees, and with
    /// every look-alike of an angle bracket as the bracket. <c>At</c> gives, for each character of the result, where it
    /// is in <paramref name="text"/>, so words found in the result are found in the text.
    /// </summary>
    public static (string Text, int[] At) Seen(string text)
    {
        var seen = new StringBuilder(text.Length);
        var at = new List<int>(text.Length);
        var index = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var shown = Invisible(rune) ? "" : LeftBrackets.Contains(rune.ToString()) ? "<" : RightBrackets.Contains(rune.ToString()) ? ">" : rune.ToString();
            foreach (var c in shown)
            {
                seen.Append(c);
                at.Add(index);
            }
            index += rune.Utf16SequenceLength;
        }
        return (seen.ToString(), at.ToArray());
    }

    /// <summary>The file's text, or null for a type this doesn't read. A damaged file throws.</summary>
    public static string? FromFile(byte[] data, string fileName) => Read(data, fileName)?.Text;

    /// <summary>The file's text with where its pages (a PDF) or headings (a DOCX) start, or null for a type this doesn't read. A damaged file throws.</summary>
    public static SourceContent? Read(byte[] data, string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".pdf" => PdfPages(data),
        ".docx" => DocxParts(data),
        ".html" or ".htm" => new SourceContent(FromHtml(Decode(data)).Text),
        ".txt" or ".md" or ".csv" or ".json" => new SourceContent(Decode(data)),
        _ => null
    };

    public static string Pdf(byte[] data) => PdfPages(data).Text;

    /// <summary>A PDF's text, a page after a blank line, and the offset each page starts at.</summary>
    public static SourceContent PdfPages(byte[] data)
    {
        using var document = PdfDocument.Open(data);
        var text = new StringBuilder();
        var starts = new List<int>();
        foreach (var page in document.GetPages())
        {
            if (starts.Count > 0)
                text.Append("\n\n");
            starts.Add(text.Length);
            // Words, not page.Text: a page's letters often carry no space glyphs between words.
            text.AppendJoin(' ', page.GetWords().Select(w => w.Text));
        }
        return Settle(new SourceContent(text.ToString(), starts));
    }

    /// <summary>One line per paragraph; the document's own InnerText runs them together.</summary>
    public static string Docx(byte[] data) => DocxParts(data).Text;

    /// <summary>
    /// A DOCX's text, one line per paragraph, and where each heading starts: a paragraph in a heading style (Word names
    /// them "heading 1" to "heading 9" in every language) or the Title style.
    /// </summary>
    public static SourceContent DocxParts(byte[] data)
    {
        using var stream = new MemoryStream(data);
        using var document = WordprocessingDocument.Open(stream, false);
        var main = document.MainDocumentPart;
        var body = main?.Document?.Body;
        if (body is null)
            return new SourceContent("");
        var headingStyles = (main!.StyleDefinitionsPart?.Styles?.Elements<Style>() ?? [])
            .Where(s => s.StyleId?.Value is not null && IsHeadingName(s.StyleName?.Val?.Value))
            .Select(s => s.StyleId!.Value!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var text = new StringBuilder();
        var headings = new List<SourceHeading>();
        var first = true;
        foreach (var paragraph in body.Descendants<Paragraph>())
        {
            if (!first)
                text.Append('\n');
            first = false;
            var line = paragraph.InnerText;
            var style = paragraph.ParagraphProperties?.ParagraphStyleId?.Val?.Value;
            if (style is not null && !string.IsNullOrWhiteSpace(line) && (headingStyles.Contains(style) || IsHeadingName(style)))
                headings.Add(new SourceHeading(text.Length, Spaces().Replace(line, " ").Trim()));
            text.Append(line);
        }
        return Settle(new SourceContent(text.ToString(), Headings: headings));
    }

    /// <summary>"heading 1", "Heading1" or "Title": a heading style by its name or, in a file without a styles part, its id.</summary>
    private static bool IsHeadingName(string? name) =>
        name is not null && (HeadingName().IsMatch(name) || name.Equals("Title", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// <paramref name="content"/> with its text normalized as every source's is (<see cref="Normalize"/>), and its page
    /// and heading starts moved to where they are in that text. A start is the first character of its page or heading; a
    /// page with no text starts where the next one does.
    /// </summary>
    public static SourceContent Settle(SourceContent content)
    {
        if (content.PageStarts is null && content.Headings is null)
            return content with { Text = Normalize(content.Text) };
        // A mark that isn't in the text goes in front of each start's first character, and is read back out afterwards.
        const char mark = '\uE000';
        var text = content.Text.Replace(mark.ToString(), "").Replace("\r\n", "\n").Replace('\r', '\n');
        var starts = (content.PageStarts ?? []).Select(o => (Offset: o, Heading: (string?)null))
            .Concat((content.Headings ?? []).Select(h => (h.Offset, Heading: (string?)h.Text)))
            .Select((s, i) => (Offset: FirstText(text, s.Offset), s.Heading, Order: i))
            .OrderBy(s => s.Offset).ThenBy(s => s.Order).ToList();
        var marked = new StringBuilder(text.Length + starts.Count);
        var at = 0;
        foreach (var start in starts)
        {
            marked.Append(text, at, start.Offset - at).Append(mark);
            at = start.Offset;
        }
        marked.Append(text, at, text.Length - at);

        // A mark with no text after it would keep the whitespace before it from being trimmed.
        var end = marked.Length;
        while (end > 0 && (marked[end - 1] == mark || char.IsWhiteSpace(marked[end - 1])))
            end--;
        var normalized = Normalize(marked.ToString(0, end));
        var settled = new StringBuilder(normalized.Length);
        var found = new List<int>();
        foreach (var c in normalized)
        {
            if (c == mark)
                found.Add(settled.Length);
            else
                settled.Append(c);
        }
        // Starts after the last text (empty pages at the end) lost their marks: they start at the end.
        var offsets = starts.Select((s, i) => (s.Heading, s.Order, Offset: i < found.Count ? found[i] : settled.Length)).OrderBy(s => s.Order).ToList();
        return new SourceContent(settled.ToString(),
            content.PageStarts is null ? null : offsets.Where(s => s.Heading is null).Select(s => s.Offset).ToList(),
            content.Headings is null ? null : offsets.Where(s => s.Heading is not null).Select(s => new SourceHeading(s.Offset, s.Heading!)).ToList());
    }

    /// <summary>The first character at or after <paramref name="offset"/> that isn't whitespace; the text's end when there is none.</summary>
    private static int FirstText(string text, int offset)
    {
        var at = Math.Clamp(offset, 0, text.Length);
        while (at < text.Length && char.IsWhiteSpace(text[at]))
            at++;
        return at;
    }

    /// <summary>A page's readable text and its title: no scripts, styles or tags, entities decoded, one block per line.</summary>
    public static (string Text, string? Title) FromHtml(string html)
    {
        var title = Title().Match(html) is { Success: true } m ? WebUtility.HtmlDecode(m.Groups[1].Value).Trim() : null;
        var text = Hidden().Replace(html, " ");
        text = Block().Replace(text, "\n");
        text = Tag().Replace(text, " ");
        text = WebUtility.HtmlDecode(text);
        var lines = text.Split('\n').Select(l => Spaces().Replace(l, " ").Trim());
        return (Normalize(string.Join("\n", lines)), string.IsNullOrEmpty(title) ? null : title);
    }

    public static string Decode(byte[] data)
    {
        using var reader = new StreamReader(new MemoryStream(data), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>Unix line ends, no more than one blank line in a row, no outer whitespace.</summary>
    public static string Normalize(string text) => BlankLines().Replace(text.Replace("\r\n", "\n").Replace('\r', '\n'), "\n\n").Trim();

    [GeneratedRegex(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Title();

    [GeneratedRegex(@"<(script|style|noscript|head|template)\b.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Hidden();

    [GeneratedRegex(@"<(br|/?(p|div|li|ul|ol|tr|table|h[1-6]|section|article|header|footer|blockquote|pre))\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Block();

    [GeneratedRegex(@"<[^>]*>", RegexOptions.Singleline)]
    private static partial Regex Tag();

    [GeneratedRegex(@"[ \t\f\v\u00A0]+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\n\s*\n(\s*\n)*")]
    private static partial Regex BlankLines();

    [GeneratedRegex(@"\s+")]
    private static partial Regex AnySpace();

    [GeneratedRegex(@"^heading ?[1-9]$", RegexOptions.IgnoreCase)]
    private static partial Regex HeadingName();
}

/// <summary>Where a heading starts in a source's text, and what it says.</summary>
public record SourceHeading(int Offset, string Text);

/// <summary>A source's text as read, with the offset each PDF page starts at and each DOCX heading; null for a type that has none.</summary>
public record SourceContent(string Text, IReadOnlyList<int>? PageStarts = null, IReadOnlyList<SourceHeading>? Headings = null);
