// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using ScenarioBuilder.Api.Domain;
using ScenarioBuilder.Api.Infrastructure;
using static ScenarioBuilder.Api.Tests.TestApi;

namespace ScenarioBuilder.Api.Tests;

/// <summary>What keeps an execution the version it says it is, and its clock and record in step.</summary>
public partial class ExecutionTests
{
    [Fact]
    public async Task A_release_that_fails_part_way_stops_executions_until_one_finishes()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app);
        object[] more = [new { title = "Systems restored", phase = "Response", offset = "01:00" }, new { title = "Debrief", phase = "Response", offset = "01:30" }];
        (await Put(client, id, "keyEvents", new { value = Events.Concat(more).ToArray() })).EnsureSuccessStatusCode();

        // Chronicle takes the first new event and refuses the second: the record holds part of version 2.
        var appended = 0;
        chronicle.Before = r => r.Method == HttpMethod.Post && r.RequestUri!.AbsolutePath.EndsWith("/entries", StringComparison.Ordinal) && ++appended > 1
            ? FakeChronicle.Json("""{"title":"no","code":"REFUSED"}""", HttpStatusCode.BadRequest) : null;
        Assert.Equal("CHRONICLE_FAILED", await Code(await client.PostAsync($"/api/scenarios/{id}/release", null)));
        chronicle.Before = null;
        Assert.True(chronicle.Has("harbor-blackout", "pe-e4"));
        Assert.False(chronicle.Has("harbor-blackout", "pe-e5"));

        var refused = await client.PostAsJsonAsync($"/api/scenarios/{id}/executions", new { });
        Assert.Equal((HttpStatusCode.Conflict, "RELEASE_INCOMPLETE"), (refused.StatusCode, await Code(refused)));
        Assert.False(chronicle.Records.ContainsKey("harbor-blackout-x1"));
        // The scenario's own page learns of it from the pull document, so its Execute says so before it is tried.
        var pulled = (await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}"))!;
        Assert.True((bool)pulled["release"]!["incomplete"]!);
        Assert.True(PullTests.Schema.Evaluate(System.Text.Json.JsonSerializer.SerializeToElement(pulled)).IsValid);

        // Finishing it from the Finish page is a version too, though only the rest was left to write.
        Assert.Equal(2, (int)(await Body(await client.PostAsync($"/api/scenarios/{id}/chronicle", null)))["releasedVersion"]!);
        Assert.Null((await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}"))!["release"]!["incomplete"]);
        var execution = await Execute(client, id, HttpStatusCode.Created);
        Assert.Equal(2, (int)execution["scenarioVersion"]!);
        Assert.True(chronicle.Has("harbor-blackout-x1", "pe-e5"));
    }

    [Fact]
    public async Task An_executions_network_is_the_enclave_as_released_not_as_edited_since()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeServer();
        using var app = With(factory, grayspace);
        var (client, id) = await Ready(app);
        var spec = (await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/enclave"))!["spec"]!.AsObject();
        spec["hosts"] = new JsonArray(new JsonObject { ["name"] = "web", ["image"] = "ubuntu-24.04-vm" });
        (await client.PutAsJsonAsync($"/api/scenarios/{id}/enclave", new { spec })).EnsureSuccessStatusCode();

        var first = (int)(await Start(client, id))["id"]!;
        Assert.DoesNotContain("\"web\"", SpecOf(app, first));

        // Released again, the edit is what the next execution deploys.
        (await client.PostAsync($"/api/scenarios/{id}/release", null)).EnsureSuccessStatusCode();
        var second = (int)(await Start(client, id))["id"]!;
        Assert.Contains("\"web\"", SpecOf(app, second));
    }

    private static string SpecOf(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> app, int execution)
    {
        using var scope = app.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<BuilderDb>().Runs.Single(r => r.Id == execution).Spec;
    }

    [Fact]
    public async Task Two_clock_moves_asked_at_once_take_turns_so_an_ended_execution_stays_ended()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app);
        var execution = (int)(await Execute(client, id, HttpStatusCode.Created))["id"]!;
        (await Clock(client, id, execution, "start")).EnsureSuccessStatusCode();

        var moves = await Task.WhenAll(Clock(client, id, execution, "pause"), Clock(client, id, execution, "end"));

        Assert.Equal(HttpStatusCode.OK, moves[1].StatusCode);
        if (moves[0].StatusCode != HttpStatusCode.OK)
        {
            // The end went first: the pause is refused, and published nothing.
            Assert.Equal("CLOCK_ENDED", await Code(moves[0]));
            Assert.False(chronicle.Has("harbor-blackout-x1", "ms-pause-1"));
        }
        Assert.Equal("ended", (string)(await Run(client, id, execution))["execution"]!["clock"]!["state"]!);
        Assert.Equal("CLOCK_ENDED", await Code(await Clock(client, id, execution, "resume")));
    }

    [Fact]
    public async Task A_scenario_whose_slug_is_an_executions_record_id_isnt_published_into_that_record()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app);
        await Execute(client, id, HttpStatusCode.Created);
        var entries = chronicle.Entries("harbor-blackout-x1").Count;

        var other = await CreateScenario(client, "Harbor Blackout x1", TabletopType);
        var refused = await client.PostAsync($"/api/scenarios/{other}/release", null);

        Assert.Equal((HttpStatusCode.Conflict, "CHRONICLE_FAILED"), (refused.StatusCode, await Code(refused)));
        Assert.Equal(entries, chronicle.Entries("harbor-blackout-x1").Count);
        Assert.Equal("NOT_RELEASED", await Code(await client.PostAsJsonAsync($"/api/scenarios/{other}/executions", new { })));
    }

    [Fact]
    public async Task A_failed_network_the_record_didnt_hear_of_is_relayed_once_Chronicle_answers()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        var grayspace = new FakeServer();
        using var app = With(factory, grayspace, chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app, SmallUnitType);
        var run = await Start(client, id);
        var deployment = $"dep-grayspace-{(string)(await Run(client, id, (int)run["id"]!))["execution"]!["network"]!["deployment"]!}";
        await Step(app);
        deployment = $"dep-grayspace-{(string)(await Run(client, id, (int)run["id"]!))["execution"]!["network"]!["deployment"]!}";
        Assert.Equal("building", (string)chronicle.Item("harbor-blackout-x1", deployment)["state"]!);

        // The rollout fails while Chronicle refuses everything: the run halts, and nothing would step it again.
        chronicle.Before = _ => FakeChronicle.Json("""{"title":"no","code":"REFUSED"}""", HttpStatusCode.BadRequest);
        grayspace.Finish(grayspace.LastJob("rollout"), "failed", "terraform apply failed");
        await Step(app);
        chronicle.Before = null;
        Assert.Equal("building", (string)chronicle.Item("harbor-blackout-x1", deployment)["state"]!);

        await Step(app);
        Assert.Equal("failed", (string)chronicle.Item("harbor-blackout-x1", deployment)["state"]!);
        var entries = chronicle.Entries("harbor-blackout-x1").Count;
        await Step(app);   // heard: nothing more
        Assert.Equal(entries, chronicle.Entries("harbor-blackout-x1").Count);
    }

    [Fact]
    public async Task A_long_feed_still_says_when_on_the_clock_each_thing_happened()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app);
        var execution = (int)(await Execute(client, id, HttpStatusCode.Created))["id"]!;
        // Started at 10:00, paused from 10:10 to 10:30; then more reports than the feed sends, the last at 10:40.
        void Say(string json) => chronicle.Publish("harbor-blackout-x1", "asRun", JsonNode.Parse(json)!.AsObject(), "ghosts");
        Say("""{"kind":"milestone","id":"ms-start","at":"2026-12-07T10:00:00Z","type":"start","visibility":"participant"}""");
        Say("""{"kind":"milestone","id":"ms-pause-1","at":"2026-12-07T10:10:00Z","type":"pause","visibility":"participant"}""");
        Say("""{"kind":"milestone","id":"ms-resume-1","at":"2026-12-07T10:30:00Z","type":"resume","visibility":"participant"}""");
        for (var n = 0; n < Timeline.FeedLength + 5; n++)
            Say($$"""{"kind":"observation","id":"ob-{{n}}","at":"2026-12-07T10:40:00Z","text":"Seen {{n}}","visibility":"participant"}""");

        var feed = (await TimelineOf(client, id, execution))["feed"]!.AsArray();

        Assert.Equal(Timeline.FeedLength, feed.Count);
        Assert.DoesNotContain(feed, f => (string)f!["kind"]! == "milestone");
        Assert.All(feed, f => Assert.Equal(20 * 60, (double)f!["clockSeconds"]!));
    }

    [Fact]
    public async Task An_execution_asked_for_during_a_release_waits_for_it_and_runs_the_version_it_made()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app);
        (await Put(client, id, "keyEvents", new { value = Events.Append(new { title = "Systems restored", phase = "Response", offset = "01:00" }).ToArray() })).EnsureSuccessStatusCode();

        // The release stops in the middle of writing to Chronicle.
        using var reached = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        chronicle.Before = r =>
        {
            if (r.Method == HttpMethod.Post && r.RequestUri!.AbsolutePath.EndsWith("/entries", StringComparison.Ordinal))
            {
                reached.Set();
                go.Wait(TimeSpan.FromSeconds(30));
            }
            return null;
        };
        var release = Task.Run(() => client.PostAsync($"/api/scenarios/{id}/release", null));
        Assert.True(reached.Wait(TimeSpan.FromSeconds(30)));
        var execute = Task.Run(() => client.PostAsJsonAsync($"/api/scenarios/{id}/executions", new { }));
        await Task.Delay(300);
        Assert.False(execute.IsCompleted);
        Assert.False(chronicle.Records.ContainsKey("harbor-blackout-x1"));
        chronicle.Before = null;
        go.Set();

        (await release).EnsureSuccessStatusCode();
        var answered = await execute;
        var execution = await Body(answered);
        Assert.True(answered.StatusCode == HttpStatusCode.Created, execution.ToJsonString());
        Assert.Equal(2, (int)execution["scenarioVersion"]!);
        Assert.True(chronicle.Has("harbor-blackout-x1", "pe-e4"));
    }

    [Fact]
    public async Task A_destroyed_network_the_record_didnt_hear_of_is_relayed_once_Chronicle_answers()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        var grayspace = new FakeServer { Hosts = Hosts };
        using var app = With(factory, grayspace, chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app, SmallUnitType);
        var run = (int)(await Start(client, id))["id"]!;
        await Step(app);
        grayspace.Finish(grayspace.LastJob("rollout"));
        await Step(app);
        var deployment = $"dep-grayspace-{(string)(await Run(client, id, run))["execution"]!["network"]!["deployment"]!}";
        Assert.Equal("ready", (string)chronicle.Item("harbor-blackout-x1", deployment)["state"]!);

        // Torn down while Chronicle refuses everything: the run is removed, and no step comes back to it.
        (await client.DeleteAsync($"/api/scenarios/{id}/executions/{run}")).EnsureSuccessStatusCode();
        await Step(app);
        chronicle.Before = _ => FakeChronicle.Json("""{"title":"no","code":"REFUSED"}""", HttpStatusCode.BadRequest);
        grayspace.Finish(grayspace.LastJob("destroy_base"));
        await Step(app);
        chronicle.Before = null;
        Assert.Equal("removed", await StateOf(client, id, run));
        Assert.Equal("ready", (string)chronicle.Item("harbor-blackout-x1", deployment)["state"]!);

        await Step(app);
        Assert.Equal("destroyed", (string)chronicle.Item("harbor-blackout-x1", deployment)["state"]!);
        var entries = chronicle.Entries("harbor-blackout-x1").Count;
        await Step(app);   // heard: nothing more
        Assert.Equal(entries, chronicle.Entries("harbor-blackout-x1").Count);
    }

    [Fact]
    public async Task The_home_page_reads_an_ended_executions_record_once_and_a_running_ones_each_time()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app);
        var ended = (int)(await Execute(client, id, HttpStatusCode.Created))["id"]!;
        var running = (int)(await Execute(client, id, HttpStatusCode.Created))["id"]!;
        foreach (var move in new[] { "start", "end" })
            (await Clock(client, id, ended, move)).EnsureSuccessStatusCode();
        (await Clock(client, id, running, "start")).EnsureSuccessStatusCode();
        int Reads(string record) => chronicle.Calls.Count(c => c == $"GET /api/chronicles/{record}");
        var (before1, before2) = (Reads("harbor-blackout-x1"), Reads("harbor-blackout-x2"));

        var first = (await client.GetFromJsonAsync<JsonArray>("/api/executions"))!;
        var second = (await client.GetFromJsonAsync<JsonArray>("/api/executions"))!;

        Assert.Equal((1, 2), (Reads("harbor-blackout-x1") - before1, Reads("harbor-blackout-x2") - before2));
        Assert.All(new[] { first, second }, list => Assert.All(list, e => Assert.Equal(3, (int)e!["progress"]!["events"]!)));

        // A record that doesn't answer leaves the execution listed, without progress.
        chronicle.Before = r => r.RequestUri!.AbsolutePath.EndsWith("-x2", StringComparison.Ordinal) ? FakeChronicle.Json("{}", HttpStatusCode.BadRequest) : null;
        var third = (await client.GetFromJsonAsync<JsonArray>("/api/executions"))!;
        Assert.Null(third.Single(e => (int)e!["id"]! == running)!["progress"]);
        Assert.NotNull(third.Single(e => (int)e!["id"]! == ended)!["progress"]);
    }

    [Theory]
    [InlineData("09:10:00", 600.0)]      // running since the start
    [InlineData("09:35:00", 1800.0)]     // paused at 09:30: the clock stands
    [InlineData("09:45:30", 2130.0)]     // resumed at 09:40
    [InlineData("08:59:00", null)]       // before the start
    public void The_time_on_the_clock_leaves_out_the_pauses(string at, double? seconds)
    {
        static DateTime On(string time) => DateTime.Parse($"2026-12-07T{time}Z").ToUniversalTime();
        (string, DateTime)[] moves = [("start", On("09:00:00")), ("pause", On("09:30:00")), ("resume", On("09:40:00"))];

        Assert.Equal(seconds, Timeline.ClockAt(On(at), moves));
        Assert.Null(Timeline.ClockAt(On(at), []));
    }
}
