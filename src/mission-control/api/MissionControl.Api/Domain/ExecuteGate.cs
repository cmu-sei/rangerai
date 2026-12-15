// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

namespace MissionControl.Api.Domain;

/// <summary>
/// What stands between a scenario and an execution. Only a check that stops does: a finding with severity
/// <c>stop</c> that isn't an open question or a missing draft. Those two are what the scenario still lacks, which the
/// Execute dialog reports and a person may execute without.
/// </summary>
public static class ExecuteGate
{
    /// <summary>The findings that refuse an execution.</summary>
    public static List<Finding> Stops(IEnumerable<Finding> findings) =>
        findings.Where(f => f.StopsExecute()).ToList();

    /// <summary>What the scenario still lacks: open questions and missing drafts.</summary>
    public static List<Finding> Lacks(IEnumerable<Finding> findings) =>
        findings.Where(f => f.HoldsStage()).ToList();

    public static List<Finding> Warnings(IEnumerable<Finding> findings) => findings.Where(f => f.Severity != Finding.Stop).ToList();
}

/// <summary>
/// The findings Execute reads: the open stage's gate, as <see cref="Ledger.Progress"/> gives it. One place, so the
/// rule can be given more to read (and a test can give it a stop).
/// </summary>
public sealed class ExecuteChecks
{
    public Func<ScenarioType, Scenario, IReadOnlyList<Decision>, Enclave?, IReadOnlyList<Finding>> Findings { get; set; } =
        (scenarioType, scenario, decisions, enclave) => Ledger.Progress(scenarioType, scenario, decisions, enclave).Gate.Findings;
}
