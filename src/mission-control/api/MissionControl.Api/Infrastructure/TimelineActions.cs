// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using MissionControl.Api.Domain;

namespace MissionControl.Api.Infrastructure;

/// <summary>An action on a timeline that can't be done as asked: its HTTP status, code and message.</summary>
public sealed class TimelineException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}

/// <summary>Who did something, as the record's entries name them: Mission Control's app, and the person (or the agent for them).</summary>
public sealed record Actor(string User, bool Agent)
{
    public JsonObject Author() => new() { ["app"] = ChronicleClient.App, ["actor"] = User, ["via"] = Agent ? "agent" : "person" };
}

/// <summary>
/// What people do to a timeline, published to a Chronicle record (a scenario's or an execution's): give an event to
/// exercise control, confirm an app's proposed assignment, add an event, carry one out by hand, and mark the clock's
/// milestones. Each reads the record first, so it publishes only what changes and revises the entry it replaces. An
/// action on an event or assignment takes the caller's audience (<see cref="Timeline.Rank"/>): an item above it is
/// answered as one that isn't there, so nobody acts on, or learns of, what they can't see.
/// </summary>
public sealed class TimelineActions(ChronicleClient chronicle)
{
    /// <summary>Who exercise control is, as an assignment's <c>by</c>.</summary>
    public const string Excon = "excon";

    public const string ExconHow = "Exercise control carries it out by hand.";

    /// <summary>
    /// Gives a planned event to exercise control: an assignment <c>as-excon-{event}</c>, confirmed. Already given and
    /// confirmed, it publishes nothing; given but not confirmed, it revises it to confirmed.
    /// </summary>
    public async Task<JsonObject> GiveToExcon(string chronicleId, string plannedEventId, string? how, Actor actor, int audience, CancellationToken ct)
    {
        var record = await Record(chronicleId, ct);
        var items = Items(record);
        if (!items.TryGetValue(plannedEventId, out var planned) || (string?)planned["kind"] != "plannedEvent" || Hidden(planned, audience))
            throw new TimelineException(StatusCodes.Status404NotFound, "EVENT_UNKNOWN",
                $"The record {chronicleId} has no event {plannedEventId}.");
        var id = $"as-{Excon}-{plannedEventId}";
        var assignment = new JsonObject
        {
            ["kind"] = "assignment", ["id"] = id, ["of"] = plannedEventId, ["by"] = Excon,
            ["how"] = string.IsNullOrWhiteSpace(how) ? ExconHow : how.Trim(), ["state"] = "confirmed", ["visibility"] = "excon"
        };
        if (items.TryGetValue(id, out var current))
        {
            if (Hidden(current, audience))
                throw new TimelineException(StatusCodes.Status404NotFound, "EVENT_UNKNOWN",
                    $"The record {chronicleId} has no event {plannedEventId}.");
            if ((string?)current["state"] == "confirmed" && (string?)current["how"] == (string?)assignment["how"])
                return current;
            await chronicle.Append(chronicleId, ChronicleRecordBuilder.Entry(chronicleId, "asBuilt", assignment, DateTime.UtcNow, null, actor.Author(),
                "Given to exercise control.", "revise", Latest(record).GetValueOrDefault(id)), ct);
        }
        else
            await chronicle.Append(chronicleId, ChronicleRecordBuilder.Entry(chronicleId, "asBuilt", assignment, DateTime.UtcNow, null, actor.Author(),
                $"Given to exercise control: {(string?)planned["title"]}."), ct);
        return assignment;
    }

    /// <summary>
    /// Confirms an app's proposed assignment: revises its state to confirmed, stated. One confirmed already is left alone.
    /// One that needs approval is refused: what the app drafted is approved in that app (GHOSTS keeps a drafted workflow
    /// out of n8n until then), and confirming it here would have the app carry out something nobody approved. With no
    /// reference there is no draft: the app is saying it won't carry the event out, and the refusal gives its reason.
    /// </summary>
    public async Task<JsonObject> Confirm(string chronicleId, string assignmentId, Actor actor, int audience, CancellationToken ct)
    {
        var record = await Record(chronicleId, ct);
        if (!Items(record).TryGetValue(assignmentId, out var current) || (string?)current["kind"] != "assignment" || Hidden(current, audience))
            throw new TimelineException(StatusCodes.Status404NotFound, "ASSIGNMENT_UNKNOWN", $"The record {chronicleId} has no assignment {assignmentId}.");
        if ((string?)current["state"] == "confirmed" && (string?)current["standing"] is null or "stated")
            return current;
        if ((string?)current["state"] == "needsApproval")
            throw new TimelineException(StatusCodes.Status409Conflict, "NEEDS_APPROVAL", string.IsNullOrWhiteSpace((string?)current["reference"])
                // Nothing drafted: the app is saying it won't carry the event out, and confirming that would say the opposite.
                ? $"{(string?)current["by"]} will not carry out {(string?)current["of"]} as things stand{((string?)current["how"] is { Length: > 0 } how ? $". It says: {how}" : ".")} It can't be confirmed here; give the event to exercise control instead."
                : $"{(string?)current["by"]} drafted something new to carry out {(string?)current["of"]}. A person approves the draft in {(string?)current["by"]}, which then confirms it; it can't be confirmed here.");
        var confirmed = (JsonObject)current.DeepClone();
        confirmed["state"] = "confirmed";
        confirmed.Remove("standing");
        await chronicle.Append(chronicleId, ChronicleRecordBuilder.Entry(chronicleId, "asBuilt", confirmed, DateTime.UtcNow, null, actor.Author(),
            $"Confirmed: {(string?)current["by"]} carries out {(string?)current["of"]}.", "revise", Latest(record).GetValueOrDefault(assignmentId)), ct);
        return confirmed;
    }

    /// <summary>
    /// Adds an event to the record's Intent: a planned event, its id <c>pe-</c> and the event's id (or its title's words),
    /// numbered when taken. Its objectives are the record's objective ids, or the scenario's (O1), which it maps; only
    /// those the caller's audience sees can be named, or are named back when one isn't found.
    /// </summary>
    public async Task<JsonObject> AddEvent(string chronicleId, TimelineEvent e, string visibility, Actor actor, int audience, CancellationToken ct)
    {
        var record = await Record(chronicleId, ct);
        var items = Items(record);
        var objectives = items.Values.Where(i => (string?)i["kind"] == "objective" && !Hidden(i, audience)).Select(i => (string)i["id"]!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string? Objective(string given) =>
            objectives.Contains(given) ? objectives.First(o => string.Equals(o, given, StringComparison.OrdinalIgnoreCase))
            : objectives.Contains($"obj-{WorldParser.SlugOf(given)}") ? $"obj-{WorldParser.SlugOf(given)}" : null;
        if (e.ObjectiveIds.FirstOrDefault(o => Objective(o) is null) is { } unknown)
            throw new TimelineException(StatusCodes.Status400BadRequest, "OBJECTIVE_UNKNOWN",
                $"The record has no objective {unknown}. Objectives: {string.Join(", ", objectives.Order())}.");
        var stem = string.IsNullOrWhiteSpace(e.Id) ? $"pe-{WorldParser.SlugOf(e.Title, 30)}" : ChronicleRecordBuilder.PlannedEventId(e.Id);
        var id = stem;
        for (var n = 2; items.ContainsKey(id); n++)
            id = $"{stem}-{n}";
        var item = ChronicleRecordBuilder.ItemOf("plannedEvent", id,
            ChronicleRecordBuilder.PlannedEventFields(e, visibility, Objective, ChronicleRecordBuilder.Knowers(record), null));
        await chronicle.Append(chronicleId, ChronicleRecordBuilder.Entry(chronicleId, "intent", item, DateTime.UtcNow, null, actor.Author(),
            "Added during the execution."), ct);
        return item;
    }

    /// <summary>
    /// Says a person carried an event out by hand: an injectDelivery naming it, to whom it reached (the event's
    /// recipients unless given) and how it went.
    /// </summary>
    public async Task<JsonObject> CarryOut(string chronicleId, string plannedEventId, string? note, IReadOnlyList<string>? to, Actor actor, int audience, DateTime at, CancellationToken ct)
    {
        var record = await Record(chronicleId, ct);
        var items = Items(record);
        if (!items.TryGetValue(plannedEventId, out var planned) || (string?)planned["kind"] != "plannedEvent" || Hidden(planned, audience))
            throw new TimelineException(StatusCodes.Status404NotFound, "EVENT_UNKNOWN", $"The record {chronicleId} has no event {plannedEventId}.");
        var stem = $"delivery-{plannedEventId}";
        var id = stem;
        for (var n = 2; items.ContainsKey(id); n++)
            id = $"{stem}-{n}";
        var recipients = to is { Count: > 0 } ? to : (planned["inject"]?["to"] as JsonArray ?? []).Select(t => (string?)t).OfType<string>().ToList();
        var delivery = new JsonObject
        {
            ["kind"] = "injectDelivery", ["id"] = id, ["at"] = at.ToUniversalTime().ToString("O"), ["plannedEventId"] = plannedEventId,
            ["visibility"] = (string?)planned["visibility"] ?? "excon"
        };
        if (recipients.Count > 0)
            delivery["to"] = new JsonArray(recipients.Select(r => (JsonNode)r).ToArray());
        if (!string.IsNullOrWhiteSpace(note))
            delivery["note"] = note.Trim();
        await chronicle.Append(chronicleId, ChronicleRecordBuilder.Entry(chronicleId, "asRun", delivery, DateTime.UtcNow, null, actor.Author(),
            $"Carried out by hand: {(string?)planned["title"]}."), ct);
        return delivery;
    }

    /// <summary>
    /// A milestone of the execution's clock (start, pause, resume, end), as Mission Control controls it; everyone sees
    /// it, and its note, so nothing goes in the note that participants shouldn't read.
    /// One already in the record with this id and type (published by a move whose answer was lost, or that couldn't save
    /// the clock afterwards) publishes nothing more, so the move can be asked again instead of being refused for good.
    /// Answers when the milestone happened: the time the record already holds for it, otherwise <paramref name="at"/>.
    /// One the clock has moved on from since (an end given up, then a pause) is revised to <paramref name="at"/>.
    /// </summary>
    public async Task<DateTime> Milestone(string chronicleId, string type, string id, string? note, DateTime at, Actor actor, CancellationToken ct)
    {
        var record = await Record(chronicleId, ct);
        var items = Items(record);
        var (op, revises) = ("add", (string?)null);
        if (items.TryGetValue(id, out var existing) && (string?)existing["kind"] == "milestone" && (string?)existing["type"] == type)
        {
            // Its time stands unless the clock moved again after it (the move was given up, then others made): then it happens now.
            var recorded = When(existing);
            var overtaken = recorded is null || items.Values.Any(i => (string?)i["kind"] == "milestone" && When(i) > recorded);
            if (!overtaken)
                return recorded!.Value;
            (op, revises) = ("revise", Latest(record).GetValueOrDefault(id));
        }
        var milestone = new JsonObject
        {
            ["kind"] = "milestone", ["id"] = id, ["at"] = at.ToUniversalTime().ToString("O"), ["type"] = type, ["visibility"] = "participant"
        };
        if (!string.IsNullOrWhiteSpace(note))
            milestone["note"] = note.Trim();
        await chronicle.Append(chronicleId, ChronicleRecordBuilder.Entry(chronicleId, "asRun", milestone, at, null, actor.Author(),
            $"The execution {(type switch { "start" => "started", "pause" => "paused", "resume" => "resumed", _ => "ended" })}.", op, revises), ct);
        return at;
    }

    /// <summary>The id of the observation that keeps why an execution was started while events weren't ready.</summary>
    public const string StartedAnywayId = "ob-start-anyway";

    /// <summary>
    /// Keeps why a person started the execution while <paramref name="events"/> events weren't ready: an observation by
    /// that person about the start milestone, for exercise control only. The milestone itself is for everyone, and a
    /// reason written by exercise control, with a count of events some can't see, isn't. One already in the record
    /// (from a start that couldn't save the clock afterwards) publishes nothing more.
    /// </summary>
    public async Task StartedAnyway(string chronicleId, string milestoneId, int events, string reason, DateTime at, Actor actor, CancellationToken ct)
    {
        var record = await Record(chronicleId, ct);
        if (Items(record).ContainsKey(StartedAnywayId))
            return;
        var observation = new JsonObject
        {
            ["kind"] = "observation", ["id"] = StartedAnywayId, ["at"] = at.ToUniversalTime().ToString("O"), ["by"] = actor.User,
            ["text"] = $"Started anyway: {ExecutionReadiness.Events(events)} {(events == 1 ? "was" : "were")} not ready. Reason: {reason.Trim()}",
            ["about"] = new JsonArray(milestoneId), ["visibility"] = "excon"
        };
        await chronicle.Append(chronicleId, ChronicleRecordBuilder.Entry(chronicleId, "asRun", observation, at, null, actor.Author(),
            "Why the execution was started while events weren't ready."), ct);
    }

    private static DateTime? When(JsonObject item) =>
        DateTime.TryParse((string?)item["at"], null, System.Globalization.DateTimeStyles.RoundtripKind, out var at) ? at.ToUniversalTime() : null;

    /// <summary>Whether the item is above what the caller's audience sees.</summary>
    private static bool Hidden(JsonObject item, int audience) => Timeline.Rank((string?)item["visibility"]) > audience;

    private async Task<JsonObject> Record(string chronicleId, CancellationToken ct) =>
        await chronicle.Get(chronicleId, ct)
        ?? throw new TimelineException(StatusCodes.Status409Conflict, "RECORD_MISSING", $"Chronicle has no record {chronicleId}.");

    private static Dictionary<string, JsonObject> Items(JsonObject record) =>
        ChronicleRecordBuilder.ItemsOf(record).GroupBy(x => (string)x.Item["id"]!).ToDictionary(g => g.Key, g => g.Last().Item);

    private static Dictionary<string, string> Latest(JsonObject record)
    {
        var latest = new Dictionary<string, string>();
        foreach (var e in (record["history"] as JsonArray ?? []).OfType<JsonObject>())
            if ((string?)e["itemId"] is { } itemId && (string?)e["id"] is { } entryId)
                latest[itemId] = entryId;
        return latest;
    }
}
