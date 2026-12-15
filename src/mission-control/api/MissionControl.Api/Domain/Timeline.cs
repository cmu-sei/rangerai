// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Globalization;
using System.Text.Json.Nodes;

namespace MissionControl.Api.Domain;

/// <summary>An app's or a role's statement in the record that it will carry out an event: Chronicle's assignment item.</summary>
public sealed record AssignmentView(string Id, string By, string? How, string? Reference, string State, string Standing);

/// <summary>What was reported of an event having happened: an As Run item that names it.</summary>
public sealed record ResultView(string Id, string Kind, DateTime? At, string? Text, string? By);

/// <summary>
/// One event of a timeline, with who carries it out. A scenario's say whether the event is in the scenario's record yet
/// (<see cref="InRecord"/>); an execution's whether it has happened, its results, when it is due on a running clock, and
/// whether it was added during the execution. What doesn't apply is left out.
/// </summary>
public sealed record TimelineEventView(
    int Number, string Id, string PlannedEventId, string Title, string? Phase, string? Offset, string? Channel, string? From,
    IReadOnlyList<string> To, string? Content, string? ExpectedResponse, IReadOnlyList<string> ObjectiveIds, string Visibility,
    IReadOnlyList<AssignmentView> Assignments)
{
    public bool? InRecord { get; init; }
    public bool? AddedDuringExecution { get; init; }
    public bool? Happened { get; init; }
    public DateTime? HappenedAt { get; init; }
    public IReadOnlyList<ResultView>? Results { get; init; }
    public DateTime? DueAt { get; init; }
}

/// <summary>A phase and its events, in order. The events with no phase are one group, whose name is null.</summary>
public sealed record PhaseView(string? Name, IReadOnlyList<TimelineEventView> Events);

/// <summary>
/// How many events there are, how many someone carries out (assigned) and how many nobody does, how many have an
/// assignment waiting for a person (proposed, or needing approval); for an execution, how many have happened.
/// </summary>
public sealed record TimelineCounts(int Events, int Assigned, int Unassigned, int Proposed, int NeedsApproval)
{
    public int? Happened { get; init; }
    public int? Remaining { get; init; }
}

/// <summary>One thing reported in an execution's record, newest first: a milestone, a result, an observation.</summary>
public sealed record FeedItem(long Sequence, DateTime? At, string Kind, string Op, string ItemId, string? PlannedEventId, string? EventTitle, string? Text,
    string? App, string? Actor, string? Via, string Visibility)
{
    /// <summary>The time on the execution's clock when it happened, in seconds, pauses left out; none before the start.</summary>
    public double? ClockSeconds { get; init; }
}

/// <summary>
/// The timelines the UI shows, read from Chronicle records: planned events (an execution's own, or a scenario's answer),
/// the assignments in the As Built, the results in the As Run, and the record's history for the feed.
/// </summary>
public static class Timeline
{
    /// <summary>The As Run kinds that report an event as carried out: the result.</summary>
    public static readonly string[] ResultKinds = ["injectDelivery", "influenceActivity", "cyberActivity", "observation", "participantAction"];

    public const int FeedLength = 200;

    /// <summary>participant 0, excon 1, designer 2.</summary>
    public static int Rank(string? visibility) => visibility switch
    {
        "participant" => 0,
        "designer" => 2,
        _ => 1   // absent means excon in Chronicle
    };

    /// <summary>Each planned event's assignments in the record, by the planned event's id.</summary>
    public static ILookup<string, AssignmentView> Assignments(JsonObject? record, int audience) =>
        (record?["asBuilt"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(i => (string?)i["kind"] == "assignment" && (string?)i["of"] is not null && Rank((string?)i["visibility"]) <= audience)
            .ToLookup(i => (string)i["of"]!, i => new AssignmentView((string)i["id"]!, (string?)i["by"] ?? "", (string?)i["how"], (string?)i["reference"],
                (string?)i["state"] ?? "proposed", (string?)i["standing"] ?? "stated"));

    /// <summary>
    /// The scenario's timeline: its events as answered, each with the planned event it becomes in the record and that
    /// event's assignments there, grouped by phase in the answer's order. <paramref name="record"/> is null when the
    /// scenario has no record yet, or Chronicle didn't answer.
    /// </summary>
    public static (IReadOnlyList<PhaseView> Phases, TimelineCounts Counts) ForScenario(ScenarioType scenarioType, IReadOnlyList<Decision> decisions,
        JsonObject? record, int audience)
    {
        var question = scenarioType.AllQuestions.FirstOrDefault(q => q.Answer == AnswerType.Events) ?? scenarioType.Find("keyEvents")?.Question;
        var decision = question is null ? null : decisions.FirstOrDefault(d => d.QuestionId == question.Id);
        var visibility = question?.Visibility ?? "participant";
        if (question is null || decision is null || decision.NotApplicable || Rank(visibility) > audience)
            return ([], new TimelineCounts(0, 0, 0, 0, 0));
        var value = JsonNode.Parse(decision.Value);
        var legacy = question.Answer == AnswerType.List && question.IdPrefix is null;   // plain strings: the record names each by its text
        var inRecord = (record?["intent"] as JsonArray ?? []).OfType<JsonObject>().Where(i => (string?)i["kind"] == "plannedEvent").Select(i => (string)i["id"]!).ToHashSet();
        var assignments = Assignments(record, audience);
        var named = new HashSet<string>();
        var events = TimelineEvents.Read(value, question.IdPrefix).Select(e =>
        {
            // As the record builder names them: the second event that comes to an id already used is -2, the third -3.
            var stem = ChronicleRecordBuilder.PlannedEventId(legacy ? e.Title : e.Id);
            var plannedEventId = stem;
            for (var n = 2; !named.Add(plannedEventId); n++)
                plannedEventId = $"{stem}-{n}";
            return new TimelineEventView(0, e.Id, plannedEventId, e.Title, e.Phase, e.Offset, e.Channel, e.From, e.To, e.Content, e.ExpectedResponse,
                e.ObjectiveIds, visibility, [.. assignments[plannedEventId]]) { InRecord = inRecord.Contains(plannedEventId) };
        }).ToList();
        var phases = Group(events, byOffset: false);
        return (phases, Count(phases.SelectMany(p => p.Events).ToList()));
    }

    /// <summary>
    /// An execution's timeline from its record: its planned events (those added during the execution too), each with
    /// its assignments and whether it has happened, grouped by phase and, within one, by offset; the next event; the
    /// counts; and the feed of what the As Run reports, newest first. <paramref name="elapsed"/> and
    /// <paramref name="running"/> are the clock's, for when each event is due.
    /// </summary>
    public static (IReadOnlyList<PhaseView> Phases, TimelineEventView? Next, TimelineCounts Counts, IReadOnlyList<FeedItem> Feed) ForExecution(
        JsonObject record, int audience, TimeSpan elapsed, bool running, DateTime now)
    {
        var history = (record["history"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var created = Date(record["created"]);
        var firstWritten = new Dictionary<string, DateTime?>();
        foreach (var e in history)
            if ((string?)e["itemId"] is { } itemId && !firstWritten.ContainsKey(itemId))
                firstWritten[itemId] = Date(e["recordedAt"]);

        var assignments = Assignments(record, audience);
        var results = (record["asRun"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(i => ResultKinds.Contains((string?)i["kind"]) && (string?)i["plannedEventId"] is not null && Rank((string?)i["visibility"]) <= audience)
            .ToLookup(i => (string)i["plannedEventId"]!, i => new ResultView((string)i["id"]!, (string)i["kind"]!, Date(i["at"]), TextOf(i), ByOf(i)));
        var planned = (record["intent"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(i => (string?)i["kind"] == "plannedEvent" && Rank((string?)i["visibility"]) <= audience).ToList();
        var titles = planned.ToDictionary(i => (string)i["id"]!, i => (string?)i["title"]);

        var events = planned.Select(i =>
        {
            var id = (string)i["id"]!;
            var inject = i["inject"] as JsonObject;
            var offset = TimelineEvents.Offset((string?)i["offset"], out _);
            var done = results[id].OrderBy(r => r.At).ToList();
            DateTime? due = running && offset is not null && TimeSpan.TryParseExact(offset, "c", CultureInfo.InvariantCulture, out var at) ? now + (at - elapsed) : null;
            return new TimelineEventView(0, id, id, (string?)i["title"] ?? id, (string?)i["phase"], offset, (string?)inject?["channel"], (string?)inject?["from"],
                Strings(inject?["to"]), (string?)inject?["content"], (string?)i["expectedResponse"], Strings(i["objectiveIds"]), (string?)i["visibility"] ?? "excon",
                [.. assignments[id]])
            {
                AddedDuringExecution = created is { } c && firstWritten.GetValueOrDefault(id) is { } first && first >= c,
                Happened = done.Count > 0,
                HappenedAt = done.FirstOrDefault()?.At,
                Results = done,
                DueAt = done.Count == 0 ? due : null
            };
        }).ToList();
        var phases = Group(events, byOffset: true);
        var ordered = phases.SelectMany(p => p.Events).ToList();
        var counts = Count(ordered) with { Happened = ordered.Count(e => e.Happened == true), Remaining = ordered.Count(e => e.Happened != true) };

        // Every clock move in the record, so an entry's time on the clock doesn't depend on how much of the feed is sent.
        var moves = (record["asRun"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(i => (string?)i["kind"] == "milestone" && (string?)i["type"] is "start" or "pause" or "resume" or "end" && Date(i["at"]) is not null)
            .Select(i => (Type: (string)i["type"]!, At: Date(i["at"])!.Value))
            .OrderBy(m => m.At).ToList();

        var feed = history.Where(e => (string?)e["part"] == "asRun").Reverse()
            .Select(e => (Entry: e, Item: e["item"] as JsonObject ?? []))
            .Where(x => Rank((string?)x.Item["visibility"]) <= audience)
            .Take(FeedLength)
            .Select(x =>
            {
                var plannedEventId = (string?)x.Item["plannedEventId"];
                var at = Date(x.Item["at"]) ?? Date(x.Entry["recordedAt"]);
                return new FeedItem((long?)x.Entry["sequence"] ?? 0, at, (string?)x.Entry["kind"] ?? "", (string?)x.Entry["op"] ?? "add",
                    (string?)x.Entry["itemId"] ?? "", plannedEventId, plannedEventId is null ? null : titles.GetValueOrDefault(plannedEventId), TextOf(x.Item),
                    (string?)x.Entry["author"]?["app"], (string?)x.Entry["author"]?["actor"], (string?)x.Entry["author"]?["via"], (string?)x.Item["visibility"] ?? "excon")
                {
                    ClockSeconds = at is { } when ? ClockAt(when, moves) : null
                };
            }).ToList();
        return (phases, ordered.FirstOrDefault(e => e.Happened != true), counts, feed);
    }

    /// <summary>
    /// The time on the clock at <paramref name="at"/>, from the clock's <paramref name="moves"/> in order: what ran from
    /// the start, pauses left out. Null before the start, or with no start.
    /// </summary>
    public static double? ClockAt(DateTime at, IReadOnlyList<(string Type, DateTime At)> moves)
    {
        if (moves.FirstOrDefault(m => m.Type == "start") is not { Type: not null } start || at < start.At)
            return null;
        var total = TimeSpan.Zero;
        DateTime? since = null;
        foreach (var move in moves.TakeWhile(m => m.At <= at))
        {
            if (move.Type is "start" or "resume")
                since ??= move.At;
            else if (since is { } from)
            {
                total += move.At - from;
                since = null;
            }
        }
        if (since is { } running)
            total += at - running;
        return total.TotalSeconds;
    }

    /// <summary>
    /// Events grouped by phase (names compared exactly), phases ordered by their earliest event: the smallest offset, then,
    /// among phases with none, the first to appear. Within a phase, events keep their order, or with
    /// <paramref name="byOffset"/> are ordered by offset, those with none last. Numbered 1, 2… in the order shown.
    /// </summary>
    private static List<PhaseView> Group(List<TimelineEventView> events, bool byOffset)
    {
        static TimeSpan Key(TimelineEventView e) =>
            e.Offset is { } o && TimeSpan.TryParseExact(o, "c", CultureInfo.InvariantCulture, out var t) ? t : TimeSpan.MaxValue;
        var groups = events.Select((e, position) => (Event: e, Position: position))
            .GroupBy(e => e.Event.Phase)
            .OrderBy(g => g.Min(e => Key(e.Event)))
            .ThenBy(g => g.Min(e => e.Position))
            .Select(g => (g.Key, Events: byOffset ? g.OrderBy(e => Key(e.Event)).ThenBy(e => e.Position).Select(e => e.Event).ToList() : g.Select(e => e.Event).ToList()))
            .ToList();
        var number = 0;
        return groups.Select(g => new PhaseView(g.Key, g.Events.Select(e => e with { Number = ++number }).ToList())).ToList();
    }

    private static TimelineCounts Count(List<TimelineEventView> events) => new(
        events.Count,
        events.Count(e => e.Assignments.Count > 0),
        events.Count(e => e.Assignments.Count == 0),
        events.Count(e => e.Assignments.Any(a => a.State == "proposed")),
        events.Count(e => e.Assignments.Any(a => a.State == "needsApproval")));

    /// <summary>What an As Run item says, in words.</summary>
    public static string? TextOf(JsonObject item) => (string?)item["kind"] switch
    {
        "milestone" => (string?)item["type"] switch
        {
            "start" => "Started",
            "pause" => "Paused",
            "resume" => "Resumed",
            "end" => "Ended",
            var t => t
        } + ((string?)item["note"] is { Length: > 0 } note ? $": {note}" : ""),
        "injectDelivery" => (string?)item["note"] ?? (Strings(item["to"]) is { Count: > 0 } to ? $"Delivered to {string.Join(", ", to)}" : "Delivered"),
        "influenceActivity" => (string?)item["activity"]?["text"] ?? (string?)item["activity"]?["action"],
        "cyberActivity" => (string?)item["event"]?["class"],
        _ => (string?)item["text"] ?? (string?)item["note"]
    };

    private static string? ByOf(JsonObject item) => (string?)item["by"] ?? (string?)item["activity"]?["actorId"] ?? (string?)item["observedBy"];

    private static List<string> Strings(JsonNode? node) =>
        (node as JsonArray ?? []).Select(x => x is JsonValue v && v.TryGetValue(out string? s) ? s : null).OfType<string>().ToList();

    private static DateTime? Date(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue(out string? s) && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d)
            ? d.UtcDateTime
            : null;
}
