// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Tests;

/// <summary>
/// Deploy everything against a GraySpace that misbehaves: refuses, is busy, is slow, drops the line, answers with
/// something else, or does what it was asked and never says so. Each test holds a business outcome: nothing GraySpace
/// can't build leaves Mission Control; started is said only when GraySpace named a rollout; nothing is asked for twice
/// that would be done twice; an outcome nobody can know is said to be unknown, and the next press settles it; the
/// author's enclave is kept; and the call log says what happened. The GraySpace here is a fake that keeps state, as
/// the real one does: a deploy starts a rollout, a second is refused while it runs.
/// </summary>
public class GraySpaceFailureTests
{
    private const string At = "/deployments/abc/api/v1";
    private const string Capabilities = """
        {"images":[{"name":"grayspace-ubuntu-lxc","type":"lxc","os_family":"ubuntu"},{"name":"grayspace-ubuntu-vm","type":"vm","os_family":"ubuntu"},
        {"name":"grayspace-desktop","type":"lxc","os_family":"ubuntu","features":["desktop"]},{"name":"grayspace-alpine","type":"lxc","os_family":"alpine"}],
        "roles":[{"name":"ad-dc","os_families":["ubuntu"],"image_types":["vm"],"variables":{"realm":{"required":true},"domain":{"required":true},"admin_password":{"required":true}}},
        {"name":"dns","os_families":["ubuntu"]},{"name":"file","os_families":["ubuntu"]},{"name":"ghosts-client","os_families":["ubuntu"],"variables":{"client_url":{"required":true},"api_url":{"required":true}}}],
        "enclave_pool":"192.168.0.0/16","dns":{"tlds":["com"],"hosting":[{"hostname":"dns-aws"}]},"cas":[{"hostname":"ca-cyberlock"}],
        "isps":[{"name":"Lumen","locations":["Chicago"]}]}
        """;

    /// <summary>A GraySpace deployment that keeps what it is told, and can be made to fail at any call.</summary>
    private sealed class Remote : HttpMessageHandler
    {
        private readonly object gate = new();
        public List<(string Route, string? Body, string? RequestId)> Calls { get; } = [];
        public JsonObject? Enclave { get; private set; }
        public JsonObject? Draft { get; private set; }
        public List<JsonObject> Rollouts { get; } = [];
        public string Validation { get; set; } = """{"valid":true,"findings":[]}""";

        /// <summary>What to do to a call before it is answered as usual: return an answer to give instead, throw, or null to go on. Told the route and how often it has been asked.</summary>
        public Func<string, int, HttpResponseMessage?>? Fault { get; set; }
        /// <summary>What to do after the call was carried out, to lose its answer.</summary>
        public Func<string, int, HttpResponseMessage?>? After { get; set; }

        public int Count(string route) { lock (gate) return Calls.Count(c => c.Route == route); }
        public void Finish() { lock (gate) foreach (var r in Rollouts) r["state"] = "succeeded"; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var route = $"{request.Method.Method} {request.RequestUri!.PathAndQuery}";
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            int asked;
            lock (gate)
            {
                Calls.Add((route, body, request.Headers.TryGetValues("X-Request-ID", out var ids) ? ids.First() : null));
                asked = Calls.Count(c => c.Route == route);
            }
            if (Fault?.Invoke(route, asked) is { } instead)
                return instead;
            HttpResponseMessage answer;
            lock (gate)
                answer = Answer(request.Method.Method, request.RequestUri.AbsolutePath, request.RequestUri.Query, body);
            return After?.Invoke(route, asked) ?? answer;
        }

        private HttpResponseMessage Answer(string method, string path, string query, string? body)
        {
            if (path == "/api/v1/deployments/abc")
                return Json("""{"id":"abc","name":"Harbor","worker":{"state":"running"},"options":{"player":false}}""");
            if (!path.StartsWith(At))
                return Json("""{"detail":"Not Found"}""", HttpStatusCode.NotFound);
            var rest = path[At.Length..];
            switch (method, rest)
            {
                case ("GET", "/capabilities"): return Json(Capabilities);
                case ("GET", "/attachment-points"): return Json("""[{"router":"lum-chi","isp":"Lumen","location":"Chicago","free_static_addresses":9}]""");
                case ("GET", "/core"): return Json("""{"version":{"name":"grayspace/2026.11","scope":"tier1"},"status":"healthy"}""");
                case ("GET", "/enclaves"): return Json("[]");
                case ("GET", "/jobs"):
                    return Json(new JsonArray(Rollouts.AsEnumerable().Reverse().Where(r => !query.Contains("state=") || (string)r["state"]! is "queued" or "running")
                        .Take(1).Select(r => r.DeepClone()).ToArray()).ToJsonString());
                case ("PUT", "/draft"):
                    Draft = JsonNode.Parse(body!)!.AsObject();
                    return Json("{}");
                case ("POST", "/deploy"):
                    if (Rollouts.Any(r => (string)r["state"]! is "queued" or "running"))
                        return Json($$"""{"detail":"Job {{(string)Rollouts[^1]["id"]!}} (rollout) is running; wait for it or cancel it"}""", HttpStatusCode.Conflict);
                    if (Rollouts.Count > 0 && JsonNode.DeepEquals(Rollouts[^1]["draft"], Draft))
                        return Json("""{"detail":"The draft matches what is deployed; nothing to change"}""", HttpStatusCode.Conflict);
                    Rollouts.Add(new JsonObject { ["id"] = $"job-{Rollouts.Count + 1}", ["kind"] = "rollout", ["state"] = "running", ["draft"] = Draft?.DeepClone() });
                    return Json(new JsonObject { ["job"] = Rollouts[^1].DeepClone() }.ToJsonString(), HttpStatusCode.Accepted);
            }
            if (method == "PUT" && rest.StartsWith("/enclaves/"))
            {
                Enclave = JsonNode.Parse(body!)!.AsObject();
                return Json($$"""{"version":"sha256:{{Math.Abs(body!.GetHashCode()):x}}","created":true,"findings":[]}""");
            }
            if (method == "POST" && rest.EndsWith("/validate"))
                return Json(Validation);
            return Json("""{"detail":"Not Found"}""", HttpStatusCode.NotFound);
        }

        public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private static readonly string Validate = $"POST {At}/enclaves/";
    private static readonly string Deploy = $"POST {At}/deploy";
    private static readonly string PutDraft = $"PUT {At}/draft";

    /// <summary>The API under test and the factory it came from, let go together.</summary>
    private sealed record Both(ApiFactory Factory, WebApplicationFactory<Program> App) : IDisposable
    {
        public void Dispose()
        {
            App.Dispose();
            Factory.Dispose();
        }
    }

    private static async Task<(Both App, HttpClient Client, int Scenario, Remote Remote)> Ready()
    {
        var factory = new ApiFactory();
        var remote = new Remote();
        var app = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.AddHttpClient(GraySpaceClient.Client).ConfigurePrimaryHttpMessageHandler(() => remote)));
        var client = ApiFactory.SignedIn(app, "dev", false);
        (await client.PutAsJsonAsync("/api/grayspace", new { url = "http://gs.test:8000/deployments/abc", token = "t0k-secret", routerPassword = "r0uter-pass" })).EnsureSuccessStatusCode();
        return (new Both(factory, app), client, await TestApi.CreateScenario(client, scenarioTypeId: TestApi.SmallUnitType), remote);
    }

    private static async Task<(HttpStatusCode Status, JsonObject Body, string? Operation)> Press(HttpClient client, int id)
    {
        var answer = await client.PostAsync($"/api/scenarios/{id}/enclave/deploy", null);
        var text = await answer.Content.ReadAsStringAsync();
        return (answer.StatusCode, JsonNode.Parse(text)!.AsObject(), answer.Headers.TryGetValues("X-Operation-Id", out var ids) ? ids.First() : null);
    }

    private static string? Code(JsonObject body) => (string?)body["code"];
    private static string? Outcome(JsonObject body) => (string?)body["outcome"];

    [Fact]
    public async Task A_blank_scenario_deploys_an_enclave_with_a_site_and_hosts_and_says_it_started_only_with_GraySpaces_job()
    {
        var (app, client, id, remote) = await Ready();
        using var _ = app;

        var (status, body, operation) = await Press(client, id);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(("started", "job-1"), (Outcome(body), (string?)body["graySpace"]!["job"]!["id"]));
        Assert.NotEmpty(remote.Enclave!["sites"]!.AsArray());
        Assert.True(remote.Enclave["hosts"]!.AsArray().Count >= 3);
        Assert.Equal((string)remote.Enclave["slug"]!, (string)remote.Draft!["enclaves"]![0]!["slug"]!);
        // Every call of the press carries its operation, which the answer names.
        Assert.NotNull(operation);
        Assert.Equal(operation, (string?)body["operation"]);
        Assert.All(remote.Calls.Where(c => c.Route == Deploy || c.Route == PutDraft), c => Assert.StartsWith(operation!, c.RequestId));
    }

    [Theory]
    [InlineData("""{"apiVersion":"grayspace/v1","kind":"Enclave"}""")]
    [InlineData("""{"slug":"  ","prefix":"","sites":[],"hosts":[]}""")]
    [InlineData("""{"slug":"Harbor Blackout!!","prefix":"9-Harbor Net","kind":"Thing","sites":"none","hosts":null,"dns":[],"tls":{},"role_vars":7}""")]
    [InlineData("""{"slug":"base","prefix":"base","sites":[{"name":"HQ","attach":{"isp":"Comcast"},"segments":[]}],"hosts":[]}""")]
    [InlineData("""{"slug":"harbor","prefix":"harbor","sites":[],"hosts":[{"name":"WEB 01","image":"windows-11","roles":["sharepoint"],"segment":"nowhere","count":9000}]}""")]
    [InlineData("""{"slug":"harbor","prefix":"harbor","sites":[7,null,"x"],"hosts":[[],{}],"owner":{"a":1},"description":["x"]}""")]
    public async Task However_little_or_wrong_the_saved_enclave_is_what_is_posted_is_one_GraySpace_takes_with_a_site_and_hosts(string saved)
    {
        var (app, client, id, remote) = await Ready();
        using var _ = app;
        (await client.PutAsJsonAsync($"/api/scenarios/{id}/enclave", new { spec = JsonNode.Parse(saved) })).EnsureSuccessStatusCode();

        var (status, body, _) = await Press(client, id);

        Assert.True(status == HttpStatusCode.OK, body.ToJsonString());
        Assert.Equal("started", Outcome(body));
        var sent = remote.Enclave!;
        Assert.Empty(MissionControl.Api.Domain.EnclaveChecker.Problems(sent, JsonNode.Parse(Capabilities)!.AsObject()));
        Assert.NotEmpty(sent["sites"]!.AsArray());
        Assert.NotEmpty(sent["hosts"]!.AsArray());
        Assert.Equal(("grayspace/v1", "Enclave"), ((string)sent["apiVersion"]!, (string)sent["kind"]!));
        Assert.Equal((string)sent["prefix"]!, (string)remote.Draft!["enclaves"]![0]!["prefix"]!);
    }

    [Fact]
    public async Task An_enclave_GraySpace_finds_unbuildable_never_gets_saved_drafted_or_deployed_and_the_authors_draft_is_kept()
    {
        var (app, client, id, remote) = await Ready();
        using var _ = app;
        remote.Validation = """{"valid":false,"findings":[{"code":"CAPACITY","severity":"error","path":"hosts","message":"Proxmox has 4 GiB of memory free; the enclave needs 9"}]}""";

        var (status, body, _) = await Press(client, id);

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "ENCLAVE_INVALID"), (status, Code(body)));
        Assert.Contains("Proxmox has 4 GiB", (string)body["message"]!);
        Assert.Null(remote.Enclave);
        Assert.Null(remote.Draft);
        Assert.Empty(remote.Rollouts);
        // What was drafted for them is there to look at and change.
        var kept = (await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/enclave"))!;
        Assert.NotEmpty(kept["spec"]!["hosts"]!.AsArray());
    }

    [Fact]
    public async Task What_Mission_Control_knows_GraySpace_would_refuse_and_cant_put_right_is_never_sent()
    {
        var (app, client, id, remote) = await Ready();
        using var _ = app;
        // A GraySpace with no image to build a host from: no enclave can be built there.
        remote.Fault = (route, _) => route.StartsWith($"GET {At}/capabilities") ? Remote.Json("""{"images":[],"roles":[],"isps":[{"name":"Lumen","locations":["Chicago"]}]}""") : null;

        var (status, body, _) = await Press(client, id);

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "ENCLAVE_INVALID"), (status, Code(body)));
        Assert.Contains("nothing was sent", (string)body["message"]!);
        Assert.DoesNotContain(remote.Calls, c => c.Route.StartsWith("PUT ") || c.Route.StartsWith("POST "));
    }

    [Theory]
    [InlineData("""{"valid":true}""")]                       // says valid, shows no findings
    [InlineData("""[]""")]
    [InlineData("""null""")]
    [InlineData("""<html><body>502 Bad Gateway</body></html>""")]
    [InlineData("""{"valid":true,"findings":[""")]           // cut short
    public async Task A_check_whose_answer_isnt_a_check_is_not_taken_as_passed(string answer)
    {
        var (app, client, id, remote) = await Ready();
        using var _ = app;
        remote.Fault = (route, _) => route.StartsWith(Validate) ? Remote.Json(answer) : null;

        var (status, body, _) = await Press(client, id);

        Assert.Equal(HttpStatusCode.BadGateway, status);
        Assert.Contains(Code(body), new[] { "ENCLAVE_UNCHECKED", "GRAYSPACE_UNEXPECTED" });
        Assert.Null(remote.Draft);
        Assert.Empty(remote.Rollouts);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task A_busy_or_briefly_gone_GraySpace_is_asked_again_for_what_is_safe_to_ask_twice_and_the_deploy_goes_through(HttpStatusCode busy)
    {
        var (app, client, id, remote) = await Ready();
        using var _ = app;
        // The first time each read, check, save and draft is asked, GraySpace is busy.
        remote.Fault = (route, asked) => asked == 1 && route != Deploy && !route.Contains("/api/v1/deployments/abc") ? Remote.Json("""{"detail":"busy"}""", busy) : null;

        var (status, body, operation) = await Press(client, id);

        Assert.Equal((HttpStatusCode.OK, "started"), (status, Outcome(body)));
        Assert.Equal(1, remote.Count(Deploy));
        Assert.Equal(2, remote.Count(PutDraft));
        // The attempts are told apart in what GraySpace was sent and in the call log.
        Assert.Equal([$"{operation}.1", $"{operation}.2"], remote.Calls.Where(c => c.Route == PutDraft).Select(c => c.RequestId));
        var calls = (await client.GetFromJsonAsync<JsonArray>($"/api/grayspace/calls?scenario={id}"))!;
        Assert.Contains(calls, c => (string)c!["method"]! == "PUT" && ((string)c["url"]!).EndsWith("/draft") && (int)c["attempt"]! == 2 && (int)c["status"]! == 200 && (string)c["operation"]! == operation);
        Assert.Contains(calls, c => ((string)c!["url"]!).EndsWith("/draft") && (int)c["attempt"]! == 1 && (int)c["status"]! == (int)busy);
    }

    [Fact]
    public async Task A_GraySpace_that_stays_down_fails_the_deploy_plainly_after_three_tries_having_deployed_nothing()
    {
        var (app, client, id, remote) = await Ready();
        using var _ = app;
        remote.Fault = (route, _) => route.StartsWith(Validate) ? throw new HttpRequestException("Connection reset by peer") : null;

        var (status, body, _) = await Press(client, id);

        Assert.Equal((HttpStatusCode.BadGateway, "ENCLAVE_UNCHECKED"), (status, Code(body)));
        Assert.Equal(3, remote.Calls.Count(c => c.Route.StartsWith(Validate)));
        Assert.Empty(remote.Rollouts);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task The_deploy_itself_is_asked_once_whatever_GraySpace_answers(HttpStatusCode refusal)
    {
        var (app, client, id, remote) = await Ready();
        using var _ = app;
        remote.Fault = (route, _) => route == Deploy ? Remote.Json("""{"detail":"not now"}""", refusal) : null;

        var (status, body, _) = await Press(client, id);

        Assert.Equal(1, remote.Count(Deploy));
        Assert.Empty(remote.Rollouts);
        // Refused for sure (429) is a failure; a server error is no answer about whether it started, and no rollout is there to say it did.
        if (refusal == HttpStatusCode.TooManyRequests)
            Assert.Equal("GRAYSPACE_REFUSED", Code(body));
        else
            Assert.Equal((HttpStatusCode.Accepted, "unknown"), (status, Outcome(body)));
    }

    [Theory]
    [InlineData("drop")]        // the line drops after GraySpace started the rollout
    [InlineData("timeout")]     // GraySpace started it and the answer never came
    [InlineData("garbage")]     // a proxy's error page in place of the answer
    [InlineData("nojob")]       // 202, with no job named
    [InlineData("error")]       // 500 after starting it
    public async Task A_deploy_GraySpace_started_without_saying_so_is_found_and_followed_not_started_again(string lost)
    {
        var (app, client, id, remote) = await Ready();
        using var _ = app;
        remote.After = (route, _) => route != Deploy ? null : lost switch
        {
            "drop" => throw new HttpRequestException("The response ended prematurely"),
            "timeout" => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 30 seconds elapsing."),
            "garbage" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>502</html>") },
            "nojob" => Remote.Json("{}", HttpStatusCode.Accepted),
            _ => Remote.Json("""{"detail":"worker restarted"}""", HttpStatusCode.InternalServerError)
        };

        var (status, body, _) = await Press(client, id);

        Assert.Equal((HttpStatusCode.OK, "started"), (status, Outcome(body)));
        Assert.Equal("job-1", (string?)body["graySpace"]!["job"]!["id"]);
        Assert.Equal("job-1", (string?)body["enclave"]!["jobId"]);
        Assert.Single(remote.Rollouts);
        Assert.Equal(1, remote.Count(Deploy));
    }

    [Fact]
    public async Task A_deploy_nobody_can_vouch_for_is_said_to_be_unknown_and_the_next_press_settles_it_without_a_second_rollout()
    {
        var (app, client, id, remote) = await Ready();
        using var _ = app;
        // GraySpace starts the rollout, the answer is lost, and it won't say what is running either.
        remote.After = (route, _) => route == Deploy ? throw new HttpRequestException("The response ended prematurely") : null;
        remote.Fault = (route, _) => route.StartsWith($"GET {At}/jobs") ? throw new HttpRequestException("Connection refused") : null;

        var (status, body, operation) = await Press(client, id);

        Assert.Equal((HttpStatusCode.Accepted, "unknown"), (status, Outcome(body)));
        Assert.Contains("can't say whether the deployment started", (string)body["note"]!);
        Assert.Null(body["enclave"]!["jobId"]);
        // The call log says what was seen, not what is supposed: the deploy was sent and nothing came back.
        var calls = (await client.GetFromJsonAsync<JsonArray>($"/api/grayspace/calls?scenario={id}"))!;
        var deploy = calls.Single(c => (string)c!["method"]! == "POST" && ((string)c["url"]!).EndsWith("/deploy"))!;
        Assert.Null(deploy["status"]);
        Assert.Contains("ended prematurely", (string)deploy["error"]!);
        Assert.Equal(operation, (string)deploy["operation"]!);

        // GraySpace answers again. Pressed again, the rollout it had started is followed: there is still one.
        (remote.After, remote.Fault) = (null, null);
        var (again, second, _) = await Press(client, id);

        Assert.Equal((HttpStatusCode.OK, "started"), (again, Outcome(second)));
        Assert.Equal("job-1", (string?)second["enclave"]!["jobId"]);
        Assert.Single(remote.Rollouts);
    }

    [Fact]
    public async Task Pressed_ten_times_at_once_there_is_one_rollout_and_everyone_follows_it()
    {
        var (app, client, id, remote) = await Ready();
        using var _ = app;

        var presses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Task.Run(() => Press(client, id))));

        Assert.Single(remote.Rollouts);
        Assert.All(presses, p => Assert.Equal((HttpStatusCode.OK, "started", "job-1"), (p.Status, Outcome(p.Body), (string?)p.Body["graySpace"]!["job"]!["id"])));
        Assert.Equal(10, presses.Select(p => p.Operation).Distinct().Count());

        // And pressed once more when it is done, with nothing changed: nothing to do, said so, and no second rollout.
        remote.Finish();
        var (status, body, _) = await Press(client, id);
        Assert.Equal((HttpStatusCode.OK, "nothing"), (status, Outcome(body)));
        Assert.Single(remote.Rollouts);
    }

    [Fact]
    public async Task A_deploy_that_fails_between_its_steps_leaves_nothing_started_and_the_next_press_finishes_it()
    {
        var (app, client, id, remote) = await Ready();
        using var _ = app;
        // The enclave is saved; the draft can't be written.
        remote.Fault = (route, _) => route == PutDraft ? Remote.Json("""{"detail":"disk full"}""", HttpStatusCode.InternalServerError) : null;

        var (status, body, _) = await Press(client, id);

        Assert.Equal((HttpStatusCode.BadGateway, "GRAYSPACE_FAILED"), (status, Code(body)));
        Assert.NotNull(remote.Enclave);
        Assert.Equal(0, remote.Count(Deploy));

        remote.Fault = null;
        var (again, second, _) = await Press(client, id);
        Assert.Equal((HttpStatusCode.OK, "started"), (again, Outcome(second)));
        Assert.Single(remote.Rollouts);
    }

    [Fact]
    public async Task A_save_GraySpace_answers_without_a_version_is_not_taken_as_saved()
    {
        var (app, client, id, remote) = await Ready();
        using var _ = app;
        remote.After = (route, _) => route.StartsWith($"PUT {At}/enclaves/") ? Remote.Json("""{"created":true}""") : null;

        var (status, body, _) = await Press(client, id);

        Assert.Equal((HttpStatusCode.BadGateway, "GRAYSPACE_UNEXPECTED"), (status, Code(body)));
        Assert.Null(remote.Draft);
        Assert.Empty(remote.Rollouts);
    }

    [Fact]
    public async Task A_token_GraySpace_no_longer_takes_is_said_so_and_never_appears_in_what_is_kept()
    {
        var (app, client, id, remote) = await Ready();
        using var _ = app;
        remote.Fault = (route, _) => route.StartsWith($"GET {At}/capabilities") ? Remote.Json("""{"detail":"Invalid token"}""", HttpStatusCode.Unauthorized) : null;

        var (status, body, _) = await Press(client, id);

        Assert.Equal((HttpStatusCode.BadGateway, "GRAYSPACE_TOKEN_REJECTED"), (status, Code(body)));
        Assert.Empty(remote.Rollouts);
        var kept = await (await client.GetAsync($"/api/grayspace/calls?scenario={id}")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("t0k-secret", kept);
        Assert.DoesNotContain("r0uter-pass", kept);
        Assert.DoesNotContain("t0k-secret", body.ToJsonString());
    }
}
