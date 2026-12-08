// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ScenarioBuilder.Api.Domain;
using ScenarioBuilder.Api.Infrastructure;
using static ScenarioBuilder.Api.Tests.TestApi;

namespace ScenarioBuilder.Api.Tests;

/// <summary>The timeline answer: structured events and plain strings side by side, their stable ids, and what they become.</summary>
public class TimelineEventTests
{
    private static readonly int EventsStage = ScenarioTypeOf(TabletopType).Find("keyEvents")!.Value.Stage;

    private static readonly object Phish = new
    {
        title = "Phishing email reaches the help desk", phase = "Initial access", offset = "00:10", channel = "email", from = "IT Support",
        to = new[] { "Help desk" }, content = "Your mailbox is full. Click here.", expectedResponse = "The help desk reports it.", objectiveIds = new[] { "O1" }
    };

    private static async Task<(HttpClient Owner, int Id)> Tabletop(WebApplicationFactory<Program> app, ApiFactory factory)
    {
        var owner = ApiFactory.SignedIn(app);
        var id = await CreateScenario(owner);
        SetStage(factory, id, EventsStage);
        return (owner, id);
    }

    private static async Task<JsonArray> Stored(HttpClient owner, int id) =>
        (await Progress(owner, id))["answered"]!.AsArray().Single(a => (string)a!["id"]! == "keyEvents")!["value"]!.AsArray();

    [Fact]
    public async Task Events_and_plain_strings_are_taken_side_by_side_and_each_gets_an_id()
    {
        using var factory = new ApiFactory();
        var (owner, id) = await Tabletop(factory, factory);

        var put = await Put(owner, id, "keyEvents", new { value = new object[] { Phish, "The press calls", new { title = "Systems restored", offset = "1h30m" } } });

        put.EnsureSuccessStatusCode();
        var stored = await Stored(owner, id);
        Assert.Equal(["E1", "E2", "E3"], stored.Select(e => (string)e!["id"]!));
        Assert.Equal(("00:10:00", "email", "Initial access"), ((string)stored[0]!["offset"]!, (string)stored[0]!["channel"]!, (string)stored[0]!["phase"]!));
        Assert.Equal(["Help desk"], stored[0]!["to"]!.AsArray().Select(t => (string)t!));
        Assert.Equal(2, stored[1]!.AsObject().Count);   // a plain string: an id and a title
        Assert.Equal("01:30:00", (string)stored[2]!["offset"]!);

        var doc = (await owner.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}"))!;
        var events = doc["scenario"]!["keyEvents"]!.AsArray();
        Assert.Equal(("E1", "Phishing email reaches the help desk", "Phishing email reaches the help desk", "excon"),
            ((string)events[0]!["id"]!, (string)events[0]!["title"]!, (string)events[0]!["text"]!, (string)events[0]!["visibility"]!));
        Assert.Equal("The help desk reports it.", (string)events[0]!["expectedResponse"]!);
        var schema = PullTests.Schema;
        using var parsed = JsonDocument.Parse(doc.ToJsonString());
        var result = schema.Evaluate(parsed.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
        Assert.True(result.IsValid, string.Join("; ", (result.Details ?? []).Where(d => d.Errors is not null).SelectMany(d => d.Errors!.Select(e => $"{d.InstanceLocation}: {e.Value}"))));
    }

    [Fact]
    public async Task Ids_are_stable_when_events_are_reordered_retitled_by_id_removed_or_given_as_strings_again()
    {
        using var factory = new ApiFactory();
        var (owner, id) = await Tabletop(factory, factory);
        (await Put(owner, id, "keyEvents", new { value = new[] { "Alpha", "Bravo", "Charlie" } })).EnsureSuccessStatusCode();

        // Reordered as strings: each keeps its id by its title. Bravo goes; Delta is new and takes a number nobody had.
        (await Put(owner, id, "keyEvents", new { value = new[] { "Charlie", "Delta", "Alpha" } })).EnsureSuccessStatusCode();
        var stored = await Stored(owner, id);
        Assert.Equal([("E3", "Charlie"), ("E4", "Delta"), ("E1", "Alpha")], stored.Select(e => ((string)e!["id"]!, (string)e["title"]!)));

        // An event that says its id keeps it whatever its title becomes.
        (await Put(owner, id, "keyEvents", new { value = new object[] { new { id = "E4", title = "Delta, renamed" }, "Alpha", "Echo" } })).EnsureSuccessStatusCode();
        stored = await Stored(owner, id);
        Assert.Equal([("E4", "Delta, renamed"), ("E1", "Alpha"), ("E5", "Echo")], stored.Select(e => ((string)e!["id"]!, (string)e["title"]!)));
    }

    [Theory]
    [InlineData("""[{"title":"A","offset":"soon"}]""", "offset")]
    [InlineData("""[{"title":"A","colour":"red"}]""", "colour")]
    [InlineData("""[{"id":"E1","title":"A"},{"id":"E1","title":"B"}]""", "twice")]
    [InlineData("""[{"id":"E_1","title":"A"},{"id":"E-1","title":"B"}]""", "differ only in punctuation")]
    [InlineData("""[{"phase":"Opening"}]""", "no title")]
    [InlineData("""[""]""", "empty")]
    [InlineData("""[{"title":"A","to":[1]}]""", "to")]
    [InlineData("""[]""", "list of events")]
    public async Task An_event_that_doesnt_fit_is_refused_saying_why(string value, string says)
    {
        using var factory = new ApiFactory();
        var (owner, id) = await Tabletop(factory, factory);

        var response = await Put(owner, id, "keyEvents", new { value = JsonNode.Parse(value) });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await Body(response);
        Assert.Equal("VALUE_INVALID", (string)error["code"]!);
        Assert.Contains(says, (string)error["message"]!);
    }

    [Theory]
    [InlineData("00:40", "00:40:00")]
    [InlineData("1:05:30", "01:05:30")]
    [InlineData("T+00:10", "00:10:00")]
    [InlineData("H+2:00", "02:00:00")]
    [InlineData("90m", "01:30:00")]
    [InlineData("1h30m", "01:30:00")]
    [InlineData("1.02:00:00", "1.02:00:00")]
    [InlineData("1d 02:00", "1.02:00:00")]
    public void Offsets_are_written_as_Chronicle_writes_them(string given, string written)
    {
        Assert.Equal(written, TimelineEvents.Offset(given, out var invalid));
        Assert.False(invalid);
    }

    [Fact]
    public async Task Each_event_becomes_a_planned_event_with_its_phase_offset_inject_expected_response_and_objectives()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddHttpClient("chronicle").ConfigurePrimaryHttpMessageHandler(() => chronicle)));
        var (owner, id) = await Tabletop(app, factory);
        (await Put(owner, id, "objectives", new { value = new[] { "Report phishing", "Brief the press" } })).EnsureSuccessStatusCode();
        (await Put(owner, id, "keyEvents", new { value = new object[] { Phish, "The press calls" } })).EnsureSuccessStatusCode();

        (await owner.PostAsync($"/api/scenarios/{id}/chronicle", null)).EnsureSuccessStatusCode();

        var phish = chronicle.Item("harbor-blackout", "pe-e1");
        Assert.Equal(("plannedEvent", "Phishing email reaches the help desk", "Initial access", "00:10:00", "excon"),
            ((string)phish["kind"]!, (string)phish["title"]!, (string)phish["phase"]!, (string)phish["offset"]!, (string)phish["visibility"]!));
        Assert.Equal(("email", "IT Support", "Your mailbox is full. Click here."),
            ((string)phish["inject"]!["channel"]!, (string)phish["inject"]!["from"]!, (string)phish["inject"]!["content"]!));
        Assert.Equal(["Help desk"], phish["inject"]!["to"]!.AsArray().Select(t => (string)t!));
        Assert.Equal("The help desk reports it.", (string)phish["expectedResponse"]!);
        Assert.Equal(["obj-o1"], phish["objectiveIds"]!.AsArray().Select(o => (string)o!));
        Assert.True(chronicle.Has("harbor-blackout", "obj-o1"));

        // A title alone still publishes: no inject, and after the event before it, having no time of its own.
        var press = chronicle.Item("harbor-blackout", "pe-e2");
        Assert.Equal("The press calls", (string)press["title"]!);
        Assert.Null(press["inject"]);
        Assert.Null(press["offset"]);
        Assert.Equal(["pe-e1"], press["after"]!.AsArray().Select(a => (string)a!));

        // Reordering publishes no new events: their ids, and so their planned events', are the same.
        var entries = chronicle.Entries("harbor-blackout").Count;
        (await Put(owner, id, "keyEvents", new { value = new object[] { "The press calls", Phish, new { title = "A call from the regulator", from = "The regulator", to = new[] { "Legal" } } } })).EnsureSuccessStatusCode();
        (await owner.PostAsync($"/api/scenarios/{id}/chronicle", null)).EnsureSuccessStatusCode();
        Assert.DoesNotContain(chronicle.Entries("harbor-blackout").Skip(entries), e => (string)e["op"]! == "add" && (string)e["itemId"]! is "pe-e1" or "pe-e2");

        // A sender and recipients alone are an inject too: who it is from and to reaches the record.
        var regulator = chronicle.Item("harbor-blackout", "pe-e3")["inject"]!;
        Assert.Equal(("other", "The regulator", "Legal", "A call from the regulator"),
            ((string)regulator["channel"]!, (string)regulator["from"]!, (string)regulator["to"]![0]!, (string)regulator["content"]!));
    }

    [Fact]
    public void An_id_prefix_too_long_to_number_is_refused_instead_of_searching_for_a_free_id_forever()
    {
        // The record cuts an id to 40 characters, so a 40-character prefix leaves no room for the number.
        var problem = TimelineEvents.Validate("keyEvents", JsonNode.Parse("""["One","Two"]"""), null, new string('p', 40), out _);

        Assert.Contains("too long", problem);
        Assert.Null(TimelineEvents.Validate("keyEvents", JsonNode.Parse("""["One","Two"]"""), null, "E", out var events));
        Assert.Equal(["E1", "E2"], events!.Select(e => (string)e!["id"]!));
    }

    [Fact]
    public void A_generated_id_skips_one_that_comes_to_an_id_already_in_the_record()
    {
        // E1- and E1 are both pe-e1 in the record, so the event without an id takes the next number.
        Assert.Null(TimelineEvents.Validate("keyEvents", JsonNode.Parse("""[{"id":"E1-","title":"Given"},"Numbered"]"""), null, "E", out var events));

        Assert.Equal(["E1-", "E2"], events!.Select(e => (string)e!["id"]!));
    }

    [Fact]
    public void Events_that_come_to_the_same_planned_event_are_numbered_in_the_timeline_as_they_are_in_the_record()
    {
        // A list question from before events had ids names each planned event by its text.
        var type = ScenarioTypeOf(TabletopType);
        var question = type.AllQuestions.First(q => q.Answer == AnswerType.Events) with { Answer = AnswerType.List, IdPrefix = null };
        var legacy = type with { Stages = [.. type.Stages.Select(s => s with { Questions = [.. s.Questions.Select(q => q.Id == question.Id ? question : q)] })] };
        var decision = new Decision { QuestionId = question.Id, Value = """["Status update","Status update"]""" };
        var record = JsonNode.Parse("""
            {"intent":[{"kind":"plannedEvent","id":"pe-status-update"},{"kind":"plannedEvent","id":"pe-status-update-2"}],
             "asBuilt":[{"kind":"assignment","id":"as-excon-pe-status-update-2","of":"pe-status-update-2","by":"excon","state":"confirmed"}]}
            """)!.AsObject();

        var events = Timeline.ForScenario(legacy, [decision], record, 2).Phases.SelectMany(p => p.Events).ToList();

        Assert.Equal(["pe-status-update", "pe-status-update-2"], events.Select(e => e.PlannedEventId));
        Assert.Empty(events[0].Assignments);
        Assert.Equal("excon", events[1].Assignments.Single().By);
    }

    [Fact]
    public async Task The_export_and_the_executive_brief_show_each_events_details()
    {
        using var factory = new ApiFactory();
        var (owner, id) = await Tabletop(factory, factory);
        (await Put(owner, id, "keyEvents", new { value = new object[] { Phish, "The press calls" } })).EnsureSuccessStatusCode();

        var markdown = (await owner.GetStringAsync($"/api/scenarios/{id}/export?format=markdown")).Replace("\r\n", "\n");
        Assert.Contains("  - **E1** Phishing email reaches the help desk (Initial access, at 00:10:00; email from IT Support to Help desk): Your mailbox is full. Click here. Expected: The help desk reports it. Objectives: O1.\n", markdown);
        Assert.Contains("  - **E2** The press calls\n", markdown);

        var brief = await owner.GetStringAsync($"/api/scenarios/{id}/documents/crucible-tabletop-basics/executive-brief?download=true");
        Assert.Contains("- **E1** 00:10:00 Phishing email reaches the help desk (Initial access). By email from IT Support to Help desk: Your mailbox is full. Click here.", brief);
        Assert.Contains("  Expected response: The help desk reports it.", brief);
        Assert.Contains("- **E2** The press calls", brief);
    }

    [Fact]
    public async Task A_list_of_strings_from_before_events_reads_as_events_and_an_update_stores_it_as_them()
    {
        using var factory = new ApiFactory();
        var owner = factory.Client();
        // A scenario type on which keyEvents was still a list, as every one was before events.
        var tabletop = ScenarioTypeOf(TabletopType);
        var old = tabletop with
        {
            Id = "old-tabletop", Version = "0.0.0", Name = "Old Tabletop",
            Stages = tabletop.Stages.Select(s => s with { Questions = s.Questions.Select(q => q.Id == "keyEvents" ? q with { Answer = AnswerType.List } : q).ToList() }).ToList()
        };
        (await owner.PostAsJsonAsync("/api/admin/scenario-types", new { name = "Old Tabletop" })).EnsureSuccessStatusCode();
        (await owner.PutAsJsonAsync("/api/admin/scenario-types/old-tabletop", JsonSerializer.SerializeToNode(old, ScenarioTypeCatalog.Json))).EnsureSuccessStatusCode();
        (await owner.PostAsync("/api/admin/scenario-types/old-tabletop/publish", null)).EnsureSuccessStatusCode();
        var id = await CreateScenario(owner, "Old Drill", "old-tabletop");
        SetStage(factory, id, EventsStage);
        (await Put(owner, id, "keyEvents", new { value = new[] { "Alpha", "Bravo" } })).EnsureSuccessStatusCode();
        var timeline = (await owner.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/timeline"))!;
        Assert.Equal(["pe-e1", "pe-e2"], timeline["phases"]![0]!["events"]!.AsArray().Select(e => (string)e!["plannedEventId"]!));

        // Version 0.2.0 asks for events: the preview carries the strings over, and the update stores them as events with the same ids.
        (await owner.PutAsJsonAsync("/api/admin/scenario-types/old-tabletop", JsonSerializer.SerializeToNode(tabletop with { Id = "old-tabletop", Version = "0.0.0", Name = "Old Tabletop" }, ScenarioTypeCatalog.Json))).EnsureSuccessStatusCode();
        (await owner.PostAsync("/api/admin/scenario-types/old-tabletop/publish", null)).EnsureSuccessStatusCode();
        var preview = (await owner.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/scenario-type-update"))!;
        Assert.Contains(preview["carried"]!.AsArray(), c => (string)c!["id"]! == "keyEvents");
        (await owner.PostAsJsonAsync($"/api/scenarios/{id}/scenario-type-update", new { version = "0.2.0" })).EnsureSuccessStatusCode();

        var stored = await Stored(owner, id);
        Assert.Equal([("E1", "Alpha"), ("E2", "Bravo")], stored.Select(e => ((string)e!["id"]!, (string)e["title"]!)));
    }
}
