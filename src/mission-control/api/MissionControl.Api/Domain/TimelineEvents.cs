// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MissionControl.Api.Domain;

/// <summary>
/// One event of a scenario's timeline (an exercise planner's MSEL row): its stable id, a title, the phase it belongs to,
/// when it happens as an offset from the start of an execution, how it arrives (channel), who sends it, to whom, what it
/// says, the response expected, and the objectives it serves. Only the title is required.
/// </summary>
public sealed record TimelineEvent(
    string Id,
    string Title,
    string? Phase = null,
    string? Offset = null,
    string? Channel = null,
    string? From = null,
    IReadOnlyList<string>? To = null,
    string? Content = null,
    string? ExpectedResponse = null,
    IReadOnlyList<string>? ObjectiveIds = null)
{
    public IReadOnlyList<string> To { get; init; } = To ?? [];

    public IReadOnlyList<string> ObjectiveIds { get; init; } = ObjectiveIds ?? [];

    /// <summary>
    /// The offset as a TimeSpan; null when there is none, or it isn't one. It has the form Chronicle's schema gives an
    /// offset, so it is never negative, and one cut short ("00:00:.") is not read as zero.
    /// </summary>
    public TimeSpan? OffsetSpan =>
        Offset is { } o && TimelineEvents.OffsetForm().IsMatch(o) && TimeSpan.TryParseExact(o, "c", CultureInfo.InvariantCulture, out var t) ? t : null;
}

/// <summary>
/// The events answer (<see cref="AnswerType.Events"/>): reading it in any form it was stored in, checking a new one, and
/// writing it. A plain string is an event with only a title, so answers stored as a list of strings keep working.
/// </summary>
public static partial class TimelineEvents
{
    /// <summary>An offset as Chronicle's schema has it: [d.]hh:mm:ss[.fffffff].</summary>
    [GeneratedRegex(@"^([0-9]+\.)?[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,7})?\z")]
    internal static partial Regex OffsetForm();

    /// <summary>What an id without a prefix of its question's is given: E1, E2…</summary>
    public const string DefaultPrefix = "E";

    public const int TitleLength = 300;

    /// <summary>The fields an event takes, as JSON names them.</summary>
    public static readonly string[] Fields = ["id", "title", "phase", "offset", "channel", "from", "to", "content", "expectedResponse", "objectiveIds"];

    /// <summary>
    /// The events in a stored answer, whatever its form: strings, items with text, or events. Each without an id gets the
    /// one it has always had, its prefix and its place (E1 for the first), so ids read the same before and after the answer
    /// was first stored as events. Never throws; what isn't an event is skipped.
    /// </summary>
    public static List<TimelineEvent> Read(JsonNode? value, string? prefix = null)
    {
        prefix ??= DefaultPrefix;
        var events = new List<TimelineEvent>();
        var list = value switch
        {
            JsonArray a => a.ToList(),
            JsonValue v when v.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s) => [v],
            _ => []
        };
        for (var i = 0; i < list.Count; i++)
        {
            switch (list[i])
            {
                case JsonValue v when v.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s):
                    events.Add(new TimelineEvent($"{prefix}{i + 1}", s.Trim()));
                    break;
                case JsonObject o when (Text(o["title"]) ?? Text(o["text"])) is { } title:
                    events.Add(new TimelineEvent(Text(o["id"]) ?? $"{prefix}{i + 1}", title, Text(o["phase"]), Offset(Text(o["offset"]), out _),
                        Text(o["channel"]), Text(o["from"]), Strings(o["to"]), Text(o["content"]), Text(o["expectedResponse"]), Strings(o["objectiveIds"])));
                    break;
            }
        }
        return events;
    }

    /// <summary>How many numbers are tried for an event's id before giving up.</summary>
    private const int IdAttempts = 1000;

    /// <summary>
    /// Null when <paramref name="value"/> is a list of events; otherwise what it takes, worded for the agent. Each event is a
    /// string (its title) or an object with a title and any of the other <see cref="Fields"/>. An event without an id keeps
    /// the id of the event with the same title in <paramref name="previous"/>, or is given the next unused one, so
    /// reordering, adding and removing events never changes another event's id.
    /// </summary>
    public static string? Validate(string questionId, JsonNode? value, JsonNode? previous, string? prefix, out JsonArray? canonical)
    {
        canonical = null;
        prefix ??= DefaultPrefix;
        if (value is not JsonArray { Count: > 0 } list)
            return $"'{questionId}' takes a list of events: each a title, like [\"Phishing email reaches the help desk\"], or an object like " +
                   "{\"title\":\"Phishing email\",\"phase\":\"Initial access\",\"offset\":\"00:10\",\"channel\":\"email\",\"from\":\"IT support\",\"to\":[\"Help desk\"],\"content\":\"…\",\"expectedResponse\":\"…\",\"objectiveIds\":[\"O1\"]}.";

        var given = new List<(string? Id, TimelineEvent Event)>();
        for (var i = 0; i < list.Count; i++)
        {
            var n = i + 1;
            switch (list[i])
            {
                case JsonValue v when v.TryGetValue(out string? s):
                    if (string.IsNullOrWhiteSpace(s))
                        return $"Event {n} of '{questionId}' is empty; give it a title.";
                    if (s.Trim().Length > TitleLength)
                        return $"Event {n} of '{questionId}' has a title over {TitleLength} characters; put the detail in its content.";
                    given.Add((null, new TimelineEvent("", s.Trim())));
                    break;
                case JsonObject o:
                    if (o.Select(p => p.Key).FirstOrDefault(k => !Fields.Contains(k) && k is not ("text" or "visibility")) is { } unknown)
                        return $"Event {n} of '{questionId}' has '{unknown}', which an event doesn't take. It takes {string.Join(", ", Fields)}.";
                    if ((Text(o["title"]) ?? Text(o["text"])) is not { } title)
                        return $"Event {n} of '{questionId}' has no title.";
                    if (title.Length > TitleLength)
                        return $"Event {n} of '{questionId}' has a title over {TitleLength} characters; put the detail in its content.";
                    foreach (var field in new[] { "id", "phase", "offset", "channel", "from", "content", "expectedResponse" })
                        if (o[field] is { } node && !(node is JsonValue fv && fv.TryGetValue(out string? _)))
                            return $"Event {n} of '{questionId}' has a {field} that isn't text.";
                    foreach (var field in new[] { "to", "objectiveIds" })
                        if (o[field] is { } node && !IsStrings(node))
                            return $"Event {n} of '{questionId}' has a {field} that isn't text or a list of text.";
                    var id = Text(o["id"]);
                    if (id is not null && !EventId().IsMatch(id))
                        return $"Event {n} of '{questionId}' has the id '{id}'; an id is up to 40 letters, digits, '-' and '_', starting with a letter or digit.";
                    var offset = Offset(Text(o["offset"]), out var badOffset);
                    if (badOffset)
                        return $"Event {n} of '{questionId}' has the offset '{Text(o["offset"])}'; give the time from the start as hh:mm (00:40), hh:mm:ss, or 1h30m.";
                    given.Add((id, new TimelineEvent(id ?? "", title, Text(o["phase"]), offset, Text(o["channel"]), Text(o["from"]), Strings(o["to"]),
                        Text(o["content"]), Text(o["expectedResponse"]), Strings(o["objectiveIds"]))));
                    break;
                default:
                    return $"Event {n} of '{questionId}' must be a title or an object with a title.";
            }
        }

        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inRecord = new Dictionary<string, string>();
        foreach (var (id, _) in given)
        {
            if (id is null)
                continue;
            if (!taken.Add(id))
                return $"'{questionId}' has the event id '{id}' twice; each event's id is its own.";
            // The record names a planned event by its id's letters and digits, so E_1 and E-1 would be one event there.
            if (!inRecord.TryAdd(WorldParser.SlugOf(id), id))
                return $"'{questionId}' has the event ids '{inRecord[WorldParser.SlugOf(id)]}' and '{id}', which differ only in punctuation or case; give one another id.";
        }

        // Ids for events without one: the same-titled event's from before, then the next number nobody has used.
        var before = Read(previous, prefix).Where(e => !taken.Contains(e.Id)).ToList();
        var highest = given.Select(g => g.Id).OfType<string>().Concat(Read(previous, prefix).Select(e => e.Id)).Select(id => Number(id, prefix)).DefaultIfEmpty(0).Max();
        var events = new List<TimelineEvent>();
        foreach (var (id, e) in given)
        {
            var assigned = id;
            if (assigned is null)
            {
                // Neither may be an id that comes to one already in use in the record (E1 beside a given E1-).
                var same = before.FirstOrDefault(b => string.Equals(b.Title, e.Title, StringComparison.OrdinalIgnoreCase) && !inRecord.ContainsKey(WorldParser.SlugOf(b.Id)));
                if (same is not null)
                {
                    before.Remove(same);
                    assigned = same.Id;
                }
                else
                {
                    // A prefix so long that the record's id cuts the number off never comes to a free id: stop looking.
                    var tries = 0;
                    do
                        assigned = $"{prefix}{++highest}";
                    while (inRecord.ContainsKey(WorldParser.SlugOf(assigned)) && ++tries < IdAttempts);
                    if (inRecord.ContainsKey(WorldParser.SlugOf(assigned)))
                        return $"'{questionId}' can't number “{e.Title}”: its id prefix '{prefix}' is too long for the record to tell two ids apart. Give the event an id.";
                }
                taken.Add(assigned);
                inRecord[WorldParser.SlugOf(assigned)] = assigned;
            }
            events.Add(e with { Id = assigned });
        }
        canonical = new JsonArray(events.Select(e => (JsonNode)ToJson(e)).ToArray());
        return null;
    }

    /// <summary>One event as it is stored and served: only the fields it has.</summary>
    public static JsonObject ToJson(TimelineEvent e)
    {
        var o = new JsonObject { ["id"] = e.Id, ["title"] = e.Title };
        void Put(string key, string? value) { if (!string.IsNullOrWhiteSpace(value)) o[key] = value; }
        Put("phase", e.Phase);
        Put("offset", e.Offset);
        Put("channel", e.Channel);
        Put("from", e.From);
        if (e.To.Count > 0)
            o["to"] = new JsonArray(e.To.Select(t => (JsonNode)t).ToArray());
        Put("content", e.Content);
        Put("expectedResponse", e.ExpectedResponse);
        if (e.ObjectiveIds.Count > 0)
            o["objectiveIds"] = new JsonArray(e.ObjectiveIds.Select(t => (JsonNode)t).ToArray());
        return o;
    }

    /// <summary>
    /// An offset from the start as Chronicle writes one (hh:mm:ss, or d.hh:mm:ss past a day). Takes hh:mm, hh:mm:ss,
    /// d.hh:mm:ss, hh:mm:ss.f (a fraction of a second, as another app may write one), 1d 02:00 (as the pages show a time
    /// past a day), a leading + or H+/T+, and 90m, 1h, 1h30m, 45s.
    /// <paramref name="invalid"/> when there was text that isn't one.
    /// </summary>
    public static string? Offset(string? text, out bool invalid)
    {
        invalid = false;
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var s = text.Trim();
        s = Lead().Replace(s, "");
        s = Days().Replace(s, "$1.");
        TimeSpan span;
        if (Units().Match(s) is { Success: true } m && (m.Groups[1].Success || m.Groups[2].Success || m.Groups[3].Success))
            span = new TimeSpan(Int(m.Groups[1]), Int(m.Groups[2]), Int(m.Groups[3]));
        else if (Clock().Match(s) is { Success: true } c)
            // A fraction of a second, as another app may write one (00:05:30.5000000), is kept: up to seven digits, in ticks.
            span = new TimeSpan(Int(c.Groups[1]), Int(c.Groups[2]), Int(c.Groups[3]), Int(c.Groups[4]))
                + (c.Groups[5].Success ? TimeSpan.FromTicks(long.Parse(c.Groups[5].Value.PadRight(7, '0'), CultureInfo.InvariantCulture)) : TimeSpan.Zero);
        else
        {
            invalid = true;
            return null;
        }
        if (span < TimeSpan.Zero)
        {
            invalid = true;
            return null;
        }
        return span.ToString("c", CultureInfo.InvariantCulture);

        static int Int(Group g) => g.Success ? int.Parse(g.Value, CultureInfo.InvariantCulture) : 0;
    }

    private static int Number(string id, string prefix) =>
        id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && int.TryParse(id[prefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static string? Text(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    private static bool IsStrings(JsonNode node) =>
        node is JsonValue v && v.TryGetValue(out string? _) || node is JsonArray a && a.All(x => x is JsonValue xv && xv.TryGetValue(out string? _));

    /// <summary>A list of text, or one piece of text as a list of one.</summary>
    private static List<string> Strings(JsonNode? node) => node switch
    {
        JsonArray a => a.Select(Text).OfType<string>().ToList(),
        _ when Text(node) is { } one => [one],
        _ => []
    };

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]{0,39}$")]
    private static partial Regex EventId();

    [GeneratedRegex(@"^([HT]\s*)?\+\s*", RegexOptions.IgnoreCase)]
    private static partial Regex Lead();

    [GeneratedRegex(@"^(\d+)\s*d\s+(?=\d{1,3}:)", RegexOptions.IgnoreCase)]
    private static partial Regex Days();

    [GeneratedRegex(@"^(?:(\d+)\s*h)?\s*(?:(\d+)\s*m(?:in)?)?\s*(?:(\d+)\s*s)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Units();

    [GeneratedRegex(@"^(?:(\d+)\.)?(\d{1,3}):([0-5]?\d)(?::([0-5]?\d)(?:\.(\d{1,7}))?)?$")]
    private static partial Regex Clock();
}
