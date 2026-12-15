// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Scenarios;

public record CreateScenario(string? Name, string? ScenarioTypeId);

/// <summary>
/// A scenario in a list. <see cref="Status"/> is building, or ready (to execute) once its last stage's gate passes;
/// <see cref="Version"/> is the version its last execution was made from, <see cref="Executions"/> how many it has had,
/// and <see cref="Chronicle"/> where its Chronicle record stands.
/// </summary>
public record ScenarioSummary(
    int Id, string Slug, string Name, string ScenarioTypeId, string ScenarioTypeVersion, string Owner, int Stage, DateTime Created, DateTime Updated, bool Archived,
    string? YourRole = null)
{
    public string Status { get; init; } = "building";
    public int? Version { get; init; }
    public int Executions { get; init; }
    public ChronicleStatus? Chronicle { get; init; }

    /// <summary>The scenario, the caller's membership of it (Owner, Editor, Deployer or Participant), if any, and its executions' count.</summary>
    public static ScenarioSummary From(Scenario s, string status, ChronicleOptions chronicle, MembershipRole? yourRole = null, int executions = 0) =>
        new(s.Id, s.Slug, s.Name, s.ScenarioTypeId, s.ScenarioTypeVersion, s.Owner, s.Stage, s.Created, s.Updated, s.Archived, yourRole?.ToString())
        {
            Status = status,
            Version = s.Version,
            Executions = executions,
            Chronicle = ChronicleStatus.Of(s, chronicle)
        };

    /// <summary>The same, reading the scenario's answers for its status.</summary>
    public static async Task<ScenarioSummary> Of(BuilderDb db, ScenarioTypeCatalog scenarioTypes, ChronicleOptions chronicle, Scenario s, CancellationToken ct,
        MembershipRole? yourRole = null)
    {
        var decisions = await db.Decisions.AsNoTracking().Where(d => d.ScenarioId == s.Id).ToListAsync(ct);
        var enclave = await db.Enclaves.AsNoTracking().FirstOrDefaultAsync(e => e.ScenarioId == s.Id, ct);
        return From(s, StatusOf(scenarioTypes, s, decisions, enclave), chronicle, yourRole, await db.Runs.CountAsync(r => r.ScenarioId == s.Id, ct));
    }

    /// <summary>Building, for a scenario whose scenario type isn't here to say.</summary>
    public static string StatusOf(ScenarioTypeCatalog scenarioTypes, Scenario s, IReadOnlyList<Decision> decisions, Enclave? enclave) =>
        scenarioTypes.Find(s.ScenarioTypeId, s.ScenarioTypeVersion) is { } scenarioType ? ScenarioDocument.Status(scenarioType, s, decisions, enclave) : "building";
}

/// <summary>
/// POST /scenarios — a new scenario on a scenario type's first stage. The caller becomes its owner. Its Chronicle
/// record (id: the slug) is written in the background from now on, so Chronicle lists the scenario from the start; a
/// Chronicle that doesn't answer doesn't stop or slow the scenario, and the record catches up when it does.
/// </summary>
public class CreateEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/scenarios", async (CreateScenario body, HttpContext http, ScenarioTypeCatalog scenarioTypes, BuilderDb db,
            ChronicleSync sync, IOptions<ChronicleOptions> chronicle, CancellationToken ct) =>
        {
            var name = body.Name?.Trim();
            if (string.IsNullOrEmpty(name))
                return ErrorResults.BadRequest("NAME_REQUIRED", "Give the scenario a name.");
            var scenarioType = scenarioTypes.Find(body.ScenarioTypeId ?? string.Empty);
            if (scenarioType is null)
                return ErrorResults.BadRequest("SCENARIO_TYPE_UNKNOWN",
                    $"There is no scenario type '{body.ScenarioTypeId}'. Scenario types: {string.Join(", ", scenarioTypes.Offered.Select(k => k.Id))}.");
            if (scenarioTypes.IsRetired(scenarioType.Id))
                return ErrorResults.BadRequest("SCENARIO_TYPE_RETIRED",
                    $"'{scenarioType.Name}' is retired, so new scenarios can't use it. Scenario types: {string.Join(", ", scenarioTypes.Offered.Select(k => k.Id))}.");

            var taken = (await db.Scenarios.Select(s => s.Slug).ToListAsync(ct)).ToHashSet();
            var caller = Caller.From(http);
            var now = DateTime.UtcNow;
            var scenario = new Scenario
            {
                Slug = Slug.Unique(name, taken),
                Name = name,
                ScenarioTypeId = scenarioType.Id,
                ScenarioTypeVersion = scenarioType.Version,
                Owner = caller.User,
                Created = now,
                Updated = now
            };
            db.Scenarios.Add(scenario);
            await db.SaveChangesAsync(ct);
            // The creator is its first Owner.
            db.Memberships.Add(new Membership { ScenarioId = scenario.Id, Username = caller.User, Role = MembershipRole.Owner });
            await db.SaveChangesAsync(ct);

            // A question that defaults to the scenario's name starts answered with it; the owner can change it later.
            var value = JsonValue.Create(name).ToJsonString(Ledger.Storage);
            foreach (var stage in scenarioType.Stages)
                foreach (var q in stage.Questions.Where(q => q.Default == ScenarioType.ScenarioNameDefault))
                {
                    db.Edits.Add(new Edit { ScenarioId = scenario.Id, Target = q.Id, After = value, By = caller.User, Via = caller.Via, Time = now });
                    db.Decisions.Add(new Decision
                    {
                        ScenarioId = scenario.Id, QuestionId = q.Id, Stage = stage.Number, Value = value,
                        Who = caller.IsAgent ? Who.Proposed : Who.Stated, DecidedBy = caller.User, Via = caller.Via,
                        Reason = "Defaults to the scenario's name.", Time = now
                    });
                }
            await db.SaveChangesAsync(ct);

            sync.Request(scenario.Id);
            return Results.Created($"/api/scenarios/{scenario.Id}", await ScenarioSummary.Of(db, scenarioTypes, chronicle.Value, scenario, ct, MembershipRole.Owner));
        }).Requires(Need.CreateScenarios).WithTags(tag);
}
