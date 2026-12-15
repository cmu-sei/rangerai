// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

namespace MissionControl.Api.Domain;

/// <summary>
/// What stands between a scenario and an execution. Only a check that stops does: a finding with severity
/// <c>stop</c> that isn't an open question or a missing draft. Those two are what the scenario still lacks, which the
/// Execute dialog reports and a person may execute without.
/// </summary>
public static class ExecuteGate
{
    /// <summary>The findings Execute reads: the gate, as <see cref="Ledger.Progress"/> gives it, with what the checks found.</summary>
    public static IReadOnlyList<Finding> Findings(ScenarioType scenarioType, Scenario scenario, IReadOnlyList<Decision> decisions, Enclave? enclave) =>
        Ledger.Progress(scenarioType, scenario, decisions, enclave).Gate.Findings;

    /// <summary>The findings that refuse an execution.</summary>
    public static List<Finding> Stops(IEnumerable<Finding> findings) =>
        findings.Where(f => f.StopsExecute()).ToList();

    /// <summary>What the scenario still lacks: open questions and missing drafts.</summary>
    public static List<Finding> Lacks(IEnumerable<Finding> findings) =>
        findings.Where(f => f.HoldsStage()).ToList();

    public static List<Finding> Warnings(IEnumerable<Finding> findings) => findings.Where(f => f.Severity != Finding.Stop).ToList();
}
