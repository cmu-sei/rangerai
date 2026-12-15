// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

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
}

/// <summary>
/// Whether an execution's events will happen as its timeline says, before its clock starts. It reads only what apps
/// and people have published in the execution's record (assignments and results) and knows nothing of how any app
/// schedules: an app that won't carry an event out says so itself, as an assignment that needs approval with no
/// reference, and its own sentence is what is shown.
///
/// An event is ready when it has happened already or any assignment of it is confirmed (an app's, or exercise
/// control's). Otherwise it is reported once, by its open assignment nearest to ready: proposed (a person confirms it
/// here), then needing approval in its app, then not scheduled; with no assignment at all it is uncarried, which only
/// warns, so a tabletop starts. Beside that, an event with no time that no assignment explains warns. Whether an app
/// has read an event that was added or changed since isn't reported: an app rightly publishes nothing for an event it
/// has nothing to do with, so the record can't tell.
/// </summary>
public static class ExecutionReadiness
{
    public const string Stop = "stop";
    public const string Warning = "warning";

    /// <summary>
    /// The findings as <paramref name="audience"/> may read them, stops first, each group in the timeline's order. What
    /// is found on an event, or with an assignment, above the audience is counted in one finding and not named. An
    /// assignment that says no visibility of its own has its event's. <paramref name="appName"/> gives what a person
    /// calls the app an assignment is by; without it, the name the app published as.
    /// </summary>
    public static List<ReadinessFinding> Check(JsonObject record, int audience, Func<string, string>? appName = null)
    {
        var all = Check(record, appName ?? (by => by), out var events);
        var visibility = events.ToDictionary(e => e.Id, e => e.Visibility);
        var above = (record["asBuilt"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(i => (string?)i["kind"] == "assignment" && (string?)i["of"] is { } of
                && Timeline.Rank((string?)i["visibility"] ?? visibility.GetValueOrDefault(of)) > audience)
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
        Check(record, by => by, out _).Where(f => f.Severity == Stop).Select(f => f.PlannedEventId).Distinct().Count();

    public static string Events(int count) => count == 1 ? "1 event" : $"{count} events";

    /// <summary>Every finding, as a designer reads the record, in the timeline's order.</summary>
    private static List<ReadinessFinding> Check(JsonObject record, Func<string, string> appName, out List<TimelineEventView> events)
    {
        events = Timeline.ForExecution(record, 2, TimeSpan.Zero, false, DateTime.UtcNow).Phases.SelectMany(p => p.Events).ToList();
        var findings = new List<ReadinessFinding>();
        foreach (var e in events.Where(e => e.Happened != true))
        {
            if (e.Assignments.Any(a => a.State == "confirmed"))
                continue;
            findings.Add(Open(e, appName));
            if (e.Offset is null && !e.Assignments.Any(a => !string.IsNullOrWhiteSpace(a.How)))
                findings.Add(Found(Warning, "EVENT_NO_TIME", e, $"“{e.Title}” has no time, and nobody has said when it will happen.",
                    "Give it to exercise control, who decide when; or give it a time in the scenario, for the next execution."));
        }
        return findings;
    }

    /// <summary>The one finding for an event nobody has confirmed: its open assignment nearest to ready, or that it has none.</summary>
    private static ReadinessFinding Open(TimelineEventView e, Func<string, string> appName)
    {
        if (e.Assignments.Count == 0)
            return Found(Warning, "EVENT_UNCARRIED", e, $"“{e.Title}” has nobody to carry it out: no app has taken it, and it isn't given to exercise control.",
                "It will wait for a person to do it by hand. To say who, give it to exercise control.");
        if (e.Assignments.FirstOrDefault(a => a.State != "needsApproval") is { } proposed)
            return Found(Stop, "ASSIGNMENT_PROPOSED", e,
                $"“{e.Title}” is proposed, not confirmed: {appName(proposed.By)} matched it{(Said(proposed) is { } how ? $" to “{how}”" : "")} and waits for a person to confirm.",
                "Open the event and press Confirm: it is one click.");
        if (e.Assignments.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.Reference)) is { } drafted)
            return Found(Stop, "ASSIGNMENT_NEEDS_APPROVAL", e,
                $"“{e.Title}” waits for approval in {appName(drafted.By)}, which drafted something new to carry it out{(Said(drafted) is { } how ? $": {how}" : "")}.",
                $"A person approves the draft in {appName(drafted.By)}, which then confirms it. It can't be confirmed here.");
        var refused = e.Assignments[0];
        return Found(Stop, "ASSIGNMENT_NOT_SCHEDULED", e,
            $"{appName(refused.By)} will not carry out “{e.Title}” as things stand. {(Said(refused) is { } why ? $"It says: {why}" : "It didn't say why.")}",
            $"Do what {appName(refused.By)} asks, or give the event to exercise control.");
    }

    private static string? Said(AssignmentView a) => string.IsNullOrWhiteSpace(a.How) ? null : a.How.Trim();

    /// <summary>The one place a readiness finding is made.</summary>
    private static ReadinessFinding Found(string severity, string code, TimelineEventView? e, string message, string hint) =>
        new(severity, code, message) { PlannedEventId = e?.Id, EventTitle = e?.Title, Hint = hint };
}
