// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using MissionControl.Api.Infrastructure;
using static MissionControl.Api.Tests.TestApi;

namespace MissionControl.Api.Tests;

/// <summary>Executions: their GraySpace networks, their records in Chronicle, their clocks and their timelines.</summary>
public partial class ExecutionTests
{
    private const string Server = "http://gs.test:8000";
    private const string Token = "t0k-secret";

    /// <summary>
    /// Stands in for a GraySpace server: the connected deployment <c>abc</c>, and the deployments runs make, each with a
    /// worker (which can be starting), jobs the test finishes, a core and instances.
    /// </summary>
    private sealed partial class FakeServer : HttpMessageHandler
    {
        public sealed class Deployment
        {
            public string Name { get; set; } = "";
            public string Description = "";
            public string Core = "not_deployed";
            public List<string> Instances = [];
            public bool Starting;
            public string? Enclave;
            public JsonObject? Draft;
        }

        public sealed record Job(string Id, string Kind, string Deployment)
        {
            public string State { get; set; } = "queued";
            public string? Error { get; set; }
        }

        public Dictionary<string, Deployment> Deployments { get; } = [];
        public Dictionary<string, Job> Jobs { get; } = [];

        /// <summary>IDs GraySpace already has for something else.</summary>
        public HashSet<string> Taken { get; } = [];

        /// <summary>How many more creates find their ID taken.</summary>
        public int TakeNext { get; set; }

        /// <summary>The connected deployment's core, as GET /base answers it.</summary>
        public string DesignCore { get; set; } = """{"status":"healthy","version":{"name":"grayspace/2026.11","scope":"full"}}""";

        public List<(string Route, string? Body)> Calls { get; } = [];

        /// <summary>Called with each request's route before it is answered: what happens while GraySpace is asked.</summary>
        public Action<string>? OnCall { get; set; }

        private int jobs;

        /// <summary>What GraySpace's check of an enclave answers: nothing wrong, unless a test says otherwise.</summary>
        public string Validation { get; set; } = """{"valid":true,"findings":[]}""";
        public HttpStatusCode ValidationStatus { get; set; } = HttpStatusCode.OK;

        public JsonObject BodyOf(string route) => JsonNode.Parse(Calls.Last(c => c.Route == route).Body!)!.AsObject();

        /// <summary>Ends a job, and does what it did to its deployment.</summary>
        public void Finish(string jobId, string state = "succeeded", string? error = null)
        {
            var job = Jobs[jobId];
            job.State = state;
            job.Error = error;
            if (state != "succeeded")
                return;
            var d = Deployments[job.Deployment];
            if (job.Kind == "rollout")
            {
                d.Core = "healthy";
                d.Instances = [(string)d.Draft!["enclaves"]![0]!["prefix"]!];
            }
            else if (job.Kind == "destroy_base")
            {
                d.Core = "not_deployed";
                d.Instances = [];
            }
        }

        public string LastJob(string kind) => Jobs.Values.Last(j => j.Kind == kind).Id;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.PathAndQuery;
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            var route = $"{request.Method.Method} {path}";
            Calls.Add((route, body));
            OnCall?.Invoke(route);
            return Answer(request.Method.Method, path, body);
        }

        private HttpResponseMessage Answer(string method, string path, string? body)
        {
            if (CoreRoute().Match(path) is { Success: true } named)
            {
                if (named.Groups[1].Value != CoreRoutes)
                    return Json("""{"detail":"Not Found"}""", HttpStatusCode.NotFound);
                path = CoreRoute().Replace(path, "/api/v1/base", 1);   // answered below by the routes' old name
            }
            switch (method, path)
            {
                case ("GET", "/api/v1/deployments"):
                    return Json("[]");
                case ("GET", "/api/v1/deployments/abc"):
                    return Json("""{"id":"abc","default":true}""");
                case ("GET", "/deployments/abc/api/v1/base"):
                    return Json(DesignCore);
                case ("GET", "/deployments/abc/api/v1/base/versions"):
                    return Json("""[{"name":"grayspace/2026.11","deployed":false},{"name":"grayspace/2026.10","deployed":false}]""");
                case ("POST", "/api/v1/deployments"):
                {
                    var asked = JsonNode.Parse(body!)!;
                    var id = (string)asked["id"]!;
                    if (TakeNext > 0 && TakeNext-- > 0)
                        Taken.Add(id);
                    if (Taken.Contains(id) || Deployments.ContainsKey(id))
                        return Json($$"""{"detail":"Deployment '{{id}}' exists"}""", HttpStatusCode.Conflict);
                    Deployments[id] = new Deployment { Name = (string?)asked["name"] ?? "", Description = (string?)asked["description"] ?? "", Starting = StartSlowly };
                    return Json($$"""{"id":"{{id}}"}""", HttpStatusCode.Created);
                }
            }
            if (ServerDeployment().Match(path) is { Success: true } top)
            {
                var id = top.Groups[1].Value;
                if (Taken.Contains(id))
                    return Json($$"""{"id":"{{id}}","description":"someone else's"}""");
                if (!Deployments.TryGetValue(id, out var d))
                    return Json($$"""{"detail":"No deployment '{{id}}'"}""", HttpStatusCode.NotFound);
                if (method == "GET" && WorkerUnknown)
                    return Json("""{"detail":"boom"}""", HttpStatusCode.InternalServerError);
                if (method == "GET")
                    return Json(new JsonObject { ["id"] = id, ["description"] = d.Description }.ToJsonString());
                if (method == "PATCH")
                {
                    d.Description = (string?)JsonNode.Parse(body!)!["description"] ?? d.Description;
                    return Json(new JsonObject { ["id"] = id, ["description"] = d.Description }.ToJsonString());
                }
                if (d.Core != "not_deployed" || d.Instances.Count > 0)
                    return Json($$"""{"detail":"Deployment '{{id}}' has a core ({{d.Core}}); destroy it first"}""", HttpStatusCode.Conflict);
                Deployments.Remove(id);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            if (InDeployment().Match(path) is { Success: true } inside && inside.Groups[1].Value != "abc")
            {
                var id = inside.Groups[1].Value;
                var rest = inside.Groups[2].Value;
                if (!Deployments.TryGetValue(id, out var d))
                    return Json($$"""{"detail":"No deployment '{{id}}'"}""", HttpStatusCode.NotFound);
                if (d.Starting)
                    return Json($$"""{"detail":"Deployment '{{id}}' isn't running (starting)"}""", HttpStatusCode.ServiceUnavailable);
                return InRun(id, d, method, rest, body);
            }
            if (method == "POST" && path.StartsWith("/deployments/abc/api/v1/enclaves/") && path.Split('?')[0].EndsWith("/validate"))
                return Json(Validation, ValidationStatus);
            if (method == "PUT" && path.StartsWith("/deployments/abc/api/v1/enclaves/"))
                return Json("""{"version":"sha256:aa","created":true,"findings":[]}""");
            return Json("""{"detail":"Not Found"}""", HttpStatusCode.NotFound);
        }

        /// <summary>
        /// Where the core's routes are: <c>base</c>, as before contract 1.26, or <c>core</c> alone, as after 2.0 drops the
        /// alias. The other name answers 404.
        /// </summary>
        public string CoreRoutes { get; set; } = "base";

        /// <summary>The hosts a live instance's manifest lists, as JSON.</summary>
        public string Hosts { get; set; } = """[{"hostname":"ws-1"}]""";

        /// <summary>The server can't say how a deployment's worker is: asking after one made here answers 500.</summary>
        public bool WorkerUnknown { get; set; }

        /// <summary>New deployments' workers answer 503 until the test says they've started.</summary>
        public bool StartSlowly { get; set; }

        private HttpResponseMessage InRun(string id, Deployment d, string method, string rest, string? body)
        {
            switch (method, rest)
            {
                case ("GET", "jobs?kind=rollout&limit=1"):
                    return Json(new JsonArray(Jobs.Values.Where(j => j.Deployment == id && j.Kind == "rollout").Reverse().Take(1)
                        .Select(j => (JsonNode)View(j)).ToArray()).ToJsonString());
                case ("PUT", "draft"):
                    d.Draft = JsonNode.Parse(body!)!.AsObject();
                    return Json(body!);
                case ("POST", "deploy"):
                    return Json(new JsonObject { ["job"] = View(New("rollout", id)) }.ToJsonString(), HttpStatusCode.Accepted);
                case ("GET", "base"):
                    return Json($$"""{"status":"{{d.Core}}"}""");
                case ("GET", "base/versions"):
                    return Json("""[{"name":"grayspace/2026.11","deployed":false}]""");
                case ("GET", "instances"):
                    return Json(new JsonArray(d.Instances.Select(i => (JsonNode)new JsonObject { ["id"] = i }).ToArray()).ToJsonString());
                case ("DELETE", "base?destroy_instances=true"):
                {
                    if (Jobs.Values.Any(j => j.Deployment == id && j.State is "queued" or "running"))
                        return Json("""{"detail":"Another job is active"}""", HttpStatusCode.Conflict);
                    var all = d.Instances.Select(_ => New("destroy_instance", id)).Append(New("destroy_base", id));
                    return Json(new JsonArray(all.Select(j => (JsonNode)View(j)).ToArray()).ToJsonString(), HttpStatusCode.Accepted);
                }
            }
            if (method == "POST" && rest.StartsWith("enclaves/") && rest.Split('?')[0].EndsWith("/validate"))
                return Json(Validation, ValidationStatus);
            if (method == "PUT" && rest.StartsWith("enclaves/"))
            {
                d.Enclave = rest["enclaves/".Length..];
                return Json("""{"version":"sha256:aa","created":true,"findings":[]}""");
            }
            if (method == "GET" && rest.StartsWith("instances/") && d.Instances.Contains(rest["instances/".Length..]))
                return Json($$"""{"id":"{{rest["instances/".Length..]}}","hosts":{{Hosts}}}""");
            if (JobRoute().Match(rest) is { Success: true } j && Jobs.TryGetValue(j.Groups[1].Value, out var job) && job.Deployment == id)
            {
                switch (method, j.Groups[2].Value)
                {
                    case ("GET", ""):
                        return Json(View(job).ToJsonString());
                    case ("GET", "/log?follow=false"):
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"log of {job.Id}") };
                    case ("POST", "/cancel") when job.State is "queued" or "running":
                        job.State = "cancelled";
                        return Json(View(job).ToJsonString());
                    case ("POST", "/cancel"):
                        return Json("""{"detail":"The job has ended"}""", HttpStatusCode.Conflict);
                    case ("POST", "/retry"):
                        return Json(new JsonObject { ["job"] = View(New(job.Kind, id)) }.ToJsonString(), HttpStatusCode.Accepted);
                }
            }
            return Json("""{"detail":"Not Found"}""", HttpStatusCode.NotFound);
        }

        private Job New(string kind, string deployment)
        {
            var job = new Job($"job-{++jobs}", kind, deployment);
            Jobs[job.Id] = job;
            return job;
        }

        private static JsonObject View(Job j) =>
            new() { ["id"] = j.Id, ["kind"] = j.Kind, ["state"] = j.State, ["stage"] = j.State == "failed" ? "apply" : null, ["error"] = j.Error };

        [GeneratedRegex(@"^/api/v1/deployments/([a-z0-9]+)$")]
        private static partial Regex ServerDeployment();

        [GeneratedRegex(@"^/deployments/([a-z0-9]+)/api/v1/(.*)$")]
        private static partial Regex InDeployment();

        [GeneratedRegex(@"/api/v1/(core|base)(?=$|[/?])")]
        private static partial Regex CoreRoute();

        [GeneratedRegex(@"^jobs/([^/?]+)(.*)$")]
        private static partial Regex JobRoute();
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static WebApplicationFactory<Program> With(ApiFactory factory, FakeServer grayspace, Action<IWebHostBuilder>? more = null, FakeChronicle? chronicle = null) =>
        factory.WithWebHostBuilder(b =>
        {
            more?.Invoke(b);
            b.ConfigureTestServices(s =>
            {
                s.AddHttpClient("grayspace").ConfigurePrimaryHttpMessageHandler(() => grayspace);
                s.AddHttpClient("chronicle").ConfigurePrimaryHttpMessageHandler(() => chronicle ?? new FakeChronicle());
            });
        });

    /// <summary>GraySpace connected at deployment abc, and a scenario whose enclave is harbor-blackout, prefix harborbl.</summary>
    private static async Task<(HttpClient Client, int Scenario)> Ready(WebApplicationFactory<Program> app, string user = "dev", string scenarioTypeId = SmallUnitType,
        string name = "Harbor Blackout")
    {
        var client = ApiFactory.SignedIn(app, user);
        (await client.PutAsJsonAsync("/api/grayspace", new { url = $"{Server}/deployments/abc", token = Token })).EnsureSuccessStatusCode();
        var id = await CreateScenario(client, name, scenarioTypeId);
        return (client, id);
    }

    private static async Task Step(WebApplicationFactory<Program> app)
    {
        using var scope = app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<RunSteps>().AdvanceAll(CancellationToken.None);
    }

    /// <summary>Makes an execution of a scenario with a network: 202, as its network is built.</summary>
    private static async Task<JsonObject> Start(HttpClient client, int scenario, object? body = null)
    {
        var response = await PostExecution(client, scenario, body ?? new { });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return await Body(response);
    }

    private static async Task<JsonObject> Run(HttpClient client, int scenario, int run) =>
        (await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{scenario}/executions/{run}"))!;

    /// <summary>The state of the execution's network.</summary>
    private static async Task<string> StateOf(HttpClient client, int scenario, int run) =>
        (string)(await Run(client, scenario, run))["execution"]!["network"]!["state"]!;

    [Fact]
    public async Task Each_run_gets_a_deployment_of_its_own_and_teardown_removes_it()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeServer();
        using var app = With(factory, grayspace);
        var (client, id) = await Ready(app);

        var first = await Start(client, id);
        var second = await Start(client, id, new { name = "Night shift" });
        Assert.Equal(("Harbor Blackout execution 1", "Night shift"), ((string)first["name"]!, (string)second["name"]!));
        Assert.Equal("creating", (string)first["network"]!["state"]!);
        await Step(app);

        var deployments = grayspace.Deployments.Keys.ToList();
        Assert.Equal(2, deployments.Count);
        Assert.All(deployments, d => Assert.Matches("^r[a-z0-9]{3}$", d));
        var runs = (await client.GetFromJsonAsync<JsonArray>($"/api/scenarios/{id}/executions"))!;
        Assert.Equal([(int)second["id"]!, (int)first["id"]!], runs.Select(r => (int)r!["id"]!));
        var mine = (string)runs[1]!["network"]!["deployment"]!;
        Assert.Equal($"{Server}/deployments/{mine}", (string)runs[1]!["network"]!["url"]!);
        Assert.Equal($"Mission Control execution {(int)first["id"]!}", grayspace.Deployments[mine].Description);
        // GraySpace names each by scenario and execution, so it can be told from other scenarios' there.
        Assert.Equal("Harbor Blackout execution 1", grayspace.Deployments[mine].Name);
        Assert.Equal("Harbor Blackout - Night shift", grayspace.Deployments[(string)runs[0]!["network"]!["deployment"]!].Name);
        var cut = RunSteps.DeploymentName("A long scenario name that would crowd the execution out", new string('x', 40));
        Assert.Equal(("A long scenario name that would crow… - " + new string('x', 40), 80), (cut, cut.Length));

        // The enclave went into the run's deployment, and its draft is the connected deployment's core and one instance.
        Assert.Equal("harbor-blackout", grayspace.Deployments[mine].Enclave);
        var draft = grayspace.Deployments[mine].Draft!;
        Assert.Equal(("grayspace/2026.11", "full"), ((string)draft["base"]!["version"]!, (string)draft["base"]!["scope"]!));
        Assert.Equal(("harbor-blackout", "harborbl", "sha256:aa"),
            ((string)draft["enclaves"]![0]!["slug"]!, (string)draft["enclaves"]![0]!["prefix"]!, (string)draft["enclaves"]![0]!["version"]!));
        Assert.Equal("deploying", await StateOf(client, id, (int)first["id"]!));

        var rollout = (string)runs[1]!["network"]!["jobId"]!;
        grayspace.Finish(rollout);
        await Step(app);
        var live = await Run(client, id, (int)first["id"]!);
        Assert.Equal("live", (string)live["execution"]!["network"]!["state"]!);
        Assert.Equal("harborbl", (string)live["instance"]!["id"]!);
        Assert.Equal($"log of {rollout}", (string)live["log"]!);
        Assert.Equal("deploying", await StateOf(client, id, (int)second["id"]!));   // the other run is its own

        var teardown = await client.DeleteAsync($"/api/scenarios/{id}/executions/{(int)first["id"]!}");
        Assert.Equal(HttpStatusCode.Accepted, teardown.StatusCode);
        Assert.Equal("dev", (string)(await Body(teardown))["network"]!["teardownBy"]!);
        await Step(app);
        Assert.Equal("tearingDown", await StateOf(client, id, (int)first["id"]!));
        Assert.Contains(grayspace.Calls, c => c.Route == $"DELETE /deployments/{mine}/api/v1/base?destroy_instances=true");
        grayspace.Finish(grayspace.Jobs.Values.Last(j => j.Kind == "destroy_base" && j.Deployment == mine).Id);
        await Step(app);

        var removed = await Run(client, id, (int)first["id"]!);
        Assert.Equal("removed", (string)removed["execution"]!["network"]!["state"]!);
        Assert.NotNull(removed["execution"]!["network"]!["removed"]);
        Assert.DoesNotContain(mine, grayspace.Deployments.Keys);
        Assert.Single(grayspace.Deployments);
        // The connected deployment is where the enclave is built; nothing is deployed there.
        Assert.DoesNotContain(grayspace.Calls, c => c.Route.StartsWith("PUT /deployments/abc/api/v1/draft") || c.Route.StartsWith("POST /deployments/abc/api/v1/deploy")
            || c.Route.StartsWith("POST /deployments/abc/api/v1/instances") || c.Route.StartsWith("DELETE /deployments/abc"));
    }

    [Fact]
    public async Task A_GraySpace_with_only_core_routes_starts_and_tears_down_a_run_without_asking_for_the_base()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeServer { CoreRoutes = "core" };
        using var app = With(factory, grayspace);
        var (client, id) = await Ready(app);

        var run = (int)(await Start(client, id))["id"]!;
        await Step(app);
        var mine = grayspace.Deployments.Keys.Single();
        var draft = grayspace.Deployments[mine].Draft!;
        Assert.Equal(("grayspace/2026.11", "full"), ((string)draft["core"]!["version"]!, (string)draft["core"]!["scope"]!));
        Assert.True(JsonNode.DeepEquals(draft["core"], draft["base"]));   // the deprecated name, the same, for a GraySpace before 1.26

        grayspace.Finish(grayspace.LastJob("rollout"));
        await Step(app);
        Assert.Equal("live", await StateOf(client, id, run));
        Assert.Equal(HttpStatusCode.Accepted, (await client.DeleteAsync($"/api/scenarios/{id}/executions/{run}")).StatusCode);
        await Step(app);
        Assert.Contains(grayspace.Calls, c => c.Route == $"DELETE /deployments/{mine}/api/v1/core?destroy_instances=true");
        grayspace.Finish(grayspace.LastJob("destroy_base"));
        await Step(app);

        Assert.Equal("removed", await StateOf(client, id, run));
        Assert.DoesNotContain(mine, grayspace.Deployments.Keys);
        Assert.DoesNotContain(grayspace.Calls, c => c.Route.Contains("/api/v1/base"));
    }

    [Theory]
    [InlineData("base")]
    [InlineData("core")]
    public async Task Tearing_down_a_run_whose_deployment_is_gone_removes_it_without_destroying_anything(string coreRoutes)
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeServer { CoreRoutes = coreRoutes };
        using var app = With(factory, grayspace);
        var (client, id) = await Ready(app);
        var run = (int)(await Start(client, id))["id"]!;
        await Step(app);
        grayspace.Finish(grayspace.LastJob("rollout"));
        await Step(app);
        Assert.Equal("live", await StateOf(client, id, run));

        var mine = grayspace.Deployments.Keys.Single();
        grayspace.Deployments.Remove(mine);   // removed at GraySpace, behind the builder's back
        Assert.Equal(HttpStatusCode.Accepted, (await client.DeleteAsync($"/api/scenarios/{id}/executions/{run}")).StatusCode);
        await Step(app);
        await Step(app);

        Assert.Equal("removed", await StateOf(client, id, run));
        Assert.DoesNotContain(grayspace.Calls, c => c.Route.StartsWith($"DELETE /deployments/{mine}/"));
    }

    [Fact]
    public async Task A_run_waits_for_its_deployments_worker_and_takes_another_ID_when_one_is_taken()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeServer { StartSlowly = true };
        using var app = With(factory, grayspace);
        var (client, id) = await Ready(app);
        grayspace.TakeNext = RunSteps.IdAttempts;

        var run = (int)(await Start(client, id))["id"]!;
        await Step(app);
        var taken = (await Run(client, id, run))["execution"]!["network"]!;
        Assert.Equal("creating", (string)taken["state"]!);
        Assert.Contains($"{RunSteps.IdAttempts} deployment IDs taken", (string)taken["problem"]!);
        Assert.Empty(grayspace.Deployments);

        grayspace.TakeNext = 2;
        await Step(app);
        var made = Assert.Single(grayspace.Deployments.Keys);
        Assert.DoesNotContain(made, grayspace.Taken);
        Assert.Equal(RunSteps.IdAttempts + 3, grayspace.Calls.Count(c => c.Route == "POST /api/v1/deployments"));

        await Step(app);
        var waiting = (await Run(client, id, run))["execution"]!["network"]!;
        Assert.Equal("preparing", (string)waiting["state"]!);
        Assert.Contains("isn't running (starting)", (string)waiting["problem"]!);
        Assert.False((bool)waiting["halted"]!);

        grayspace.Deployments[made].Starting = false;
        await Step(app);
        var deploying = (await Run(client, id, run))["execution"]!["network"]!;
        Assert.Equal("deploying", (string)deploying["state"]!);
        Assert.Null(deploying["problem"]);
    }

    [Fact]
    public async Task A_create_or_rollout_whose_answer_was_lost_is_picked_up_not_made_again()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeServer();
        using var app = With(factory, grayspace);
        var (client, id) = await Ready(app);
        var run = (int)(await Start(client, id))["id"]!;
        await Step(app);
        var deployment = grayspace.Deployments.Keys.Single();
        var rollout = grayspace.LastJob("rollout");

        // As if the steps had stopped before recording either: back to Creating.
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BuilderDb>();
            var row = (await db.Runs.FindAsync(run))!;
            row.State = Domain.RunState.Creating;
            row.JobId = null;
            await db.SaveChangesAsync();
        }
        await Step(app);

        Assert.Single(grayspace.Deployments);
        Assert.Single(grayspace.Jobs.Values, j => j.Kind == "rollout");
        var after = (await Run(client, id, run))["execution"]!["network"]!;
        Assert.Equal(("deploying", deployment, rollout), ((string)after["state"]!, (string)after["deployment"]!, (string)after["jobId"]!));
    }

    [Fact]
    public async Task A_failed_rollout_halts_the_run_until_it_is_retried_or_torn_down()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeServer();
        using var app = With(factory, grayspace);
        var (client, id) = await Ready(app);
        var run = (int)(await Start(client, id))["id"]!;
        Assert.Equal("NOT_HALTED", await Code(await client.PostAsync($"/api/scenarios/{id}/executions/{run}/retry", null)));
        await Step(app);
        grayspace.Finish(grayspace.LastJob("rollout"), "failed", "terraform apply failed");
        await Step(app);

        var halted = (await Run(client, id, run))["execution"]!["network"]!;
        Assert.True((bool)halted["halted"]!);
        Assert.Equal("The rollout failed at apply: terraform apply failed", (string)halted["problem"]!);
        await Step(app);   // halted: nothing happens
        Assert.Single(grayspace.Jobs.Values, j => j.Kind == "rollout");

        var retried = (await Body(await client.PostAsync($"/api/scenarios/{id}/executions/{run}/retry", null)))["network"]!;
        Assert.False((bool)retried["halted"]!);
        Assert.Equal(grayspace.LastJob("rollout"), (string)retried["jobId"]!);
        grayspace.Finish(grayspace.LastJob("rollout"), "failed", "again");
        await Step(app);

        // Torn down from halted: the core it half-built is destroyed, then the deployment goes.
        grayspace.Deployments.Values.Single().Core = "degraded";
        (await client.DeleteAsync($"/api/scenarios/{id}/executions/{run}")).EnsureSuccessStatusCode();
        await Step(app);
        grayspace.Finish(grayspace.LastJob("destroy_base"));
        await Step(app);
        Assert.Equal("removed", await StateOf(client, id, run));
        Assert.Empty(grayspace.Deployments);
    }

    [Fact]
    public async Task Teardown_during_the_rollout_cancels_it_and_a_failed_destroy_halts_until_asked_again()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeServer();
        using var app = With(factory, grayspace);
        var (client, id) = await Ready(app);
        var run = (int)(await Start(client, id))["id"]!;
        await Step(app);
        var rollout = grayspace.LastJob("rollout");
        grayspace.Deployments.Values.Single().Core = "degraded";

        (await client.DeleteAsync($"/api/scenarios/{id}/executions/{run}")).EnsureSuccessStatusCode();
        await Step(app);
        Assert.Equal("cancelled", grayspace.Jobs[rollout].State);
        grayspace.Finish(grayspace.LastJob("destroy_base"), "failed", "Proxmox said no");
        await Step(app);
        var halted = (await Run(client, id, run))["execution"]!["network"]!;
        Assert.Equal(("tearingDown", true), ((string)halted["state"]!, (bool)halted["halted"]!));
        Assert.Equal("Destroying the core failed at apply: Proxmox said no", (string)halted["problem"]!);

        (await client.DeleteAsync($"/api/scenarios/{id}/executions/{run}")).EnsureSuccessStatusCode();
        await Step(app);
        Assert.Equal(2, grayspace.Jobs.Values.Count(j => j.Kind == "destroy_base"));
        grayspace.Finish(grayspace.LastJob("destroy_base"));
        await Step(app);
        Assert.Equal("removed", await StateOf(client, id, run));
    }

    [Fact]
    public async Task A_run_torn_down_before_its_deployment_is_made_just_ends()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeServer();
        using var app = With(factory, grayspace);
        var (client, id) = await Ready(app);
        var run = (int)(await Start(client, id))["id"]!;

        (await client.DeleteAsync($"/api/scenarios/{id}/executions/{run}")).EnsureSuccessStatusCode();
        await Step(app);

        Assert.Equal("removed", await StateOf(client, id, run));
        Assert.DoesNotContain(grayspace.Calls, c => c.Route == "POST /api/v1/deployments");
    }

    [Fact]
    public async Task The_run_takes_the_core_asked_for_or_the_first_shipped_one_when_none_is_deployed()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeServer { DesignCore = """{"status":"not_deployed","version":null}""" };
        using var app = With(factory, grayspace);
        var (client, id) = await Ready(app);

        var shipped = await Start(client, id);
        var asked = await Start(client, id, new { coreVersion = "grayspace/2026.10", coreScope = "full" });
        var wrong = await PostExecution(client, id, new { coreScope = "huge" });

        Assert.Equal(("grayspace/2026.11", "tier1"), ((string)shipped["network"]!["coreVersion"]!, (string)shipped["network"]!["coreScope"]!));
        Assert.Equal(("grayspace/2026.10", "full"), ((string)asked["network"]!["coreVersion"]!, (string)asked["network"]!["coreScope"]!));
        Assert.Equal("SCOPE_INVALID", await Code(wrong));
    }

    [Fact]
    public async Task An_execution_whose_network_GraySpace_cant_build_or_wont_check_is_refused_and_nothing_is_made()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeServer
        {
            Validation = """{"valid":false,"findings":[{"code":"NO_STATIC_ADDRESSES","severity":"error","path":"sites[0].attach","message":"The routers matching have at most 0 free static addresses; 1 needed"}]}"""
        };
        using var app = With(factory, grayspace);
        var (client, id) = await Ready(app);

        var refused = await PostExecution(client, id, new { });
        grayspace.ValidationStatus = HttpStatusCode.InternalServerError;
        var unchecked_ = await PostExecution(client, id, new { });

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "ENCLAVE_INVALID"), (refused.StatusCode, await Code(refused)));
        Assert.Contains("0 free static addresses", await refused.Content.ReadAsStringAsync());
        Assert.Equal((HttpStatusCode.BadGateway, "ENCLAVE_UNCHECKED"), (unchecked_.StatusCode, await Code(unchecked_)));
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>($"/api/scenarios/{id}/executions"))!);
        Assert.DoesNotContain(grayspace.Calls, c => c.Route == "POST /api/v1/deployments");
    }

    [Fact]
    public async Task GraySpace_cant_be_disconnected_or_moved_to_another_server_while_runs_are_on_it()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeServer();
        using var app = With(factory, grayspace);
        var (client, id) = await Ready(app);
        var run = (int)(await Start(client, id))["id"]!;
        await Step(app);

        var disconnect = await client.DeleteAsync("/api/grayspace");
        var move = await client.PutAsJsonAsync("/api/grayspace", new { url = "http://other.test/deployments/abc", token = Token });

        var refused = await Body(disconnect);
        Assert.Equal(("RUNS_ON_GRAYSPACE", "RUNS_ON_GRAYSPACE"), ((string)refused["code"]!, await Code(move)));
        Assert.Contains(grayspace.Deployments.Keys.Single(), (string)refused["message"]!);
        (await client.DeleteAsync($"/api/scenarios/{id}/executions/{run}")).EnsureSuccessStatusCode();
        await Step(app);   // the rollout is cancelled before it built anything, so there is nothing to destroy
        Assert.Equal("removed", await StateOf(client, id, run));
        Assert.DoesNotContain(grayspace.Jobs.Values, j => j.Kind == "destroy_base");
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/grayspace")).StatusCode);
    }

    [Fact]
    public async Task Only_a_deployer_makes_or_tears_down_an_execution_and_the_agent_never_does()
    {
        using var factory = new ApiFactory { Local = true };
        var grayspace = new FakeServer();
        using var app = With(factory, grayspace);
        var (owner, id) = await Ready(app);
        var run = (int)(await Start(owner, id))["id"]!;
        (await owner.PutAsJsonAsync($"/api/scenarios/{id}/members/lee", new { role = "Participant" })).EnsureSuccessStatusCode();
        var lee = ApiFactory.SignedIn(app, "lee");
        var agent = ApiFactory.SignedIn(app, "dev", agent: true);

        Assert.Equal(HttpStatusCode.OK, (await lee.GetAsync($"/api/scenarios/{id}/executions")).StatusCode);
        Assert.Equal("NOT_A_DEPLOYER", await Code(await PostExecution(lee, id, new { })));
        Assert.Equal("NOT_A_DEPLOYER", await Code(await lee.DeleteAsync($"/api/scenarios/{id}/executions/{run}")));
        Assert.Equal("AGENT_CANNOT_EXECUTE", await Code(await PostExecution(agent, id, new { })));
        Assert.Equal("EXECUTION_UNKNOWN", await Code(await owner.GetAsync($"/api/scenarios/{id}/executions/{run + 1}")));
    }

    [Fact]
    public async Task An_older_file_gets_the_runs_table()
    {
        var database = Path.Combine(Path.GetTempPath(), $"sb-runs-{Guid.NewGuid():N}.db");
        void On(IWebHostBuilder b) => b.UseSetting("ConnectionStrings:Builder", $"Data Source={database};Pooling=false");
        var chronicle = new FakeChronicle();
        using (var factory = new ApiFactory())
        using (var first = With(factory, new FakeServer(), On, chronicle))
            await Ready(first);
        using (var db = new SqliteConnection($"Data Source={database};Pooling=false"))
        {
            db.Open();
            using var drop = db.CreateCommand();
            drop.CommandText = "DROP TABLE runs";
            drop.ExecuteNonQuery();
        }
        using (var factory = new ApiFactory())
        using (var second = With(factory, new FakeServer(), On, chronicle))
        {
            var client = ApiFactory.SignedIn(second);
            var run = await Start(client, 1);
            await Step(second);
            Assert.Equal("deploying", await StateOf(client, 1, (int)run["id"]!));
        }
        File.Delete(database);
    }

    /// <summary>GraySpace connected as a server, as it is outside the tests: no deployment is named, and none is shared.</summary>
    private static async Task<(HttpClient Client, int Scenario)> ReadyAtServer(WebApplicationFactory<Program> app)
    {
        var client = ApiFactory.SignedIn(app, "dev");
        (await client.PutAsJsonAsync("/api/grayspace", new { url = Server, token = Token })).EnsureSuccessStatusCode();
        return (client, await CreateScenario(client, "Harbor Blackout", SmallUnitType));
    }

    private static async Task<string> Review(HttpClient client, int scenario) =>
        (string)(await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{scenario}/enclave/review"))!["state"]!;

    private static Task<HttpResponseMessage> SetReview(HttpClient client, int scenario, bool deployed) =>
        client.PutAsJsonAsync($"/api/scenarios/{scenario}/enclave/review", new { deployed });

    private static async Task StepReviews(WebApplicationFactory<Program> app)
    {
        using var scope = app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ScenarioReview>().AdvanceAll(CancellationToken.None);
    }

    [Fact]
    public async Task An_execution_checks_and_builds_its_network_in_its_own_deployment_and_the_scenario_gets_none()
    {
        using var factory = new ApiFactory { SharedDeployment = false };
        var grayspace = new FakeServer();
        using var app = With(factory, grayspace);
        var (client, id) = await ReadyAtServer(app);

        var run = await Start(client, id);
        var made = Assert.Single(grayspace.Deployments);

        Assert.Matches("^r[a-z0-9]{3}$", made.Key);
        Assert.Equal("off", await Review(client, id));
        Assert.Equal("preparing", (string)run["network"]!["state"]!);
        Assert.Equal(made.Key, (string)run["network"]!["deployment"]!);
        // Checked and stored there, and marked as the execution's once the execution has its number.
        Assert.Contains(grayspace.Calls, c => c.Route.StartsWith($"POST /deployments/{made.Key}/api/v1/enclaves/") && c.Route.Contains("/validate"));
        Assert.Equal($"Mission Control execution {(int)run["id"]!}", made.Value.Description);
        Assert.Equal("Harbor Blackout execution 1", made.Value.Name);
        Assert.DoesNotContain(grayspace.Calls, c => c.Route.Contains("/deployments/s"));

        await Step(app);
        Assert.Equal("deploying", await StateOf(client, id, (int)run["id"]!));
        Assert.Single(grayspace.Deployments);   // the one made for it, not another

        // A network GraySpace can't build is no execution, and leaves nothing on GraySpace.
        grayspace.Validation = """{"valid":false,"findings":[{"severity":"error","code":"X","path":"hosts[0]","message":"no such thing"}]}""";
        var refused = await PostExecution(client, id, new { });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Single(grayspace.Deployments);
        Assert.Single((await client.GetFromJsonAsync<JsonArray>($"/api/scenarios/{id}/executions"))!);
    }

    [Fact]
    public async Task A_deployment_made_for_an_execution_that_then_cant_be_waited_for_is_removed()
    {
        using var factory = new ApiFactory { SharedDeployment = false };
        var grayspace = new FakeServer();
        using var app = With(factory, grayspace);
        var (client, id) = await ReadyAtServer(app);
        grayspace.WorkerUnknown = true;

        var refused = await PostExecution(client, id, new { });

        Assert.Equal(HttpStatusCode.BadGateway, refused.StatusCode);
        Assert.Contains(grayspace.Calls, c => c.Route == "POST /api/v1/deployments");
        Assert.Empty(grayspace.Deployments);
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>($"/api/scenarios/{id}/executions"))!);
    }

    [Fact]
    public async Task Unticking_review_or_archiving_destroys_what_was_deployed_there_and_removes_the_deployment()
    {
        using var factory = new ApiFactory { SharedDeployment = false };
        var grayspace = new FakeServer();
        using var app = With(factory, grayspace);
        var (client, id) = await ReadyAtServer(app);

        (await SetReview(client, id, true)).EnsureSuccessStatusCode();
        var made = Assert.Single(grayspace.Deployments);
        Assert.Matches("^s[a-z0-9]{3}$", made.Key);
        made.Value.Core = "healthy";
        made.Value.Instances = ["harborbl"];

        var unticked = await Body(await SetReview(client, id, false));
        var asked = await client.GetAsync($"/api/grayspace/offers?scenario={id}");
        var again = await SetReview(client, id, true);
        await StepReviews(app);   // still destroying: nothing more to do

        Assert.Equal("removing", (string)unticked["state"]!);
        Assert.Equal(HttpStatusCode.Conflict, asked.StatusCode);   // nothing more goes to it
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("removing", await Review(client, id));
        Assert.Single(grayspace.Jobs.Values, j => j.Kind == "destroy_base");

        grayspace.Finish(grayspace.LastJob("destroy_base"));
        foreach (var job in grayspace.Jobs.Values)
            job.State = "succeeded";
        await StepReviews(app);

        Assert.Empty(grayspace.Deployments);
        Assert.Equal("off", await Review(client, id));

        // Archiving a scenario unticks it.
        (await SetReview(client, id, true)).EnsureSuccessStatusCode();
        Assert.Single(grayspace.Deployments);
        (await client.PutAsJsonAsync($"/api/scenarios/{id}/archive", new { archived = true })).EnsureSuccessStatusCode();
        await StepReviews(app);

        Assert.Empty(grayspace.Deployments);
        Assert.Equal("off", await Review(client, id));
    }
}
