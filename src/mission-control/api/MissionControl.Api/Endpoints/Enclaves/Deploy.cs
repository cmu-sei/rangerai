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
/// will build (the enclave's prefix) are recorded for the page to follow. A rollout already running there is followed,
/// not started again; 409 DEPLOY_BUSY while a core job runs there; 200 with no job when everything is already
/// deployed; 202 with outcome unknown when GraySpace was asked to deploy and didn't say whether it had.
/// </summary>
public class DeployEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/scenarios/{id:int}/enclave/deploy", async (int id, DeployEverything? body, HttpContext http, BuilderDb db, ScenarioTypeCatalog scenarioTypes,
                GraySpaceClient grayspace, AsBuiltRelay relay, IOptions<EnclaveDraftOptions> options, KeyedLocks locks, CancellationToken ct) =>
            {
                // One deploy of a scenario at a time: a second click, tab or person waits for the first, then finds
                // its rollout running and follows it.
                using var turn = await locks.Hold(KeyedLocks.Scenario(id), ct);
                if (await ScenarioState.Load(db, scenarioTypes, id, ct) is not { } state)
                    return ScenarioState.Missing(id);
                if (await EnclaveRules.Find(db, id, ct) is not { } enclave)
                    return ScenarioState.Missing(id);
                var scope = body?.CoreScope?.Trim() is { Length: > 0 } s ? s : null;
                if (scope is not (null or "full" or "tier1"))
                    return ErrorResults.BadRequest("SCOPE_INVALID", "A core's scope is full or tier1.");

                // Whatever the enclave and its scenario say, or don't, there is something to deploy: a name and prefix
                // GraySpace takes, a network drafted from the scenario when the enclave has none (a small office when
                // the scenario has none either), and everything put right that takes no decision of the author's.
                var spec = EnclaveRules.Spec(enclave);
                var repairs = EnclaveRules.Identify(spec, state.Scenario);
                var capabilities = await grayspace.ForCore("capabilities", ct) as JsonObject ?? [];
                var points = await grayspace.AttachmentPoints(ct);
                var doc = ScenarioDocument.Build(state.ScenarioType, state.Scenario, state.Decisions);
                repairs.AddRange(EnclaveDrafter.Complete(ref spec, doc, capabilities, points, options.Value));
                enclave.Spec = spec.ToJsonString();
                var slug = (string)spec["slug"]!;
                var prefix = (string)spec["prefix"]!;

                // The draft is kept here whatever comes next, for its author to see and change.
                EnclaveRules.Touch(db, enclave, http);
                await db.SaveChangesAsync(ct);

                // An enclave GraySpace can't build stops here, saying why, before it is saved there or anything is
                // deployed. What GraySpace's check finds that leaves one thing to do is done, and said in the note.
                if (await EnclaveRules.Unbuildable(grayspace, spec, capabilities, slug, prefix, ct, repairs, options.Value) is { } unbuildable)
                    return unbuildable;
                enclave.Spec = spec.ToJsonString();

                await EnclaveRules.Save(grayspace, enclave, slug, ct);
                EnclaveRules.Touch(db, enclave, http);
                await db.SaveChangesAsync(ct);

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
                        draft["player"] = GraySpaceClient.PlayerDraft(state.Scenario.Name, prefix, await grayspace.PlayerVms(null, ct));
                }
                catch (GraySpaceException e) when (state.Scenario.PlayerView)
                {
                    noPlayer = $"No Player view: {e.Message}";
                }

                var note = repairs.Count == 0 ? null : string.Join(" ", repairs);
                // What the scenario checks find in the network answers, beside what was repaired. They warn; only
                // GraySpace's own check refuses a deploy.
                var findings = ScenarioChecks.OfNetwork(state.ScenarioType, state.Scenario, state.Decisions, enclave);
                async Task<IResult> Started(JsonNode? job, string? said)
                {
                    enclave.InstanceId = prefix;
                    enclave.JobId = (string?)job?["id"];
                    EnclaveRules.Touch(db, enclave, http);
                    await db.SaveChangesAsync(ct);
                    await relay.Building(state.Scenario.Slug, EnclaveRules.Spec(enclave), enclave.Version, enclave.InstanceId, ct);
                    return Results.Ok(new DeployAnswer(EnclaveView.From(enclave), new JsonObject { ["job"] = job?.DeepClone() },
                        string.Join(" ", new[] { said, note }.Where(t => t is not null)) is { Length: > 0 } both ? both : null, noPlayer, "started", grayspace.Operation) { Findings = findings });
                }

                // Writing the draft starts nothing, and says the same thing however often it is said: a failure here
                // is a plain failure. Asking to deploy is the one step whose outcome can be unknown.
                await grayspace.Json(HttpMethod.Put, "draft", draft, ct);
                JsonNode? accepted;
                try
                {
                    accepted = await grayspace.Json(HttpMethod.Post, "deploy", null, ct);
                }
                catch (GraySpaceException e) when (e.Upstream == StatusCodes.Status409Conflict && e.Message.Contains("nothing to change", StringComparison.OrdinalIgnoreCase))
                {
                    return Results.Ok(new DeployAnswer(EnclaveView.From(enclave), null, "Everything is already deployed.", noPlayer, "nothing", grayspace.Operation) { Findings = findings });
                }
                catch (GraySpaceException e) when (e.Upstream == StatusCodes.Status409Conflict && e.Detail is JsonValue)
                {
                    // A rollout is running there: this one's, asked for a moment ago from another click, tab or
                    // person. It is followed, not refused.
                    if (await Running(grayspace, ct) is { } running)
                        return await Started(running, "A deployment was already running here: this is that one.");
                    // A core job somebody started on its own: GraySpace names it.
                    return Results.Json(new GraySpaceError("DEPLOY_BUSY", e.Message, e.Detail), statusCode: StatusCodes.Status409Conflict);
                }
                catch (GraySpaceException e) when (e.OutcomeUnknown || e.Upstream >= 500 || e.Code == "GRAYSPACE_UNEXPECTED")
                {
                    // GraySpace was asked and didn't say it had started: it may have. If a rollout is there, it did.
                    var running = await Running(grayspace, ct);
                    if (running is not null)
                        return await Started(running, "GraySpace didn't answer when asked to deploy, but the deployment is running.");
                    enclave.InstanceId = prefix;
                    EnclaveRules.Touch(db, enclave, http);
                    await db.SaveChangesAsync(ct);
                    return Results.Json(new DeployAnswer(EnclaveView.From(enclave), null,
                        $"GraySpace didn't answer when asked to deploy ({e.Message}), so Mission Control can't say whether the deployment started. Nothing is lost: "
                        + "wait a minute, then press Deploy everything again. It follows a deployment that is running and builds only what is missing.",
                        noPlayer, "unknown", grayspace.Operation) { Findings = findings }, statusCode: StatusCodes.Status202Accepted);
                }

                // Started means GraySpace named the job: an answer without one is looked up, not taken on trust.
                var job = accepted?["job"] is JsonObject named && named["id"] is JsonValue ? named : await Running(grayspace, ct);
                if (job is null)
                    return Results.Json(new DeployAnswer(EnclaveView.From(enclave), null,
                        "GraySpace accepted the deployment without naming its job, and none is running. Press Deploy everything again: it builds only what is missing.",
                        noPlayer, "unknown", grayspace.Operation) { Findings = findings }, statusCode: StatusCodes.Status202Accepted);
                return await Started(job, null);
            })
            .AddEndpointFilter<GraySpaceFilter>().Requires(Need.DeployScenario).SyncsChronicle().WithTags(tag);

    /// <summary>The rollout queued or running in the scenario's deployment, if there is one.</summary>
    private static async Task<JsonNode?> Running(GraySpaceClient grayspace, CancellationToken ct)
    {
        try
        {
            return await grayspace.Get("jobs?kind=rollout&state=queued&state=running&limit=1", ct) is JsonArray { Count: > 0 } jobs && jobs[0] is JsonObject job && job["id"] is JsonValue
                ? job : null;
        }
        catch (GraySpaceException)
        {
            return null;   // it won't say: nothing is taken as running
        }
    }
}

/// <summary>What Deploy everything started: the enclave, GraySpace's rollout job (none when nothing had to change), and anything worth saying.</summary>
/// <param name="Outcome">started: GraySpace named the rollout; nothing: everything was already deployed; unknown: GraySpace was asked and didn't say.</param>
/// <param name="Operation">What ties this deploy's calls to GraySpace together in the call log and the application log.</param>
public record DeployAnswer(EnclaveView Enclave, JsonNode? GraySpace, string? Note, string? PlayerProblem, string Outcome = "started", string? Operation = null)
{
    /// <summary>What the scenario checks find in the network answers, such as one that is only a placeholder, so the deploy built a small office.</summary>
    public List<Finding> Findings { get; init; } = [];
}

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
