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
        SetStage(factory, id, ScenarioTypeOf(TabletopType).Find("keyEvents")!.Value.Stage);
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
    public async Task With_Chronicle_down_creating_and_editing_still_work_and_the_record_catches_up_when_it_is_back()
    {
        using var factory = new ApiFactory { ChronicleSync = true };
        var chronicle = new FakeChronicle { Before = _ => FakeChronicle.Json("""{"title":"down"}""", HttpStatusCode.ServiceUnavailable) };
        using var app = With(factory, chronicle);
        var client = ApiFactory.SignedIn(app);

        var id = await CreateScenario(client);
        SetStage(factory, id, ScenarioTypeOf(TabletopType).Find("keyEvents")!.Value.Stage);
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
        SetStage(factory, id, ScenarioTypeOf(TabletopType).Find("keyEvents")!.Value.Stage);
        (await Put(client, id, "keyEvents", new { value = new[] { "Phishing email" } })).EnsureSuccessStatusCode();

        // Nothing has been written yet: giving the event brings the record up to date first.
        var given = await client.PostAsJsonAsync($"/api/scenarios/{id}/timeline/pe-e1/excon", new { });

        Assert.Equal(HttpStatusCode.OK, given.StatusCode);
        Assert.Equal("excon", (string)chronicle.Item("harbor-blackout", "as-excon-pe-e1")["by"]!);
    }
}
