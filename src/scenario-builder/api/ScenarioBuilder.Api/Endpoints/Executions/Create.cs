// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ScenarioBuilder.Api.Domain;
using ScenarioBuilder.Api.Endpoints.Enclaves;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.Executions;

/// <summary>A name for the execution, and the core its network deploys; each left out is the scenario's next execution number, and the connected deployment's core.</summary>
public record CreateExecution(string? Name, string? CoreVersion, string? CoreScope);

/// <summary>
/// POST /scenarios/{id}/executions — makes an execution of the scenario's released version. Chronicle first starts the
/// execution's own record, <c>{slug}-x{n}</c>, seeded from the scenario's. With a network (a scenario type with a
/// topology), the enclave as it stood at the release is saved to the connected deployment (so GraySpace checks it, and
/// the execution has a version), and the execution steps carry on: a deployment of its own, the enclave stored in it, and a rollout of a
/// core and one instance, at the connected deployment's version and scope (or its first shipped version at tier1 when it
/// has none deployed); 202. Without a network it is ready to start at once; 201. 409 NOT_RELEASED before a release,
/// and RELEASE_INCOMPLETE while one is unfinished. It takes its turn with the scenario's releases, so the record it
/// copies is the version it names.
/// </summary>
public class CreateEndpoint : IEndpoint
{
    private const int NameLength = 100;

    /// <summary>How many record ids Chronicle may find taken before the execution gives up.</summary>
    private const int RecordAttempts = 20;

    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/scenarios/{id:int}/executions", async (int id, CreateExecution? body, HttpContext http, ScenarioTypeCatalog scenarioTypes, BuilderDb db,
                GraySpaceClient grayspace, ChronicleClient chronicle, RunReconciler reconciler, KeyedLocks locks, CancellationToken ct) =>
            {
                using var turn = await locks.Hold(KeyedLocks.Scenario(id), ct);
                if (await ScenarioState.Load(db, scenarioTypes, id, ct) is not { } state)
                    return ScenarioState.Missing(id);
                var scenario = state.Scenario;
                // The request's filters read it before its turn came: read it again, as whoever went first left it.
                await db.Entry(scenario).ReloadAsync(ct);
                if (scenario.ReleasedVersion is null)
                    return ErrorResults.Conflict("NOT_RELEASED",
                        $"{scenario.Name} isn't released yet. Release it first: an execution runs a released version, from its record in Chronicle.");
                if (scenario.ReleasePending)
                    return ErrorResults.Conflict("RELEASE_INCOMPLETE",
                        $"The last release of {scenario.Name} didn't finish, so its record in Chronicle may hold only part of it. Release it again, then make the execution.");
                var network = state.ScenarioType.Topology;
                var scope = body?.CoreScope?.Trim() is { Length: > 0 } s ? s : null;
                if (scope is not (null or "full" or "tier1"))
                    return ErrorResults.BadRequest("SCOPE_INVALID", "A core's scope is full or tier1.");

                var now = DateTime.UtcNow;
                var number = await db.Runs.CountAsync(r => r.ScenarioId == id, ct) + 1;
                var given = body?.Name?.Trim() is { Length: > 0 } n ? n : null;
                var run = new Run
                {
                    ScenarioId = id,
                    Name = given is null ? Numbered(scenario.Name, number) : Named(given),
                    ScenarioVersion = scenario.ReleasedVersion,
                    Network = network,
                    State = network ? RunState.Creating : RunState.Removed,
                    StartedBy = Caller.From(http).User,
                    Started = now,
                    Updated = now
                };

                if (network)
                {
                    if (await EnclaveRules.Find(db, id, ct) is not { } draft)
                        return ScenarioState.Missing(id);
                    // The network is the released one. A release from before releases kept the enclave has only the draft.
                    var enclave = scenario.ReleasedEnclave is { } kept && kept != draft.Spec ? new Enclave { ScenarioId = id, Spec = kept } : draft;
                    if (EnclaveRules.Slug(enclave) is not { } slug)
                        return EnclaveRules.Unnamed();
                    var prefix = (string?)EnclaveRules.Spec(enclave)["prefix"] is { } p && p.Trim().Length > 0 ? p.Trim() : null;
                    if (prefix is null)
                        return ErrorResults.BadRequest("PREFIX_REQUIRED", "Give the enclave a hostname prefix under Enclave first; the execution's network takes it.");

                    await EnclaveRules.Save(grayspace, enclave, slug, ct);
                    if (ReferenceEquals(enclave, draft))
                    {
                        EnclaveRules.Touch(db, draft, http);
                        await db.SaveChangesAsync(ct);
                    }

                    var (deployedVersion, deployedScope) = await Core(grayspace, ct);
                    var version = body?.CoreVersion?.Trim() is { Length: > 0 } v ? v : deployedVersion;
                    if (version is null)
                        return ErrorResults.Conflict("NO_CORE_VERSION", "GraySpace ships no core version to deploy, and none was given.");
                    run.Spec = enclave.Spec;
                    run.Enclave = slug;
                    run.EnclaveVersion = enclave.Version;
                    run.Prefix = prefix;
                    run.CoreVersion = version;
                    run.CoreScope = scope ?? deployedScope ?? "tier1";
                }

                // The execution's own record, seeded from the scenario's as it stands at its release.
                for (var attempt = 0; run.ChronicleId is null; attempt++)
                {
                    var recordId = $"{scenario.Slug}-x{number + attempt}";
                    // A name left out carries the record's number, so the two agree and no two executions share one.
                    var name = given is null ? Numbered(scenario.Name, number + attempt) : Named(given);
                    try
                    {
                        await chronicle.CreateExecution(scenario.Slug, recordId, name, ct);
                        run.ChronicleId = recordId;
                        run.Name = name;
                    }
                    catch (ChronicleException e) when (e.Status == StatusCodes.Status409Conflict && attempt + 1 < RecordAttempts)
                    {
                        // Taken, by an execution from before this file: the next number.
                    }
                    catch (ChronicleException e) when (e.Status == StatusCodes.Status404NotFound)
                    {
                        return ErrorResults.Conflict("SCENARIO_NOT_IN_CHRONICLE",
                            $"Chronicle has no record {scenario.Slug} to execute. Release {scenario.Name} again, then make the execution.");
                    }
                }

                db.Runs.Add(run);
                await db.SaveChangesAsync(ct);
                if (network)
                    reconciler.Wake();
                return Results.Json(await ExecutionRules.View(db, chronicle, run, ct),
                    statusCode: network ? StatusCodes.Status202Accepted : StatusCodes.Status201Created);
            })
            .Requires(Need.DeployScenario).ChangesExecution().WithTags(tag);

    private static string Named(string name) => name.Length > NameLength ? name[..NameLength] : name;

    /// <summary>The default name: the scenario's, cut short if need be so the number always fits.</summary>
    private static string Numbered(string scenario, int number)
    {
        var suffix = $" execution {number}";
        return (scenario.Length > NameLength - suffix.Length ? scenario[..(NameLength - suffix.Length)].TrimEnd() : scenario) + suffix;
    }

    /// <summary>The connected deployment's core version and scope; with none deployed, the version it ships first (the deployed one, if marked).</summary>
    private static async Task<(string? Version, string? Scope)> Core(GraySpaceClient grayspace, CancellationToken ct)
    {
        var core = await grayspace.Core(HttpMethod.Get, "", null, ct);
        var deployed = core?["version"];
        var name = deployed is JsonObject o ? (string?)o["name"] : deployed is JsonValue value && value.TryGetValue(out string? text) ? text : null;
        var scope = (deployed as JsonObject)?["scope"] is JsonValue sv && sv.TryGetValue(out string? sc) ? sc : (string?)(core?["scope"] as JsonValue);
        if ((string?)core?["status"] != "not_deployed" && name is { Length: > 0 })
            return (name, scope);
        var versions = (await grayspace.Core(HttpMethod.Get, "versions", null, ct) as JsonArray ?? []).OfType<JsonObject>().ToList();
        var shipped = versions.FirstOrDefault(x => x["deployed"]?.GetValue<bool>() == true) ?? versions.FirstOrDefault();
        return ((string?)shipped?["name"], null);
    }
}
