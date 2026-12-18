// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using static MissionControl.Api.Tests.TestApi;

using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Tests;

public class GraySpaceTests
{
    private const string Server = "http://gs.test:8000";
    private const string Address = $"{Server}/deployments/abc";
    private const string Token = "t0k-secret";
    /// <summary>The call that says whether the connected deployment answers, made at the server's root.</summary>
    private const string Deployment = "GET /api/v1/deployments/abc";

    /// <summary>GET /capabilities as contract 1.26 writes it: the core names beside the deprecated base ones.</summary>
    private const string Capabilities126 =
        """{"base":{"name":"grayspace/2026.11","scope":"full"},"core":{"name":"grayspace/2026.11","scope":"full"},"jobs":true,"base_jobs":true,"core_jobs":true,"slice_pool":"192.168.0.0/16","images":[],"roles":[],"dns":{"tlds":["com"],"hosting":[],"resolvers":[]},"cas":[],"isps":[]}""";

    /// <summary>GET /capabilities before contract 1.26: the base names only.</summary>
    private const string Capabilities125 =
        """{"base":{"name":"grayspace/2026.11","scope":"full"},"jobs":true,"base_jobs":false,"base_jobs_unavailable_reason":"no checkout","slice_pool":"192.168.0.0/16","images":[],"roles":[],"dns":{"tlds":["com"],"hosting":[],"resolvers":[]},"cas":[],"isps":[]}""";

    /// <summary>Stands in for GraySpace: answers "METHOD /path?query" as told (404 otherwise), and records every call.</summary>
    private sealed class FakeGraySpace : HttpMessageHandler
    {
        public Dictionary<string, Func<HttpResponseMessage>> Routes { get; } = new()
        {
            [Deployment] = () => Json("""{"id":"abc","default":true,"url":"/deployments/abc"}"""),
            ["GET /deployments/abc/api/v1/capabilities"] = () => Json(Capabilities126)
        };

        public List<(string Route, string? Auth, string? Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var route = $"{request.Method.Method} {request.RequestUri!.PathAndQuery}";
            Calls.Add((route, request.Headers.Authorization?.ToString(), request.Content is null ? null : await request.Content.ReadAsStringAsync(ct)));
            if (Routes.TryGetValue(route, out var answer))
                return answer();
            // GraySpace's check of an enclave finds nothing wrong, unless a test says what it finds.
            return request.Method == HttpMethod.Post && request.RequestUri.AbsolutePath.EndsWith("/validate")
                ? Json("""{"valid":true,"findings":[]}""") : Json("""{"detail":"Not Found"}""", HttpStatusCode.NotFound);
        }

        public JsonObject BodyOf(string route) => JsonNode.Parse(Calls.Last(c => c.Route == route).Body!)!.AsObject();
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static WebApplicationFactory<Program> With(ApiFactory factory, FakeGraySpace grayspace) =>
        factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.AddHttpClient("grayspace").ConfigurePrimaryHttpMessageHandler(() => grayspace)));

    private static HttpClient Client(WebApplicationFactory<Program> app, string user = "dev", bool agent = false) =>
        ApiFactory.SignedIn(app, user, agent);

    private static Task<HttpResponseMessage> Connect(HttpClient client, string url = Address, string token = Token) =>
        client.PutAsJsonAsync("/api/grayspace", new { url, token });

    /// <summary>A connected GraySpace and a scenario, ready for enclave calls.</summary>
    private static async Task<(HttpClient Client, int Scenario)> Ready(WebApplicationFactory<Program> app)
    {
        var client = Client(app);
        (await Connect(client)).EnsureSuccessStatusCode();
        return (client, await CreateScenario(client, scenarioTypeId: SmallUnitType));
    }

    [Fact]
    public async Task An_admin_connects_once_GraySpace_accepts_the_token_which_never_comes_back()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeGraySpace();
        using var app = With(factory, grayspace);

        var connected = await Connect(Client(app), $"{Address}/api/v1/");

        Assert.Equal(HttpStatusCode.OK, connected.StatusCode);
        Assert.Equal((Deployment, $"Bearer {Token}"), (grayspace.Calls.Single().Route, grayspace.Calls.Single().Auth));
        var status = await Client(app, user: "lee").GetStringAsync("/api/grayspace");
        Assert.DoesNotContain(Token, await connected.Content.ReadAsStringAsync());
        Assert.DoesNotContain(Token, status);
        var view = JsonNode.Parse(status)!;
        Assert.True((bool)view["connected"]!);
        Assert.Equal(Address, (string)view["url"]!);
        Assert.Equal("dev", (string)view["connectedBy"]!);
        Assert.True((bool)JsonNode.Parse(await connected.Content.ReadAsStringAsync())!["answering"]!);
    }

    /// <summary>A GraySpace server that makes deployments: it lists what it has, and remembers each POST's body by its ID.</summary>
    private static Dictionary<string, JsonObject> Making(FakeGraySpace grayspace)
    {
        var made = new Dictionary<string, JsonObject>();
        grayspace.Routes["GET /api/v1/deployments"] = () => Json("""[{"id":"abc","default":true,"description":"Somebody's"}]""");
        grayspace.Routes["POST /api/v1/deployments"] = () =>
        {
            var body = grayspace.BodyOf("POST /api/v1/deployments");
            var id = (string)body["id"]!;
            made[id] = body;
            grayspace.Routes[$"GET /api/v1/deployments/{id}"] = () => Json(new JsonObject { ["id"] = id, ["worker"] = new JsonObject { ["state"] = "running" } }.ToJsonString());
            grayspace.Routes[$"GET /deployments/{id}/api/v1/enclaves"] = () => Json("[]");
            return Json(body.ToJsonString(), HttpStatusCode.Created);
        };
        return made;
    }

    /// <summary>Ticks "Deploy this scenario's network for review": the scenario gets a deployment of its own.</summary>
    private static Task<HttpResponseMessage> Review(HttpClient client, int id, bool deployed = true) =>
        client.PutAsJsonAsync($"/api/scenarios/{id}/enclave/review", new { deployed });

    [Fact]
    public async Task A_scenario_has_a_deployment_of_its_own_only_once_someone_asks_for_it_named_after_it()
    {
        using var factory = new ApiFactory { SharedDeployment = false };
        var grayspace = new FakeGraySpace();
        var made = Making(grayspace);
        using var app = With(factory, grayspace);
        var admin = Client(app);

        var connected = await Connect(admin, $"{Server}/");
        var nothingYet = made.Count;
        var first = await CreateScenario(admin, scenarioTypeId: SmallUnitType);
        var second = await CreateScenario(admin, scenarioTypeId: SmallUnitType);
        var unasked = await admin.GetAsync($"/api/grayspace/offers?scenario={first}");
        var before = await admin.GetFromJsonAsync<JsonObject>($"/api/scenarios/{first}/enclave/review");
        var drafted = await admin.PostAsync($"/api/scenarios/{first}/enclave/draft", null);   // from the scenario alone
        var untouched = made.Count;
        var ticked = await Review(admin, first);
        (await Review(admin, first)).EnsureSuccessStatusCode();   // again: the one it has
        (await Review(admin, second)).EnsureSuccessStatusCode();
        var offers = await admin.GetAsync($"/api/grayspace/offers?scenario={first}");
        var unnamed = await admin.GetAsync("/api/grayspace/offers");

        Assert.Equal(HttpStatusCode.OK, connected.StatusCode);
        Assert.Equal(Server, (string)JsonNode.Parse(await connected.Content.ReadAsStringAsync())!["url"]!);
        Assert.Equal(0, nothingYet);   // connecting makes nothing
        // Nor does asking GraySpace about a scenario, or drafting its enclave: it says there is nothing to ask.
        Assert.Equal(HttpStatusCode.Conflict, unasked.StatusCode);
        Assert.Equal("NO_SCENARIO_DEPLOYMENT", await Code(unasked));
        Assert.Equal("off", (string)before!["state"]!);
        Assert.Equal(HttpStatusCode.OK, drafted.StatusCode);
        Assert.Equal(0, untouched);
        var review = JsonNode.Parse(await ticked.Content.ReadAsStringAsync())!;
        Assert.Equal("on", (string)review["state"]!);
        Assert.Contains((string)review["deployment"]!, made.Keys);
        Assert.Equal(HttpStatusCode.OK, offers.StatusCode);
        Assert.Equal(2, made.Count);
        Assert.All(made.Keys, id => Assert.Matches("^s[a-z0-9]{3}$", id));
        var names = made.Values.Select(b => (string)b["name"]!).ToList();
        var scenarios = (await admin.GetFromJsonAsync<JsonArray>("/api/scenarios"))!.Select(x => (string)x!["name"]!).ToList();
        Assert.Equal(scenarios.Order(), names.Order());
        Assert.Contains(made.Values, b => (string)b["description"]! == $"Mission Control scenario {first}");
        Assert.DoesNotContain(grayspace.Calls, c => c.Route.Contains("/deployments/abc/"));   // never somebody else's
        // Offers answer part by part: with no scenario named, each part says so, and nothing is made.
        Assert.Contains("?scenario=", (string)JsonNode.Parse(await unnamed.Content.ReadAsStringAsync())!["problems"]!["capabilities"]!);
    }

    [Fact]
    public async Task A_scenarios_deployment_GraySpace_no_longer_has_is_made_again_when_asked_for_and_a_taken_ID_is_tried_again()
    {
        using var factory = new ApiFactory { SharedDeployment = false };
        var grayspace = new FakeGraySpace();
        var made = Making(grayspace);
        using var app = With(factory, grayspace);
        var admin = Client(app);
        (await Connect(admin, Server)).EnsureSuccessStatusCode();
        var id = await CreateScenario(admin, scenarioTypeId: SmallUnitType);
        (await Review(admin, id)).EnsureSuccessStatusCode();
        (await admin.GetAsync($"/api/grayspace/offers?scenario={id}")).EnsureSuccessStatusCode();
        var before = made.Keys.Single();

        grayspace.Routes.Remove($"GET /api/v1/deployments/{before}");   // removed on GraySpace
        var make = grayspace.Routes["POST /api/v1/deployments"];
        var refusals = 1;
        grayspace.Routes["POST /api/v1/deployments"] = () => refusals-- > 0 ? Json("""{"detail":"taken"}""", HttpStatusCode.Conflict) : make();
        var gone = await admin.GetAsync($"/api/grayspace/offers?scenario={id}");
        var off = await admin.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/enclave/review");
        var madeNothing = made.Count;
        (await Review(admin, id)).EnsureSuccessStatusCode();
        var again = await admin.GetAsync($"/api/grayspace/offers?scenario={id}");

        Assert.Equal("NO_SCENARIO_DEPLOYMENT", await Code(gone));   // not made again by asking
        Assert.Equal("off", (string)off!["state"]!);
        Assert.Equal(1, madeNothing);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(2, made.Count);
        Assert.Equal(3, grayspace.Calls.Count(c => c.Route == "POST /api/v1/deployments"));
        Assert.Contains(grayspace.Calls, c => c.Route == $"GET /deployments/{made.Keys.Single(k => k != before)}/api/v1/enclaves");
    }

    [Fact]
    public async Task A_deployment_in_the_address_or_saved_from_before_is_cut_back_to_the_server()
    {
        var grayspace = new FakeGraySpace();
        var made = Making(grayspace);
        // Saved by a build that connected one deployment for every scenario.
        using var before = new ApiFactory();
        grayspace.Routes["GET /api/v1/deployments/mc"] = () => Json("""{"id":"mc"}""");
        using (var old = With(before, grayspace))
            (await Connect(Client(old), $"{Server}/deployments/mc")).EnsureSuccessStatusCode();

        using var factory = new ApiFactory(before.Database) { SharedDeployment = false };
        using var app = With(factory, grayspace);
        var admin = Client(app);
        var id = await CreateScenario(admin, scenarioTypeId: SmallUnitType);
        (await Review(admin, id)).EnsureSuccessStatusCode();
        (await admin.GetAsync($"/api/grayspace/offers?scenario={id}")).EnsureSuccessStatusCode();   // no reconnect needed
        var status = await admin.GetFromJsonAsync<JsonObject>("/api/grayspace");
        var named = await Connect(admin, $"{Server}/deployments/mc/");

        Assert.Equal(Server, (string)status!["url"]!);
        Assert.Equal(Server, (string)JsonNode.Parse(await named.Content.ReadAsStringAsync())!["url"]!);
        Assert.Equal((string)(await admin.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}"))!["name"]!, (string)made.Values.Single()["name"]!);
        Assert.DoesNotContain(grayspace.Calls, c => c.Route.StartsWith("GET /deployments/mc/"));
    }

    [Fact]
    public async Task A_router_password_goes_with_each_deployment_it_makes_is_kept_and_never_comes_back()
    {
        using var factory = new ApiFactory { SharedDeployment = false };
        var grayspace = new FakeGraySpace();
        var made = Making(grayspace);
        using var app = With(factory, grayspace);
        var admin = Client(app);

        var tooShort = await admin.PutAsJsonAsync("/api/grayspace", new { url = Server, token = Token, routerPassword = "abc" });
        var connected = await admin.PutAsJsonAsync("/api/grayspace", new { url = Server, token = Token, routerPassword = "r0uter-pw" });
        var kept = await Connect(admin, Server);   // no password given: the saved one stays
        var id = await CreateScenario(admin, scenarioTypeId: SmallUnitType);
        (await Review(admin, id)).EnsureSuccessStatusCode();
        (await admin.GetAsync($"/api/grayspace/offers?scenario={id}")).EnsureSuccessStatusCode();

        Assert.Equal("ROUTER_PASSWORD_INVALID", await Code(tooShort));
        var view = await connected.Content.ReadAsStringAsync();
        Assert.DoesNotContain("r0uter-pw", view);
        Assert.True((bool)JsonNode.Parse(view)!["routerPassword"]!);
        Assert.True((bool)JsonNode.Parse(await kept.Content.ReadAsStringAsync())!["routerPassword"]!);
        Assert.Equal("r0uter-pw", (string)made.Values.Single()["router_password"]!);
        Assert.DoesNotContain("r0uter-pw", await admin.GetStringAsync("/api/grayspace/calls"));   // blanked in the call log
    }

    [Fact]
    public async Task With_no_core_deployed_validate_and_attachment_points_name_the_core_an_execution_would_deploy()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeGraySpace();
        grayspace.Routes["GET /deployments/abc/api/v1/core"] = () => Json("""{"version":null,"status":"not_deployed"}""");
        grayspace.Routes["GET /deployments/abc/api/v1/core/versions"] = () => Json("""[{"name":"grayspace/2026.11"}]""");
        grayspace.Routes["GET /deployments/abc/api/v1/attachment-points?version=grayspace%2F2026.11&scope=tier1"] = () => Json("""[{"router":"lum-chi","isp":"Lumen","location":"Chicago"}]""");
        using var app = With(factory, grayspace);
        var (client, id) = await Ready(app);
        (await client.PutAsJsonAsync($"/api/scenarios/{id}/enclave", new { spec = new { apiVersion = "grayspace/v1", kind = "Enclave", slug = "harbor-blackout", prefix = "hb" } })).EnsureSuccessStatusCode();
        var route = "POST /deployments/abc/api/v1/enclaves/harbor-blackout/validate?core=grayspace%2F2026.11&scope=tier1";
        grayspace.Routes[route] = () => Json("""{"valid":true,"findings":[]}""");

        grayspace.Routes["GET /deployments/abc/api/v1/capabilities"] = () => Json("""{"detail":"name one with ?version="}""", HttpStatusCode.Conflict);
        grayspace.Routes["GET /deployments/abc/api/v1/capabilities?version=grayspace%2F2026.11&scope=tier1"] = () =>
            Json("""{"base":{"name":"grayspace/2026.11","scope":"tier1"},"images":[{"name":"alpine"}],"roles":[],"dns":{"tlds":["com"]},"cas":[{"name":"root"}],"isps":[{"name":"Lumen","locations":["Chicago"]}]}""");
        grayspace.Routes["GET /deployments/abc/api/v1/core/preview?version=grayspace%2F2026.11&scope=tier1"] = () =>
            Json("""{"type":"FeatureCollection","features":[{"properties":{"kind":"link","id":"l1"}}]}""");

        var validated = await client.PostAsync($"/api/scenarios/{id}/enclave/validate", null);
        var offers = (await client.GetFromJsonAsync<JsonObject>("/api/grayspace/offers"))!;

        // The page's sections fill from the shipped version: sites (ISPs), DNS and CAs, and link conditions (the map).
        Assert.Equal("Lumen", (string)offers["capabilities"]!["isps"]![0]!["name"]!);
        Assert.Equal("com", (string)offers["capabilities"]!["dns"]!["tlds"]![0]!);
        Assert.Equal("alpine", (string)offers["server"]!["images"]![0]!["name"]!);
        Assert.Null(offers["capabilities"]!["core"]);   // none is deployed
        Assert.Equal("link", (string)offers["map"]!["features"]![0]!["properties"]!["kind"]!);
        Assert.DoesNotContain(offers["problems"]!.AsObject(), p => p.Key is "capabilities" or "map" or "attachmentPoints" or "server");

        Assert.Equal(HttpStatusCode.OK, validated.StatusCode);
        Assert.Contains(grayspace.Calls, c => c.Route == route);
        Assert.Equal("lum-chi", (string)offers["attachmentPoints"]![0]!["router"]!);
    }

    [Fact]
    public async Task A_core_GraySpace_cant_match_to_a_shipped_version_is_asked_about_by_name()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeGraySpace();
        // A core still being deployed: it has a version, and GraySpace won't describe "the deployed one" yet.
        grayspace.Routes["GET /deployments/abc/api/v1/core"] = () => Json("""{"version":{"name":"grayspace/2026.11","scope":"tier1"},"status":"unknown"}""");
        var refused = () => Json("""{"detail":"The deployed core version is unknown or not a shipped version; name one with ?version="}""", HttpStatusCode.Conflict);
        grayspace.Routes["GET /deployments/abc/api/v1/capabilities"] = refused;
        grayspace.Routes["GET /deployments/abc/api/v1/attachment-points"] = refused;
        grayspace.Routes["GET /deployments/abc/api/v1/capabilities?version=grayspace%2F2026.11&scope=tier1"] = () => Json(Capabilities126);
        grayspace.Routes["GET /deployments/abc/api/v1/attachment-points?version=grayspace%2F2026.11&scope=tier1"] = () => Json("""[{"router":"lum-chi","isp":"Lumen","location":"Chicago"}]""");
        using var app = With(factory, grayspace);
        var (client, id) = await Ready(app);

        var offers = (await client.GetFromJsonAsync<JsonObject>($"/api/grayspace/offers?scenario={id}"))!;
        var drafted = await client.PostAsync($"/api/scenarios/{id}/enclave/draft", null);

        Assert.Equal("lum-chi", (string)offers["attachmentPoints"]![0]!["router"]!);
        Assert.NotEqual(HttpStatusCode.Conflict, drafted.StatusCode);   // nothing to draft yet, or drafted: never GraySpace's 409
        Assert.DoesNotContain("name one with ?version=", await drafted.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Deploy_everything_is_one_rollout_in_the_scenarios_deployment_core_instance_and_Player_view()
    {
        using var factory = new ApiFactory { SharedDeployment = false };
        var grayspace = new FakeGraySpace();
        var made = Making(grayspace);
        using var app = With(factory, grayspace);
        var admin = Client(app);
        (await Connect(admin, Server)).EnsureSuccessStatusCode();
        var id = await CreateScenario(admin, scenarioTypeId: SmallUnitType);
        (await Review(admin, id)).EnsureSuccessStatusCode();
        (await admin.GetAsync($"/api/grayspace/offers?scenario={id}")).EnsureSuccessStatusCode();
        var dep = made.Keys.Single();
        var at = $"/deployments/{dep}/api/v1";
        grayspace.Routes[$"GET /api/v1/deployments/{dep}"] = () => Json(new JsonObject { ["id"] = dep, ["options"] = new JsonObject { ["player"] = true } }.ToJsonString());
        grayspace.Routes[$"GET {at}/core"] = () => Json("""{"version":null,"status":"not_deployed"}""");
        grayspace.Routes[$"GET {at}/core/versions"] = () => Json("""[{"name":"grayspace/2026.11"}]""");
        grayspace.Routes[$"GET {at}/capabilities?version=grayspace%2F2026.11&scope=tier1"] = () =>
            Json("""{"images":[{"name":"ubuntu-24.04","type":"lxc","os_family":"ubuntu","memory":1024},{"name":"grayspace-alpine","type":"lxc","os_family":"alpine","memory":256}],"roles":[],"dns":{"tlds":["com"]},"cas":[],"isps":[{"name":"Lumen","locations":["Chicago"]}]}""");
        grayspace.Routes[$"GET {at}/attachment-points?version=grayspace%2F2026.11&scope=tier1"] = () => Json("""[{"router":"lum-chi","isp":"Lumen","location":"Chicago"}]""");
        string? slug = null;
        grayspace.Routes[$"PUT {at}/draft"] = () => Json("{}");
        grayspace.Routes[$"POST {at}/deploy"] = () => Json("""{"job":{"id":"job-r1","kind":"rollout","state":"queued"}}""", HttpStatusCode.Accepted);
        grayspace.Routes[$"GET {at}/player/templates"] = () => Json("""[{"id":"t-map","name":"Map","url":"{mapUrl}"},{"id":"t-vms","name":"Virtual Machines","url":"{vmUrl}/views/{viewId}"}]""");
        var name = (string)(await admin.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}"))!["name"]!;
        slug = (string)(await admin.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/enclave"))!["spec"]!["slug"]!;
        grayspace.Routes[$"PUT {at}/enclaves/{slug}"] = () => Json("""{"version":"sha256:aa","created":true,"findings":[]}""");

        var answer = await admin.PostAsync($"/api/scenarios/{id}/enclave/deploy", null);
        var body = JsonNode.Parse(await answer.Content.ReadAsStringAsync())!;

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal("job-r1", (string)body["enclave"]!["jobId"]!);
        // The blank scenario's enclave was drafted (a small office), saved, and put in the draft with a core and a Player view.
        var stored = grayspace.BodyOf($"PUT {at}/enclaves/{slug}");
        Assert.Equal(3, stored["hosts"]!.AsArray().Count);
        var draft = grayspace.BodyOf($"PUT {at}/draft");
        var prefix = (string)stored["prefix"]!;
        Assert.Equal(("grayspace/2026.11", "tier1"), ((string)draft["core"]!["version"]!, (string)draft["core"]!["scope"]!));
        Assert.Equal((slug, "sha256:aa", prefix), ((string)draft["enclaves"]![0]!["slug"]!, (string)draft["enclaves"]![0]!["version"]!, (string)draft["enclaves"]![0]!["prefix"]!));
        Assert.Equal(name, (string)draft["player"]!["view_name"]!);
        Assert.Equal($"enclave:{prefix}", (string)draft["player"]!["assign"]![0]!["scope"]!);
        // The view has Player's VMs application, and the team gets it: without it nobody can open the machines from Player.
        Assert.Equal("""[{"name":"VMs","template_id":"t-vms"}]""", draft["player"]!["applications"]!.ToJsonString());
        Assert.Equal("""[{"name":"Participants","applications":["VMs"]}]""", draft["player"]!["teams"]!.ToJsonString());
        Assert.True((bool)made[dep]["options"]!["player"]!);   // asked for when the deployment was made
        Assert.Equal(prefix, (string)body["enclave"]!["instanceId"]!);

        // The page follows it before the instance exists; and a rollout still running is said so.
        grayspace.Routes[$"GET {at}/jobs/job-r1"] = () => Json("""{"id":"job-r1","kind":"rollout","state":"running"}""");
        grayspace.Routes[$"GET {at}/jobs/job-r1/log?follow=false"] = () => Json("\"core\"");
        var followed = await admin.GetAsync($"/api/scenarios/{id}/enclave/instance");
        grayspace.Routes[$"POST {at}/deploy"] = () => Json("""{"detail":"Job job-r1 (rollout) is running; wait for it or cancel it"}""", HttpStatusCode.Conflict);
        var busy = await admin.PostAsync($"/api/scenarios/{id}/enclave/deploy", null);
        Assert.Equal(HttpStatusCode.OK, followed.StatusCode);
        Assert.Equal("DEPLOY_BUSY", await Code(busy));

        // An enclave GraySpace can't build stops before anything is deployed, saying why.
        var deploys = grayspace.Calls.Count(c => c.Route == $"POST {at}/deploy");
        grayspace.Routes[$"POST {at}/enclaves/{slug}/validate?core=grayspace%2F2026.11&scope=tier1&instance={prefix}"] = () =>
            Json("""{"valid":false,"findings":[{"code":"NO_ADDRESSES","severity":"error","path":"sites[0]","message":"No free address at Lumen"}]}""");
        var invalid = await admin.PostAsync($"/api/scenarios/{id}/enclave/deploy", null);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "ENCLAVE_INVALID"), (invalid.StatusCode, await Code(invalid)));
        Assert.Contains("No free address at Lumen", await invalid.Content.ReadAsStringAsync());
        Assert.Equal(deploys, grayspace.Calls.Count(c => c.Route == $"POST {at}/deploy"));
        // One GraySpace won't check isn't deployed either.
        grayspace.Routes[$"POST {at}/enclaves/{slug}/validate?core=grayspace%2F2026.11&scope=tier1&instance={prefix}"] = () => Json("""{"detail":"boom"}""", HttpStatusCode.InternalServerError);
        var unchecked_ = await admin.PostAsync($"/api/scenarios/{id}/enclave/deploy", null);
        Assert.Equal((HttpStatusCode.BadGateway, "ENCLAVE_UNCHECKED"), (unchecked_.StatusCode, await Code(unchecked_)));
        Assert.Equal(deploys, grayspace.Calls.Count(c => c.Route == $"POST {at}/deploy"));
        grayspace.Routes.Remove($"POST {at}/enclaves/{slug}/validate?core=grayspace%2F2026.11&scope=tier1&instance={prefix}");

        // What GraySpace finds that leaves one thing to do is done, and it is asked again: the deploy goes ahead, saying what changed.
        var asked = 0;
        grayspace.Routes[$"POST {at}/enclaves/{slug}/validate?core=grayspace%2F2026.11&scope=tier1&instance={prefix}"] = () => asked++ == 0
            ? Json("""{"valid":false,"findings":[{"code":"NO_STATIC_ADDRESSES","severity":"error","path":"sites[0].attach","message":"lum-chi has no free static address","suggestion":{"router":"ntt-chi"}}]}""")
            : Json("""{"valid":true,"findings":[]}""");
        grayspace.Routes[$"POST {at}/deploy"] = () => Json("""{"job":{"id":"job-r2","kind":"rollout","state":"queued"}}""", HttpStatusCode.Accepted);
        var heeded = await admin.PostAsync($"/api/scenarios/{id}/enclave/deploy", null);
        Assert.Equal(HttpStatusCode.OK, heeded.StatusCode);
        Assert.Equal(2, asked);
        Assert.Contains("ntt-chi", (string)JsonNode.Parse(await heeded.Content.ReadAsStringAsync())!["note"]!);
        Assert.Equal("ntt-chi", (string)grayspace.BodyOf($"PUT {at}/enclaves/{slug}")["sites"]![0]!["attach"]!["router"]!);
        grayspace.Routes.Remove($"POST {at}/enclaves/{slug}/validate?core=grayspace%2F2026.11&scope=tier1&instance={prefix}");
        stored = grayspace.BodyOf($"PUT {at}/enclaves/{slug}");

        // A site saved as joining an ISP this core doesn't have joins one it does: nobody has to know which there are.
        var elsewhere = stored.DeepClone().AsObject();
        elsewhere["sites"]![0]!["attach"] = new JsonObject { ["isp"] = "Comcast" };
        (await admin.PutAsJsonAsync($"/api/scenarios/{id}/enclave", new { spec = elsewhere })).EnsureSuccessStatusCode();
        grayspace.Routes[$"POST {at}/deploy"] = () => Json("""{"job":{"id":"job-r3","kind":"rollout","state":"queued"}}""", HttpStatusCode.Accepted);
        var moved = await admin.PostAsync($"/api/scenarios/{id}/enclave/deploy", null);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.Equal("""{"isp":"Lumen","location":"Chicago"}""", grayspace.BodyOf($"PUT {at}/enclaves/{slug}")["sites"]![0]!["attach"]!.ToJsonString());

        // An administrator reads back what was said to GraySpace for this scenario, with no secret in it.
        var calls = (await admin.GetFromJsonAsync<JsonArray>($"/api/grayspace/calls?scenario={id}"))!;
        var put = calls.First(c => (string)c!["method"]! == "PUT" && ((string)c["url"]!).EndsWith("/draft"))!;
        Assert.Equal((200, dep, id), ((int)put["status"]!, (string)put["deployment"]!, (int)put["scenario"]!));
        Assert.Contains("\"prefix\"", (string)put["request"]!);
        Assert.Contains(calls, c => (int?)c!["status"] == 409);
        Assert.DoesNotContain(Token, calls.ToJsonString());

        // A Player with no VMs template, or a GraySpace that can't list them, still gets its view: with no application.
        grayspace.Routes[$"GET {at}/player/templates"] = () => Json("""{"detail":"Crucible didn't answer"}""", HttpStatusCode.BadGateway);
        grayspace.Routes[$"POST {at}/deploy"] = () => Json("""{"job":{"id":"job-r4","kind":"rollout","state":"queued"}}""", HttpStatusCode.Accepted);
        (await admin.PostAsync($"/api/scenarios/{id}/enclave/deploy", null)).EnsureSuccessStatusCode();
        Assert.Null(grayspace.BodyOf($"PUT {at}/draft")["player"]!["applications"]);
        Assert.Equal("""[{"name":"Participants"}]""", grayspace.BodyOf($"PUT {at}/draft")["player"]!["teams"]!.ToJsonString());

        // Turned off, the next deploy sends no view.
        (await admin.PutAsJsonAsync($"/api/scenarios/{id}/enclave/player", new { enabled = false })).EnsureSuccessStatusCode();
        grayspace.Routes[$"PATCH /api/v1/deployments/{dep}"] = () => Json("{}");
        grayspace.Routes[$"POST {at}/deploy"] = () => Json("""{"job":{"id":"job-r2","kind":"rollout","state":"queued"}}""", HttpStatusCode.Accepted);
        (await admin.PostAsync($"/api/scenarios/{id}/enclave/deploy", null)).EnsureSuccessStatusCode();
        Assert.Null(grayspace.BodyOf($"PUT {at}/draft")["player"]);
        Assert.False((bool)grayspace.BodyOf($"PATCH /api/v1/deployments/{dep}")["options"]!["player"]!);
    }

    [Fact]
    public async Task Deploy_answer_carries_network_warnings_and_they_never_refuse_a_deploy()
    {
        using var factory = new ApiFactory { SharedDeployment = false };
        var grayspace = new FakeGraySpace();
        var made = Making(grayspace);
        using var app = With(factory, grayspace);
        var admin = Client(app);
        (await Connect(admin, Server)).EnsureSuccessStatusCode();
        var id = await CreateScenario(admin, scenarioTypeId: SmallUnitType);
        (await Review(admin, id)).EnsureSuccessStatusCode();
        (await admin.GetAsync($"/api/grayspace/offers?scenario={id}")).EnsureSuccessStatusCode();
        var dep = made.Keys.Single();
        var at = $"/deployments/{dep}/api/v1";
        grayspace.Routes[$"GET /api/v1/deployments/{dep}"] = () => Json(new JsonObject { ["id"] = dep, ["options"] = new JsonObject() }.ToJsonString());
        grayspace.Routes[$"GET {at}/core"] = () => Json("""{"version":null,"status":"not_deployed"}""");
        grayspace.Routes[$"GET {at}/core/versions"] = () => Json("""[{"name":"grayspace/2026.11"}]""");
        grayspace.Routes[$"GET {at}/capabilities?version=grayspace%2F2026.11&scope=tier1"] = () =>
            Json("""{"images":[{"name":"ubuntu-24.04","type":"lxc","os_family":"ubuntu","memory":1024},{"name":"grayspace-alpine","type":"lxc","os_family":"alpine","memory":256}],"roles":[],"dns":{"tlds":["com"]},"cas":[],"isps":[{"name":"Lumen","locations":["Chicago"]}]}""");
        grayspace.Routes[$"GET {at}/attachment-points?version=grayspace%2F2026.11&scope=tier1"] = () => Json("""[{"router":"lum-chi","isp":"Lumen","location":"Chicago"}]""");
        grayspace.Routes[$"PUT {at}/draft"] = () => Json("{}");
        grayspace.Routes[$"POST {at}/deploy"] = () => Json("""{"job":{"id":"job-r1","kind":"rollout","state":"queued"}}""", HttpStatusCode.Accepted);
        var slug = (string)(await admin.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/enclave"))!["spec"]!["slug"]!;
        grayspace.Routes[$"PUT {at}/enclaves/{slug}"] = () => Json("""{"version":"sha256:aa","created":true,"findings":[]}""");
        // The network answers say nothing yet: placeholders where the hosts and segments should be.
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BuilderDb>();
            db.Scenarios.Single(s => s.Id == id).Stage = 3;
            db.SaveChanges();
        }
        (await Put(admin, id, "hosts", new { value = new[] { "TBD" } })).EnsureSuccessStatusCode();
        (await Put(admin, id, "segments", new { value = new[] { "None (no network segments)" } })).EnsureSuccessStatusCode();

        var answer = await admin.PostAsync($"/api/scenarios/{id}/enclave/deploy", null);
        var body = JsonNode.Parse(await answer.Content.ReadAsStringAsync())!;

        // The deploy goes ahead with the small office, and says which answers it had nothing from, beside anything it repaired.
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal("job-r1", (string)body["enclave"]!["jobId"]!);
        Assert.Equal(3, grayspace.BodyOf($"PUT {at}/enclaves/{slug}")["hosts"]!.AsArray().Count);
        Assert.Equal(["dc01", "files01", "staff-ws"], body["enclave"]!["spec"]!["hosts"]!.AsArray().Select(h => (string)h!["name"]!));
        var findings = body["findings"]!.AsArray();
        Assert.Equal(["segments", "hosts"], findings.Select(f => (string)f!["questionId"]!));
        Assert.All(findings, f => Assert.Equal(("ANSWER_IS_PLACEHOLDER", "warning"), ((string)f!["code"]!, (string)f["severity"]!)));
        Assert.All(findings, f => Assert.Contains("small office", (string)f!["hint"]!));
    }

    [Fact]
    public async Task Status_asks_the_saved_GraySpace_whether_it_answers_now()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeGraySpace();
        using var app = With(factory, grayspace);
        var client = Client(app);
        (await Connect(client)).EnsureSuccessStatusCode();

        var answering = (await client.GetFromJsonAsync<JsonObject>("/api/grayspace"))!;
        grayspace.Routes[Deployment] = () => throw new HttpRequestException("Connection refused");
        var silent = (await client.GetFromJsonAsync<JsonObject>("/api/grayspace"))!;

        Assert.True((bool)answering["answering"]!);
        Assert.Null(answering["problem"]);
        Assert.Equal(5, grayspace.Calls.Count(c => c.Route == Deployment && c.Auth == $"Bearer {Token}"));   // Connect, a status, then three tries of the status nothing answered
        Assert.True((bool)silent["connected"]!);
        Assert.False((bool)silent["answering"]!);
        Assert.Contains($"GraySpace at {Server} didn't answer (Connection refused)", (string)silent["problem"]!);
    }

    [Fact]
    public async Task Only_an_admin_connects_or_disconnects_and_the_agent_never_touches_GraySpace()
    {
        using var factory = new ApiFactory { Local = true };
        using var app = With(factory, new FakeGraySpace());
        var (_, id) = await Ready(app);

        Assert.Equal("NOT_ADMIN", await Code(await Connect(Client(app, user: "lee"))));
        Assert.Equal("NOT_ADMIN", await Code(await Client(app, user: "lee").DeleteAsync("/api/grayspace")));
        var agent = Client(app, agent: true);
        Assert.Equal("AGENT_CANNOT_DEPLOY", await Code(await agent.GetAsync("/api/grayspace/offers")));
        Assert.Equal("AGENT_CANNOT_DEPLOY", await Code(await agent.GetAsync($"/api/scenarios/{id}/enclave")));
        Assert.Equal("AGENT_CANNOT_DEPLOY", await Code(await agent.PostAsync($"/api/scenarios/{id}/enclave/save", null)));

        Assert.Equal(HttpStatusCode.NoContent, (await Client(app).DeleteAsync("/api/grayspace")).StatusCode);
        Assert.False((bool)(await Client(app).GetFromJsonAsync<JsonObject>("/api/grayspace"))!["connected"]!);
    }

    [Fact]
    public async Task A_refused_token_or_an_unreachable_GraySpace_saves_nothing()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeGraySpace();
        using var app = With(factory, grayspace);
        var admin = Client(app);

        grayspace.Routes[Deployment] = () => Json("""{"detail":"Missing or invalid bearer token"}""", HttpStatusCode.Unauthorized);
        var refused = await Connect(admin);
        grayspace.Routes[Deployment] = () => throw new HttpRequestException("Connection refused");
        var unreachable = await Connect(admin);

        Assert.Equal((HttpStatusCode.BadGateway, "GRAYSPACE_TOKEN_REJECTED"), (refused.StatusCode, await Code(refused)));
        Assert.Equal((HttpStatusCode.BadGateway, "GRAYSPACE_UNREACHABLE"), (unreachable.StatusCode, await Code(unreachable)));
        Assert.Equal("URL_INVALID", await Code(await Connect(admin, url: "gs.test")));
        Assert.Equal("TOKEN_REQUIRED", await Code(await Connect(admin, token: " ")));
        Assert.False((bool)(await admin.GetFromJsonAsync<JsonObject>("/api/grayspace"))!["connected"]!);
        Assert.Equal("NOT_CONNECTED", await Code(await admin.GetAsync("/api/grayspace/offers")));
    }

    [Fact]
    public async Task Offers_pass_GraySpace_through_and_say_which_parts_it_did_not_give()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeGraySpace();
        grayspace.Routes["GET /deployments/abc/api/v1/core"] = () => Json("""{"status":"healthy","routers":{"expected":3,"running":3}}""");
        grayspace.Routes["GET /deployments/abc/api/v1/map"] = () => Json("""
            {"type":"FeatureCollection","features":[{"type":"Feature","id":"lum-chi","geometry":{"type":"Point","coordinates":[-87.63,41.88]},
             "properties":{"id":"lum-chi","kind":"router","isp":"Lumen","asn":3356,"location":"Chicago"}}]}
            """);
        grayspace.Routes["GET /deployments/abc/api/v1/enclaves"] = () => Json("""[{"slug":"other","kind":"slice","description":""}]""");
        using var app = With(factory, grayspace);
        var (client, _) = await Ready(app);

        var offers = (await client.GetFromJsonAsync<JsonObject>("/api/grayspace/offers"))!;

        Assert.Equal("192.168.0.0/16", (string)offers["server"]!["slice_pool"]!);
        Assert.Equal("com", (string)offers["capabilities"]!["dns"]!["tlds"]![0]!);
        Assert.Equal("healthy", (string)offers["core"]!["status"]!);
        Assert.True(JsonNode.DeepEquals(offers["core"], offers["base"]));   // for a page from before the core names
        Assert.Equal("grayspace/2026.11", (string)offers["server"]!["core"]!["name"]!);
        Assert.DoesNotContain(grayspace.Calls, c => c.Route == "GET /deployments/abc/api/v1/base");
        Assert.Equal("other", (string)offers["enclaves"]![0]!["slug"]!);
        // No GET /attachment-points: the map's routers stand in for them.
        Assert.Equal(("lum-chi", "Lumen", "Chicago", 41.88), ((string)offers["attachmentPoints"]![0]!["router"]!, (string)offers["attachmentPoints"]![0]!["isp"]!,
            (string)offers["attachmentPoints"]![0]!["location"]!, (double)offers["attachmentPoints"]![0]!["latitude"]!));
        Assert.Null(offers["versions"]);
        Assert.Contains("Not Found", (string)offers["problems"]!["versions"]!);
    }

    [Fact]
    public async Task With_no_core_deployed_it_connects_and_offers_what_the_server_has()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeGraySpace();
        var capabilities = grayspace.Routes["GET /deployments/abc/api/v1/capabilities"];
        grayspace.Routes["GET /deployments/abc/api/v1/capabilities"] = () => Json(
            """{"detail":"The deployed base version is unknown or not a shipped version; name one with ?version="}""", HttpStatusCode.Conflict);
        grayspace.Routes["GET /deployments/abc/api/v1/core/versions"] = () => Json("""[{"name":"grayspace/2026.11","deployed":false}]""");
        grayspace.Routes["GET /deployments/abc/api/v1/core"] = () => Json("""{"version":null,"status":"not_deployed"}""");
        grayspace.Routes["GET /deployments/abc/api/v1/capabilities?version=grayspace%2F2026.11&scope=tier1"] = capabilities;
        using var app = With(factory, grayspace);
        var (client, _) = await Ready(app);

        var offers = (await client.GetFromJsonAsync<JsonObject>("/api/grayspace/offers"))!;

        // What the version it would deploy offers, for the server and for the page's sections alike; no core is named.
        foreach (var part in new[] { "server", "capabilities" })
        {
            Assert.Equal("192.168.0.0/16", (string)offers[part]!["slice_pool"]!);
            Assert.Null(offers[part]!["core"]);
            Assert.Null(offers[part]!["base"]);
        }
        Assert.DoesNotContain(offers["problems"]!.AsObject(), p => p.Key == "capabilities");
    }

    [Fact]
    public async Task A_new_enclave_is_named_from_the_scenario_and_the_draft_is_kept()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeGraySpace();
        using var app = With(factory, grayspace);
        var (client, id) = await Ready(app);

        var fresh = (await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/enclave"))!;
        var spec = fresh["spec"]!.AsObject();
        spec["hosts"] = new JsonArray(new JsonObject { ["name"] = "web", ["image"] = "ubuntu-24.04-vm" });
        var put = await client.PutAsJsonAsync($"/api/scenarios/{id}/enclave", new { spec });
        var kept = (await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/enclave"))!;

        Assert.Equal(("grayspace/v1", "Enclave", "harbor-blackout", "harborbl"),
            ((string)fresh["spec"]!["apiVersion"]!, (string)fresh["spec"]!["kind"]!, (string)fresh["spec"]!["slug"]!, (string)fresh["spec"]!["prefix"]!));
        Assert.Null(fresh["updatedBy"]);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal("web", (string)kept["spec"]!["hosts"]![0]!["name"]!);
        Assert.Equal("dev", (string)kept["updatedBy"]!);
        Assert.Single(grayspace.Calls);   // only Connect's deployment call: editing the draft calls nothing
        Assert.Equal("SPEC_REQUIRED", await Code(await client.PutAsJsonAsync($"/api/scenarios/{id}/enclave", new { spec = (object?)null })));
        Assert.Equal("SCENARIO_UNKNOWN", await Code(await client.GetAsync("/api/scenarios/999/enclave")));
    }

    [Fact]
    public async Task Save_validate_and_plan_send_the_draft_and_record_the_version_and_job()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeGraySpace();
        grayspace.Routes["PUT /deployments/abc/api/v1/enclaves/harbor-blackout"] = () => Json("""{"slug":"harbor-blackout","version":"sha256:aa","created":true,"findings":[]}""");
        grayspace.Routes["POST /deployments/abc/api/v1/enclaves/harbor-blackout/validate"] = () =>
            Json("""{"valid":false,"version":"sha256:aa","findings":[{"code":"NO_SITES","severity":"warning","path":"sites","message":"no sites"}]}""");
        grayspace.Routes["POST /deployments/abc/api/v1/enclaves/harbor-blackout/plan"] = () => Json("""{"job":{"id":"job-plan","kind":"plan","state":"queued"}}""");
        using var app = With(factory, grayspace);
        var (client, id) = await Ready(app);

        var validated = await Body(await client.PostAsync($"/api/scenarios/{id}/enclave/validate", null));
        var saved = await Body(await client.PostAsync($"/api/scenarios/{id}/enclave/save", null));
        var planned = await Body(await client.PostAsync($"/api/scenarios/{id}/enclave/plan", null));

        Assert.Equal("NO_SITES", (string)validated["graySpace"]!["findings"]![0]!["code"]!);
        Assert.Null(validated["enclave"]!["version"]);
        Assert.Equal("harbor-blackout", (string)grayspace.BodyOf("POST /deployments/abc/api/v1/enclaves/harbor-blackout/validate")["slug"]!);
        Assert.Equal("sha256:aa", (string)saved["enclave"]!["version"]!);
        Assert.Equal("sha256:aa", (string)(await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}"))!["deployments"]![0]!["version"]!);
        Assert.Equal("grayspace/v1", (string)grayspace.BodyOf("PUT /deployments/abc/api/v1/enclaves/harbor-blackout")["apiVersion"]!);
        Assert.Equal("sha256:aa", (string)grayspace.BodyOf("POST /deployments/abc/api/v1/enclaves/harbor-blackout/plan")["version"]!);
        Assert.Equal("job-plan", (string)planned["enclave"]!["jobId"]!);
        Assert.All(grayspace.Calls, c => Assert.Equal($"Bearer {Token}", c.Auth));
    }

    [Fact]
    public async Task A_Range_Operator_deploys_and_destroys_a_scenario_it_isnt_a_member_of_and_an_Editor_cant()
    {
        using var factory = new ApiFactory { Local = true, Roles = new() { ["ro"] = [AppRoles.RangeOperator], ["pat"] = [] } };
        var grayspace = new FakeGraySpace();
        grayspace.Routes["PUT /deployments/abc/api/v1/enclaves/harbor-blackout"] = () => Json("""{"slug":"harbor-blackout","version":"sha256:aa","created":false,"findings":[]}""");
        grayspace.Routes["POST /deployments/abc/api/v1/instances"] = () => Json("""{"instance":"harborbl","job":{"id":"job-1","kind":"create","state":"queued"}}""");
        grayspace.Routes["DELETE /deployments/abc/api/v1/instances/harborbl"] = () => Json("""{"instance":"harborbl","job":{"id":"job-3","kind":"destroy","state":"queued"}}""");
        using var app = With(factory, grayspace);
        var (owner, id) = await Ready(app);
        var url = $"/api/scenarios/{id}/enclave";
        (await owner.PutAsJsonAsync($"/api/scenarios/{id}/members/pat", new { role = "Editor" })).EnsureSuccessStatusCode();

        var pat = ApiFactory.SignedIn(app, "pat", roles: factory.Roles);
        Assert.Equal("NOT_A_DEPLOYER", await Code(await pat.PostAsJsonAsync($"{url}/instance", new { })));

        var ro = ApiFactory.SignedIn(app, "ro", roles: factory.Roles);
        Assert.Equal(HttpStatusCode.OK, (await ro.PostAsJsonAsync($"{url}/instance", new { })).StatusCode);
        Assert.Equal("NOT_A_DEPLOYER", await Code(await pat.DeleteAsync($"{url}/instance")));
        Assert.Equal(HttpStatusCode.OK, (await ro.DeleteAsync($"{url}/instance")).StatusCode);
        // Deploying isn't editing: the Range Operator can't change the topology.
        Assert.Equal("NOT_AN_EDITOR", await Code(await ro.PostAsync($"{url}/save", null)));
    }

    [Fact]
    public async Task An_instance_is_created_followed_retried_cancelled_and_destroyed()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeGraySpace();
        grayspace.Routes["PUT /deployments/abc/api/v1/enclaves/harbor-blackout"] = () => Json("""{"slug":"harbor-blackout","version":"sha256:aa","created":false,"findings":[]}""");
        grayspace.Routes["POST /deployments/abc/api/v1/instances"] = () => Json("""{"instance":"harborbl","job":{"id":"job-1","kind":"create","state":"queued"}}""");
        grayspace.Routes["GET /deployments/abc/api/v1/instances/harborbl"] = () => Json("""{"id":"harborbl","state":"provisioning"}""");
        grayspace.Routes["GET /deployments/abc/api/v1/jobs/job-1"] = () => Json("""{"id":"job-1","state":"failed","stage":"apply"}""");
        grayspace.Routes["GET /deployments/abc/api/v1/jobs/job-1/log?follow=false"] = () => new HttpResponseMessage { Content = new StringContent("validate ok\napply failed\n") };
        grayspace.Routes["POST /deployments/abc/api/v1/jobs/job-1/retry"] = () => Json("""{"job":{"id":"job-2","kind":"create","state":"queued"}}""");
        grayspace.Routes["POST /deployments/abc/api/v1/jobs/job-2/cancel"] = () => Json("""{"id":"job-2","state":"running","cancel_requested":true}""");
        grayspace.Routes["DELETE /deployments/abc/api/v1/instances/harborbl"] = () => Json("""{"instance":"harborbl","job":{"id":"job-3","kind":"destroy","state":"queued"}}""");
        using var app = With(factory, grayspace);
        var (client, id) = await Ready(app);
        var url = $"/api/scenarios/{id}/enclave";

        Assert.Equal("NO_INSTANCE", await Code(await client.DeleteAsync($"{url}/instance")));
        Assert.Equal("NO_JOB", await Code(await client.PostAsync($"{url}/job/retry", null)));
        var created = await Body(await client.PostAsJsonAsync($"{url}/instance", new { prefix = "copy2" }));
        var followed = (await client.GetFromJsonAsync<JsonObject>($"{url}/instance"))!;
        var retried = await Body(await client.PostAsync($"{url}/job/retry", null));
        var cancelled = await Body(await client.PostAsync($"{url}/job/cancel", null));
        var destroyed = await Body(await client.DeleteAsync($"{url}/instance"));

        var create = grayspace.BodyOf("POST /deployments/abc/api/v1/instances");
        Assert.Equal(("harbor-blackout", "sha256:aa", "copy2"), ((string)create["enclave"]!, (string)create["version"]!, (string)create["prefix"]!));
        Assert.Equal(("harborbl", "job-1"), ((string)created["enclave"]!["instanceId"]!, (string)created["enclave"]!["jobId"]!));
        Assert.Equal(("provisioning", "apply"), ((string)followed["instance"]!["state"]!, (string)followed["job"]!["stage"]!));
        Assert.Contains("apply failed", (string)followed["log"]!);
        Assert.Equal("job-2", (string)retried["enclave"]!["jobId"]!);
        Assert.Equal(("job-2", true), ((string)cancelled["enclave"]!["jobId"]!, (bool)cancelled["graySpace"]!["cancel_requested"]!));
        Assert.Equal(("harborbl", "job-3"), ((string)destroyed["enclave"]!["instanceId"]!, (string)destroyed["enclave"]!["jobId"]!));
        Assert.Equal("ACTION_UNKNOWN", await Code(await client.PostAsync($"{url}/job/resume", null)));
    }

    [Fact]
    public async Task A_refused_create_keeps_GraySpace_findings_and_records_the_saved_version()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeGraySpace();
        grayspace.Routes["PUT /deployments/abc/api/v1/enclaves/harbor-blackout"] = () => Json("""{"slug":"harbor-blackout","version":"sha256:bb","created":true,"findings":[]}""");
        grayspace.Routes["POST /deployments/abc/api/v1/instances"] = () =>
            Json("""{"detail":{"findings":[{"code":"IMAGE_UNKNOWN","severity":"error","path":"hosts[0].image","message":"unknown image win-11"}]}}""", HttpStatusCode.UnprocessableEntity);
        using var app = With(factory, grayspace);
        var (client, id) = await Ready(app);

        var refused = await client.PostAsJsonAsync($"/api/scenarios/{id}/enclave/instance", new { });
        var body = await Body(refused);
        var enclave = (await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/enclave"))!;

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "GRAYSPACE_REFUSED"), (refused.StatusCode, (string)body["code"]!));
        Assert.Contains("hosts[0].image: unknown image win-11", (string)body["message"]!);
        Assert.Equal("IMAGE_UNKNOWN", (string)body["detail"]!["findings"]![0]!["code"]!);
        Assert.Equal("sha256:bb", (string)enclave["version"]!);
        Assert.Null(enclave["instanceId"]);
    }

    [Fact]
    public async Task An_admin_checks_deploys_configures_and_destroys_the_core_and_follows_its_job()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeGraySpace();
        grayspace.Routes["GET /deployments/abc/api/v1/core"] = () => Json("""{"version":null,"status":"not_deployed","routers":{"expected":0},"bgp":{}}""");
        grayspace.Routes["GET /deployments/abc/api/v1/core/versions"] = () => Json("""[{"name":"grayspace/2026.10","csv_sha256":"aa","deployed":false,"summary":null}]""");
        grayspace.Routes["GET /deployments/abc/api/v1/core/preflight?version=grayspace%2F2026.10&scope=tier1"] = () =>
            Json("""{"ready":true,"version":"grayspace/2026.10","scope":"tier1","checks":[{"name":"proxmox-api","status":"ok","message":"reachable"}]}""");
        grayspace.Routes["POST /deployments/abc/api/v1/core/deploy"] = () => Json("""{"job":{"id":"job-b1","kind":"deploy_base","target":"base","state":"queued"}}""", HttpStatusCode.Accepted);
        grayspace.Routes["POST /deployments/abc/api/v1/core/configure"] = () => Json("""{"job":{"id":"job-b2","kind":"configure_base","target":"base","state":"queued"}}""", HttpStatusCode.Accepted);
        grayspace.Routes["GET /deployments/abc/api/v1/jobs?target=base&limit=1"] = () => Json("""[{"id":"job-b2","kind":"configure_base","target":"base","state":"failed","stage":"ansible"}]""");
        grayspace.Routes["GET /deployments/abc/api/v1/jobs/job-b2/log?follow=false"] = () => new HttpResponseMessage { Content = new StringContent("ansible failed\n") };
        grayspace.Routes["POST /deployments/abc/api/v1/jobs/job-b2/retry"] = () => Json("""{"job":{"id":"job-b3","kind":"configure_base","target":"base","state":"queued"}}""", HttpStatusCode.Accepted);
        grayspace.Routes["DELETE /deployments/abc/api/v1/core"] = () => Json("""[{"id":"job-b4","kind":"destroy_base","target":"base","state":"queued"}]""", HttpStatusCode.Accepted);
        using var app = With(factory, grayspace);
        var (client, _) = await Ready(app);

        var offers = (await client.GetFromJsonAsync<JsonObject>("/api/grayspace/offers"))!;
        var preflight = (await client.GetFromJsonAsync<JsonObject>("/api/grayspace/base/preflight?version=grayspace/2026.10&scope=tier1"))!;
        var deployed = await Body(await client.PostAsJsonAsync("/api/grayspace/base/deploy", new { version = "grayspace/2026.10", scope = "tier1" }));
        var configured = await Body(await client.PostAsync("/api/grayspace/base/configure", null));
        var followed = (await client.GetFromJsonAsync<JsonObject>("/api/grayspace/base/job"))!;
        var retried = await Body(await client.PostAsync("/api/grayspace/base/job/retry", null));
        var destroyed = JsonNode.Parse(await (await client.DeleteAsync("/api/grayspace/base")).Content.ReadAsStringAsync())!;

        Assert.Equal("grayspace/2026.10", (string)offers["versions"]![0]!["name"]!);
        Assert.True((bool)preflight["ready"]!);
        Assert.Equal("job-b1", (string)deployed["job"]!["id"]!);
        var deploy = grayspace.BodyOf("POST /deployments/abc/api/v1/core/deploy");
        Assert.Equal(("grayspace/2026.10", "tier1"), ((string)deploy["version"]!, (string)deploy["scope"]!));
        Assert.Equal("job-b2", (string)configured["job"]!["id"]!);
        Assert.Equal(("job-b2", "ansible"), ((string)followed["job"]!["id"]!, (string)followed["job"]!["stage"]!));
        Assert.Contains("ansible failed", (string)followed["log"]!);
        Assert.Equal("job-b3", (string)retried["job"]!["id"]!);
        Assert.Equal("job-b4", (string)destroyed[0]!["id"]!);
        Assert.DoesNotContain(grayspace.Calls, c => c.Route.Contains("/api/v1/base"));
        Assert.Equal("ACTION_UNKNOWN", await Code(await client.PostAsync("/api/grayspace/base/rebuild", null)));
        Assert.Equal("ACTION_UNKNOWN", await Code(await client.PostAsync("/api/grayspace/base/job/resume", null)));
    }

    [Fact]
    public async Task Only_an_admin_changes_the_core_and_it_never_takes_live_instances_down_with_it()
    {
        using var factory = new ApiFactory { Local = true };
        var grayspace = new FakeGraySpace();
        grayspace.Routes["DELETE /deployments/abc/api/v1/core"] = () =>
            Json("""{"detail":"2 slice instance(s) are live (harborbl, mer); destroy them first, or pass destroy_instances=true"}""", HttpStatusCode.Conflict);
        grayspace.Routes["GET /deployments/abc/api/v1/jobs?target=base&limit=1"] = () => Json("[]");
        using var app = With(factory, grayspace);
        var (admin, _) = await Ready(app);
        var lee = Client(app, user: "lee");

        Assert.Equal("NOT_ADMIN", await Code(await lee.GetAsync("/api/grayspace/base/preflight?version=grayspace/2026.10")));
        Assert.Equal("NOT_ADMIN", await Code(await lee.PostAsJsonAsync("/api/grayspace/base/deploy", new { version = "grayspace/2026.10" })));
        Assert.Equal("NOT_ADMIN", await Code(await lee.PostAsync("/api/grayspace/base/configure", null)));
        Assert.Equal("NOT_ADMIN", await Code(await lee.DeleteAsync("/api/grayspace/base")));
        Assert.Equal("NOT_ADMIN", await Code(await lee.PostAsync("/api/grayspace/base/job/cancel", null)));
        Assert.Equal("AGENT_CANNOT_DEPLOY", await Code(await Client(app, agent: true).GetAsync("/api/grayspace/base/job")));
        var none = (await lee.GetFromJsonAsync<JsonObject>("/api/grayspace/base/job"))!;
        Assert.Null(none["job"]);
        Assert.Equal("NO_JOB", await Code(await admin.PostAsync("/api/grayspace/base/job/cancel", null)));

        var refused = await admin.DeleteAsync("/api/grayspace/base");
        var body = await Body(refused);

        Assert.Equal((HttpStatusCode.Conflict, "GRAYSPACE_REFUSED"), (refused.StatusCode, (string)body["code"]!));
        Assert.Contains("harborbl, mer", (string)body["message"]!);
        Assert.DoesNotContain(grayspace.Calls, c => c.Route.Contains("destroy_instances"));
        // A refusal is GraySpace's answer, not a missing route: it isn't asked again under the base names.
        Assert.DoesNotContain(grayspace.Calls, c => c.Route == "DELETE /deployments/abc/api/v1/base");
    }

    [Fact]
    public async Task A_GraySpace_before_contract_1_26_is_asked_by_its_base_names()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeGraySpace();
        grayspace.Routes["GET /deployments/abc/api/v1/capabilities"] = () => Json(Capabilities125);
        grayspace.Routes["GET /deployments/abc/api/v1/base"] = () => Json("""{"status":"healthy","routers":{"expected":3,"running":3}}""");
        grayspace.Routes["GET /deployments/abc/api/v1/base/versions"] = () => Json("""[{"name":"grayspace/2026.11","deployed":true}]""");
        grayspace.Routes["GET /deployments/abc/api/v1/base/preflight?version=grayspace%2F2026.11&scope=tier1"] = () => Json("""{"ready":true,"checks":[]}""");
        grayspace.Routes["POST /deployments/abc/api/v1/base/deploy"] = () => Json("""{"job":{"id":"job-b1","kind":"deploy_base","target":"base","state":"queued"}}""", HttpStatusCode.Accepted);
        grayspace.Routes["POST /deployments/abc/api/v1/base/configure"] = () => Json("""{"job":{"id":"job-b2","kind":"configure_base","target":"base","state":"queued"}}""", HttpStatusCode.Accepted);
        grayspace.Routes["DELETE /deployments/abc/api/v1/base"] = () => Json("""[{"id":"job-b3","kind":"destroy_base","target":"base","state":"queued"}]""", HttpStatusCode.Accepted);
        using var app = With(factory, grayspace);
        var (client, _) = await Ready(app);

        var offers = (await client.GetFromJsonAsync<JsonObject>("/api/grayspace/offers"))!;
        var preflight = (await client.GetFromJsonAsync<JsonObject>("/api/grayspace/base/preflight?version=grayspace/2026.11&scope=tier1"))!;
        var deployed = await Body(await client.PostAsJsonAsync("/api/grayspace/base/deploy", new { version = "grayspace/2026.11", scope = "tier1" }));
        var configured = await Body(await client.PostAsync("/api/grayspace/base/configure", null));
        var destroyed = JsonNode.Parse(await (await client.DeleteAsync("/api/grayspace/base")).Content.ReadAsStringAsync())!;

        Assert.Equal("healthy", (string)offers["core"]!["status"]!);
        Assert.True(JsonNode.DeepEquals(offers["core"], offers["base"]));   // for a page from before the core names
        Assert.Equal("grayspace/2026.11", (string)offers["versions"]![0]!["name"]!);
        Assert.DoesNotContain(offers["problems"]!.AsObject(), p => p.Key is "core" or "versions");
        // The core names are filled from the base ones, for both the server part and the capabilities.
        foreach (var part in new[] { "server", "capabilities" })
        {
            Assert.Equal("grayspace/2026.11", (string)offers[part]!["core"]!["name"]!);
            Assert.False((bool)offers[part]!["core_jobs"]!);
            Assert.Equal("no checkout", (string)offers[part]!["core_jobs_unavailable_reason"]!);
        }
        Assert.True((bool)preflight["ready"]!);
        Assert.Equal("job-b1", (string)deployed["job"]!["id"]!);
        Assert.Equal("grayspace/2026.11", (string)grayspace.BodyOf("POST /deployments/abc/api/v1/base/deploy")["version"]!);
        Assert.Equal("job-b2", (string)configured["job"]!["id"]!);
        Assert.Equal("job-b3", (string)destroyed[0]!["id"]!);
        // Each was asked by its core name first.
        Assert.Contains(grayspace.Calls, c => c.Route == "POST /deployments/abc/api/v1/core/deploy");
        Assert.Contains(grayspace.Calls, c => c.Route == "DELETE /deployments/abc/api/v1/core");
    }

    [Fact]
    public async Task Reusing_an_enclave_on_GraySpace_makes_its_spec_the_draft()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeGraySpace();
        grayspace.Routes["GET /deployments/abc/api/v1/enclaves/meridian"] = () =>
            Json("""{"slug":"meridian","kind":"slice","description":"","version":"sha256:cc","spec":{"apiVersion":"grayspace/v1","kind":"Slice","slug":"meridian","prefix":"mer"}}""");
        grayspace.Routes["GET /deployments/abc/api/v1/enclaves/base"] = () => Json("""{"slug":"base","kind":"base","description":"","spec":null}""");
        using var app = With(factory, grayspace);
        var (client, id) = await Ready(app);

        var reused = await Body(await client.PostAsJsonAsync($"/api/scenarios/{id}/enclave/reuse", new { slug = "meridian" }));

        Assert.Equal(("meridian", "mer", "sha256:cc"), ((string)reused["enclave"]!["spec"]!["slug"]!, (string)reused["enclave"]!["spec"]!["prefix"]!, (string)reused["enclave"]!["version"]!));
        Assert.Equal("ENCLAVE_HAS_NO_SPEC", await Code(await client.PostAsJsonAsync($"/api/scenarios/{id}/enclave/reuse", new { slug = "base" })));
        Assert.Equal("GRAYSPACE_REFUSED", await Code(await client.PostAsJsonAsync($"/api/scenarios/{id}/enclave/reuse", new { slug = "nope" })));
    }
}
