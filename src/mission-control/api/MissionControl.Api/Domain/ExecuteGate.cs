// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

namespace MissionControl.Api.Domain;

/// <summary>
/// What stands between a scenario and an execution. Only a check that stops does: a finding with severity
/// <c>stop</c> that isn't an open question or a missing draft. Those two are what the scenario still lacks, which the
/// Execute dialog reports and a person may execute without.
/// </summary>
public static class ExecuteGate
{
    /// <summary>The stops that say the scenario isn't finished, rather than that something in it is wrong.</summary>
    public static readonly IReadOnlySet<string> Unfinished = new HashSet<string> { "QUESTION_OPEN", "DRAFT_MISSING" };

    /// <summary>The findings that refuse an execution.</summary>
    public static List<Finding> Stops(IEnumerable<Finding> findings) =>
        findings.Where(f => f.Severity == "stop" && !Unfinished.Contains(f.Code)).ToList();

    /// <summary>What the scenario still lacks: open questions and missing drafts.</summary>
    public static List<Finding> Lacks(IEnumerable<Finding> findings) =>
        findings.Where(f => f.Severity == "stop" && Unfinished.Contains(f.Code)).ToList();

    public static List<Finding> Warnings(IEnumerable<Finding> findings) => findings.Where(f => f.Severity != "stop").ToList();
}

/// <summary>
/// The findings Execute reads: the open stage's gate, as <see cref="Ledger.Progress"/> gives it. One place, so the
/// rule can be given more to read (and a test can give it a stop).
/// </summary>
public sealed class ExecuteChecks
{
    public Func<ScenarioType, Scenario, IReadOnlyList<Decision>, IReadOnlyList<Finding>> Findings { get; set; } =
        (scenarioType, scenario, decisions) => Ledger.Progress(scenarioType, scenario, decisions).Gate.Findings;
}
