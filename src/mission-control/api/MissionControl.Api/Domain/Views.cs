// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;

namespace MissionControl.Api.Domain;

public record QuestionView(string Id, int Stage, string Text, string Why, string? Recommended, AnswerType Answer, List<string>? Options)
{
    public static QuestionView From(ScenarioTypeQuestion q, int stage) => new(q.Id, stage, q.Text, q.Why, q.Recommended, q.Answer, q.Options);
}

/// <summary>An answer, or the record that its question doesn't apply to this scenario: then there is no value, and the reason says why.</summary>
public record AnsweredView(string Id, int Stage, JsonNode? Value, Who Who, string By, Via Via, string? Reason, DateTime Time, bool NotApplicable = false)
{
    /// <summary>
    /// The passages of the scenario's sources the answer came from; absent when it cites none. Only the scenario's
    /// designers (its owners and editors, and Administrators) are given them: a quote is a source's own text.
    /// </summary>
    public List<Citation>? Citations { get; init; }

    public static AnsweredView From(Decision d) =>
        new(d.QuestionId, d.Stage, JsonNode.Parse(d.Value), d.Who, d.DecidedBy, d.Via, d.Reason, d.Time, d.NotApplicable) { Citations = Domain.Citations.View(d.Citations) };
}

public record ProposalView(int Id, string QuestionId, JsonNode? Before, JsonNode? After, string Reason, string ProposedBy, ProposalStatus Status)
{
    /// <summary>The passages the proposed value came from, as an answer's; absent when it cites none.</summary>
    public List<Citation>? Citations { get; init; }

    public static ProposalView From(Proposal p) =>
        new(p.Id, p.QuestionId, p.Before is null ? null : JsonNode.Parse(p.Before), JsonNode.Parse(p.After), p.Reason, p.ProposedBy, p.Status) { Citations = Domain.Citations.View(p.Citations) };
}

/// <summary>
/// Something wrong with the scenario as it stands, and the stage it is about. Severity is "stop" or "warning".
/// <see cref="QuestionId"/> is the answer it is about, <see cref="Item"/> the place of the list item or event in that
/// answer (from 0), and <see cref="Hint"/> what to do about it. An open question or a missing draft
/// (<see cref="HoldsStage"/>) keeps its stage from closing; a stop from a check (<see cref="ScenarioChecks"/>) keeps the
/// scenario from being executed; a warning stops nothing.
/// </summary>
public record Finding(string Severity, string Code, string Message, int Stage, string? QuestionId = null, int? Item = null, string? Hint = null)
{
    public const string Stop = "stop";
    public const string Warning = "warning";
    public const string QuestionOpen = "QUESTION_OPEN";
    public const string DraftMissing = "DRAFT_MISSING";

    /// <summary>Whether it keeps its stage from closing: a question not answered, or a draft not written.</summary>
    public bool HoldsStage() => Code is QuestionOpen or DraftMissing;

    /// <summary>Whether it keeps the scenario from being executed: a stop that a check found.</summary>
    public bool StopsExecute() => Severity == Stop && !HoldsStage();
}

/// <summary>
/// <see cref="Passes"/> says whether the open stage can close: every question answered and every draft due written.
/// <see cref="Findings"/> holds those and what the checks found in every answer so far, which never keeps a stage open.
/// </summary>
public record GateView(bool Passes, List<Finding> Findings);

/// <summary>Where a scenario stands: the open stage, what's left in it, and everything answered so far.</summary>
public record ProgressView(
    string ScenarioTypeId,
    int Stage,
    string StageTitle,
    bool LastStage,
    GateView Gate,
    List<QuestionView> Open,
    List<AnsweredView> Answered,
    List<string> DraftsDue,
    bool Delegated)
{
    /// <summary>The version of the scenario type the scenario was made on, which is the one it runs on.</summary>
    public string ScenarioTypeVersion { get; init; } = string.Empty;

    /// <summary>The context the person gave, so the agent knows what it can search. The progress endpoint fills it.</summary>
    public List<SourceSummary> Sources { get; init; } = [];

    /// <summary>The caller's membership of the scenario (Owner, Editor, Deployer or Participant); null when they have none.</summary>
    public string? YourRole { get; init; }
}

public record SourceSummary(int Id, string Name, SourceKind Kind, int Characters);
