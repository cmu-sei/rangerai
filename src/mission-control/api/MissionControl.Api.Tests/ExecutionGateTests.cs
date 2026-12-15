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
        SetStage(app, id, ScenarioTypeOf(TabletopType).Find("keyEvents")!.Value.Stage);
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

        var refused = await PostExecution(client, id, new { });

        Assert.Equal("CHRONICLE_FAILED", await Code(refused));
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>($"/api/scenarios/{id}/executions"))!);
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
        SetStage(app, id, Math.Max(tabletop.Find("keyEvents")!.Value.Stage, tabletop.Find("attackTechniques")!.Value.Stage));
        (await Put(client, id, "attackTechniques", new { value = new[] { "T1566 Phishing", "T9999 Made Up" } })).EnsureSuccessStatusCode();

        var preview = await Preview(client, id);
        Assert.False((bool)preview["canExecute"]!);
        Assert.Contains("ATTACK_UNKNOWN_TECHNIQUE", preview["stops"]!.AsArray().Select(f => (string)f!["code"]!));
        var refused = await PostExecution(client, id, new { });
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
        var shown = (string)(await Preview(client, id))["basedOn"]!;

        // The assistant records an answer while the dialog is open.
        var agent = ApiFactory.SignedIn(app, agent: true);
        (await Put(agent, id, "objectives", new { value = new[] { "Report phishing" }, reason = "It is what the event trains." })).EnsureSuccessStatusCode();

        var refused = await PostExecution(client, id, new { basedOn = shown });
        Assert.Equal((HttpStatusCode.Conflict, "VERSION_CHANGED"), (refused.StatusCode, await Code(refused)));
        Assert.False(chronicle.Records.ContainsKey("harbor-blackout-x1"));

        var now = (string)(await Preview(client, id))["basedOn"]!;
        Assert.NotEqual(shown, now);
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

        var third = await Execute(client, id, HttpStatusCode.Created, new { basedOn = (string)preview["basedOn"]! });
        Assert.Equal(2, (int)third["scenarioVersion"]!);
        Assert.True(chronicle.Has("harbor-blackout-x3", "pe-e4"));
        Assert.Equal(2, (int)(await client.GetFromJsonAsync<JsonArray>("/api/scenarios"))![0]!["version"]!);
        Assert.Equal(2, (int)(await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}"))!["version"]!);
        Assert.Empty((await Preview(client, id))["changes"]!.AsArray());
    }

    [Fact]
    public async Task An_execution_is_refused_without_the_previews_basedOn()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app);

        foreach (var body in new object[] { new { }, new { name = "Night shift" }, new { basedOn = " " } })
        {
            var refused = await client.PostAsJsonAsync($"/api/scenarios/{id}/executions", body);
            var answer = await Body(refused);
            Assert.Equal((HttpStatusCode.BadRequest, "BASED_ON_REQUIRED"), (refused.StatusCode, (string)answer["code"]!));
            Assert.Contains($"/api/scenarios/{id}/executions/preview", (string)answer["message"]!);
        }
        Assert.False(chronicle.Records.ContainsKey("harbor-blackout-x1"));
        // One that names nothing is a scenario nobody was shown.
        Assert.Equal("VERSION_CHANGED", await Code(await client.PostAsJsonAsync($"/api/scenarios/{id}/executions", new { basedOn = "made-up" })));
    }

    [Fact]
    public async Task A_name_or_the_members_changed_while_the_dialog_is_open_refuses_the_execution()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app);

        // Each of these writes no answer, and each is something the execution's record is made from.
        Func<Task<HttpResponseMessage>>[] changes =
        [
            () => client.PutAsJsonAsync($"/api/scenarios/{id}/name", new { name = "Harbor Blackout II" }),
            () => client.PutAsJsonAsync($"/api/scenarios/{id}/members/ro", new { role = "Deployer" })
        ];
        foreach (var change in changes)
        {
            var shown = await BasedOn(client, id);
            (await change()).EnsureSuccessStatusCode();
            var refused = await PostExecution(client, id, new { basedOn = shown });
            Assert.Equal((HttpStatusCode.Conflict, "VERSION_CHANGED"), (refused.StatusCode, await Code(refused)));
            Assert.NotEqual(shown, await BasedOn(client, id));
        }
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>($"/api/scenarios/{id}/executions"))!);

        // Reading changes nothing, and neither does handing the decisions over.
        var before = await BasedOn(client, id);
        await Preview(client, id);
        (await client.PutAsJsonAsync($"/api/scenarios/{id}/delegation", new { delegated = true })).EnsureSuccessStatusCode();
        Assert.Equal(before, await BasedOn(client, id));
        await Execute(client, id, HttpStatusCode.Created, new { basedOn = before });
    }

    [Fact]
    public async Task A_network_changed_while_the_dialog_is_open_refuses_the_execution()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeServer();
        using var app = With(factory, grayspace);
        var (client, id) = await Ready(app);
        var shown = await BasedOn(client, id);

        var spec = (await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/enclave"))!["spec"]!.AsObject();
        spec["hosts"] = new JsonArray(new JsonObject { ["name"] = "web", ["image"] = "ubuntu-24.04-vm" });
        (await client.PutAsJsonAsync($"/api/scenarios/{id}/enclave", new { spec })).EnsureSuccessStatusCode();

        var refused = await PostExecution(client, id, new { basedOn = shown });
        Assert.Equal((HttpStatusCode.Conflict, "VERSION_CHANGED"), (refused.StatusCode, await Code(refused)));
        Assert.DoesNotContain(grayspace.Calls, c => c.Route == "POST /api/v1/deployments");
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>($"/api/scenarios/{id}/executions"))!);

        // Shown the network as it is, it executes; and the token it was shown still stands after its own save of the enclave.
        var made = await Start(client, id);
        Assert.Contains("\"web\"", SpecOf(app, (int)made["id"]!));
    }

    [Fact]
    public async Task An_answer_recorded_while_GraySpace_checks_the_network_is_not_executed_unseen()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeServer();
        var chronicle = new FakeChronicle();
        using var app = With(factory, grayspace, chronicle: chronicle);
        var (client, id) = await Ready(app);
        var question = ScenarioTypeOf(SmallUnitType).Stages[0].Questions[0];
        var shown = await BasedOn(client, id);

        // The assistant records an answer after the request's turn came and its gate and basedOn were checked: while
        // GraySpace is asked about the enclave, which takes seconds on a real one.
        var agent = ApiFactory.SignedIn(app, agent: true);
        var recorded = false;
        grayspace.OnCall = _ =>
        {
            if (recorded)
                return;
            recorded = true;
            Task.Run(() => Put(agent, id, question.Id, new { value = ValidValue(question), reason = "It fits." })).GetAwaiter().GetResult().EnsureSuccessStatusCode();
        };
        var refused = await PostExecution(client, id, new { basedOn = shown });
        grayspace.OnCall = null;

        Assert.True(recorded);
        Assert.Equal((HttpStatusCode.Conflict, "VERSION_CHANGED"), (refused.StatusCode, await Code(refused)));
        // Nothing that can't be undone was done: no record for an execution, no deployment, no execution.
        Assert.DoesNotContain(chronicle.Records.Keys, k => k.Contains("-x"));
        Assert.DoesNotContain(grayspace.Calls, c => c.Route == "POST /api/v1/deployments");
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>($"/api/scenarios/{id}/executions"))!);

        // Shown the answer, the person executes it, and the execution is made on that reading.
        var preview = await Preview(client, id);
        Assert.Contains(preview["changes"]!.AsArray(), c => (string)c!["target"]! == question.Id && (string)c["via"]! == "agent");
        await Start(client, id, new { basedOn = (string)preview["basedOn"]! });
    }

    [Fact]
    public async Task An_answer_recorded_while_the_scenarios_record_is_written_refuses_the_execution()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app);
        var shown = await BasedOn(client, id);

        // The assistant records an answer after the scenario was read for its record, while Chronicle is written to.
        var agent = ApiFactory.SignedIn(app, agent: true);
        var recorded = false;
        chronicle.Before = _ =>
        {
            if (!recorded)
            {
                recorded = true;
                Task.Run(() => Put(agent, id, "objectives", new { value = new[] { "Report phishing" }, reason = "It is what the event trains." })).GetAwaiter().GetResult().EnsureSuccessStatusCode();
            }
            return null;
        };
        var refused = await PostExecution(client, id, new { basedOn = shown });
        chronicle.Before = null;

        Assert.True(recorded);
        Assert.Equal((HttpStatusCode.Conflict, "VERSION_CHANGED"), (refused.StatusCode, await Code(refused)));
        Assert.DoesNotContain(chronicle.Records.Keys, k => k.Contains("-x"));
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>($"/api/scenarios/{id}/executions"))!);

        // Shown the answer, the person executes it.
        var preview = await Preview(client, id);
        Assert.Contains(preview["changes"]!.AsArray(), c => (string)c!["target"]! == "objectives");
        await Execute(client, id, HttpStatusCode.Created, new { basedOn = (string)preview["basedOn"]! });
        Assert.True(chronicle.Has("harbor-blackout-x1", "obj-o1"));
    }

    [Fact]
    public async Task What_the_record_newly_shows_refuses_the_execution_before_GraySpace_is_asked_and_says_it_was_the_record()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeServer();
        var chronicle = new FakeChronicle();
        using var app = With(factory, grayspace, chronicle: chronicle);
        var (client, id) = await Ready(app);
        SetStage(app, id, ScenarioTypeOf(SmallUnitType).LastStage);
        (await Put(client, id, "organizations", new { value = new[] { "Harbor Authority: friendly", "Daily Wave" } })).EnsureSuccessStatusCode();
        await Start(client, id);
        // Another app has a person in Daily Wave, and the designer takes Daily Wave out. Nobody has written the record
        // since, so the scenario holds no note of it and the preview has nothing to show.
        chronicle.Publish("harbor-blackout", "world", new JsonObject { ["kind"] = "persona", ["id"] = "per-npc", ["name"] = "Sam Reyes", ["organizationId"] = "org-daily-wave", ["origin"] = "generated" }, "ghosts");
        (await Put(client, id, "organizations", new { value = new[] { "Harbor Authority: friendly" } })).EnsureSuccessStatusCode();
        var shown = await Preview(client, id);
        Assert.DoesNotContain(shown["warnings"]!.AsArray(), w => (string)w!["code"]! == "RECORD_KEEPS_REMOVED");
        grayspace.Calls.Clear();

        var refused = await PostExecution(client, id, new { basedOn = (string)shown["basedOn"]! });

        // Refused on the record, in those words, with nothing asked of GraySpace and nothing saved there.
        var why = await Body(refused);
        Assert.Equal((HttpStatusCode.Conflict, "RECORD_CHANGED"), (refused.StatusCode, (string)why["code"]!));
        Assert.Contains("record", (string)why["message"]!);
        Assert.DoesNotContain("changed since you looked", (string)why["message"]!);
        Assert.Empty(grayspace.Calls);
        // The preview shows it now, and the execution is made from that.
        var next = await Preview(client, id);
        Assert.Contains(next["warnings"]!.AsArray(), w => (string)w!["code"]! == "RECORD_KEEPS_REMOVED");
        await Start(client, id, new { basedOn = (string)next["basedOn"]! });
    }

    [Fact]
    public async Task A_record_Chronicle_wouldnt_seed_an_execution_from_refuses_it_before_GraySpace_is_asked()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeServer();
        var chronicle = new FakeChronicle();
        using var app = With(factory, grayspace, chronicle: chronicle);
        var (client, id) = await Ready(app);
        await Start(client, id);
        // Another app's fact is known by an organization the record doesn't have: nothing Mission Control removed, so
        // it has no note of it, and only Chronicle's own check of the copy finds it.
        chronicle.Publish("harbor-blackout", "world", new JsonObject { ["kind"] = "fact", ["id"] = "f-rumour", ["text"] = "A rumour", ["knownBy"] = new JsonArray("org-x") }, "ghosts");
        grayspace.Calls.Clear();
        chronicle.Calls.Clear();

        var refused = await PostExecution(client, id);

        var why = await Body(refused);
        Assert.Equal((HttpStatusCode.Conflict, "SCENARIO_RECORD_REFUSED"), (refused.StatusCode, (string)why["code"]!));
        Assert.All(new[] { "f-rumour", "org-x" }, word => Assert.Contains(word, (string)why["message"]!));
        Assert.Empty(grayspace.Calls);
        Assert.DoesNotContain(chronicle.Calls, c => c.EndsWith("/executions", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_record_no_copy_can_be_made_of_refuses_the_execution_before_GraySpace_is_asked_with_the_rule_it_breaks()
    {
        using var factory = new ApiFactory();
        var grayspace = new FakeServer();
        var chronicle = new FakeChronicle();
        using var app = With(factory, grayspace, chronicle: chronicle);
        var (client, id) = await Ready(app);
        await Start(client, id);
        // Another app's planned event is before the start: Chronicle can't even make the copy an execution starts from.
        chronicle.Publish("harbor-blackout", "intent", new JsonObject { ["kind"] = "plannedEvent", ["id"] = "pe-early", ["title"] = "Early call", ["offset"] = "-00:05:00" }, "ghosts");
        grayspace.Calls.Clear();
        chronicle.Calls.Clear();

        var refused = await PostExecution(client, id);

        var why = await Body(refused);
        Assert.Equal((HttpStatusCode.Conflict, "SCENARIO_RECORD_REFUSED"), (refused.StatusCode, (string)why["code"]!));
        Assert.Contains("PLANNED_EVENT_OFFSET_NEGATIVE", (string)why["message"]!);
        Assert.Empty(grayspace.Calls);
        Assert.DoesNotContain(chronicle.Calls, c => c.EndsWith("/executions", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_preview_and_the_execution_agree_on_the_version_when_the_previous_execution_had_no_network()
    {
        using var factory = new ApiFactory();
        using var app = With(factory, new FakeServer());
        var (client, id) = await Ready(app);
        var first = await Start(client, id);
        // The previous execution was made when the scenario type had no topology.
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MissionControl.Api.Infrastructure.BuilderDb>();
            var run = db.Runs.Single(r => r.Id == (int)first["id"]!);
            (run.Network, run.Spec) = (false, "{}");
            db.SaveChanges();
        }

        var preview = await Preview(client, id);
        var second = await Start(client, id, new { basedOn = (string)preview["basedOn"]! });

        Assert.Equal((2, true), ((int)preview["version"]!, (bool)preview["networkChanged"]!));
        Assert.Equal(2, (int)second["scenarioVersion"]!);
    }

    [Fact]
    public async Task The_preview_and_the_execution_agree_on_the_version_when_making_it_repairs_the_enclave()
    {
        using var factory = new ApiFactory();
        using var app = With(factory, new FakeServer());
        var (client, id) = await Ready(app);
        var first = await Start(client, id);
        // The enclave, as the previous execution had it, has a host under a name GraySpace doesn't take: making an
        // execution renames it.
        var spec = (await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/enclave"))!["spec"]!.AsObject();
        spec["hosts"] = new JsonArray(new JsonObject { ["name"] = "Web Server", ["image"] = "ubuntu-24.04-vm" });
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MissionControl.Api.Infrastructure.BuilderDb>();
            db.Enclaves.Single(e => e.ScenarioId == id).Spec = spec.ToJsonString();
            db.Runs.Single(r => r.Id == (int)first["id"]!).Spec = spec.ToJsonString();
            db.SaveChanges();
        }

        var preview = await Preview(client, id);
        var second = await Start(client, id, new { basedOn = (string)preview["basedOn"]! });

        Assert.Contains("web-server", SpecOf(app, (int)second["id"]!));   // repaired
        Assert.Equal((1, false), ((int)preview["version"]!, (bool)preview["networkChanged"]!));
        Assert.Equal(1, (int)second["scenarioVersion"]!);
        // The repaired enclave is the stored one now, and the next execution has the same network.
        var next = await Preview(client, id);
        Assert.Equal((1, false), ((int)next["version"]!, (bool)next["networkChanged"]!));
    }

    [Fact]
    public async Task After_an_execution_from_before_its_edit_was_kept_the_version_moves_on_once()
    {
        using var factory = new ApiFactory();
        using var app = With(factory, new FakeServer());
        var (client, id) = await WithEvents(factory, app);
        var old = await Execute(client, id, HttpStatusCode.Created);
        // As an execution made before this was kept: which edits it had can't be told.
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MissionControl.Api.Infrastructure.BuilderDb>();
            db.Runs.Single(r => r.Id == (int)old["id"]!).ScenarioEdit = null;
            db.SaveChanges();
        }

        var preview = await Preview(client, id);
        var next = await Execute(client, id, HttpStatusCode.Created, new { basedOn = (string)preview["basedOn"]! });
        var after = await Execute(client, id, HttpStatusCode.Created);

        Assert.Equal((2, 0), ((int)preview["version"]!, preview["changes"]!.AsArray().Count));
        Assert.Equal((1, 2, 2), ((int)old["scenarioVersion"]!, (int)next["scenarioVersion"]!, (int)after["scenarioVersion"]!));
    }

    [Fact]
    public async Task Before_the_first_execution_the_preview_lists_everything_recorded_since_the_scenario_was_made()
    {
        using var factory = new ApiFactory();
        using var app = With(factory, new FakeServer());
        var (client, id) = await WithEvents(factory, app);
        var agent = ApiFactory.SignedIn(app, agent: true);
        (await Put(agent, id, "objectives", new { value = new[] { "Report phishing" }, reason = "It is what the event trains." })).EnsureSuccessStatusCode();

        var preview = await Preview(client, id);

        Assert.Null(preview["previous"]);
        var changes = preview["changes"]!.AsArray().Select(c => ((string)c!["target"]!, (string)c["via"]!, c["before"] is null)).ToList();
        // The name the scenario was made with is its first answer.
        Assert.Equal([("exerciseName", "person", true), ("keyEvents", "person", true), ("objectives", "agent", true)], changes);
        Assert.Equal(1, (int)preview["version"]!);

        // Once executed, the next preview starts from that execution.
        await Execute(client, id, HttpStatusCode.Created);
        Assert.Empty((await Preview(client, id))["changes"]!.AsArray());
    }

    [Fact]
    public async Task An_answer_changed_and_changed_back_is_no_change_and_no_new_version()
    {
        using var factory = new ApiFactory();
        using var app = With(factory, new FakeServer());
        var (client, id) = await WithEvents(factory, app);
        var first = await Execute(client, id, HttpStatusCode.Created);

        (await Put(client, id, "keyEvents", new { value = Events.Take(2).ToArray() })).EnsureSuccessStatusCode();
        (await Put(client, id, "keyEvents", new { value = Events })).EnsureSuccessStatusCode();

        // The list and the version agree: nothing to list, so the version stays.
        var preview = await Preview(client, id);
        Assert.Equal((0, 1), (preview["changes"]!.AsArray().Count, (int)preview["version"]!));
        var second = await Execute(client, id, HttpStatusCode.Created);
        Assert.Equal((1, 1), ((int)first["scenarioVersion"]!, (int)second["scenarioVersion"]!));
    }

    [Fact]
    public async Task The_preview_says_what_every_stage_still_lacks_and_the_open_stages_gate_is_as_it_was()
    {
        using var factory = new ApiFactory();
        using var app = With(factory, new FakeServer());
        var client = ApiFactory.SignedIn(app);
        var id = await CreateScenario(client);
        var tabletop = ScenarioTypeOf(TabletopType);
        var later = tabletop.Stages.Skip(1).SelectMany(s => s.Questions).Select(q => q.Id).ToList();
        Assert.NotEmpty(later);
        // Making the scenario answered its name; everything else is open.
        var answered = (await Progress(client, id))["answered"]!.AsArray().Select(a => (string)a!["id"]!).ToHashSet();
        bool Open(ScenarioTypeQuestion q) => !answered.Contains(q.Id);

        var preview = await Preview(client, id);

        // Every unanswered question of every stage, and every draft nobody wrote, though only stage 0 is open.
        var lacks = preview["lacks"]!.AsArray();
        Assert.Equal(tabletop.AllQuestions.Where(Open).Select(q => q.Id).Order(), lacks.Where(f => (string)f!["code"]! == "QUESTION_OPEN").Select(f => (string)f!["questionId"]!).Order());
        Assert.Equal(tabletop.Drafts.Count, lacks.Count(f => (string)f!["code"]! == "DRAFT_MISSING"));
        // Counted by stage, with each stage's title, so a dialog can say it in a line a stage.
        var byStage = preview["lacksByStage"]!.AsArray();
        Assert.Equal(tabletop.Stages.Select(s => (s.Number, s.Title, s.Questions.Count(Open), tabletop.Drafts.Count(d => d.DueAfterStage == s.Number))),
            byStage.Select(s => ((int)s!["stage"]!, (string)s["title"]!, (int)s["questions"]!, (int)s["drafts"]!)));
        Assert.True((bool)preview["canExecute"]!);   // reported, and no bar

        // What holds the open stage closed hasn't changed: its own questions, and nothing of a later stage.
        var held = (await Progress(client, id))["gate"]!["findings"]!.AsArray().Where(f => (string)f!["code"]! is "QUESTION_OPEN" or "DRAFT_MISSING").ToList();
        Assert.Equal(tabletop.Stages[0].Questions.Where(Open).Select(q => q.Id), held.Select(f => (string)f!["questionId"]!));
        Assert.DoesNotContain(held, f => later.Contains((string)f!["questionId"]!));

        // A stage with nothing left isn't listed.
        await AnswerStage(client, id, 0);
        foreach (var draft in tabletop.Drafts.Where(d => d.DueAfterStage == 0))
            (await Draft(client, id, "Written.", draft.Field)).EnsureSuccessStatusCode();
        Assert.DoesNotContain((await Preview(client, id))["lacksByStage"]!.AsArray(), s => (int)s!["stage"]! == 0);
    }

    [Fact]
    public async Task A_scenario_that_a_check_on_its_enclave_stops_is_building_wherever_its_status_is_shown()
    {
        // The scenario types, each making a host that the Hosts answer and the enclave disagree on a stop.
        var types = Directory.CreateTempSubdirectory("sb-types-").FullName;
        try
        {
            foreach (var file in Directory.GetFiles(ApiFactory.ScenarioTypesDirectory))
            {
                var type = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
                type["checks"] = new JsonObject { [ScenarioChecks.HostNotInEnclave] = "stop" };
                File.WriteAllText(Path.Combine(types, Path.GetFileName(file)), type.ToJsonString());
            }
            using var factory = new ApiFactory();
            using var app = With(factory, new FakeServer(), b => b.UseSetting("ScenarioTypes:Directory", types));
            var (client, id) = await Ready(app);
            var smallUnit = ScenarioTypeOf(SmallUnitType);
            await ReachStage(client, id, smallUnit.LastStage, smallUnit);
            await AnswerStage(client, id, smallUnit.LastStage, smallUnit);
            foreach (var draft in smallUnit.Drafts.Where(d => d.DueAfterStage == smallUnit.LastStage))
                (await Draft(client, id, "Written.", draft.Field)).EnsureSuccessStatusCode();
            async Task<string> Listed() => (string)(await client.GetFromJsonAsync<JsonArray>("/api/scenarios"))![0]!["status"]!;
            async Task<string> Pulled() => (string)(await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}"))!["status"]!;
            Assert.Equal(("ready", "ready", "ready"), (await Listed(), await Pulled(), (string)(await Preview(client, id))["status"]!));

            // The enclave gets a host the Hosts answer doesn't list.
            var spec = (await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/enclave"))!["spec"]!.AsObject();
            spec["hosts"] = new JsonArray(new JsonObject { ["name"] = "web", ["image"] = "ubuntu-24.04-vm" });
            (await client.PutAsJsonAsync($"/api/scenarios/{id}/enclave", new { spec })).EnsureSuccessStatusCode();

            var refused = await PostExecution(client, id);
            Assert.Equal((HttpStatusCode.Conflict, "CHECKS_STOPPED"), (refused.StatusCode, await Code(refused)));
            var preview = await Preview(client, id);
            Assert.Equal(("building", false), ((string)preview["status"]!, (bool)preview["canExecute"]!));
            Assert.All(preview["stops"]!.AsArray(), f => Assert.Equal(ScenarioChecks.HostNotInEnclave, (string)f!["code"]!));
            Assert.Equal(("building", "building"), (await Listed(), await Pulled()));
            var renamed = await client.PutAsJsonAsync($"/api/scenarios/{id}/name", new { name = "Harbor Blackout II" });
            Assert.Equal("building", (string)(await Body(renamed))["status"]!);
            Assert.StartsWith("> Draft: ", await client.GetStringAsync($"/api/scenarios/{id}/export?format=markdown"));
        }
        finally
        {
            Directory.Delete(types, recursive: true);
        }
    }

    [Fact]
    public async Task The_assistant_reads_what_an_execution_would_be_made_from_and_still_never_makes_one()
    {
        using var factory = new ApiFactory();
        using var app = With(factory, new FakeServer());
        var (_, id) = await WithEvents(factory, app);
        var agent = ApiFactory.SignedIn(app, agent: true);

        Assert.True((bool)(await Preview(agent, id))["canExecute"]!);
        var refused = await PostExecution(agent, id, new { });
        Assert.Equal((HttpStatusCode.Forbidden, "AGENT_CANNOT_EXECUTE"), (refused.StatusCode, await Code(refused)));
    }
}
