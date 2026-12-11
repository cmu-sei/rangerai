// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MissionControl.Api.Domain;
using MissionControl.Api.Endpoints.GraySpace;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Enclaves;

/// <summary>The core to deploy when the scenario's deployment has none: left out, the first version GraySpace ships, at tier1.</summary>
public record DeployEverything(string? CoreVersion, string? CoreScope);

/// <summary>
/// POST /scenarios/{id}/enclave/deploy — Deploy everything, as one GraySpace rollout in the scenario's own deployment:
/// the core if none is deployed, then an instance of the enclave, then the Player view when the scenario has one. An
/// empty enclave is first drafted from the scenario (a small office when it has no network yet); a host whose roles
/// can't run on its image is moved to one they can; GraySpace checks the enclave, and one it can't build stops there
/// (422 ENCLAVE_INVALID, with its findings) before anything is deployed; the enclave is saved
/// to GraySpace as a version; the deployment's draft is written (<c>PUT /draft</c>) and deployed (<c>POST /deploy</c>).
/// GraySpace carries the rollout through on its own, so nobody has to stay on the page; its job and the instance it
/// will build (the enclave's prefix) are recorded for the page to follow. 409 DEPLOY_BUSY while a core job or a rollout
/// is running there; 200 with no job when everything is already deployed.
/// </summary>
public class DeployEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/scenarios/{id:int}/enclave/deploy", async (int id, DeployEverything? body, HttpContext http, BuilderDb db, ScenarioTypeCatalog scenarioTypes,
                GraySpaceClient grayspace, AsBuiltRelay relay, IOptions<EnclaveDraftOptions> options, CancellationToken ct) =>
            {
                if (await ScenarioState.Load(db, scenarioTypes, id, ct) is not { } state)
                    return ScenarioState.Missing(id);
                if (await EnclaveRules.Find(db, id, ct) is not { } enclave)
                    return ScenarioState.Missing(id);
                var scope = body?.CoreScope?.Trim() is { Length: > 0 } s ? s : null;
                if (scope is not (null or "full" or "tier1"))
                    return ErrorResults.BadRequest("SCOPE_INVALID", "A core's scope is full or tier1.");

                // Nothing drafted yet: from the scenario, as Draft from scenario does.
                var spec = EnclaveRules.Spec(enclave);
                var capabilities = await grayspace.ForCore("capabilities", ct) as JsonObject ?? [];
                if (spec["sites"] is not JsonArray { Count: > 0 } && spec["hosts"] is not JsonArray { Count: > 0 })
                {
                    var points = await grayspace.AttachmentPoints(ct);
                    var doc = ScenarioDocument.Build(state.ScenarioType, state.Scenario, state.Decisions);
                    spec = EnclaveDrafter.Draft(doc, spec, capabilities, points, options.Value);
                }
                // Whatever is drafted, nobody should have to fix it by hand to deploy it: a host whose roles can't run on
                // its image goes onto one they can.
                var repairs = EnclaveDrafter.Repair(spec, capabilities);
                enclave.Spec = spec.ToJsonString();
                if (EnclaveRules.Slug(enclave) is not { } slug)
                    return EnclaveRules.Unnamed();
                if ((string?)spec["prefix"] is not { } given || given.Trim().Length == 0)
                    return ErrorResults.BadRequest("PREFIX_REQUIRED", "Give the enclave a hostname prefix under Enclave first; its instance takes it.");
                var prefix = given.Trim();

                await EnclaveRules.Save(grayspace, enclave, slug, ct);
                EnclaveRules.Touch(db, enclave, http);
                await db.SaveChangesAsync(ct);

                // GraySpace's own check, before anything is built: an enclave it can't build stops here, saying why,
                // not after the core has deployed.
                try
                {
                    var query = await grayspace.Undeployed("core", ct);
                    var check = await grayspace.Json(HttpMethod.Post,
                        $"enclaves/{Uri.EscapeDataString(slug)}/validate{query}{(query.Length == 0 ? "?" : "&")}instance={Uri.EscapeDataString(prefix)}", spec, ct);
                    var errors = (check?["findings"] as JsonArray ?? []).OfType<JsonObject>().Where(f => (string?)f["severity"] == "error").ToList();
                    if (errors.Count > 0)
                        return Results.Json(new GraySpaceError("ENCLAVE_INVALID",
                            $"GraySpace can't build this enclave, so nothing was deployed: {string.Join("; ", errors.Select(f => $"{(string?)f["path"]}: {(string?)f["message"]}"))}",
                            check!["findings"]!.DeepClone()), statusCode: StatusCodes.Status422UnprocessableEntity);
                }
                catch (GraySpaceException)
                {
                    // It wouldn't check: the rollout does, and says so in its log.
                }

                var (deployedVersion, deployedScope, deployed) = await grayspace.CoreTarget(ct);
                var version = deployed ? deployedVersion : body?.CoreVersion?.Trim() is { Length: > 0 } v ? v : deployedVersion;
                if (version is null && !deployed)
                    return ErrorResults.Conflict("NO_CORE_VERSION", "GraySpace ships no core version to deploy, and none was given.");
                var draft = new JsonObject
                {
                    ["enclaves"] = new JsonArray(new JsonObject { ["slug"] = slug, ["version"] = enclave.Version, ["prefix"] = prefix })
                };
                // No core in the draft keeps the one deployed; contract 1.26 names it core and keeps base as an alias.
                if (version is not null)
                {
                    var coreScope = deployed ? deployedScope : scope ?? GraySpaceClient.DefaultScope;
                    foreach (var name in new[] { "core", "base" })
                    {
                        var core = new JsonObject { ["version"] = version };
                        if (coreScope is not null)
                            core["scope"] = coreScope;
                        draft[name] = core;
                    }
                }
                // The Player view, when the scenario has one and this GraySpace can make it.
                string? noPlayer = null;
                try
                {
                    if (await grayspace.SetPlayer(state.Scenario.PlayerView, ct))
                        draft["player"] = GraySpaceClient.PlayerDraft(state.Scenario.Name, prefix);
                }
                catch (GraySpaceException e) when (state.Scenario.PlayerView)
                {
                    noPlayer = $"No Player view: {e.Message}";
                }

                JsonNode? accepted;
                try
                {
                    await grayspace.Json(HttpMethod.Put, "draft", draft, ct);
                    accepted = await grayspace.Json(HttpMethod.Post, "deploy", null, ct);
                }
                catch (GraySpaceException e) when (e.Upstream == StatusCodes.Status409Conflict && e.Message.Contains("nothing to change", StringComparison.OrdinalIgnoreCase))
                {
                    return Results.Ok(new DeployAnswer(EnclaveView.From(enclave), null, "Everything is already deployed.", noPlayer));
                }
                catch (GraySpaceException e) when (e.Upstream == StatusCodes.Status409Conflict && e.Detail is JsonValue)
                {
                    // A core job or a rollout is running there: GraySpace names it.
                    return Results.Json(new GraySpaceError("DEPLOY_BUSY", e.Message, e.Detail), statusCode: StatusCodes.Status409Conflict);
                }

                enclave.InstanceId = prefix;
                enclave.JobId = EnclaveRules.JobOf(accepted);
                EnclaveRules.Touch(db, enclave, http);
                await db.SaveChangesAsync(ct);
                await relay.Building(state.Scenario.Slug, EnclaveRules.Spec(enclave), enclave.Version, enclave.InstanceId, ct);
                return Results.Ok(new DeployAnswer(EnclaveView.From(enclave), accepted, repairs.Count == 0 ? null : string.Join(" ", repairs), noPlayer));
            })
            .AddEndpointFilter<GraySpaceFilter>().Requires(Need.DeployScenario).WithTags(tag);
}

/// <summary>What Deploy everything started: the enclave, GraySpace's rollout job (none when nothing had to change), and anything worth saying.</summary>
public record DeployAnswer(EnclaveView Enclave, JsonNode? GraySpace, string? Note, string? PlayerProblem);

/// <summary>Whether the scenario's network gets a Player view.</summary>
public record PlayerViewSetting(bool Enabled);

/// <summary>GET /scenarios/{id}/enclave/player — whether the scenario's network gets a Crucible Player view when it deploys; on by default.</summary>
public class PlayerViewEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}/enclave/player", async (int id, BuilderDb db, CancellationToken ct) =>
                await db.Scenarios.FindAsync([id], ct) is { } scenario ? Results.Ok(new PlayerViewSetting(scenario.PlayerView)) : ScenarioState.Missing(id))
            .Requires(Need.ReadScenario).WithTags(tag);
}

/// <summary>PUT /scenarios/{id}/enclave/player — turns the scenario's Player view on or off; it takes effect at the next deploy, and for executions made after.</summary>
public class SetPlayerViewEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPut("/scenarios/{id:int}/enclave/player", async (int id, PlayerViewSetting body, BuilderDb db, CancellationToken ct) =>
            {
                if (await db.Scenarios.FindAsync([id], ct) is not { } scenario)
                    return ScenarioState.Missing(id);
                scenario.PlayerView = body.Enabled;
                await db.SaveChangesAsync(ct);
                return Results.Ok(new PlayerViewSetting(scenario.PlayerView));
            })
            .Requires(Need.EditScenario).WithTags(tag);
}
