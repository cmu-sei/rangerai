// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints;

/// <summary>A scenario is on a scenario type, or a version of one, that isn't published on this server.</summary>
public sealed class ScenarioTypeUnpublishedException(string message) : InvalidOperationException(message);

/// <summary>A scenario with its scenario type and the rows the ledger rules read, loaded together.</summary>
public sealed record ScenarioState(Scenario Scenario, ScenarioType ScenarioType, List<Decision> Decisions)
{
    public static async Task<ScenarioState?> Load(BuilderDb db, ScenarioTypeCatalog scenarioTypes, int id, CancellationToken ct)
    {
        var scenario = await db.Scenarios.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (scenario is null)
            return null;
        var scenarioType = scenarioTypes.Find(scenario.ScenarioTypeId, scenario.ScenarioTypeVersion)
                   ?? throw new ScenarioTypeUnpublishedException($"Scenario {id} is on scenario type '{scenario.ScenarioTypeId}' {scenario.ScenarioTypeVersion}, which isn't published here.");
        var decisions = await db.Decisions.Where(d => d.ScenarioId == id).ToListAsync(ct);
        var enclave = scenarioType.Topology ? await db.Enclaves.AsNoTracking().FirstOrDefaultAsync(e => e.ScenarioId == id, ct) : null;
        return new ScenarioState(scenario, scenarioType, decisions) { Enclave = enclave };
    }

    public static IResult Missing(int id) => ErrorResults.NotFound("SCENARIO_UNKNOWN", $"There is no scenario {id}.");

    /// <summary>The scenario's enclave as it was when the scenario was loaded, for the checks to read; none without a network.</summary>
    public Enclave? Enclave { get; init; }

    public ProgressView Progress() => Ledger.Progress(ScenarioType, Scenario, Decisions, Enclave);
}
