// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ScenarioBuilder.Api.Domain;
using ScenarioBuilder.Api.Endpoints.Enclaves;
using ScenarioBuilder.Api.Endpoints.GraySpace;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.Runs;

/// <summary>A name for the run, and the core it deploys; each left out is the scenario's next run number, and the connected deployment's core.</summary>
public record StartRun(string? Name, string? CoreVersion, string? CoreScope);

/// <summary>
/// POST /scenarios/{id}/runs — starts a run: saves the enclave draft to the connected deployment (so GraySpace checks
/// it, and the run has a version), then records the run, which the run steps carry on with: a deployment of its own,
/// the enclave stored in it, and a rollout of a core and one instance. The core is the connected deployment's version
/// and scope, or its first shipped version at tier1 when it has none deployed. 202, with the run as it starts.
/// </summary>
public class StartEndpoint : IEndpoint
{
    private const int NameLength = 100;

    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/scenarios/{id:int}/runs", async (int id, StartRun? body, HttpContext http, BuilderDb db, GraySpaceClient grayspace,
                RunReconciler reconciler, CancellationToken ct) =>
            {
                if (await EnclaveRules.Find(db, id, ct) is not { } enclave)
                    return ScenarioState.Missing(id);
                if (EnclaveRules.Slug(enclave) is not { } slug)
                    return EnclaveRules.Unnamed();
                var scope = body?.CoreScope?.Trim() is { Length: > 0 } s ? s : null;
                if (scope is not (null or "full" or "tier1"))
                    return ErrorResults.BadRequest("SCOPE_INVALID", "A core's scope is full or tier1.");
                var prefix = (string?)EnclaveRules.Spec(enclave)["prefix"] is { } p && p.Trim().Length > 0 ? p.Trim() : null;
                if (prefix is null)
                    return ErrorResults.BadRequest("PREFIX_REQUIRED", "Give the enclave a hostname prefix under Enclave first; the run's instance takes it.");

                await EnclaveRules.Save(grayspace, enclave, slug, ct);
                EnclaveRules.Touch(db, enclave, http);
                await db.SaveChangesAsync(ct);

                var (deployedVersion, deployedScope) = await Core(grayspace, ct);
                var version = body?.CoreVersion?.Trim() is { Length: > 0 } v ? v : deployedVersion;
                if (version is null)
                    return ErrorResults.Conflict("NO_CORE_VERSION", "GraySpace ships no core version to deploy, and none was given.");

                var scenario = (await db.Scenarios.FindAsync([id], ct))!;
                var number = await db.Runs.CountAsync(r => r.ScenarioId == id, ct) + 1;
                var name = body?.Name?.Trim() is { Length: > 0 } n ? n : $"{scenario.Name} run {number}";
                var now = DateTime.UtcNow;
                var run = new Run
                {
                    ScenarioId = id,
                    Name = name.Length > NameLength ? name[..NameLength] : name,
                    Spec = enclave.Spec,
                    Enclave = slug,
                    EnclaveVersion = enclave.Version,
                    Prefix = prefix,
                    CoreVersion = version,
                    CoreScope = scope ?? deployedScope ?? "tier1",
                    State = RunState.Creating,
                    StartedBy = Caller.From(http).User,
                    Started = now,
                    Updated = now
                };
                db.Runs.Add(run);
                await db.SaveChangesAsync(ct);
                reconciler.Wake();
                return Results.Json(RunView.From(run, await RunRules.Connected(db, ct)), statusCode: StatusCodes.Status202Accepted);
            })
            .AddEndpointFilter<GraySpaceFilter>().Requires(Need.DeployScenario).WithTags(tag);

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
