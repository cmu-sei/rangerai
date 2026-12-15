// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Globalization;
using System.Text.Json.Nodes;

namespace MissionControl.Api.Domain;

/// <summary>
/// A <see cref="Finding"/> about an execution's start: the event it is about (none for <c>EVENTS_NOT_SHOWN</c>), and what
/// a person can do about it.
/// </summary>
public sealed record ReadinessFinding(string Severity, string Code, string Message) : Finding(Severity, Code, Message, 0)
{
    public string? PlannedEventId { get; init; }
    public string? EventTitle { get; init; }
    public string? Hint { get; init; }
}

/// <summary>
/// Whether an execution's events will happen as its timeline says, before its clock starts. It reads only what apps
/// and people have published in the execution's record (assignments, results, and who wrote what when) and knows
/// nothing of how any app schedules: an app that won't carry an event out says so itself, as an assignment that needs
/// approval with no reference, and its own sentence is what is shown.
///
/// An event is ready when it has happened already or any assignment of it is confirmed (an app's, or exercise
/// control's). Otherwise it is reported once, by its open assignment nearest to ready: proposed (a person confirms it
/// here), then needing approval in its app, then not scheduled; with no assignment at all it is uncarried, which only
/// warns, so a tabletop starts. Beside that, an event with no time that no assignment explains warns, and so does one
/// added or changed during the execution after the latest entry of an app that carries out its other events: the app
/// may not have read it yet. (An app that read it and published nothing looks the same; the record can't tell.)
/// </summary>
public static class ExecutionReadiness
{
    public const string Stop = "stop";
    public const string Warning = "warning";

    /// <summary>
    /// The findings as <paramref name="audience"/> may read them, stops first, each group in the timeline's order. What
    /// is found on an event, or with an assignment, above the audience is counted in one finding and not named.
    /// </summary>
    public static List<ReadinessFinding> Check(JsonObject record, int audience)
    {
        var all = Check(record, out var events);
        var above = (record["asBuilt"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(i => (string?)i["kind"] == "assignment" && Timeline.Rank((string?)i["visibility"]) > audience)
            .Select(i => (string?)i["of"]).ToHashSet();
        var hidden = events.Where(e => Timeline.Rank(e.Visibility) > audience || above.Contains(e.Id)).Select(e => e.Id).ToHashSet();
        var shown = all.Where(f => !hidden.Contains(f.PlannedEventId!)).ToList();
        var unseen = all.Where(f => hidden.Contains(f.PlannedEventId!)).ToList();
        if (unseen.Count > 0)
        {
            var count = unseen.Select(f => f.PlannedEventId).Distinct().Count();
            shown.Add(Found(unseen.Any(f => f.Severity == Stop) ? Stop : Warning, "EVENTS_NOT_SHOWN", null,
                $"{Events(count)} you can't see {(count == 1 ? "isn't" : "aren't")} ready.", "A designer of the scenario can see and settle them."));
        }
        return [.. shown.Where(f => f.Severity == Stop), .. shown.Where(f => f.Severity != Stop)];
    }

    /// <summary>How many events have a stop open, whoever may see them: what starting anyway passes over.</summary>
    public static int StoppedEvents(JsonObject record) =>
        Check(record, out _).Where(f => f.Severity == Stop).Select(f => f.PlannedEventId).Distinct().Count();

    public static string Events(int count) => count == 1 ? "1 event" : $"{count} events";

    /// <summary>Every finding, as a designer reads the record, in the timeline's order.</summary>
    private static List<ReadinessFinding> Check(JsonObject record, out List<TimelineEventView> events)
    {
        events = Timeline.ForExecution(record, 2, TimeSpan.Zero, false, DateTime.UtcNow).Phases.SelectMany(p => p.Events).ToList();

        // Where the record's history last wrote each planned event since the execution was made (what was copied from the
        // scenario is older than the record), and where each app last wrote anything.
        var history = (record["history"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var created = When(record["created"]);
        var written = new Dictionary<string, int>();
        var heard = new Dictionary<string, int>();
        for (var i = 0; i < history.Count; i++)
        {
            if ((string?)history[i]["part"] == "intent" && (string?)history[i]["itemId"] is { } itemId && created is not null && When(history[i]["recordedAt"]) >= created)
                written[itemId] = i;
            if ((string?)history[i]["author"]?["app"] is { } app)
                heard[app] = i;
        }
        // The apps that carry out events of this execution, and have written to its record under that name.
        var apps = events.SelectMany(e => e.Assignments).Select(a => a.By).Where(by => by != Excon && heard.ContainsKey(by)).Distinct().ToList();

        var findings = new List<ReadinessFinding>();
        foreach (var e in events.Where(e => e.Happened != true))
        {
            if (e.Assignments.Any(a => a.State == "confirmed" && a.By == Excon))
                continue;
            if (!e.Assignments.Any(a => a.State == "confirmed"))
            {
                findings.Add(Open(e));
                if (e.Offset is null && !e.Assignments.Any(a => !string.IsNullOrWhiteSpace(a.How)))
                    findings.Add(Found(Warning, "EVENT_NO_TIME", e, $"“{e.Title}” has no time, and nobody has said when it will happen.",
                        "Give it to exercise control, who decide when; or give it a time in the scenario, for the next execution."));
            }
            if (written.TryGetValue(e.Id, out var at) && apps.Where(app => heard[app] < at).ToList() is { Count: > 0 } silent)
                findings.Add(Found(Warning, "DECISIONS_PENDING", e,
                    $"{string.Join(" and ", silent)} {(silent.Count == 1 ? "has" : "have")} published nothing since “{e.Title}” was added or changed, so may not have decided on it yet.",
                    $"Wait a moment for {string.Join(" and ", silent)}, or give the event to exercise control."));
        }
        return findings;
    }

    private const string Excon = "excon";

    /// <summary>The one finding for an event nobody has confirmed: its open assignment nearest to ready, or that it has none.</summary>
    private static ReadinessFinding Open(TimelineEventView e)
    {
        if (e.Assignments.Count == 0)
            return Found(Warning, "EVENT_UNCARRIED", e, $"“{e.Title}” has nobody to carry it out: no app has taken it, and it isn't given to exercise control.",
                "It will wait for a person to do it by hand. To say who, give it to exercise control.");
        if (e.Assignments.FirstOrDefault(a => a.State != "needsApproval") is { } proposed)
            return Found(Stop, "ASSIGNMENT_PROPOSED", e,
                $"“{e.Title}” is proposed, not confirmed: {proposed.By} matched it{(Said(proposed) is { } how ? $" to “{how}”" : "")} and waits for a person to confirm.",
                "Open the event and press Confirm: it is one click.");
        if (e.Assignments.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.Reference)) is { } drafted)
            return Found(Stop, "ASSIGNMENT_NEEDS_APPROVAL", e,
                $"“{e.Title}” waits for approval in {drafted.By}, which drafted something new to carry it out{(Said(drafted) is { } how ? $": {how}" : "")}.",
                $"A person approves the draft in {drafted.By}, which then confirms it. It can't be confirmed here.");
        var refused = e.Assignments[0];
        return Found(Stop, "ASSIGNMENT_NOT_SCHEDULED", e,
            $"{refused.By} will not carry out “{e.Title}” as things stand. {(Said(refused) is { } why ? $"It says: {why}" : "It didn't say why.")}",
            $"Change what {refused.By} asks for, or give the event to exercise control.");
    }

    private static DateTimeOffset? When(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue(out string? s) && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;

    private static string? Said(AssignmentView a) => string.IsNullOrWhiteSpace(a.How) ? null : a.How.Trim();

    /// <summary>The one place a readiness finding is made.</summary>
    private static ReadinessFinding Found(string severity, string code, TimelineEventView? e, string message, string hint) =>
        new(severity, code, message) { PlannedEventId = e?.Id, EventTitle = e?.Title, Hint = hint };
}
