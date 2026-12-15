// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using MissionControl.Api.Domain;
using static MissionControl.Api.Tests.TestApi;

namespace MissionControl.Api.Tests;

/// <summary>Execute is the one gate: what it is made from, what stops it, and the version it carries.</summary>
public partial class ExecutionTests
{
    private static readonly Finding BadTechnique = new("stop", "ATTACK_ID_UNKNOWN", "T9999 isn't an ATT&CK technique.", 2);

    /// <summary>A check that stops, on top of what the gate finds, as the structural checks will add.</summary>
    private static void Stop(WebApplicationFactory<Program> app, Finding? finding) =>
        app.Services.GetRequiredService<ExecuteChecks>().Findings = (scenarioType, scenario, decisions, enclave) =>
            [.. Ledger.Progress(scenarioType, scenario, decisions).Gate.Findings, .. finding is null ? Array.Empty<Finding>() : [finding]];

    private static async Task<JsonObject> Preview(HttpClient client, int scenario) =>
        (await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{scenario}/executions/preview"))!;

    [Fact]
    public void Only_a_check_that_stops_refuses_an_execution_not_an_open_question_or_a_missing_draft()
    {
        Finding[] findings =
        [
            new("stop", "QUESTION_OPEN", "'participants' is not answered.", 0),
            new("stop", "DRAFT_MISSING", "The executiveSummary draft isn't written yet.", 0),
            BadTechnique,
            new("warning", "EVENT_LATE", "An event is close to the end.", 2)
        ];

        Assert.Equal(["ATTACK_ID_UNKNOWN"], ExecuteGate.Stops(findings).Select(f => f.Code));
        Assert.Equal(["QUESTION_OPEN", "DRAFT_MISSING"], ExecuteGate.Lacks(findings).Select(f => f.Code));
        Assert.Equal(["EVENT_LATE"], ExecuteGate.Warnings(findings).Select(f => f.Code));
        Assert.Empty(ExecuteGate.Stops(findings.Take(2)));
    }

    [Fact]
    public async Task Making_an_execution_writes_the_scenario_to_Chronicle_first_even_one_still_building()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var client = ApiFactory.SignedIn(app);
        var id = await CreateScenario(client);
        SetStage(factory, id, ScenarioTypeOf(TabletopType).Find("keyEvents")!.Value.Stage);
        (await Put(client, id, "keyEvents", new { value = Events })).EnsureSuccessStatusCode();
        Assert.Empty(chronicle.Records);   // nothing has written it

        var preview = await Preview(client, id);
        Assert.Equal(("building", true, 1), ((string)preview["status"]!, (bool)preview["canExecute"]!, (int)preview["version"]!));
        Assert.Contains(preview["lacks"]!.AsArray(), f => (string)f!["code"]! == "QUESTION_OPEN");   // reported, and no bar
        Assert.Null(preview["previous"]);

        var execution = await Execute(client, id, HttpStatusCode.Created);

        Assert.Equal(1, (int)execution["scenarioVersion"]!);
        Assert.True(chronicle.Has("harbor-blackout", "pe-e1"));
        Assert.True(chronicle.Has("harbor-blackout-x1", "pe-e3"));
        Assert.Equal("synced", (string)(await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}"))!["chronicle"]!["state"]!);
    }

    [Fact]
    public async Task A_Chronicle_that_fails_refuses_the_execution()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle { Before = _ => FakeChronicle.Json("""{"title":"down"}""", HttpStatusCode.ServiceUnavailable) };
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var client = ApiFactory.SignedIn(app);
        var id = await CreateScenario(client);

        var refused = await client.PostAsJsonAsync($"/api/scenarios/{id}/executions", new { });

        Assert.Equal("CHRONICLE_FAILED", await Code(refused));
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>($"/api/scenarios/{id}/executions"))!);
    }

    [Fact]
    public async Task A_check_that_stops_refuses_the_execution_with_what_it_found()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app);
        Stop(app, BadTechnique);

        var preview = await Preview(client, id);
        Assert.False((bool)preview["canExecute"]!);
        Assert.Equal(["ATTACK_ID_UNKNOWN"], preview["stops"]!.AsArray().Select(f => (string)f!["code"]!));

        var refused = await client.PostAsJsonAsync($"/api/scenarios/{id}/executions", new { });
        var body = await Body(refused);
        Assert.Equal((HttpStatusCode.Conflict, "CHECKS_STOPPED"), (refused.StatusCode, (string)body["code"]!));
        Assert.Equal("T9999 isn't an ATT&CK technique.", (string)Assert.Single(body["findings"]!.AsArray())!["message"]!);
        Assert.False(chronicle.Records.ContainsKey("harbor-blackout-x1"));

        // Fixed, it executes.
        Stop(app, null);
        await Execute(client, id, HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_made_up_technique_in_an_answer_stops_the_execution_until_it_is_fixed()
    {
        // No stand-in for the checks here: the answer itself is what the real checks stop on.
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app);
        var tabletop = ScenarioTypeOf(TabletopType);
        SetStage(factory, id, Math.Max(tabletop.Find("keyEvents")!.Value.Stage, tabletop.Find("attackTechniques")!.Value.Stage));
        (await Put(client, id, "attackTechniques", new { value = new[] { "T1566 Phishing", "T9999 Made Up" } })).EnsureSuccessStatusCode();

        var preview = await Preview(client, id);
        Assert.False((bool)preview["canExecute"]!);
        Assert.Contains("ATTACK_UNKNOWN_TECHNIQUE", preview["stops"]!.AsArray().Select(f => (string)f!["code"]!));
        var refused = await client.PostAsJsonAsync($"/api/scenarios/{id}/executions", new { });
        Assert.Equal((HttpStatusCode.Conflict, "CHECKS_STOPPED"), (refused.StatusCode, await Code(refused)));
        Assert.Equal("building", (string)(await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}"))!["status"]!);
        // The made-up id never reaches Chronicle as a fact; the real one does.
        await Synced(app, id);
        var record = chronicle.Records["harbor-blackout"].ToJsonString();
        Assert.DoesNotContain("T9999", record);
        Assert.Contains("T1566", record);

        (await Put(client, id, "attackTechniques", new { value = new[] { "T1566 Phishing" } })).EnsureSuccessStatusCode();
        Assert.DoesNotContain("ATTACK_UNKNOWN_TECHNIQUE", (await Preview(client, id))["stops"]!.AsArray().Select(f => (string)f!["code"]!));
        await Execute(client, id, HttpStatusCode.Created);
    }

    [Fact]
    public async Task An_execution_based_on_what_changed_since_it_was_shown_is_refused_so_the_dialog_reloads()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app);
        var shown = (int)(await Preview(client, id))["basedOn"]!;

        // The assistant records an answer while the dialog is open.
        var agent = ApiFactory.SignedIn(app, agent: true);
        (await Put(agent, id, "objectives", new { value = new[] { "Report phishing" }, reason = "It is what the event trains." })).EnsureSuccessStatusCode();

        var refused = await client.PostAsJsonAsync($"/api/scenarios/{id}/executions", new { basedOn = shown });
        Assert.Equal((HttpStatusCode.Conflict, "VERSION_CHANGED"), (refused.StatusCode, await Code(refused)));
        Assert.False(chronicle.Records.ContainsKey("harbor-blackout-x1"));

        var now = (int)(await Preview(client, id))["basedOn"]!;
        Assert.True(now > shown);
        var execution = await Execute(client, id, HttpStatusCode.Created, new { basedOn = now });
        Assert.True(chronicle.Has("harbor-blackout-x1", "obj-o1"));
        Assert.Equal(1, (int)execution["scenarioVersion"]!);
    }

    [Fact]
    public async Task The_version_moves_on_only_when_an_execution_is_made_from_changed_content_and_the_preview_says_what_changed()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app);

        var first = await Execute(client, id, HttpStatusCode.Created);
        var second = await Execute(client, id, HttpStatusCode.Created);
        Assert.Equal((1, 1), ((int)first["scenarioVersion"]!, (int)second["scenarioVersion"]!));
        var unchanged = await Preview(client, id);
        Assert.Equal((1, 0), ((int)unchanged["version"]!, unchanged["changes"]!.AsArray().Count));
        Assert.Equal((int)second["id"]!, (int)unchanged["previous"]!["id"]!);

        // Two edits to one answer are one change: from what the last execution had to what there is now.
        (await Put(client, id, "keyEvents", new { value = Events.Take(2).ToArray() })).EnsureSuccessStatusCode();
        (await Put(client, id, "keyEvents", new { value = Events.Append(new { title = "Systems restored", phase = "Response", offset = "01:00" }).ToArray() })).EnsureSuccessStatusCode();
        // Handing decisions over isn't a change to the scenario.
        (await client.PutAsJsonAsync($"/api/scenarios/{id}/delegation", new { delegated = true })).EnsureSuccessStatusCode();

        var preview = await Preview(client, id);
        Assert.Equal(2, (int)preview["version"]!);
        var change = Assert.Single(preview["changes"]!.AsArray())!;
        Assert.Equal(("keyEvents", "answer", "dev", "person"), ((string)change["target"]!, (string)change["type"]!, (string)change["by"]!, (string)change["via"]!));
        Assert.Equal((3, 4), (change["before"]!.AsArray().Count, change["after"]!.AsArray().Count));
        Assert.NotNull(change["time"]);

        var third = await Execute(client, id, HttpStatusCode.Created, new { basedOn = (int)preview["basedOn"]! });
        Assert.Equal(2, (int)third["scenarioVersion"]!);
        Assert.True(chronicle.Has("harbor-blackout-x3", "pe-e4"));
        Assert.Equal(2, (int)(await client.GetFromJsonAsync<JsonArray>("/api/scenarios"))![0]!["version"]!);
        Assert.Equal(2, (int)(await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}"))!["version"]!);
        Assert.Empty((await Preview(client, id))["changes"]!.AsArray());
    }

    [Fact]
    public async Task The_assistant_reads_what_an_execution_would_be_made_from_and_still_never_makes_one()
    {
        using var factory = new ApiFactory();
        using var app = With(factory, new FakeServer());
        var (_, id) = await WithEvents(factory, app);
        var agent = ApiFactory.SignedIn(app, agent: true);

        Assert.True((bool)(await Preview(agent, id))["canExecute"]!);
        var refused = await agent.PostAsJsonAsync($"/api/scenarios/{id}/executions", new { });
        Assert.Equal((HttpStatusCode.Forbidden, "AGENT_CANNOT_EXECUTE"), (refused.StatusCode, await Code(refused)));
    }
}
