// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;

namespace MissionControl.Api.Infrastructure;

/// <summary>A GraySpace call that didn't succeed, as the builder API answers it: a status, a code and a message, and GraySpace's own detail.</summary>
public sealed class GraySpaceException(int status, string code, string message, JsonNode? detail = null, int? upstream = null) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public JsonNode? Detail { get; } = detail;

    /// <summary>The status GraySpace answered with; null when it didn't answer, or the call never reached it.</summary>
    public int? Upstream { get; } = upstream;

    /// <summary>GraySpace was asked to change something and didn't answer: it may have, or may not.</summary>
    public bool OutcomeUnknown { get; init; }
}

/// <summary>
/// Calls the connected GraySpace's Terrain API (1.7.0 and the enclave-only builds after it, through 1.26, which calls the
/// base the core) with its token as a bearer. Answers come back as GraySpace wrote them; a failed call throws
/// <see cref="GraySpaceException"/>. One GraySpace runs several deployments, each a core and its enclaves: the
/// connection's address is the server's. An execution of a scenario has a deployment of its own there, reached with
/// <see cref="In"/>; a scenario has one, named after it, only when someone asked to look at its network before any
/// execution (<see cref="MakeReview"/>), and the scenario's calls go under that. Deployments are made and removed with
/// <see cref="AtServer"/>.
/// </summary>
public sealed class GraySpaceClient(BuilderDb db, IHttpClientFactory clients, IHttpContextAccessor? context = null, IConfiguration? configuration = null,
    GraySpaceCallLog? log = null, ILogger<GraySpaceClient>? logger = null)
{
    /// <summary>
    /// <c>GraySpace:SharedDeployment</c>, off unless set: the connection's address may name one deployment
    /// (<c>http://host/deployments/abc</c>) that every scenario then uses, for development against a single simulated
    /// deployment. Off, the connection is only ever the server's, and each scenario has a deployment of its own.
    /// </summary>
    public bool SharedDeployment => configuration?.GetValue<bool>("GraySpace:SharedDeployment") == true;

    public const string Client = "grayspace";

    public async Task<JsonNode?> Json(HttpMethod method, string path, JsonNode? body, CancellationToken ct)
    {
        return Parse(await Text(method, path, body, ct));
    }

    public Task<JsonNode?> Get(string path, CancellationToken ct) => Json(HttpMethod.Get, path, null, ct);

    /// <summary>
    /// One of the core's routes: <paramref name="path"/> under <c>/core</c> (<c>""</c>, <c>"versions"</c>,
    /// <c>"preflight?version=…"</c>). Contract 1.26 renamed the base the core; a GraySpace before it has no
    /// <c>/core</c>, so a 404 there asks again at <c>/base</c>, the name 1.26 keeps as a deprecated alias until 2.0.
    /// A 404 from the route itself comes back the same from either, having changed nothing.
    /// </summary>
    public Task<JsonNode?> Core(HttpMethod method, string path, JsonNode? body, CancellationToken ct) =>
        CoreOrBase(route => Json(method, route, body, ct), path);

    /// <summary>
    /// <see cref="Core"/> in a run's <paramref name="deployment"/>, as <see cref="In"/> is. A deployment that isn't
    /// there answers 404 at <c>/core</c> and at <c>/base</c> alike, so that 404 still comes back.
    /// </summary>
    public Task<JsonNode?> CoreIn(string deployment, HttpMethod method, string path, JsonNode? body, CancellationToken ct) =>
        CoreOrBase(route => In(deployment, method, route, body, ct), path);

    private static async Task<JsonNode?> CoreOrBase(Func<string, Task<JsonNode?>> send, string path)
    {
        var rest = path.Length == 0 || path[0] == '?' ? path : $"/{path}";
        try
        {
            return await send($"core{rest}");
        }
        catch (GraySpaceException e) when (e.Status == StatusCodes.Status404NotFound)
        {
            return await send($"base{rest}");
        }
    }

    /// <summary>
    /// GET /capabilities with the core names contract 1.26 added (<c>core</c>, <c>core_jobs</c>,
    /// <c>core_jobs_unavailable_reason</c>), taken from the base ones when an older GraySpace wrote only those.
    /// </summary>
    public async Task<JsonNode?> Capabilities(string? version, CancellationToken ct)
    {
        return CoreNames(await Get(version is null ? "capabilities" : $"capabilities?version={Uri.EscapeDataString(version)}", ct));
    }

    /// <summary>Capabilities with the core names contract 1.26 added, taken from the base ones when an older GraySpace wrote only those.</summary>
    public static JsonNode? CoreNames(JsonNode? capabilities)
    {
        if (capabilities is JsonObject o)
            foreach (var (core, base_) in new[] { ("core", "base"), ("core_jobs", "base_jobs"), ("core_jobs_unavailable_reason", "base_jobs_unavailable_reason") })
                if (!o.ContainsKey(core) && o.TryGetPropertyValue(base_, out var value))
                    o[core] = value?.DeepClone();
        return capabilities;
    }

    public async Task<string> Text(HttpMethod method, string path, JsonNode? body, CancellationToken ct)
    {
        var connection = await Connection(ct);
        return await Send(await Workbench(connection, ct), connection.Token, method, path, body, ct);
    }

    /// <summary>The description that marks a deployment as a scenario's.</summary>
    public static string ScenarioMarker(int scenarioId) => $"Mission Control scenario {scenarioId}";

    /// <summary>How many deployment IDs GraySpace may have taken before a scenario's deployment gives up.</summary>
    private const int IdAttempts = 10;

    /// <summary>How long a new deployment's worker is waited for before its calls go ahead and say so themselves.</summary>
    private static readonly TimeSpan WorkerWait = TimeSpan.FromSeconds(30);

    /// <summary>One scenario's deployment is made at a time.</summary>
    private static readonly SemaphoreSlim Making = new(1, 1);

    private string? workbench;

    /// <summary>
    /// The base URL of the deployment this request's calls go under: the one the request chose (<see cref="Use"/>, as
    /// an execution does with its own), else the scenario's review deployment, which exists only when someone asked
    /// for it on the Deploy to GraySpace page (<see cref="MakeReview"/>). A scenario without one answers 409
    /// NO_SCENARIO_DEPLOYMENT: nothing is made on GraySpace for a scenario by asking it something. The scenario is
    /// the request's, from its route (<c>/scenarios/{id}/…</c>) or its <c>?scenario=</c>; 400 SCENARIO_REQUIRED when the
    /// request names none. A saved address that names a deployment is cut back to its server, unless
    /// <see cref="SharedDeployment"/> is set, when every scenario uses that one.
    /// </summary>
    private async Task<string> Workbench(Domain.GraySpaceConnection connection, CancellationToken ct)
    {
        if (Split(connection.Url).Deployment is not null)
        {
            if (SharedDeployment)
                return connection.Url;
            // Saved by a build that connected one deployment for every scenario: the server is what is connected.
            var server = Split(connection.Url).Server;
            await db.Database.ExecuteSqlInterpolatedAsync($"""UPDATE "GraySpaceConnections" SET "Url" = {server} WHERE "Id" = {connection.Id}""", ct);
            connection.Url = server;
        }
        if (workbench is not null)
            return workbench;
        if (ScenarioOfRequest() is not { } scenarioId)
            throw new GraySpaceException(StatusCodes.Status400BadRequest, "SCENARIO_REQUIRED",
                "A scenario's network is looked at in its own GraySpace deployment: say which scenario, as ?scenario= and its ID.");

        var scenario = await db.Scenarios.AsNoTracking().Where(s => s.Id == scenarioId).Select(s => new { s.Name, s.GraySpaceDeployment, s.GraySpaceRemoving }).FirstOrDefaultAsync(ct)
            ?? throw new GraySpaceException(StatusCodes.Status404NotFound, "SCENARIO_NOT_FOUND", $"There is no scenario {scenarioId}.");
        if (scenario.GraySpaceDeployment is { Length: > 0 } made && !scenario.GraySpaceRemoving)
        {
            if (await Ready(connection, made, ct))
                return workbench = DeploymentUrl(connection.Url, made);
            // Removed on GraySpace by someone else: the scenario has none, until it is asked for again.
            await db.Database.ExecuteSqlInterpolatedAsync($"""UPDATE "Scenarios" SET "GraySpaceDeployment" = NULL WHERE "Id" = {scenarioId} AND "GraySpaceDeployment" = {made}""", ct);
        }
        throw new GraySpaceException(StatusCodes.Status409Conflict, NoScenarioDeployment,
            $"{scenario.Name} has no network on GraySpace: one is deployed for each execution. To look at this scenario's network there first, tick \"Deploy this scenario's network for review\" on the Deploy to GraySpace page.");
    }

    /// <summary>The code a scenario's GraySpace calls answer with when it has no review deployment.</summary>
    public const string NoScenarioDeployment = "NO_SCENARIO_DEPLOYMENT";

    /// <summary>
    /// Points the rest of this request's calls at <paramref name="deployment"/> instead of the scenario's review
    /// deployment: an execution checks and stores its network in its own. Nothing changes with
    /// <see cref="SharedDeployment"/>, when there is only the one.
    /// </summary>
    public async Task Use(string deployment, CancellationToken ct)
    {
        var connection = await Connection(ct);
        if (!(SharedDeployment && Split(connection.Url).Deployment is not null))
            workbench = DeploymentUrl(connection.Url, deployment);
    }

    /// <summary>Whether every scenario and execution uses the one deployment the connection names (<see cref="SharedDeployment"/>).</summary>
    public async Task<bool> Shared(CancellationToken ct) =>
        SharedDeployment && await db.GraySpaceConnections.AsNoTracking().FirstOrDefaultAsync(ct) is { } connection && Split(connection.Url).Deployment is not null;

    /// <summary>
    /// The scenario's review deployment, made now if it has none (or GraySpace no longer has it): named after the
    /// scenario, with an ID of s and three letters or digits. Only ever called because a person asked for it.
    /// </summary>
    public async Task<string> MakeReview(int scenarioId, CancellationToken ct)
    {
        var connection = await Connection(ct);
        await Making.WaitAsync(ct);
        try
        {
            var scenario = await db.Scenarios.AsNoTracking().Where(s => s.Id == scenarioId).Select(s => new { s.Name, s.GraySpaceDeployment, s.PlayerView }).FirstOrDefaultAsync(ct)
                ?? throw new GraySpaceException(StatusCodes.Status404NotFound, "SCENARIO_NOT_FOUND", $"There is no scenario {scenarioId}.");
            if (scenario.GraySpaceDeployment is { Length: > 0 } made && await Ready(connection, made, ct))
                return made;
            for (var attempt = 0; ; attempt++)
            {
                if (attempt == IdAttempts)
                    throw new GraySpaceException(StatusCodes.Status409Conflict, "DEPLOYMENT_IDS_TAKEN",
                        $"GraySpace had {IdAttempts} deployment IDs taken in a row. Try again.");
                // s and three letters or digits; an execution's starts with r.
                var candidate = "s" + System.Security.Cryptography.RandomNumberGenerator.GetString("abcdefghijklmnopqrstuvwxyz0123456789", 3);
                try
                {
                    await Create(connection, candidate, scenario.Name, ScenarioMarker(scenarioId), scenario.PlayerView, ct);
                }
                catch (GraySpaceException e) when (e.Upstream == StatusCodes.Status409Conflict)
                {
                    continue;   // somebody else's: another ID
                }
                // Written apart from the request's own changes, which it saves when it is ready to.
                await db.Database.ExecuteSqlInterpolatedAsync($"""UPDATE "Scenarios" SET "GraySpaceDeployment" = {candidate}, "GraySpaceRemoving" = 0 WHERE "Id" = {scenarioId}""", ct);
                await Ready(connection, candidate, ct);
                return candidate;
            }
        }
        finally
        {
            Making.Release();
        }
    }

    /// <summary>Waits while <paramref name="deployment"/>'s worker starts; false when the server has no such deployment.</summary>
    public async Task<bool> Ready(string deployment, CancellationToken ct) => await Ready(await Connection(ct), deployment, ct);

    /// <summary>
    /// Whether the server still has <paramref name="deployment"/>, having waited while its worker starts (a new
    /// deployment answers 503 until then). A worker that never starts is left for the call itself to report.
    /// </summary>
    private async Task<bool> Ready(Domain.GraySpaceConnection connection, string deployment, CancellationToken ct)
    {
        for (var until = DateTime.UtcNow + WorkerWait; ; await Task.Delay(TimeSpan.FromSeconds(1), ct))
        {
            JsonNode? detail;
            try
            {
                detail = Parse(await Send(Split(connection.Url).Server, connection.Token, HttpMethod.Get, $"deployments/{Uri.EscapeDataString(deployment)}", null, ct));
            }
            catch (GraySpaceException e) when (e.Upstream == StatusCodes.Status404NotFound)
            {
                return false;
            }
            if ((string?)detail?["worker"]?["state"] != "starting" || DateTime.UtcNow > until)
                return true;
        }
    }

    /// <summary>The scenario a request is about: its <c>?scenario=</c>, else the ID in a <c>/scenarios/{id}</c> route.</summary>
    private int? ScenarioOfRequest()
    {
        if (context?.HttpContext is not { } http)
            return null;
        if (int.TryParse(http.Request.Query["scenario"], out var asked))
            return asked;
        return http.Request.Path.Value?.Contains("/scenarios/", StringComparison.OrdinalIgnoreCase) == true
            && http.Request.RouteValues.TryGetValue("id", out var value) && int.TryParse(value?.ToString(), out var id) ? id : null;
    }

    /// <summary>
    /// What POST /deployments takes for a deployment Mission Control makes: its ID, name and the description that marks
    /// it, and the connection's router password when one is saved, without which GraySpace's preflight refuses to
    /// deploy a core there (unless the site sets its own).
    /// </summary>
    public static JsonObject NewDeployment(string id, string name, string description, string? routerPassword, bool player = false)
    {
        // A scenario's name is whatever its author typed: GraySpace gets it on one line, short enough to show.
        var body = new JsonObject { ["id"] = id, ["name"] = Domain.EnclaveDrafter.OneLine(name, 80) is { Length: > 0 } shown ? shown : id, ["description"] = description };
        if (routerPassword is { Length: > 0 })
            body["router_password"] = routerPassword;
        if (player)
            body["options"] = new JsonObject { ["player"] = true };
        return body;
    }

    /// <summary>
    /// Makes a deployment on the connected server, with the connection's router password and, when
    /// <paramref name="player"/>, GraySpace's Player option, which a Player view needs. A GraySpace that refuses the
    /// option (it has no Crucible connection, say) is asked again without it: the network still deploys, with no view.
    /// </summary>
    public async Task<JsonNode?> CreateDeployment(string id, string name, string description, CancellationToken ct, bool player = false)
    {
        var connection = await Connection(ct);
        return Parse(await Create(connection, id, name, description, player, ct));
    }

    private async Task<string> Create(Domain.GraySpaceConnection connection, string id, string name, string description, bool player, CancellationToken ct)
    {
        var server = Split(connection.Url).Server;
        try
        {
            return await Send(server, connection.Token, HttpMethod.Post, "deployments", NewDeployment(id, name, description, connection.RouterPassword, player), ct);
        }
        catch (GraySpaceException e) when (player && e.Upstream is >= 400 and < 500 and not StatusCodes.Status409Conflict and not 401 and not 403)
        {
            return await Send(server, connection.Token, HttpMethod.Post, "deployments", NewDeployment(id, name, description, connection.RouterPassword), ct);
        }
    }

    /// <summary>Whether <paramref name="deployment"/> on the connected server has GraySpace's Player option, so a draft may carry a Player view.</summary>
    public async Task<bool> HasPlayer(string deployment, CancellationToken ct)
    {
        try
        {
            return (await AtServer(HttpMethod.Get, $"deployments/{Uri.EscapeDataString(deployment)}", null, ct))?["options"]?["player"] is JsonValue v && v.TryGetValue(out bool on) && on;
        }
        catch (GraySpaceException e) when (e.Upstream == StatusCodes.Status404NotFound)
        {
            return false;
        }
    }

    /// <summary>
    /// Turns the Player option of the request's deployment (<see cref="Workbench"/>) on or off, if it isn't already,
    /// and waits for its worker, which GraySpace restarts. Returns whether it is on afterwards.
    /// </summary>
    public async Task<bool> SetPlayer(bool wanted, CancellationToken ct)
    {
        var connection = await Connection(ct);
        if (Split(await Workbench(connection, ct)).Deployment is not { } deployment)
            return false;
        if (await HasPlayer(deployment, ct) == wanted)
            return wanted;
        await AtServer(HttpMethod.Patch, $"deployments/{Uri.EscapeDataString(deployment)}", new JsonObject { ["options"] = new JsonObject { ["player"] = wanted } }, ct);
        await Ready(connection, deployment, ct);
        return wanted;
    }

    /// <summary>
    /// A draft's Player view for one enclave instance: a view named <paramref name="name"/> with one team,
    /// Participants, that sees every site and host of the instance, and none of the core's. With
    /// <paramref name="vms"/> (<see cref="PlayerVms"/>) the view has Player's VMs application and the team gets it:
    /// without it the machines are registered to the team, and nobody can open them from Player.
    /// </summary>
    public static JsonObject PlayerDraft(string name, string prefix, JsonObject? vms = null)
    {
        var team = new JsonObject { ["name"] = "Participants" };
        var draft = new JsonObject { ["view_name"] = Domain.EnclaveDrafter.OneLine(name, 80) is { Length: > 0 } shown ? shown : prefix };
        if (vms is not null)
        {
            draft["applications"] = new JsonArray(vms.DeepClone());
            team["applications"] = new JsonArray((string)vms["name"]!);
        }
        draft["teams"] = new JsonArray(team);
        draft["assign"] = new JsonArray(new JsonObject { ["scope"] = $"enclave:{prefix}", ["teams"] = new JsonArray("Participants") });
        return draft;
    }

    /// <summary>
    /// The VMs application for a Player view in <paramref name="deployment"/> (the request's own when null), from
    /// Player's application templates as GraySpace lists them (<c>GET /player/templates</c>): the one named VMs or
    /// Virtual Machines, else one whose address is Player's VM app. Null when GraySpace can't say or Player has none:
    /// the view is still made, without it.
    /// </summary>
    public async Task<JsonObject?> PlayerVms(string? deployment, CancellationToken ct)
    {
        try
        {
            var listed = deployment is null ? await Get("player/templates", ct) : await In(deployment, HttpMethod.Get, "player/templates", null, ct);
            var templates = (listed as JsonArray ?? []).OfType<JsonObject>().Where(t => Text(t["id"]) is { Length: > 0 }).ToList();
            var found = templates.FirstOrDefault(t => Text(t["name"]) is { } n && (n.Equals("VMs", StringComparison.OrdinalIgnoreCase) || n.Equals("Virtual Machines", StringComparison.OrdinalIgnoreCase)))
                ?? templates.FirstOrDefault(t => Text(t["url"])?.Contains("{vmUrl}", StringComparison.OrdinalIgnoreCase) == true);
            if (found is not null)
                return new JsonObject { ["name"] = "VMs", ["template_id"] = Text(found["id"]) };
            logger?.LogWarning("Player has no VMs application template ({Count} listed): the Player view gets no VMs application", templates.Count);
        }
        catch (GraySpaceException e)
        {
            logger?.LogWarning("GraySpace didn't list Player's application templates ({Message}): the Player view gets no VMs application", e.Message);
        }
        return null;

        static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    }

    /// <summary>A call to the connected server itself, outside any deployment: to list, create or remove deployments.</summary>
    public async Task<JsonNode?> AtServer(HttpMethod method, string path, JsonNode? body, CancellationToken ct)
    {
        var connection = await Connection(ct);
        return Parse(await Send(Split(connection.Url).Server, connection.Token, method, path, body, ct));
    }

    /// <summary>A call to another deployment on the connected server, such as a run's: its routes, by the same token.</summary>
    public async Task<JsonNode?> In(string deployment, HttpMethod method, string path, JsonNode? body, CancellationToken ct) =>
        Parse(await TextIn(deployment, method, path, body, ct));

    public async Task<string> TextIn(string deployment, HttpMethod method, string path, JsonNode? body, CancellationToken ct)
    {
        var connection = await Connection(ct);
        return await Send(DeploymentUrl(connection.Url, deployment), connection.Token, method, path, body, ct);
    }

    /// <summary>The base URL of <paramref name="deployment"/> on the server <paramref name="connected"/> is on.</summary>
    public static string DeploymentUrl(string connected, string deployment) =>
        $"{Split(connected).Server}/deployments/{Uri.EscapeDataString(deployment)}";

    private static JsonNode? Parse(string text)
    {
        try
        {
            return text.Trim().Length == 0 ? null : JsonNode.Parse(text);
        }
        catch (System.Text.Json.JsonException)
        {
            // A proxy's error page, or an answer cut short: not something to act on as if GraySpace had said it.
            throw new GraySpaceException(StatusCodes.Status502BadGateway, "GRAYSPACE_UNEXPECTED",
                "GraySpace's answer wasn't one Mission Control can read (not JSON, or cut short). Nothing was taken from it.");
        }
    }

    /// <summary>How often a call that is safe to repeat is made before giving up, and how long the first wait between is.</summary>
    public int Attempts => Math.Clamp(configuration?.GetValue<int?>("GraySpace:Attempts") ?? 3, 1, 5);
    public TimeSpan RetryDelay => TimeSpan.FromMilliseconds(Math.Clamp(configuration?.GetValue<int?>("GraySpace:RetryDelayMilliseconds") ?? 400, 0, 5000));

    /// <summary>
    /// What ties this client's calls together: the request that made them (its trace identifier, also answered in the
    /// X-Operation-Id header), or, for work no request made, an identifier of the client's own. Every call in the call
    /// log and the application log carries it, and GraySpace is sent it as X-Request-ID.
    /// </summary>
    public string Operation => context?.HttpContext?.TraceIdentifier ?? own;
    private readonly string own = "mc-" + Guid.NewGuid().ToString("N")[..12];

    /// <summary>
    /// The core the connected deployment has, or, with none deployed (as in the deployment Mission Control makes for
    /// itself), the one an execution would deploy: the first version GraySpace ships, at tier1. No version when it
    /// ships none.
    /// </summary>
    public async Task<(string? Version, string? Scope, bool Deployed)> CoreTarget(CancellationToken ct)
    {
        var core = await Core(HttpMethod.Get, "", null, ct);
        var deployed = core?["version"];
        var name = deployed is JsonObject o ? (string?)o["name"] : deployed is JsonValue value && value.TryGetValue(out string? text) ? text : null;
        var scope = (deployed as JsonObject)?["scope"] is JsonValue sv && sv.TryGetValue(out string? sc) ? sc : (string?)(core?["scope"] as JsonValue);
        // A core is deployed unless GraySpace says none is; one from before versions were recorded has no name.
        var isDeployed = (string?)core?["status"] != "not_deployed";
        if (name is { Length: > 0 })
            return (name, scope, isDeployed);
        var versions = (await Core(HttpMethod.Get, "versions", null, ct) as JsonArray ?? []).OfType<JsonObject>().ToList();
        var shipped = versions.FirstOrDefault(x => x["deployed"]?.GetValue<bool>() == true) ?? versions.FirstOrDefault();
        return ((string?)shipped?["name"], isDeployed ? scope : null, isDeployed);
    }

    /// <summary>The scope a core deploys at when nobody chose one: the smaller.</summary>
    public const string DefaultScope = "tier1";

    /// <summary>
    /// The query that points a route at <see cref="CoreTarget"/> when no core is deployed, as <paramref name="name"/>
    /// (<c>version</c>, or <c>core</c> for validate) and <c>scope</c>; empty with a core deployed, which every route
    /// describes by default, when GraySpace ships no version, or when it won't say what its core is.
    /// </summary>
    public async Task<string> Undeployed(string name, CancellationToken ct)
    {
        try
        {
            var (version, scope, deployed) = await CoreTarget(ct);
            return deployed || version is null ? "" : $"?{name}={Uri.EscapeDataString(version)}&scope={scope ?? DefaultScope}";
        }
        catch (GraySpaceException)
        {
            return "";   // the core didn't say: the route answers for itself, as it would have
        }
    }

    /// <summary>
    /// A route that describes a core (<c>capabilities</c>, <c>attachment-points</c>): the deployed one, or with none
    /// deployed the one an execution would deploy (<see cref="Undeployed"/>). GraySpace answers 409 when it has a core
    /// it can't match to a version it ships, as while one is still being deployed, or when it wouldn't say what its core
    /// is: it is then asked again for the version the core names, or the first it ships.
    /// </summary>
    public async Task<JsonNode?> ForCore(string path, CancellationToken ct)
    {
        var query = await Undeployed("version", ct);
        try
        {
            return await Get(path + query, ct);
        }
        catch (GraySpaceException e) when (e.Upstream == StatusCodes.Status409Conflict && query.Length == 0)
        {
            string? version = null, scope = null;
            try
            {
                (version, scope, _) = await CoreTarget(ct);
            }
            catch (GraySpaceException)
            {
                // The core won't say: the versions it ships still may.
            }
            try
            {
                version ??= (await Core(HttpMethod.Get, "versions", null, ct) as JsonArray ?? []).Select(v => (string?)v?["name"]).FirstOrDefault(n => n is not null);
            }
            catch (GraySpaceException)
            {
            }
            if (version is null)
                throw;
            return await Get($"{path}?version={Uri.EscapeDataString(version)}&scope={scope ?? DefaultScope}", ct);
        }
    }

    /// <summary>
    /// Where sites and internet hosts can join the core: GET /attachment-points, as GraySpace wrote it, for the
    /// deployed core, or with none deployed the one an execution would deploy. A GraySpace
    /// without that route (it was dropped after 1.7.0) gets the core's routers from GET /map instead, each with its
    /// ISP, ASN, location and coordinates.
    /// </summary>
    public async Task<JsonArray> AttachmentPoints(CancellationToken ct)
    {
        try
        {
            return await ForCore("attachment-points", ct) as JsonArray ?? [];
        }
        catch (GraySpaceException e) when (e.Status == StatusCodes.Status404NotFound)
        {
            var map = await Get("map", ct);
            return new JsonArray((map?["features"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(f => (string?)f["properties"]?["kind"] == "router")
                .Select(f =>
                {
                    var p = f["properties"]!;
                    var at = f["geometry"]?["coordinates"] as JsonArray;
                    return (JsonNode)new JsonObject
                    {
                        ["router"] = (string?)p["id"] ?? (string?)f["id"],
                        ["isp"] = (string?)p["isp"],
                        ["asn"] = p["asn"]?.DeepClone(),
                        ["location"] = (string?)p["location"],
                        ["latitude"] = at?.Count > 1 ? at[1]?.DeepClone() : null,
                        ["longitude"] = at?.Count > 1 ? at[0]?.DeepClone() : null
                    };
                }).ToArray());
        }
    }

    /// <summary>Whether the connected deployment answers now; throws when it doesn't.</summary>
    public async Task Check(CancellationToken ct)
    {
        var connection = await Connection(ct);
        await Check(connection.Url, connection.Token, ct);
    }

    /// <summary>
    /// Whether the deployment at <paramref name="url"/> answers with <paramref name="token"/>, which it does with or
    /// without a deployed core: GET /deployments/{id} at the server's root.
    /// </summary>
    public Task Check(string url, string token, CancellationToken ct)
    {
        var (server, deployment) = Split(url);
        return Send(server, token, HttpMethod.Get, deployment is null ? "deployments" : $"deployments/{Uri.EscapeDataString(deployment)}", null, ct);
    }

    /// <summary>A deployment's base URL as the server's address and the deployment's ID; no ID when the address names none.</summary>
    public static (string Server, string? Deployment) Split(string url)
    {
        var at = url.LastIndexOf("/deployments/", StringComparison.OrdinalIgnoreCase);
        var id = at < 0 ? "" : url[(at + "/deployments/".Length)..];
        return id.Length == 0 || id.Contains('/') ? (url, null) : (url[..at], Uri.UnescapeDataString(id));
    }

    private async Task<Domain.GraySpaceConnection> Connection(CancellationToken ct) =>
        await db.GraySpaceConnections.FirstOrDefaultAsync(ct)
        ?? throw new GraySpaceException(StatusCodes.Status409Conflict, "NOT_CONNECTED",
            "GraySpace isn't connected. An admin connects it under Connection on the Deploy to GraySpace page.");

    /// <summary>One call to the GraySpace at <paramref name="url"/>: Connect tries an address and token with it before saving them.</summary>
    public async Task<string> Send(string url, string token, HttpMethod method, string path, JsonNode? body, CancellationToken ct)
    {
        // A call that changes nothing, or that says the same thing however often it is said (GraySpace's PUTs: an
        // enclave's version is its content's, and a draft replaces the draft), is tried again when GraySpace is busy or
        // the line drops. A POST, PATCH or DELETE is sent once: said twice it could be done twice.
        var repeatable = method == HttpMethod.Get || method == HttpMethod.Put || (method == HttpMethod.Post && path.Split('?')[0].EndsWith("/validate"));
        var attempts = repeatable ? Attempts : 1;
        var called = $"{url}/api/v1/{path}";
        var sent = body?.ToJsonString();
        var scenario = ScenarioOfRequest();
        if (context?.HttpContext?.Response is { HasStarted: false } answer)
            answer.Headers["X-Operation-Id"] = Operation;

        int status;
        string text;
        for (var attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, called);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            // GraySpace doesn't promise to keep it, but a proxy's or its own access log that does can be matched to ours.
            request.Headers.TryAddWithoutValidation("X-Request-ID", $"{Operation}.{attempt}");
            if (sent is not null)
                request.Content = new StringContent(sent, Encoding.UTF8, "application/json");

            // Every attempt is kept for an administrator to read back (GraySpaceCallLog): what was asked, and what came back.
            var at = DateTime.UtcNow;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            TimeSpan? wait = null;
            try
            {
                using var response = await clients.CreateClient(Client).SendAsync(request, ct);
                status = (int)response.StatusCode;
                text = await response.Content.ReadAsStringAsync(ct);
                log?.Add(at, method.Method, called, scenario, status, clock.ElapsedMilliseconds, sent, text, null, Operation, attempt);
                logger?.LogInformation("GraySpace {Method} {Url} answered {Status} in {Milliseconds} ms (operation {Operation}, attempt {Attempt}, scenario {Scenario})",
                    method.Method, called, status, clock.ElapsedMilliseconds, Operation, attempt, scenario);
                if (attempt < attempts && status is 429 or 502 or 504)
                    wait = response.Headers.RetryAfter?.Delta is { } asked && asked <= TimeSpan.FromSeconds(5) ? asked : RetryDelay * attempt;
            }
            catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
            {
                log?.Add(at, method.Method, called, scenario, null, clock.ElapsedMilliseconds, sent, null, e.Message, Operation, attempt);
                logger?.LogWarning("GraySpace {Method} {Url} gave no answer after {Milliseconds} ms: {Error} (operation {Operation}, attempt {Attempt}, scenario {Scenario})",
                    method.Method, called, clock.ElapsedMilliseconds, e.Message, Operation, attempt, scenario);
                if (attempt >= attempts)
                    // No answer isn't a refusal: what was asked of GraySpace may have been done all the same.
                    throw new GraySpaceException(StatusCodes.Status502BadGateway, "GRAYSPACE_UNREACHABLE",
                        $"GraySpace at {url} didn't answer ({e.Message}). Check the address, and that the builder's API can reach it.")
                    { OutcomeUnknown = !repeatable };
                (status, text, wait) = (0, "", RetryDelay * attempt);
            }
            if (wait is null)
                break;
            await Task.Delay(wait.Value, ct);
        }

        if (status is >= 200 and < 300)
            return text;
        var detail = Detail(text);
        throw status switch
        {
            401 or 403 => new GraySpaceException(StatusCodes.Status502BadGateway, "GRAYSPACE_TOKEN_REJECTED",
                $"GraySpace at {url} refused the token. An admin reconnects with its GRAYSPACE_API_TOKEN.", detail, status),
            >= 500 => new GraySpaceException(StatusCodes.Status502BadGateway, "GRAYSPACE_FAILED",
                $"GraySpace failed: {Describe(detail, status)}", detail, status),
            _ => new GraySpaceException(status, "GRAYSPACE_REFUSED", $"GraySpace refused it: {Describe(detail, status)}", detail, status)
        };
    }

    /// <summary>GraySpace's <c>detail</c>, as FastAPI writes it; or the text, when it isn't JSON.</summary>
    private static JsonNode? Detail(string text)
    {
        try
        {
            return JsonNode.Parse(text) is JsonObject o && o.TryGetPropertyValue("detail", out var detail) ? detail : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return text.Length == 0 ? null : JsonValue.Create(text);
        }
    }

    /// <summary>A detail in a sentence: its text, its validation messages, or its findings' messages.</summary>
    private static string Describe(JsonNode? detail, int status) => detail switch
    {
        JsonValue v when v.TryGetValue(out string? s) => s,
        JsonArray errors => string.Join("; ", errors.Select(e => $"{string.Join('.', e?["loc"]?.AsArray().Select(l => l?.ToString()) ?? [])}: {e?["msg"]}")),
        JsonObject { } o when o["findings"] is JsonArray findings =>
            $"{(string?)o["message"] ?? $"{findings.Count} finding(s)"}: {string.Join("; ", findings.Select(f => $"{f?["path"]}: {f?["message"]}"))}",
        JsonObject { } o when o["message"] is JsonValue m => m.ToString(),
        _ => $"HTTP {status}."
    };
}
