// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using MissionControl.Api.Infrastructure;
using static MissionControl.Api.Tests.TestApi;

namespace MissionControl.Api.Tests;

/// <summary>Release, and each execution's own record: its clock and milestones, its network relayed, and its timeline.</summary>
public partial class ExecutionTests
{
    private const string Hosts = """
        [{"name":"dc01","hostname":"harborbl-dc01","ip":"10.0.0.10","labels":{"chronicle.of":"host-dc01"}},
         {"name":"ws","hostname":"harborbl-ws","ip":"10.0.0.11","labels":{}}]
        """;

    private static readonly object[] Events =
    [
        new { title = "Phishing email", phase = "Initial access", offset = "00:10", channel = "email", from = "IT Support", to = new[] { "Help desk" }, content = "Click here." },
        new { title = "The press calls", phase = "Response", offset = "00:40", channel = "phone" },
        new { title = "Ransom note", phase = "Initial access", offset = "00:20" }
    ];

    /// <summary>A released scenario with three events, on the tabletop (no network) unless another scenario type is given.</summary>
    private static async Task<(HttpClient Client, int Scenario)> WithEvents(ApiFactory factory, WebApplicationFactory<Program> app, string scenarioTypeId = TabletopType,
        string name = "Harbor Blackout")
    {
        var client = ApiFactory.SignedIn(app);
        (await client.PutAsJsonAsync("/api/grayspace", new { url = $"{Server}/deployments/abc", token = Token })).EnsureSuccessStatusCode();
        var id = await CreateScenario(client, name, scenarioTypeId);
        SetStage(factory, id, ScenarioTypeOf(scenarioTypeId).Find("keyEvents")!.Value.Stage);
        (await Put(client, id, "keyEvents", new { value = Events })).EnsureSuccessStatusCode();
        (await client.PostAsync($"/api/scenarios/{id}/release", null)).EnsureSuccessStatusCode();
        return (client, id);
    }

    private static async Task<JsonObject> Execute(HttpClient client, int scenario, HttpStatusCode expected, object? body = null)
    {
        var response = await client.PostAsJsonAsync($"/api/scenarios/{scenario}/executions", body ?? new { });
        Assert.Equal(expected, response.StatusCode);
        return await Body(response);
    }

    private static Task<HttpResponseMessage> Clock(HttpClient client, int scenario, int execution, string move, string? note = null) =>
        client.PostAsJsonAsync($"/api/scenarios/{scenario}/executions/{execution}/{move}", new { note });

    private static async Task<JsonObject> TimelineOf(HttpClient client, int scenario, int execution) =>
        (await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{scenario}/executions/{execution}/timeline"))!;

    private static List<JsonObject> EventsOf(JsonObject timeline) =>
        timeline["phases"]!.AsArray().SelectMany(p => p!["events"]!.AsArray()).OfType<JsonObject>().ToList();

    /// <summary>Moves the execution's clock back, as if it had been running that much longer.</summary>
    private static void Rewind(WebApplicationFactory<Program> app, int execution, TimeSpan by)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BuilderDb>();
        var run = db.Runs.Single(r => r.Id == execution);
        run.ClockSince -= by;
        db.SaveChanges();
    }

    [Fact]
    public async Task Releasing_publishes_and_makes_the_scenario_ready_at_the_next_version()
    {
        using var factory = new ApiFactory { Local = true };
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var owner = ApiFactory.SignedIn(app);
        var id = await CreateScenario(owner);
        Assert.Equal("building", (string)(await owner.GetFromJsonAsync<JsonArray>("/api/scenarios"))![0]!["status"]!);
        Assert.Equal("AGENT_CANNOT_RELEASE", await Code(await ApiFactory.SignedIn(app, agent: true).PostAsync($"/api/scenarios/{id}/release", null)));

        var first = await Body(await owner.PostAsync($"/api/scenarios/{id}/release", null));
        Assert.Equal((1, "ready", "harbor-blackout"), ((int)first["version"]!, (string)first["status"]!, (string)first["chronicleId"]!));
        Assert.True(chronicle.Records.ContainsKey("harbor-blackout"));

        // Editing leaves version 1 released, and says it changed since; the next release is 2.
        (await Put(owner, id, "participants", new { value = "Harbor operators" })).EnsureSuccessStatusCode();
        var listed = (await owner.GetFromJsonAsync<JsonArray>("/api/scenarios"))![0]!;
        Assert.Equal(("ready", 1, true, 0), ((string)listed["status"]!, (int)listed["releasedVersion"]!, (bool)listed["changedSinceRelease"]!, (int)listed["executions"]!));
        var second = await Body(await owner.PostAsync($"/api/scenarios/{id}/release", null));
        Assert.Equal(2, (int)second["version"]!);
        var doc = (await owner.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}"))!;
        Assert.Equal(("ready", 2, "dev", false), ((string)doc["status"]!, (int)doc["release"]!["version"]!, (string)doc["release"]!["by"]!, (bool)doc["release"]!["changedSince"]!));

        // Only an owner releases; a Chronicle that refuses records no release.
        (await owner.PutAsJsonAsync($"/api/scenarios/{id}/members/lee", new { role = "Editor" })).EnsureSuccessStatusCode();
        Assert.Equal("NOT_OWNER", await Code(await ApiFactory.SignedIn(app, "lee").PostAsync($"/api/scenarios/{id}/release", null)));
        chronicle.Before = r => r.Method == HttpMethod.Get ? FakeChronicle.Json("""{"title":"no"}""", HttpStatusCode.Forbidden) : null;
        Assert.Equal("CHRONICLE_FAILED", await Code(await owner.PostAsync($"/api/scenarios/{id}/release", null)));
        chronicle.Before = null;
        Assert.Equal(2, (int)(await owner.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}"))!["release"]!["version"]!);
    }

    [Fact]
    public async Task A_scenario_executes_only_once_released()
    {
        using var factory = new ApiFactory();
        using var app = With(factory, new FakeServer());
        var client = ApiFactory.SignedIn(app);
        var id = await CreateScenario(client);

        var refused = await client.PostAsJsonAsync($"/api/scenarios/{id}/executions", new { });

        Assert.Equal((HttpStatusCode.Conflict, "NOT_RELEASED"), (refused.StatusCode, await Code(refused)));
    }

    [Fact]
    public async Task An_execution_without_a_network_gets_its_own_record_and_runs_on_a_clock_that_excludes_pauses()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        var grayspace = new FakeServer();
        using var app = With(factory, grayspace, chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app);
        grayspace.Calls.Clear();

        var execution = await Execute(client, id, HttpStatusCode.Created, new { name = "First run" });

        var executionId = (int)execution["id"]!;
        Assert.Equal(("First run", "harbor-blackout-x1", 1, "ready"), ((string)execution["name"]!, (string)execution["chronicleId"]!, (int)execution["scenarioVersion"]!, (string)execution["status"]!));
        Assert.Null(execution["network"]);
        Assert.Equal(("notStarted", 0.0), ((string)execution["clock"]!["state"]!, (double)execution["clock"]!["elapsedSeconds"]!));
        var record = chronicle.Records["harbor-blackout-x1"];
        Assert.Equal(("execution", "harbor-blackout"), ((string)record["role"]!, (string)record["seededFrom"]![0]!));
        // The record carries the scenario's name too, for Chronicle and the apps that name their own from it.
        Assert.Equal("Harbor Blackout - First run", (string)record["name"]!);
        Assert.True(chronicle.Has("harbor-blackout-x1", "pe-e1"));
        Assert.Empty(grayspace.Calls);   // nothing asked of GraySpace
        Assert.Equal("NO_NETWORK", await Code(await client.DeleteAsync($"/api/scenarios/{id}/executions/{executionId}")));

        Assert.Equal("CLOCK_NOT_RUNNING", await Code(await Clock(client, id, executionId, "pause")));
        Assert.Equal("CLOCK_NOT_STARTED", await Code(await Clock(client, id, executionId, "end")));
        var started = await Body(await Clock(client, id, executionId, "start"));
        Assert.Equal(("running", "running"), ((string)started["status"]!, (string)started["clock"]!["state"]!));
        Assert.Equal("CLOCK_STARTED", await Code(await Clock(client, id, executionId, "start")));
        Rewind(app, executionId, TimeSpan.FromMinutes(10));
        var paused = await Body(await Clock(client, id, executionId, "pause", "Fire drill"));
        Assert.InRange((double)paused["clock"]!["elapsedSeconds"]!, 600, 605);
        Assert.Null(paused["clock"]!["runningSince"]);
        await Task.Delay(1200);   // paused: the clock doesn't move
        Assert.Equal((double)paused["clock"]!["elapsedSeconds"]!,
            (double)(await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/executions/{executionId}"))!["execution"]!["clock"]!["elapsedSeconds"]!);
        (await Clock(client, id, executionId, "resume")).EnsureSuccessStatusCode();
        Rewind(app, executionId, TimeSpan.FromMinutes(5));
        var ended = await Body(await Clock(client, id, executionId, "end"));
        Assert.Equal(("ended", 1), ((string)ended["status"]!, (int)ended["clock"]!["pauses"]!));
        Assert.InRange((double)ended["clock"]!["elapsedSeconds"]!, 900, 910);
        Assert.Equal("CLOCK_ENDED", await Code(await Clock(client, id, executionId, "resume")));

        // Each move is a milestone in the execution's record, and nothing reaches the scenario's.
        var milestones = chronicle.Entries("harbor-blackout-x1").Where(e => (string)e["kind"]! == "milestone").Select(e => e["item"]!).ToList();
        Assert.Equal([("ms-start", "start"), ("ms-pause-1", "pause"), ("ms-resume-1", "resume"), ("ms-end", "end")],
            milestones.Select(m => ((string)m["id"]!, (string)m["type"]!)));
        Assert.Equal("Fire drill", (string)milestones[1]["note"]!);
        Assert.All(chronicle.Entries("harbor-blackout-x1").Where(e => (string)e["kind"]! == "milestone"),
            e => Assert.Equal(("mission-control", "dev", "person"), ((string)e["author"]!["app"]!, (string)e["author"]!["actor"]!, (string)e["author"]!["via"]!)));
        Assert.DoesNotContain(chronicle.Entries("harbor-blackout"), e => (string)e["part"]! == "asRun");

        // A second execution is a record of its own, and the scenario counts both.
        var second = await Execute(client, id, HttpStatusCode.Created);
        Assert.Equal(("harbor-blackout-x2", "Harbor Blackout execution 2"), ((string)second["chronicleId"]!, (string)second["name"]!));
        Assert.Equal(2, (int)(await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}"))!["executions"]!);
    }

    [Fact]
    public async Task A_record_id_already_taken_moves_to_the_next_number_and_a_missing_scenario_record_says_release_again()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app);
        chronicle.Records["harbor-blackout-x1"] = new JsonObject { ["id"] = "harbor-blackout-x1", ["history"] = new JsonArray() };

        var execution = await Execute(client, id, HttpStatusCode.Created);
        Assert.Equal(("harbor-blackout-x2", "Harbor Blackout execution 2"), ((string)execution["chronicleId"]!, (string)execution["name"]!));   // the name's number is the record's

        // A long scenario name is cut short, never the number.
        var (_, longId) = await WithEvents(factory, app, name: new string('H', 100));
        var named = (string)(await Execute(client, longId, HttpStatusCode.Created))["name"]!;
        Assert.Equal(100, named.Length);
        Assert.EndsWith(" execution 1", named);

        chronicle.Records.Remove("harbor-blackout");
        Assert.Equal("SCENARIO_NOT_IN_CHRONICLE", await Code(await client.PostAsJsonAsync($"/api/scenarios/{id}/executions", new { })));
    }

    [Fact]
    public async Task With_a_network_the_clock_waits_for_it_to_be_live_and_its_hosts_are_relayed_into_the_executions_record()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        var grayspace = new FakeServer { Hosts = Hosts };
        using var app = With(factory, grayspace, chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app, SmallUnitType);

        var first = (int)(await Execute(client, id, HttpStatusCode.Accepted))["id"]!;
        var second = (int)(await Execute(client, id, HttpStatusCode.Accepted))["id"]!;
        Assert.Equal("NETWORK_NOT_LIVE", await Code(await Clock(client, id, first, "start")));
        await Step(app);
        var deployments = (await client.GetFromJsonAsync<JsonArray>($"/api/scenarios/{id}/executions"))!
            .ToDictionary(e => (int)e!["id"]!, e => (string)e!["network"]!["deployment"]!);
        var building = chronicle.Item("harbor-blackout-x1", $"dep-grayspace-{deployments[first]}");
        Assert.Equal(("building", "grayspace", "harbor-blackout"), ((string)building["state"]!, (string)building["builder"]!, (string)building["reference"]!));
        Assert.Equal("deploying", (string)(await Run(client, id, first))["execution"]!["status"]!);

        foreach (var run in new[] { first, second })
            grayspace.Finish(grayspace.Jobs.Values.Single(j => j.Kind == "rollout" && j.Deployment == deployments[run]).Id);
        await Step(app);
        await Step(app);   // a relay already made publishes nothing more

        foreach (var (run, record) in new[] { (first, "harbor-blackout-x1"), (second, "harbor-blackout-x2") })
        {
            var d = deployments[run];
            var ready = chronicle.Item(record, $"dep-grayspace-{d}");
            Assert.Equal("ready", (string)ready["state"]!);
            Assert.Equal(["host-dc01"], ready["builds"]!.AsArray().Select(b => (string)b!));
            var dc01 = chronicle.Item(record, $"rz-{d}-dc01");
            Assert.Equal(("host-dc01", "harborbl-dc01"), ((string)dc01["of"]!, (string)dc01["identifiers"]!["hostname"]!));
            Assert.Equal(3, chronicle.Entries(record).Count(e => (string)e["part"]! == "asBuilt"));   // building, the host, ready
        }
        Assert.NotEqual(deployments[first], deployments[second]);
        Assert.DoesNotContain(chronicle.Entries("harbor-blackout"), e => (string)e["part"]! == "asBuilt");

        Assert.Equal("ready", (string)(await Run(client, id, first))["execution"]!["status"]!);
        (await Clock(client, id, first, "start")).EnsureSuccessStatusCode();
        (await Clock(client, id, first, "end")).EnsureSuccessStatusCode();

        // Torn down, the network is relayed as destroyed.
        (await client.DeleteAsync($"/api/scenarios/{id}/executions/{first}")).EnsureSuccessStatusCode();
        await Step(app);
        grayspace.Finish(grayspace.Jobs.Values.Last(j => j.Kind == "destroy_base" && j.Deployment == deployments[first]).Id);
        await Step(app);
        var destroyed = chronicle.Item("harbor-blackout-x1", $"dep-grayspace-{deployments[first]}");
        Assert.Equal("destroyed", (string)destroyed["state"]!);
        Assert.Equal(["host-dc01"], destroyed["builds"]!.AsArray().Select(b => (string)b!));   // what it had built stays said
        Assert.Equal("ended", (string)(await Run(client, id, first))["execution"]!["status"]!);
    }

    [Fact]
    public async Task The_scenarios_timeline_shows_who_carries_out_each_event_and_people_give_and_confirm_them()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app);
        // GHOSTS proposes to carry out the phishing email.
        chronicle.Publish("harbor-blackout", "asBuilt", JsonNode.Parse("""
            {"kind":"assignment","id":"as-ghosts-pe-e1","of":"pe-e1","by":"ghosts","how":"Send email workflow","reference":"send-email","state":"proposed","visibility":"excon"}
            """)!.AsObject(), "ghosts");

        var timeline = (await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/timeline"))!;

        Assert.True((bool)timeline["published"]!);
        // Phases in order of their earliest event; within one, the answer's order; numbered as shown.
        Assert.Equal(["Initial access", "Response"], timeline["phases"]!.AsArray().Select(p => (string)p!["name"]!));
        var events = EventsOf(timeline);
        Assert.Equal([(1, "E1", "pe-e1"), (2, "E3", "pe-e3"), (3, "E2", "pe-e2")], events.Select(e => ((int)e["number"]!, (string)e["id"]!, (string)e["plannedEventId"]!)));
        Assert.Equal(("ghosts", "proposed", "Send email workflow"),
            ((string)events[0]["assignments"]![0]!["by"]!, (string)events[0]["assignments"]![0]!["state"]!, (string)events[0]["assignments"]![0]!["how"]!));
        Assert.True((bool)events[0]["inRecord"]!);
        Assert.Equal((3, 1, 2, 1, 0), ((int)timeline["counts"]!["events"]!, (int)timeline["counts"]!["assigned"]!, (int)timeline["counts"]!["unassigned"]!,
            (int)timeline["counts"]!["proposed"]!, (int)timeline["counts"]!["needsApproval"]!));

        var confirmed = await Body(await client.PostAsync($"/api/scenarios/{id}/assignments/as-ghosts-pe-e1/confirm", null));
        Assert.Equal("confirmed", (string)confirmed["state"]!);
        var revise = chronicle.Entries("harbor-blackout").Last();
        Assert.Equal(("revise", "as-ghosts-pe-e1", "dev"), ((string)revise["op"]!, (string)revise["itemId"]!, (string)revise["author"]!["actor"]!));
        var excon = await Body(await client.PostAsJsonAsync($"/api/scenarios/{id}/timeline/pe-e2/excon", new { how = "The lead controller phones it in." }));
        Assert.Equal(("as-excon-pe-e2", "excon", "confirmed"), ((string)excon["id"]!, (string)excon["by"]!, (string)excon["state"]!));
        var entries = chronicle.Entries("harbor-blackout").Count;
        (await client.PostAsJsonAsync($"/api/scenarios/{id}/timeline/pe-e2/excon", new { how = "The lead controller phones it in." })).EnsureSuccessStatusCode();
        Assert.Equal(entries, chronicle.Entries("harbor-blackout").Count);   // given already: nothing more
        Assert.Equal("EVENT_UNKNOWN", await Code(await client.PostAsJsonAsync($"/api/scenarios/{id}/timeline/pe-nope/excon", new { })));
        Assert.Equal("ASSIGNMENT_UNKNOWN", await Code(await client.PostAsync($"/api/scenarios/{id}/assignments/as-nope/confirm", null)));

        var after = EventsOf((await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/timeline"))!);
        Assert.Equal("confirmed", (string)after[0]["assignments"]![0]!["state"]!);
        Assert.Equal("excon", (string)after[2]["assignments"]![0]!["by"]!);

        // An execution made now copies the assignments as they stand.
        var execution = (int)(await Execute(client, id, HttpStatusCode.Created))["id"]!;
        var copied = EventsOf(await TimelineOf(client, id, execution));
        Assert.Equal(["ghosts", "", "excon"], copied.Select(e => (string?)e["assignments"]!.AsArray().FirstOrDefault()?["by"] ?? ""));
    }

    [Fact]
    public async Task During_an_execution_events_are_added_carried_out_by_hand_and_reported_in_its_feed()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app);
        var execution = (int)(await Execute(client, id, HttpStatusCode.Created))["id"]!;
        var events = $"/api/scenarios/{id}/executions/{execution}/events";
        Assert.Equal("CLOCK_NOT_STARTED", await Code(await client.PostAsJsonAsync($"{events}/pe-e1/carried-out", new { })));
        (await Clock(client, id, execution, "start")).EnsureSuccessStatusCode();

        var before = await TimelineOf(client, id, execution);
        Assert.Equal("pe-e1", (string)before["next"]!["plannedEventId"]!);
        Assert.NotNull(before["next"]!["dueAt"]);
        Assert.Equal((3, 0, 3), ((int)before["counts"]!["events"]!, (int)before["counts"]!["happened"]!, (int)before["counts"]!["remaining"]!));
        Assert.All(EventsOf(before), e => Assert.False((bool)e["addedDuringExecution"]!));

        var added = await client.PostAsJsonAsync(events, new { title = "Regulator asks for a statement", phase = "Response", offset = "00:30", channel = "email", objectiveIds = new[] { "nope" } });
        Assert.Equal("OBJECTIVE_UNKNOWN", await Code(added));
        Assert.Equal("EVENT_INVALID", await Code(await client.PostAsJsonAsync(events, new { phase = "Response" })));
        added = await client.PostAsJsonAsync(events, new { title = "Regulator asks for a statement", phase = "Response", offset = "00:30", channel = "email" });
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var regulator = await Body(added);
        Assert.Equal(("pe-regulator-asks-for-a-statement", "00:30:00", "email", true),
            ((string)regulator["plannedEventId"]!, (string)regulator["offset"]!, (string)regulator["channel"]!, (bool)regulator["addedDuringExecution"]!));
        Assert.False(chronicle.Has("harbor-blackout", "pe-regulator-asks-for-a-statement"));   // the scenario stays as released

        var delivered = await client.PostAsJsonAsync($"{events}/pe-e1/carried-out", new { note = "Sent from the IT Support mailbox." });
        Assert.Equal(HttpStatusCode.Created, delivered.StatusCode);
        var delivery = await Body(delivered);
        Assert.Equal(("injectDelivery", "pe-e1", "Help desk"), ((string)delivery["kind"]!, (string)delivery["plannedEventId"]!, (string)delivery["to"]![0]!));
        Assert.Equal("EVENT_UNKNOWN", await Code(await client.PostAsJsonAsync($"{events}/pe-nope/carried-out", new { })));
        (await client.PostAsJsonAsync($"{events}/pe-e2/excon", new { })).EnsureSuccessStatusCode();
        // GHOSTS reports what its NPC did.
        chronicle.Publish("harbor-blackout-x1", "asRun", JsonNode.Parse("""
            {"kind":"observation","id":"obs-ghosts-1","at":"2026-12-07T10:20:00Z","plannedEventId":"pe-e3","by":"ghosts","text":"Ransom note dropped on WS-1.","visibility":"excon"}
            """)!.AsObject(), "ghosts");

        var timeline = await TimelineOf(client, id, execution);
        var all = EventsOf(timeline);
        Assert.Equal(["pe-e1", "pe-e3", "pe-regulator-asks-for-a-statement", "pe-e2"], all.Select(e => (string)e["plannedEventId"]!));   // by phase, then offset
        Assert.Equal([true, true, false, false], all.Select(e => (bool)e["happened"]!));
        Assert.Equal("Sent from the IT Support mailbox.", (string)all[0]["results"]![0]!["text"]!);
        Assert.Equal(("observation", "ghosts"), ((string)all[1]["results"]![0]!["kind"]!, (string)all[1]["results"]![0]!["by"]!));
        Assert.True((bool)all[2]["addedDuringExecution"]!);
        Assert.Equal("excon", (string)all[3]["assignments"]![0]!["by"]!);
        Assert.Equal("pe-regulator-asks-for-a-statement", (string)timeline["next"]!["plannedEventId"]!);
        Assert.Equal((4, 2, 2, 1), ((int)timeline["counts"]!["events"]!, (int)timeline["counts"]!["happened"]!, (int)timeline["counts"]!["remaining"]!, (int)timeline["counts"]!["assigned"]!));
        var feed = timeline["feed"]!.AsArray();
        Assert.Equal(["observation", "injectDelivery", "milestone"], feed.Select(f => (string)f!["kind"]!));
        Assert.Equal(("Ransom note", "ghosts"), ((string)feed[0]!["eventTitle"]!, (string)feed[0]!["app"]!));
        Assert.Equal(("Started", "dev"), ((string)feed[2]!["text"]!, (string)feed[2]!["actor"]!));

        // Ended: the record is for the review; nothing more is added.
        (await Clock(client, id, execution, "end")).EnsureSuccessStatusCode();
        Assert.Equal("CLOCK_ENDED", await Code(await client.PostAsJsonAsync(events, new { title = "Too late" })));
    }

    [Fact]
    public async Task Who_may_read_and_who_may_run_an_execution_and_what_each_audience_sees()
    {
        using var factory = new ApiFactory { Local = true };
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (owner, id) = await WithEvents(factory, app);
        var execution = (int)(await Execute(owner, id, HttpStatusCode.Created))["id"]!;
        (await owner.PutAsJsonAsync($"/api/scenarios/{id}/members/sam", new { role = "Participant" })).EnsureSuccessStatusCode();
        (await owner.PutAsJsonAsync($"/api/scenarios/{id}/members/ro", new { role = "Deployer" })).EnsureSuccessStatusCode();
        var sam = ApiFactory.SignedIn(app, "sam");
        var ro = ApiFactory.SignedIn(app, "ro");
        var agent = ApiFactory.SignedIn(app, "dev", agent: true);
        var stranger = ApiFactory.SignedIn(app, "pat");
        var at = $"/api/scenarios/{id}/executions/{execution}";

        Assert.Equal(HttpStatusCode.OK, (await sam.GetAsync(at)).StatusCode);
        Assert.Equal("NOT_A_DEPLOYER", await Code(await sam.PostAsJsonAsync($"{at}/start", new { })));
        Assert.Equal("NOT_A_DEPLOYER", await Code(await sam.PostAsJsonAsync($"{at}/events", new { title = "Mine" })));
        Assert.Equal("NOT_A_DEPLOYER", await Code(await sam.PostAsJsonAsync($"/api/scenarios/{id}/executions", new { })));
        Assert.Equal("NOT_AN_EDITOR", await Code(await ro.PostAsJsonAsync($"/api/scenarios/{id}/timeline/pe-e1/excon", new { })));
        Assert.Equal("SCENARIO_UNKNOWN", await Code(await stranger.GetAsync($"{at}/timeline")));
        Assert.Equal("AGENT_CANNOT_EXECUTE", await Code(await agent.PostAsJsonAsync($"{at}/start", new { })));
        Assert.Equal("AGENT_CANNOT_EXECUTE", await Code(await agent.PostAsJsonAsync($"{at}/events", new { title = "Mine" })));
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync($"{at}/timeline")).StatusCode);   // the assistant reads the timeline
        (await ro.PostAsJsonAsync($"{at}/start", new { })).EnsureSuccessStatusCode();
        (await ro.PostAsJsonAsync($"{at}/events", new { title = "For everyone", visibility = "participant" })).EnsureSuccessStatusCode();

        // The tabletop's events are for exercise control: a participant sees only the one added for everyone, and no excon results.
        Assert.Equal(["pe-for-everyone"], EventsOf(await TimelineOf(sam, id, execution)).Select(e => (string)e["plannedEventId"]!));
        Assert.Equal(4, EventsOf(await TimelineOf(ro, id, execution)).Count);
        Assert.Empty((await sam.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/timeline"))!["phases"]!.AsArray());
        Assert.Equal(["Started"], (await TimelineOf(sam, id, execution))["feed"]!.AsArray().Select(f => (string)f!["text"]!));
    }

    [Fact]
    public async Task What_only_designers_see_is_hidden_from_exercise_control_and_cant_be_acted_on_by_it()
    {
        using var factory = new ApiFactory { Local = true, Roles = { ["rangeop"] = [AppRoles.RangeOperator] } };
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (owner, id) = await WithEvents(factory, app);
        var execution = (int)(await Execute(owner, id, HttpStatusCode.Created))["id"]!;
        (await owner.PutAsJsonAsync($"/api/scenarios/{id}/members/ro", new { role = "Deployer" })).EnsureSuccessStatusCode();
        (await Clock(owner, id, execution, "start")).EnsureSuccessStatusCode();
        chronicle.Publish("harbor-blackout-x1", "intent", JsonNode.Parse("""
            {"kind":"plannedEvent","id":"pe-twist","title":"The twist","visibility":"designer","inject":{"channel":"email","content":"x","to":["The mole"]}}
            """)!.AsObject(), "mission-control");
        chronicle.Publish("harbor-blackout-x1", "asBuilt", JsonNode.Parse("""
            {"kind":"assignment","id":"as-ghosts-pe-twist","of":"pe-twist","by":"ghosts","how":"Secret workflow","state":"proposed","visibility":"designer"}
            """)!.AsObject(), "ghosts");
        chronicle.Publish("harbor-blackout-x1", "intent", JsonNode.Parse("""
            {"kind":"objective","id":"obj-secret","text":"Find the mole","visibility":"designer"}
            """)!.AsObject(), "mission-control");
        var at = $"/api/scenarios/{id}/executions/{execution}";

        // A Deployer, and a Range Operator who is no member, read as exercise control: Chronicle gives them the same rung.
        foreach (var excon in new[] { ApiFactory.SignedIn(app, "ro"), ApiFactory.SignedIn(app, "rangeop", roles: factory.Roles) })
        {
            Assert.DoesNotContain("pe-twist", EventsOf(await TimelineOf(excon, id, execution)).Select(e => (string)e["plannedEventId"]!));
            Assert.Equal("EVENT_UNKNOWN", await Code(await excon.PostAsJsonAsync($"{at}/events/pe-twist/carried-out", new { })));
            Assert.Equal("EVENT_UNKNOWN", await Code(await excon.PostAsJsonAsync($"{at}/events/pe-twist/excon", new { })));
            Assert.Equal("ASSIGNMENT_UNKNOWN", await Code(await excon.PostAsync($"{at}/assignments/as-ghosts-pe-twist/confirm", null)));
            Assert.Equal("VISIBILITY_INVALID", await Code(await excon.PostAsJsonAsync($"{at}/events", new { title = "Mine", visibility = "designer" })));
            // An objective above their audience is one that isn't there, and the refusal doesn't list it.
            var refused = await excon.PostAsJsonAsync($"{at}/events", new { title = "Mine", objectiveIds = new[] { "obj-secret" } });
            var body = await Body(refused);
            Assert.Equal("OBJECTIVE_UNKNOWN", (string)body["code"]!);
            Assert.DoesNotContain("obj-secret", ((string)body["message"]!).Split("Objectives:")[1]);
        }
        Assert.Equal("proposed", (string)chronicle.Item("harbor-blackout-x1", "as-ghosts-pe-twist")["state"]!);
        Assert.False(chronicle.Has("harbor-blackout-x1", "delivery-pe-twist"));

        // The owner is a designer: sees it, and acts on it.
        Assert.Contains("pe-twist", EventsOf(await TimelineOf(owner, id, execution)).Select(e => (string)e["plannedEventId"]!));
        Assert.Equal("confirmed", (string)(await Body(await owner.PostAsync($"{at}/assignments/as-ghosts-pe-twist/confirm", null)))["state"]!);
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync($"{at}/events/pe-twist/carried-out", new { })).StatusCode);
    }

    [Fact]
    public async Task The_home_page_lists_every_execution_the_caller_can_see_with_its_progress()
    {
        using var factory = new ApiFactory { Local = true };
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (owner, harbor) = await WithEvents(factory, app);
        var (_, other) = await WithEvents(factory, app, name: "Salt Lantern");
        var running = (int)(await Execute(owner, harbor, HttpStatusCode.Created))["id"]!;
        var waiting = (int)(await Execute(owner, other, HttpStatusCode.Created))["id"]!;
        (await Clock(owner, harbor, running, "start")).EnsureSuccessStatusCode();
        (await owner.PostAsJsonAsync($"/api/scenarios/{harbor}/executions/{running}/events/pe-e1/excon", new { })).EnsureSuccessStatusCode();
        (await owner.PostAsJsonAsync($"/api/scenarios/{harbor}/executions/{running}/events/pe-e1/carried-out", new { })).EnsureSuccessStatusCode();
        (await owner.PutAsJsonAsync($"/api/scenarios/{other}/members/sam", new { role = "Participant" })).EnsureSuccessStatusCode();

        var all = (await owner.GetFromJsonAsync<JsonArray>("/api/executions"))!;

        Assert.Equal([waiting, running], all.Select(e => (int)e!["id"]!));
        Assert.Equal(("Salt Lantern", "ready"), ((string)all[0]!["scenarioName"]!, (string)all[0]!["status"]!));
        Assert.Null(all[0]!["progress"]);   // not started: nothing to read
        var progress = all[1]!["progress"]!;
        Assert.Equal((3, 1, "pe-e3"), ((int)progress["events"]!, (int)progress["happened"]!, (string)progress["next"]!["plannedEventId"]!));
        Assert.Equal(["excon"], progress["carriedOutBy"]!.AsArray().Select(b => (string)b!));
        // sam is a member of Salt Lantern only.
        Assert.Equal([waiting], (await ApiFactory.SignedIn(app, "sam").GetFromJsonAsync<JsonArray>("/api/executions"))!.Select(e => (int)e!["id"]!));
    }

    [Fact]
    public async Task A_run_from_before_executions_keeps_working_its_old_marker_recognized_and_the_table_gains_the_columns()
    {
        var database = Path.Combine(Path.GetTempPath(), $"sb-old-{Guid.NewGuid():N}.db");
        void On(IWebHostBuilder b) => b.UseSetting("ConnectionStrings:Builder", $"Data Source={database};Pooling=false");
        var chronicle = new FakeChronicle();
        using (var factory = new ApiFactory())
        using (var first = With(factory, new FakeServer(), On, chronicle))
            await Ready(first);
        using (var db = new SqliteConnection($"Data Source={database};Pooling=false"))
        {
            // The file as it was: runs without an execution's columns, and a scenario never released; one run whose create's answer was lost.
            db.Open();
            using var shape = db.CreateCommand();
            shape.CommandText = """
                DROP TABLE runs;
                CREATE TABLE "runs" ("id" INTEGER NOT NULL CONSTRAINT "PK_runs" PRIMARY KEY AUTOINCREMENT, "scenario_id" INTEGER NOT NULL, "name" TEXT NOT NULL,
                  "deployment" TEXT NOT NULL, "spec" TEXT NOT NULL, "enclave" TEXT NOT NULL, "enclave_version" TEXT NULL, "prefix" TEXT NOT NULL,
                  "core_version" TEXT NOT NULL, "core_scope" TEXT NOT NULL, "state" TEXT NOT NULL, "job_id" TEXT NULL, "problem" TEXT NULL, "halted" INTEGER NOT NULL,
                  "started_by" TEXT NOT NULL, "started" TEXT NOT NULL, "updated" TEXT NOT NULL, "teardown_by" TEXT NULL, "teardown_requested" TEXT NULL, "ended" TEXT NULL);
                INSERT INTO runs (scenario_id, name, deployment, spec, enclave, prefix, core_version, core_scope, state, halted, started_by, started, updated)
                  VALUES (1, 'Harbor Blackout run 1', 'rold', '{}', 'harbor-blackout', 'harborbl', 'grayspace/2026.11', 'full', 'Creating', 0, 'dev', '2026-11-30 10:00:00', '2026-11-30 10:00:00');
                ALTER TABLE Scenarios DROP COLUMN ReleasedVersion;
                ALTER TABLE Scenarios DROP COLUMN Released;
                ALTER TABLE Scenarios DROP COLUMN ReleasedBy;
                """;
            shape.ExecuteNonQuery();
        }
        var grayspace = new FakeServer();
        grayspace.Deployments["rold"] = new FakeServer.Deployment { Description = "Mission Control run 1" };
        using (var factory = new ApiFactory())
        using (var second = With(factory, grayspace, On, chronicle))
        {
            var client = ApiFactory.SignedIn(second);
            Assert.Equal("building", (string)(await client.GetFromJsonAsync<JsonArray>("/api/scenarios"))![0]!["status"]!);
            await Step(second);

            var old = (await Run(client, 1, 1))["execution"]!;
            Assert.Equal(("rold", "deploying"), ((string)old["network"]!["deployment"]!, (string)old["network"]!["state"]!));   // its own deployment, picked up
            Assert.Null(old["chronicleId"]);
            Assert.Equal("notStarted", (string)old["clock"]!["state"]!);
            Assert.Single(grayspace.Deployments);
            Assert.Equal("NO_RECORD", await Code(await Clock(client, 1, 1, "start")));
            Assert.NotNull((await TimelineOf(client, 1, 1))["unavailable"]);
            Assert.Equal(HttpStatusCode.Accepted, (await client.DeleteAsync("/api/scenarios/1/executions/1")).StatusCode);
        }
        File.Delete(database);
    }
    [Fact]
    public async Task A_publish_that_changes_a_released_scenarios_record_releases_the_next_version_so_executions_say_what_they_copied()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app);

        // Nothing changed since the release: the publish adds nothing and the version stays.
        var unchanged = await Body(await client.PostAsync($"/api/scenarios/{id}/chronicle", null));
        Assert.Equal(1, (int)unchanged["releasedVersion"]!);

        // A new event, published from the Finish page, is in the record executions copy: that is version 2.
        (await Put(client, id, "keyEvents", new { value = Events.Append(new { title = "Systems restored", phase = "Response", offset = "01:00" }).ToArray() })).EnsureSuccessStatusCode();
        var changed = await Body(await client.PostAsync($"/api/scenarios/{id}/chronicle", null));
        Assert.Equal(2, (int)changed["releasedVersion"]!);
        var execution = await Execute(client, id, HttpStatusCode.Created);
        Assert.Equal(2, (int)execution["scenarioVersion"]!);
        Assert.True(chronicle.Has("harbor-blackout-x1", "pe-e4"));
        var listed = (await client.GetFromJsonAsync<JsonArray>("/api/scenarios"))![0]!;
        Assert.Equal((2, false), ((int)listed["releasedVersion"]!, (bool)listed["changedSinceRelease"]!));
    }

    [Fact]
    public async Task An_assignment_that_needs_approval_is_approved_in_its_app_not_confirmed_here()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app);
        chronicle.Publish("harbor-blackout", "asBuilt", JsonNode.Parse("""
            {"kind":"assignment","id":"as-ghosts-pe-e3","of":"pe-e3","by":"ghosts","how":"Draft workflow \"Drop a ransom note\"","reference":"draft-1","state":"needsApproval","visibility":"excon"}
            """)!.AsObject(), "ghosts");
        var execution = (int)(await Execute(client, id, HttpStatusCode.Created))["id"]!;
        var entries = chronicle.Entries("harbor-blackout").Count;

        var refused = await client.PostAsync($"/api/scenarios/{id}/assignments/as-ghosts-pe-e3/confirm", null);
        Assert.Equal((HttpStatusCode.Conflict, "NEEDS_APPROVAL"), (refused.StatusCode, await Code(refused)));
        Assert.Equal("NEEDS_APPROVAL", await Code(await client.PostAsync($"/api/scenarios/{id}/executions/{execution}/assignments/as-ghosts-pe-e3/confirm", null)));

        Assert.Equal(entries, chronicle.Entries("harbor-blackout").Count);
        Assert.Equal("needsApproval", (string)chronicle.Item("harbor-blackout-x1", "as-ghosts-pe-e3")["state"]!);
    }

    [Fact]
    public async Task A_clock_move_whose_milestone_reached_the_record_but_not_the_clock_can_be_asked_again()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app);
        var execution = (int)(await Execute(client, id, HttpStatusCode.Created))["id"]!;
        // An earlier Start published its milestone, then failed before the clock was saved.
        chronicle.Publish("harbor-blackout-x1", "asRun", JsonNode.Parse("""
            {"kind":"milestone","id":"ms-start","at":"2026-12-07T10:00:00Z","type":"start","visibility":"participant"}
            """)!.AsObject(), "mission-control");

        var started = await Body(await Clock(client, id, execution, "start"));

        Assert.Equal("running", (string)started["clock"]!["state"]!);
        Assert.Equal(DateTime.Parse("2026-12-07T10:00:00Z").ToUniversalTime(), ((DateTime)started["clock"]!["startedAt"]!).ToUniversalTime());   // when the record says it started
        Assert.Single(chronicle.Entries("harbor-blackout-x1"), e => (string)e["itemId"]! == "ms-start");
        (await Clock(client, id, execution, "pause")).EnsureSuccessStatusCode();
        Assert.Single(chronicle.Entries("harbor-blackout-x1"), e => (string)e["itemId"]! == "ms-pause-1");

        // An end the record holds from before that pause was given up: ending now revises it to now, not back to then.
        chronicle.Publish("harbor-blackout-x1", "asRun", JsonNode.Parse("""
            {"kind":"milestone","id":"ms-end","at":"2026-12-07T10:30:00Z","type":"end","visibility":"participant"}
            """)!.AsObject(), "mission-control");
        var ended = await Body(await Clock(client, id, execution, "end"));
        Assert.Equal("ended", (string)ended["clock"]!["state"]!);
        var end = DateTime.Parse((string)chronicle.Item("harbor-blackout-x1", "ms-end")["at"]!).ToUniversalTime();
        Assert.True(end > DateTime.Parse((string)chronicle.Item("harbor-blackout-x1", "ms-pause-1")["at"]!).ToUniversalTime());
        Assert.Equal(2, chronicle.Entries("harbor-blackout-x1").Count(e => (string)e["itemId"]! == "ms-end"));
    }
    [Fact]
    public async Task An_event_taken_off_the_timeline_leaves_the_record_with_its_assignments_at_the_next_release()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app);
        chronicle.Publish("harbor-blackout", "asBuilt", JsonNode.Parse("""
            {"kind":"assignment","id":"as-ghosts-pe-e3","of":"pe-e3","by":"ghosts","how":"Drop a file workflow","state":"confirmed","visibility":"excon"}
            """)!.AsObject(), "ghosts");
        (await client.PostAsJsonAsync($"/api/scenarios/{id}/timeline/pe-e3/excon", new { })).EnsureSuccessStatusCode();

        // The ransom note (E3) comes off the timeline; the others keep their ids by their titles.
        (await Put(client, id, "keyEvents", new { value = Events.Take(2).ToArray() })).EnsureSuccessStatusCode();
        var released = await Body(await client.PostAsync($"/api/scenarios/{id}/release", null));

        Assert.Equal(2, (int)released["version"]!);
        Assert.False(chronicle.Has("harbor-blackout", "pe-e3"));
        Assert.False(chronicle.Has("harbor-blackout", "as-ghosts-pe-e3"));
        Assert.False(chronicle.Has("harbor-blackout", "as-excon-pe-e3"));
        Assert.True(chronicle.Has("harbor-blackout", "pe-e1"));
        var retracts = chronicle.Entries("harbor-blackout").Where(e => (string)e["op"]! == "retract").ToList();
        Assert.Equal(["as-ghosts-pe-e3", "as-excon-pe-e3", "pe-e3"], retracts.Select(e => (string)e["itemId"]!));
        Assert.All(retracts, e => Assert.Null(e["item"]));
        Assert.All(retracts, e => Assert.NotNull(e["revises"]));

        var execution = (int)(await Execute(client, id, HttpStatusCode.Created))["id"]!;
        Assert.Equal(["pe-e1", "pe-e2"], EventsOf(await TimelineOf(client, id, execution)).Select(e => (string)e["plannedEventId"]!).Order());
    }
}
