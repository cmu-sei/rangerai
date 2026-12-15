// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using static MissionControl.Api.Tests.TestApi;

namespace MissionControl.Api.Tests;

/// <summary>A scenario's Chronicle record is written by Mission Control itself, from the moment the scenario is made.</summary>
public class ChronicleSyncTests
{
    private static WebApplicationFactory<Program> With(ApiFactory factory, FakeChronicle chronicle) =>
        factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddHttpClient("chronicle").ConfigurePrimaryHttpMessageHandler(() => chronicle)));

    private static async Task<JsonObject> ChronicleOf(HttpClient client, int id) =>
        (await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}"))!["chronicle"]!.AsObject();

    private static async Task Until(Func<Task<bool>> met)
    {
        for (var tries = 0; tries < 200; tries++)
        {
            if (await met())
                return;
            await Task.Delay(50);
        }
        Assert.Fail("It didn't happen within ten seconds.");
    }

    [Fact]
    public async Task A_new_scenario_reaches_Chronicle_without_anyone_asking()
    {
        using var factory = new ApiFactory { ChronicleSync = true };
        var chronicle = new FakeChronicle();
        using var app = With(factory, chronicle);
        var client = ApiFactory.SignedIn(app);

        var created = await client.PostAsJsonAsync("/api/scenarios", new { name = "Harbor Blackout", scenarioTypeId = TabletopType });
        var id = (int)(await Body(created))["id"]!;
        Assert.Empty(chronicle.Calls);   // the request didn't wait on Chronicle
        Assert.Equal("waiting", (string)(await ChronicleOf(client, id))["state"]!);

        await Flushed(app);

        Assert.Equal("Harbor Blackout", (string)chronicle.Records["harbor-blackout"]["name"]!);
        var status = await ChronicleOf(client, id);
        Assert.Equal(("synced", "harbor-blackout", "http://localhost:4320/events/harbor-blackout"),
            ((string)status["state"]!, (string)status["chronicleId"]!, (string)status["url"]!));
        Assert.NotNull(status["synced"]);
        Assert.Equal("synced", (string)(await client.GetFromJsonAsync<JsonArray>("/api/scenarios"))![0]!["chronicle"]!["state"]!);
    }

    [Fact]
    public async Task The_background_writes_it_by_itself_after_the_debounce()
    {
        using var factory = new ApiFactory { ChronicleSync = true, ChronicleSyncDebounce = 0 };
        var chronicle = new FakeChronicle();
        using var app = With(factory, chronicle);
        var client = ApiFactory.SignedIn(app);

        var id = await CreateScenario(client);

        await Until(async () => (string)(await ChronicleOf(client, id))["state"]! == "synced");
        Assert.True(chronicle.Records.ContainsKey("harbor-blackout"));
    }

    [Fact]
    public async Task Every_change_to_what_the_record_holds_is_written_whoever_made_it()
    {
        using var factory = new ApiFactory { ChronicleSync = true };
        var chronicle = new FakeChronicle();
        using var app = With(factory, chronicle);
        var client = ApiFactory.SignedIn(app);
        var id = await CreateScenario(client);
        SetStage(app, id, ScenarioTypeOf(TabletopType).Find("keyEvents")!.Value.Stage);
        await Flushed(app);

        // A person's answer.
        (await Put(client, id, "keyEvents", new { value = new[] { "Phishing email" } })).EnsureSuccessStatusCode();
        Assert.Equal("waiting", (string)(await ChronicleOf(client, id))["state"]!);
        await Flushed(app);
        Assert.Equal("Phishing email", (string)chronicle.Item("harbor-blackout", "pe-e1")["title"]!);

        // The assistant's.
        var agent = ApiFactory.SignedIn(app, agent: true);
        (await Put(agent, id, "objectives", new { value = new[] { "Report phishing" }, reason = "It is what the event trains." })).EnsureSuccessStatusCode();
        await Flushed(app);
        Assert.True(chronicle.Has("harbor-blackout", "obj-o1"));

        // The name, and the members.
        (await client.PutAsJsonAsync($"/api/scenarios/{id}/name", new { name = "Harbor Blackout II" })).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync($"/api/scenarios/{id}/members/ro", new { role = "Deployer" })).EnsureSuccessStatusCode();
        await Flushed(app);
        Assert.Contains(chronicle.Members["harbor-blackout"], m => (string)m!["username"]! == "ro" && (string)m["rung"]! == "excon");
        Assert.Equal("synced", (string)(await ChronicleOf(client, id))["state"]!);

        // Something that changes nothing in the record asks nothing of Chronicle.
        chronicle.Calls.Clear();
        (await client.PutAsJsonAsync($"/api/scenarios/{id}/archive", new { archived = true })).EnsureSuccessStatusCode();
        await Flushed(app);
        Assert.Empty(chronicle.Calls);
    }

    [Fact]
    public async Task What_is_taken_out_of_the_scenario_is_taken_out_of_its_record_and_of_the_next_execution()
    {
        using var factory = new ApiFactory { ChronicleSync = true };
        var chronicle = new FakeChronicle();
        using var app = With(factory, chronicle);
        var client = ApiFactory.SignedIn(app);
        var id = await CreateScenario(client);
        SetStage(app, id, ScenarioTypeOf(TabletopType).LastStage);
        (await Put(client, id, "attackTechniques", new { value = new[] { "T1566 Phishing" } })).EnsureSuccessStatusCode();
        (await Put(client, id, "objectives", new { value = new[] { "Report phishing", "Escalate early" } })).EnsureSuccessStatusCode();
        (await Put(client, id, "organizations", new { value = new[] { "Harbor Authority: friendly", "Daily Wave", "Port Police" } })).EnsureSuccessStatusCode();
        await Flushed(app);
        Assert.All(new[] { "attack-technique", "obj-o1", "obj-o2", "org-daily-wave", "org-port-police" }, item => Assert.True(chronicle.Has("harbor-blackout", item), item));
        // Another app adds a person of its own to one of the organizations.
        chronicle.Publish("harbor-blackout", "world",
            new JsonObject { ["kind"] = "persona", ["id"] = "per-npc", ["name"] = "Sam Reyes", ["organizationId"] = "org-daily-wave", ["origin"] = "generated" }, "ghosts");

        // The techniques don't apply after all, an objective is dropped, and so are two organizations.
        (await Put(client, id, "attackTechniques", new { notApplicable = true, reason = "No adversary in this one." })).EnsureSuccessStatusCode();
        (await Put(client, id, "objectives", new { value = new[] { "Report phishing" } })).EnsureSuccessStatusCode();
        (await Put(client, id, "organizations", new { value = new[] { "Harbor Authority: friendly" } })).EnsureSuccessStatusCode();
        await Flushed(app);

        Assert.All(new[] { "attack-technique", "obj-o2", "org-port-police" }, item => Assert.False(chronicle.Has("harbor-blackout", item), item));
        Assert.All(new[] { "obj-o1", "org-harbor-authority", "per-npc" }, item => Assert.True(chronicle.Has("harbor-blackout", item), item));
        var retract = chronicle.Entries("harbor-blackout").Last(e => (string?)e["itemId"] == "attack-technique");
        Assert.Equal(("retract", "world", "fact", "mission-control"), ((string)retract["op"]!, (string)retract["part"]!, (string)retract["kind"]!, (string)retract["author"]!["app"]!));
        // What another app's item still names stays, so the record can seed an execution; it goes once nothing names it.
        Assert.True(chronicle.Has("harbor-blackout", "org-daily-wave"));
        Assert.Equal("synced", (string)(await ChronicleOf(client, id))["state"]!);
        // By Chronicle's own rules the history holds, and so does an execution seeded from the record.
        var record = global::Chronicle.ChronicleJson.Deserialize<global::Chronicle.ChronicleRecord>(chronicle.Records["harbor-blackout"].ToJsonString());
        Assert.DoesNotContain(global::Chronicle.Validation.Check(record), f => f.Severity == global::Chronicle.Severity.Error);
        Assert.DoesNotContain(global::Chronicle.Validation.Check(global::Chronicle.ChronicleRecord.StartExecution(record, "seeded", "Seeded", DateTimeOffset.UtcNow)),
            f => f.Severity == global::Chronicle.Severity.Error);

        (await PostExecution(client, id)).EnsureSuccessStatusCode();
        Assert.All(new[] { "attack-technique", "obj-o2", "org-port-police" }, item => Assert.False(chronicle.Has("harbor-blackout-x1", item), item));
        Assert.True(chronicle.Has("harbor-blackout-x1", "obj-o1"));

        // Nothing more to take out: a write with no change publishes nothing.
        var entries = chronicle.Entries("harbor-blackout").Count;
        await Synced(app, id);
        Assert.Equal(entries, chronicle.Entries("harbor-blackout").Count);
    }

    [Fact]
    public async Task An_event_taken_off_the_timeline_always_goes_with_its_assignments_and_the_preview_says_what_another_app_still_names()
    {
        using var factory = new ApiFactory { ChronicleSync = true };
        var chronicle = new FakeChronicle();
        using var app = With(factory, chronicle);
        var client = ApiFactory.SignedIn(app);
        var id = await CreateScenario(client);
        SetStage(app, id, ScenarioTypeOf(TabletopType).LastStage);
        (await Put(client, id, "keyEvents", new { value = new[] { "Phishing email", "Ransom note" } })).EnsureSuccessStatusCode();
        (await Put(client, id, "organizations", new { value = new[] { "Harbor Authority: friendly", "Daily Wave" } })).EnsureSuccessStatusCode();
        await Flushed(app);
        // Another app carries out the second event, plans one of its own after it, and has a person in Daily Wave.
        const string record = "harbor-blackout";
        chronicle.Publish(record, "asBuilt", new JsonObject { ["kind"] = "assignment", ["id"] = "as-ghosts-pe-e2", ["of"] = "pe-e2", ["by"] = "ghosts", ["state"] = "confirmed" }, "ghosts");
        chronicle.Publish(record, "intent", new JsonObject { ["kind"] = "plannedEvent", ["id"] = "pe-follow-up", ["title"] = "Follow-up call", ["after"] = new JsonArray("pe-e2") }, "ghosts");
        chronicle.Publish(record, "world", new JsonObject { ["kind"] = "persona", ["id"] = "per-npc", ["name"] = "Sam Reyes", ["organizationId"] = "org-daily-wave", ["origin"] = "generated" }, "ghosts");

        // The designer takes the second event off the timeline, and Daily Wave out of the scenario.
        (await Put(client, id, "keyEvents", new { value = new[] { "Phishing email" } })).EnsureSuccessStatusCode();
        (await Put(client, id, "organizations", new { value = new[] { "Harbor Authority: friendly" } })).EnsureSuccessStatusCode();
        await Flushed(app);

        // The event is gone with its assignment, whatever still names it: nothing carries out what the designer removed.
        Assert.All(new[] { "pe-e2", "as-ghosts-pe-e2" }, item => Assert.False(chronicle.Has(record, item), item));
        // What isn't an event stays while another app's item names it, and the person executing is told of both.
        Assert.True(chronicle.Has(record, "org-daily-wave"));
        async Task<List<(string Code, string Message)>> Notes(string among)
        {
            var preview = (await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/executions/preview"))!;
            // Whatever stops it, the preview doesn't offer the execution.
            Assert.Equal(preview["stops"]!.AsArray().Count == 0, (bool)preview["canExecute"]!);
            return preview[among]!.AsArray().Select(w => ((string)w!["code"]!, (string)w["message"]!)).Where(w => w.Item1.StartsWith("RECORD_", StringComparison.Ordinal)).ToList();
        }
        var kept = Assert.Single(await Notes("warnings")).Message;
        Assert.All(new[] { "Daily Wave", "ghosts", "per-npc" }, word => Assert.Contains(word, kept));
        // Chronicle wouldn't seed an execution from a record that names what isn't there: it stops the execution.
        var names = Assert.Single(await Notes("stops"));
        Assert.Equal("RECORD_NAMES_REMOVED", names.Code);
        Assert.All(new[] { "Ransom note", "ghosts", "pe-follow-up" }, word => Assert.Contains(word, names.Message));

        // Execute reads the record again and refuses first, with the finding, before anything else is asked for.
        chronicle.Calls.Clear();
        var stopped = await PostExecution(client, id);
        var why = await Body(stopped);
        Assert.Equal((HttpStatusCode.Conflict, "CHECKS_STOPPED"), (stopped.StatusCode, (string)why["code"]!));
        Assert.Equal("RECORD_NAMES_REMOVED", (string)Assert.Single(why["findings"]!.AsArray())!["code"]!);
        Assert.Contains("putting the event back on the timeline", (string)why["message"]!);
        Assert.DoesNotContain(chronicle.Calls, c => c.EndsWith("/executions", StringComparison.Ordinal));

        // The record is read again only if that is quick: with the scenario's turn taken, or Chronicle slow, the
        // preview answers with the stop as it was last found, and the record isn't marked as failed.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        using (await app.Services.GetRequiredService<MissionControl.Api.Infrastructure.KeyedLocks>().Hold(MissionControl.Api.Infrastructure.KeyedLocks.Scenario(id), CancellationToken.None))
            Assert.Single(await Notes("stops").WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(2));
        chronicle.Delay = TimeSpan.FromSeconds(30);
        Assert.Single(await Notes("stops").WaitAsync(TimeSpan.FromSeconds(20)));
        chronicle.Delay = TimeSpan.Zero;
        Assert.Equal(("synced", null), ((string)(await ChronicleOf(client, id))["state"]!, (string?)(await ChronicleOf(client, id))["error"]));

        // The other app lets go of both, and tells nobody. The preview reads the record again while it has a stop from
        // it, so the stop doesn't outlive its cause: Daily Wave goes too, and nothing of the record is left to show.
        var latest = chronicle.Entries(record).ToLookup(e => (string)e["itemId"]!, e => (string)e["id"]!);
        chronicle.Publish(record, "intent", new JsonObject { ["kind"] = "plannedEvent", ["id"] = "pe-follow-up", ["title"] = "Follow-up call" }, "ghosts", latest["pe-follow-up"].Last());
        chronicle.Publish(record, "world", new JsonObject { ["kind"] = "persona", ["id"] = "per-npc", ["name"] = "Sam Reyes", ["origin"] = "generated" }, "ghosts", latest["per-npc"].Last());
        Assert.Empty(await Notes("stops"));
        Assert.Empty(await Notes("warnings"));
        Assert.False(chronicle.Has(record, "org-daily-wave"));
        // A reference Mission Control doesn't know of is Chronicle's to find: Execute passes its findings on, in words.
        chronicle.Before = r => r.Method == HttpMethod.Post && r.RequestUri!.AbsolutePath.EndsWith("/executions", StringComparison.Ordinal)
            ? FakeChronicle.Json("""{"code":"INVALID_CHRONICLE","findings":[{"severity":"error","code":"UNRESOLVED_REFERENCE","message":"'per-npc' names 'org-x', which isn't in the Chronicle."}]}""", (HttpStatusCode)422)
            : null;
        var refused = await PostExecution(client, id);
        var said = await Body(refused);
        Assert.Equal((HttpStatusCode.Conflict, "SCENARIO_RECORD_REFUSED"), (refused.StatusCode, (string)said["code"]!));
        Assert.All(new[] { "names something that is no longer there", "'per-npc' names 'org-x'" }, word => Assert.Contains(word, (string)said["message"]!));
        chronicle.Before = null;
        (await PostExecution(client, id)).EnsureSuccessStatusCode();
        Assert.All(new[] { "pe-e2", "org-daily-wave" }, item => Assert.False(chronicle.Has("harbor-blackout-x1", item), item));
        Assert.True(chronicle.Has("harbor-blackout-x1", "pe-follow-up"));
    }

    [Fact]
    public async Task An_event_another_app_revised_still_goes_when_the_designer_takes_it_off_and_an_event_of_that_apps_own_stays()
    {
        using var factory = new ApiFactory { ChronicleSync = true };
        var chronicle = new FakeChronicle();
        using var app = With(factory, chronicle);
        var client = ApiFactory.SignedIn(app);
        var id = await CreateScenario(client);
        SetStage(app, id, ScenarioTypeOf(TabletopType).LastStage);
        (await Put(client, id, "keyEvents", new { value = new[] { "Phishing email", "Ransom note" } })).EnsureSuccessStatusCode();
        await Flushed(app);
        // Another app gives the second event a time, takes it, and plans an event of its own.
        const string record = "harbor-blackout";
        var revised = (JsonObject)chronicle.Item(record, "pe-e2").DeepClone();
        revised["offset"] = "00:45:00";
        chronicle.Publish(record, "intent", revised, "ghosts", (string)chronicle.Entries(record).Last(e => (string?)e["itemId"] == "pe-e2")["id"]!);
        chronicle.Publish(record, "asBuilt", new JsonObject { ["kind"] = "assignment", ["id"] = "as-ghosts-pe-e2", ["of"] = "pe-e2", ["by"] = "ghosts", ["state"] = "confirmed" }, "ghosts");
        chronicle.Publish(record, "intent", new JsonObject { ["kind"] = "plannedEvent", ["id"] = "pe-ghosts-own", ["title"] = "Background mail" }, "ghosts");

        (await Put(client, id, "keyEvents", new { value = new[] { "Phishing email" } })).EnsureSuccessStatusCode();
        await Flushed(app);

        Assert.All(new[] { "pe-e2", "as-ghosts-pe-e2" }, item => Assert.False(chronicle.Has(record, item), item));
        Assert.All(new[] { "pe-e1", "pe-ghosts-own" }, item => Assert.True(chronicle.Has(record, item), item));
        (await PostExecution(client, id)).EnsureSuccessStatusCode();
        Assert.False(chronicle.Has("harbor-blackout-x1", "pe-e2"));
    }

    [Fact]
    public async Task A_rename_a_new_description_or_a_newer_scenario_type_version_reaches_the_record_itself_and_the_next_execution()
    {
        using var factory = new ApiFactory { ChronicleSync = true };
        var chronicle = new FakeChronicle();
        using var app = With(factory, chronicle);
        var client = ApiFactory.SignedIn(app);
        // A scenario type of its own, so a newer version of it can be published.
        object Type(string question) => new
        {
            id = "drill", version = "0.0.0", name = "Drill", topology = false, drafts = Array.Empty<object>(),
            stages = new object[] { new { number = 0, title = "Plan", questions = new[] { new { id = "intent", text = question, why = "w", answer = "text", path = "/engagement/intent" } } } }
        };
        async Task Publish(object type)
        {
            (await client.PutAsJsonAsync("/api/admin/scenario-types/drill", type)).EnsureSuccessStatusCode();
            (await client.PostAsync("/api/admin/scenario-types/drill/publish", null)).EnsureSuccessStatusCode();
        }
        (await client.PostAsJsonAsync("/api/admin/scenario-types", new { name = "Drill" })).EnsureSuccessStatusCode();
        await Publish(Type("What is it for?"));
        var id = await CreateScenario(client, "Harbor Blackout", "drill");
        await Flushed(app);
        var first = (string)chronicle.Records["harbor-blackout"]["scenarioType"]!["version"]!;
        Assert.Equal("Harbor Blackout", (string)chronicle.Records["harbor-blackout"]["name"]!);

        (await client.PutAsJsonAsync($"/api/scenarios/{id}/name", new { name = "Harbor Blackout II" })).EnsureSuccessStatusCode();
        (await Put(client, id, "intent", new { value = "Practise the first hour." })).EnsureSuccessStatusCode();
        await Publish(Type("What is the drill for?"));
        (await client.PostAsJsonAsync($"/api/scenarios/{id}/scenario-type-update", new { version = "0.2.0" })).EnsureSuccessStatusCode();
        await Flushed(app);

        var record = chronicle.Records["harbor-blackout"];
        Assert.Equal(("Harbor Blackout II", "Practise the first hour."), ((string)record["name"]!, (string)record["description"]!));
        Assert.Equal(("0.1.0", "0.2.0"), (first, (string)record["scenarioType"]!["version"]!));
        Assert.Equal("synced", (string)(await ChronicleOf(client, id))["state"]!);
        (await PostExecution(client, id)).EnsureSuccessStatusCode();
        Assert.Equal((string)record["scenarioType"]!["version"]!, (string)chronicle.Records["harbor-blackout-x1"]["scenarioType"]!["version"]!);

        // With nothing of it changed, the record's header isn't written again.
        chronicle.Calls.Clear();
        await Synced(app, id);
        Assert.DoesNotContain(chronicle.Calls, c => c.EndsWith("/header", StringComparison.Ordinal));
    }

    /// <summary>Keeps what was logged as a warning.</summary>
    private sealed class Warnings : Microsoft.Extensions.Logging.ILoggerProvider, Microsoft.Extensions.Logging.ILogger
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Said { get; } = [];
        public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => logLevel == Microsoft.Extensions.Logging.LogLevel.Warning;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == Microsoft.Extensions.Logging.LogLevel.Warning)
                Said.Enqueue(formatter(state, exception));
        }
        public void Dispose() { }
    }

    [Fact]
    public async Task A_rename_an_older_Chronicle_cant_take_is_still_synced_and_says_so_in_the_status_and_once_in_the_log()
    {
        using var factory = new ApiFactory { ChronicleSync = true };
        // A Chronicle from before a record's name could be set: it answers 404 on that route.
        var chronicle = new FakeChronicle { HasHeaderRoute = false };
        var warnings = new Warnings();
        using var app = With(factory, chronicle).WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<Microsoft.Extensions.Logging.ILoggerProvider>(warnings)));
        var client = ApiFactory.SignedIn(app);
        var id = await CreateScenario(client);
        await Flushed(app);
        Assert.Null((await ChronicleOf(client, id))["note"]);

        (await client.PutAsJsonAsync($"/api/scenarios/{id}/name", new { name = "Harbor Blackout II" })).EnsureSuccessStatusCode();
        await Flushed(app);
        SetStage(app, id, ScenarioTypeOf(TabletopType).Find("keyEvents")!.Value.Stage);
        (await Put(client, id, "keyEvents", new { value = new[] { "Phishing email" } })).EnsureSuccessStatusCode();
        await Flushed(app);

        // The items are written and the sync isn't failed, but the record's name is the old one, and that is said.
        Assert.True(chronicle.Has("harbor-blackout", "pe-e1"));
        Assert.Equal("Harbor Blackout", (string)chronicle.Records["harbor-blackout"]["name"]!);
        var status = await ChronicleOf(client, id);
        Assert.Equal("synced", (string)status["state"]!);
        Assert.Null(status["error"]);
        Assert.All(new[] { "name", "scenario type", "older" }, word => Assert.Contains(word, (string)status["note"]!));
        Assert.Contains((await client.GetFromJsonAsync<JsonArray>("/api/scenarios"))!, s => (string?)s!["chronicle"]?["note"] is not null);
        // Once for the scenario, however many writes found it so.
        Assert.Single(warnings.Said, w => w.Contains("older", StringComparison.Ordinal) && w.Contains("harbor-blackout", StringComparison.Ordinal));
        // The person executing is told too, and isn't stopped.
        var preview = (await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/executions/preview"))!;
        Assert.Contains(preview["warnings"]!.AsArray(), w => (string)w!["code"]! == "RECORD_HEADER_NOT_UPDATED");

        // A Chronicle that takes it: the name is set and the note goes.
        chronicle.HasHeaderRoute = true;
        await Synced(app, id);
        Assert.Equal("Harbor Blackout II", (string)chronicle.Records["harbor-blackout"]["name"]!);
        Assert.Null((await ChronicleOf(client, id))["note"]);
    }

    [Fact]
    public async Task With_Chronicle_down_creating_and_editing_still_work_and_the_record_catches_up_when_it_is_back()
    {
        using var factory = new ApiFactory { ChronicleSync = true };
        var chronicle = new FakeChronicle { Before = _ => FakeChronicle.Json("""{"title":"down"}""", HttpStatusCode.ServiceUnavailable) };
        using var app = With(factory, chronicle);
        var client = ApiFactory.SignedIn(app);

        var id = await CreateScenario(client);
        SetStage(app, id, ScenarioTypeOf(TabletopType).Find("keyEvents")!.Value.Stage);
        (await Put(client, id, "keyEvents", new { value = new[] { "Phishing email" } })).EnsureSuccessStatusCode();
        await Flushed(app);

        var waiting = await ChronicleOf(client, id);
        Assert.Equal("waiting", (string)waiting["state"]!);
        Assert.NotNull(waiting["error"]);
        Assert.Empty(chronicle.Records);

        // Back up: the retry, on its own, writes everything that was missed.
        chronicle.Before = null;
        await Until(async () => (string)(await ChronicleOf(client, id))["state"]! == "synced");
        Assert.True(chronicle.Has("harbor-blackout", "pe-e1"));
        Assert.Null((await ChronicleOf(client, id))["error"]);
    }

    [Fact]
    public async Task A_write_that_is_cancelled_part_way_leaves_the_scenario_marked_as_behind()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, chronicle);
        var client = ApiFactory.SignedIn(app);
        var id = await CreateScenario(client);
        SetStage(app, id, ScenarioTypeOf(TabletopType).Find("keyEvents")!.Value.Stage);
        await Synced(app, id);
        Assert.Equal("synced", (string)(await ChronicleOf(client, id))["state"]!);
        (await Put(client, id, "keyEvents", new { value = new[] { "Phishing email" } })).EnsureSuccessStatusCode();

        // The write is cancelled once it has begun talking to Chronicle, as when the API is stopped.
        using var stop = new CancellationTokenSource();
        chronicle.Before = _ =>
        {
            stop.Cancel();
            throw new OperationCanceledException(stop.Token);
        };
        using (var turn = await app.Services.GetRequiredService<MissionControl.Api.Infrastructure.KeyedLocks>().Hold(MissionControl.Api.Infrastructure.KeyedLocks.Scenario(id), CancellationToken.None))
        using (var scope = app.Services.CreateScope())
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                scope.ServiceProvider.GetRequiredService<MissionControl.Api.Infrastructure.ScenarioRecord>().Write(id, stop.Token));
        chronicle.Before = null;

        // Nothing was written, and the scenario doesn't say it was.
        Assert.False(chronicle.Has("harbor-blackout", "pe-e1"));
        Assert.Equal("off", (string)(await ChronicleOf(client, id))["state"]!);   // behind; "off" because this app writes only when asked
        using (var scope = app.Services.CreateScope())
            Assert.True(scope.ServiceProvider.GetRequiredService<MissionControl.Api.Infrastructure.BuilderDb>().Scenarios.Single(s => s.Id == id).ChroniclePending);

        await Synced(app, id);
        Assert.True(chronicle.Has("harbor-blackout", "pe-e1"));
        Assert.Equal("synced", (string)(await ChronicleOf(client, id))["state"]!);
    }

    [Fact]
    public async Task A_change_that_lands_while_the_record_is_written_keeps_it_marked_and_is_written_next()
    {
        using var factory = new ApiFactory { ChronicleSync = true };
        var chronicle = new FakeChronicle();
        using var app = With(factory, chronicle);
        var client = ApiFactory.SignedIn(app);
        var id = await CreateScenario(client);
        SetStage(app, id, ScenarioTypeOf(TabletopType).Find("keyEvents")!.Value.Stage);
        await Flushed(app);
        (await Put(client, id, "keyEvents", new { value = new[] { "Phishing email" } })).EnsureSuccessStatusCode();

        // The write stops in the middle; an answer is recorded; the write finishes.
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
        var write = Task.Run(() => Flushed(app));
        Assert.True(reached.Wait(TimeSpan.FromSeconds(30)));
        (await Put(client, id, "keyEvents", new { value = new[] { "Phishing email", "Ransom note" } })).EnsureSuccessStatusCode();
        chronicle.Before = null;
        go.Set();
        await write;

        // Written, without the answer that landed meanwhile, and so not yet as it stands.
        Assert.True(chronicle.Has("harbor-blackout", "pe-e1"));
        Assert.False(chronicle.Has("harbor-blackout", "pe-e2"));
        var status = await ChronicleOf(client, id);
        Assert.Equal(("waiting", null), ((string)status["state"]!, (string?)status["error"]));

        await Flushed(app);
        Assert.True(chronicle.Has("harbor-blackout", "pe-e2"));
        Assert.Equal("synced", (string)(await ChronicleOf(client, id))["state"]!);
    }

    [Fact]
    public async Task A_record_Chronicle_refuses_is_said_to_be_refused_with_its_reason_and_tried_again_slowly()
    {
        using var factory = new ApiFactory { ChronicleSync = true };
        var chronicle = new FakeChronicle { Before = _ => FakeChronicle.Json("""{"title":"The record names a side it doesn't have.","code":"REFERENCE_UNKNOWN"}""", (HttpStatusCode)422) };
        using var app = With(factory, chronicle);
        var client = ApiFactory.SignedIn(app);
        var id = await CreateScenario(client);
        await Flushed(app);

        var status = await ChronicleOf(client, id);
        Assert.Equal("refused", (string)status["state"]!);
        Assert.Contains("names a side", (string)status["error"]!);
        Assert.Equal("refused", (string)(await client.GetFromJsonAsync<JsonArray>("/api/scenarios"))![0]!["chronicle"]!["state"]!);
        Assert.True(PullTests.Schema.Evaluate(System.Text.Json.JsonSerializer.SerializeToElement(await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}"))).IsValid);

        // A Chronicle that is down is asked again in a twentieth of a second here; one that refused isn't.
        var asked = chronicle.Calls.Count;
        await Task.Delay(600);
        Assert.Equal(asked, chronicle.Calls.Count);

        // Not being reachable is another thing, and says so.
        chronicle.Before = _ => FakeChronicle.Json("""{"title":"down"}""", HttpStatusCode.ServiceUnavailable);
        (await client.PutAsJsonAsync($"/api/scenarios/{id}/name", new { name = "Harbor Blackout II" })).EnsureSuccessStatusCode();
        await Flushed(app);
        Assert.Equal("waiting", (string)(await ChronicleOf(client, id))["state"]!);

        chronicle.Before = null;
        await Until(async () => (string)(await ChronicleOf(client, id))["state"]! == "synced");
        Assert.Null((await ChronicleOf(client, id))["error"]);
    }

    [Fact]
    public async Task A_scenario_whose_scenario_type_isnt_published_here_says_why_its_record_isnt_written()
    {
        using var factory = new ApiFactory { ChronicleSync = true };
        var chronicle = new FakeChronicle();
        using var app = With(factory, chronicle);
        var client = ApiFactory.SignedIn(app);
        var id = await CreateScenario(client);
        await Flushed(app);
        // Its scenario type's version is no longer published here, and its record is behind.
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MissionControl.Api.Infrastructure.BuilderDb>();
            var scenario = db.Scenarios.Single(s => s.Id == id);
            (scenario.ScenarioTypeVersion, scenario.ChroniclePending) = ("0.0.1-gone", true);
            db.SaveChanges();
        }
        app.Services.GetRequiredService<MissionControl.Api.Infrastructure.ChronicleSync>().Request(id);
        chronicle.Calls.Clear();

        await Flushed(app);

        // Not "waiting" with no reason: waiting won't mend it, and the status says what is wrong.
        var status = (await client.GetFromJsonAsync<JsonArray>("/api/scenarios"))![0]!["chronicle"]!;
        Assert.Equal("refused", (string)status["state"]!);
        Assert.Contains("isn't published here", (string)status["error"]!);
        Assert.Empty(chronicle.Calls);
    }

    [Theory]
    [InlineData(400, true)]
    [InlineData(403, true)]
    [InlineData(422, true)]
    [InlineData(408, false)]
    [InlineData(429, false)]
    [InlineData(502, false)]
    [InlineData(503, false)]
    public void Only_an_answer_that_says_no_is_a_refusal(int status, bool refused) =>
        Assert.Equal(refused, MissionControl.Api.Infrastructure.ScenarioRecord.Refused(new MissionControl.Api.Infrastructure.ChronicleException(status, "x")));

    [Fact]
    public async Task At_startup_every_scenario_whose_record_is_behind_is_written()
    {
        var database = Path.Combine(Path.GetTempPath(), $"sb-sync-{Guid.NewGuid():N}.db");
        void On(IWebHostBuilder b) => b.UseSetting("ConnectionStrings:Builder", $"Data Source={database};Pooling=false");
        // Nothing reaches Chronicle: the scenario is made, its record isn't.
        using (var factory = new ApiFactory())
        using (var before = factory.WithWebHostBuilder(On))
            await CreateScenario(ApiFactory.SignedIn(before));

        var chronicle = new FakeChronicle();
        using (var factory = new ApiFactory { ChronicleSync = true })
        using (var app = With(factory, chronicle).WithWebHostBuilder(On))
        {
            var client = ApiFactory.SignedIn(app);
            await Flushed(app);

            Assert.True(chronicle.Records.ContainsKey("harbor-blackout"));
            Assert.Equal("synced", (string)(await ChronicleOf(client, 1))["state"]!);
        }
        File.Delete(database);
    }

    /// <summary>Fails the first commit after it is armed, once the commit has happened: the process stopping right after a save.</summary>
    [Fact]
    public async Task At_startup_a_scenario_whose_records_notes_were_never_worked_out_is_written_again()
    {
        var database = Path.Combine(Path.GetTempPath(), $"sb-sync-{Guid.NewGuid():N}.db");
        void On(IWebHostBuilder b) => b.UseSetting("ConnectionStrings:Builder", $"Data Source={database};Pooling=false");
        var chronicle = new FakeChronicle();
        using (var factory = new ApiFactory { ChronicleSync = true })
        using (var before = With(factory, chronicle).WithWebHostBuilder(On))
        {
            await CreateScenario(ApiFactory.SignedIn(before));
            await Flushed(before);
            // As a scenario synced before notes were kept: written, not behind, and no note of what its record shows.
            using var scope = before.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MissionControl.Api.Infrastructure.BuilderDb>();
            var scenario = db.Scenarios.Single();
            Assert.False(scenario.ChroniclePending);
            scenario.ChronicleNotes = null;
            db.SaveChanges();
        }
        chronicle.Calls.Clear();

        using (var factory = new ApiFactory { ChronicleSync = true })
        using (var app = With(factory, chronicle).WithWebHostBuilder(On))
        {
            await Flushed(app);

            Assert.NotEmpty(chronicle.Calls);
            using var scope = app.Services.CreateScope();
            Assert.NotNull(scope.ServiceProvider.GetRequiredService<MissionControl.Api.Infrastructure.BuilderDb>().Scenarios.Single().ChronicleNotes);
        }
        File.Delete(database);
    }

    private sealed class StopsAfterCommit : Microsoft.EntityFrameworkCore.Diagnostics.DbTransactionInterceptor
    {
        public bool Armed { get; set; }

        public override Task TransactionCommittedAsync(System.Data.Common.DbTransaction transaction, Microsoft.EntityFrameworkCore.Diagnostics.TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (!Armed)
                return Task.CompletedTask;
            Armed = false;
            throw new InvalidOperationException("The process stopped here.");
        }
    }

    [Fact]
    public async Task An_answer_saved_just_before_the_process_stops_is_written_at_the_next_startup()
    {
        var database = Path.Combine(Path.GetTempPath(), $"sb-sync-{Guid.NewGuid():N}.db");
        void On(IWebHostBuilder b) => b.UseSetting("ConnectionStrings:Builder", $"Data Source={database};Pooling=false");
        var chronicle = new FakeChronicle();
        var stops = new StopsAfterCommit();
        using (var factory = new ApiFactory { ChronicleSync = true })
        using (var app = With(factory, chronicle).WithWebHostBuilder(b =>
        {
            On(b);
            b.ConfigureTestServices(s => Microsoft.Extensions.DependencyInjection.EntityFrameworkServiceCollectionExtensions.ConfigureDbContext<MissionControl.Api.Infrastructure.BuilderDb>(s, o => o.AddInterceptors(stops)));
        }))
        {
            var client = ApiFactory.SignedIn(app);
            var id = await CreateScenario(client);
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<MissionControl.Api.Infrastructure.BuilderDb>();
                db.Scenarios.Single(s => s.Id == id).Stage = ScenarioTypeOf(TabletopType).Find("keyEvents")!.Value.Stage;
                db.SaveChanges();
            }
            await Flushed(app);
            Assert.Equal("synced", (string)(await ChronicleOf(client, id))["state"]!);

            // The answer is committed, and nothing after the commit happens: no reply, and nothing queued in memory.
            stops.Armed = true;
            Assert.Equal(HttpStatusCode.InternalServerError, (await Put(client, id, "keyEvents", new { value = new[] { "Phishing email" } })).StatusCode);
            Assert.False(stops.Armed);
            Assert.Contains((await Progress(client, id))["answered"]!.AsArray(), a => (string)a!["id"]! == "keyEvents");
            Assert.False(chronicle.Has("harbor-blackout", "pe-e1"));
        }

        using (var factory = new ApiFactory { ChronicleSync = true })
        using (var app = With(factory, chronicle).WithWebHostBuilder(On))
        {
            await Flushed(app);

            Assert.True(chronicle.Has("harbor-blackout", "pe-e1"));
            Assert.Equal("synced", (string)(await ChronicleOf(ApiFactory.SignedIn(app), 1))["state"]!);
        }
        File.Delete(database);
    }

    [Fact]
    public async Task Nobody_releases_or_publishes_a_scenario_any_more()
    {
        using var factory = new ApiFactory();
        var client = factory.Client();
        var id = await CreateScenario(client);

        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/scenarios/{id}/release", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/scenarios/{id}/chronicle", null)).StatusCode);
    }

    [Fact]
    public async Task A_scenario_is_building_until_its_last_stages_gate_passes_then_ready_to_execute()
    {
        using var factory = new ApiFactory();
        var client = factory.Client();
        var id = await CreateScenario(client);
        var tabletop = ScenarioTypeOf(TabletopType);
        async Task<string> Listed() => (string)(await client.GetFromJsonAsync<JsonArray>("/api/scenarios"))![0]!["status"]!;
        Assert.Equal("building", await Listed());

        // On its last stage with a question still open: building.
        await ReachStage(client, id, tabletop.LastStage);
        Assert.Equal("building", await Listed());

        await AnswerStage(client, id, tabletop.LastStage);
        foreach (var draft in tabletop.Drafts.Where(d => d.DueAfterStage == tabletop.LastStage))
            (await Draft(client, id, "Written.", draft.Field)).EnsureSuccessStatusCode();
        Assert.True((bool)(await Progress(client, id))["gate"]!["passes"]!);
        Assert.Equal("ready", await Listed());
        Assert.Equal("ready", (string)(await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}"))!["status"]!);
    }

    [Fact]
    public async Task An_event_just_added_can_be_given_to_exercise_control_at_once()
    {
        using var factory = new ApiFactory { ChronicleSync = true };
        var chronicle = new FakeChronicle();
        using var app = With(factory, chronicle);
        var client = ApiFactory.SignedIn(app);
        var id = await CreateScenario(client);
        SetStage(app, id, ScenarioTypeOf(TabletopType).Find("keyEvents")!.Value.Stage);
        (await Put(client, id, "keyEvents", new { value = new[] { "Phishing email" } })).EnsureSuccessStatusCode();

        // Nothing has been written yet: giving the event brings the record up to date first.
        var given = await client.PostAsJsonAsync($"/api/scenarios/{id}/timeline/pe-e1/excon", new { });

        Assert.Equal(HttpStatusCode.OK, given.StatusCode);
        Assert.Equal("excon", (string)chronicle.Item("harbor-blackout", "as-excon-pe-e1")["by"]!);
    }
}
