// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using static MissionControl.Api.Tests.TestApi;

namespace MissionControl.Api.Tests;

/// <summary>A question recorded as not applying to a scenario: answered for the gate, and nothing in the document.</summary>
public class NotApplicableTests
{
    private static Task<HttpResponseMessage> DoesNotApply(HttpClient client, int id, string questionId, string? reason) =>
        Put(client, id, questionId, new { notApplicable = true, reason });

    [Fact]
    public async Task A_person_records_that_a_question_does_not_apply_with_a_reason()
    {
        using var factory = new ApiFactory();
        var owner = factory.Client();
        var id = await CreateScenario(owner);

        Assert.Equal("REASON_REQUIRED", await Code(await DoesNotApply(owner, id, "recording", " ")));
        Assert.Equal("VALUE_INVALID", await Code(await Put(owner, id, "recording", new { value = "Notes only", notApplicable = true, reason = "x" })));
        var recorded = await Body(await DoesNotApply(owner, id, "recording", "Nothing is recorded: the room has no equipment."));

        Assert.Equal((true, "stated", "Nothing is recorded: the room has no equipment."), ((bool)recorded["notApplicable"]!, (string)recorded["who"]!, (string)recorded["reason"]!));
        Assert.Null(recorded["value"]);
        var progress = await Progress(owner, id);
        Assert.DoesNotContain(progress["open"]!.AsArray(), q => (string)q!["id"]! == "recording");
        var answered = progress["answered"]!.AsArray().Single(a => (string)a!["id"]! == "recording")!;
        Assert.True((bool)answered["notApplicable"]!);
        // A real answer afterwards replaces it.
        Assert.False((bool)(await Body(await Put(owner, id, "recording", new { value = "Notes only" })))["notApplicable"]!);
    }

    [Fact]
    public async Task The_gate_counts_it_answered_and_the_checks_have_nothing_to_report()
    {
        using var factory = new ApiFactory();
        var owner = factory.Client();
        var id = await CreateScenario(owner);
        await AnswerStage(owner, id, 0);
        (await DoesNotApply(owner, id, "complements", "This exercise stands alone.")).EnsureSuccessStatusCode();
        // The same thing as a placeholder is a finding; recorded as not applying, it isn't.
        (await Put(owner, id, "scopeDocuments", new { value = "N/A" })).EnsureSuccessStatusCode();

        var findings = (await Progress(owner, id))["gate"]!["findings"]!.AsArray();

        var placeholder = Assert.Single(findings)!;
        Assert.Equal(("ANSWER_IS_PLACEHOLDER", "scopeDocuments", "warning"), ((string)placeholder["code"]!, (string)placeholder["questionId"]!, (string)placeholder["severity"]!));
        Assert.True((bool)(await Progress(owner, id))["gate"]!["passes"]!);
        Assert.Equal(HttpStatusCode.OK, (await Advance(owner, id)).StatusCode);
    }

    [Fact]
    public async Task The_document_carries_nothing_for_it_but_the_decision()
    {
        using var factory = new ApiFactory();
        var owner = factory.Client();
        var id = await CreateScenario(owner);
        await AnswerStage(owner, id, 0);
        (await DoesNotApply(owner, id, "complements", "This exercise stands alone.")).EnsureSuccessStatusCode();

        var doc = (await owner.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}"))!;

        Assert.Null(doc["engagement"]!["complements"]);
        var decision = doc["decisions"]!.AsArray().Single(d => (string)d!["question"]! == "complements")!.AsObject();
        Assert.Equal((true, "This exercise stands alone."), ((bool)decision["notApplicable"]!, (string)decision["reason"]!));
        Assert.False(decision.ContainsKey("value"));
        Assert.True(PullTests.Schema.Evaluate(JsonSerializer.SerializeToElement(doc)).IsValid);
        var markdown = await owner.GetStringAsync($"/api/scenarios/{id}/export?format=markdown");
        Assert.Contains("_Doesn't apply._\n  _Stated by dev. This exercise stands alone._", markdown.Replace("\r\n", "\n"));
    }

    [Fact]
    public async Task The_agent_records_it_as_proposed_and_proposes_it_for_a_stated_answer()
    {
        using var factory = new ApiFactory();
        var owner = factory.Client();
        var agent = factory.Client(agent: true);
        var id = await CreateScenario(owner);

        Assert.Equal("REASON_REQUIRED", await Code(await DoesNotApply(agent, id, "recording", null)));
        var recorded = await Body(await DoesNotApply(agent, id, "recording", "A tabletop with no equipment in the room."));
        Assert.Equal((true, "proposed", "agent"), ((bool)recorded["notApplicable"]!, (string)recorded["who"]!, (string)recorded["via"]!));

        // A stated answer changes only through a proposal, and that can be that it doesn't apply.
        (await Put(owner, id, "complements", new { value = "None" })).EnsureSuccessStatusCode();
        Assert.Equal("STATED", await Code(await DoesNotApply(agent, id, "complements", "It stands alone.")));
        var proposal = await agent.PostAsJsonAsync($"/api/scenarios/{id}/proposals", new { questionId = "complements", notApplicable = true, reason = "It stands alone." });
        Assert.Equal(HttpStatusCode.Created, proposal.StatusCode);
        var proposed = await Body(proposal);
        Assert.Null(proposed["after"]);
        (await owner.PostAsync($"/api/scenarios/{id}/proposals/{(int)proposed["id"]!}/apply", null)).EnsureSuccessStatusCode();

        var answered = (await Progress(owner, id))["answered"]!.AsArray().Single(a => (string)a!["id"]! == "complements")!;
        Assert.Equal((true, "stated", "It stands alone."), ((bool)answered["notApplicable"]!, (string)answered["who"]!, (string)answered["reason"]!));
        // And back: a value proposed for a question that was recorded as not applying.
        var back = await Body(await agent.PostAsJsonAsync($"/api/scenarios/{id}/proposals", new { questionId = "complements", value = "The spring exercise", reason = "It follows one." }));
        (await owner.PostAsync($"/api/scenarios/{id}/proposals/{(int)back["id"]!}/apply", null)).EnsureSuccessStatusCode();
        Assert.Equal("The spring exercise", (string)(await owner.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}"))!["engagement"]!["complements"]!);
    }

    [Fact]
    public async Task The_agent_may_not_record_a_placeholder()
    {
        using var factory = new ApiFactory();
        var owner = factory.Client();
        var agent = factory.Client(agent: true);
        var id = await CreateScenario(owner);

        var refused = await Put(agent, id, "recording", new { value = "N/A (tabletop)", who = "proposed", reason = "Nothing to record." });
        Assert.Equal((HttpStatusCode.BadRequest, "PLACEHOLDER"), (refused.StatusCode, await Code(refused)));
        SetStage(factory, id, 1);
        var item = await Put(agent, id, "teachingPoints", new { value = new[] { "Test the generators", "TBD" }, who = "proposed", reason = "From the brief." });
        Assert.Contains("mark_not_applicable", (string)(await Body(item))["message"]!);
        (await Put(owner, id, "complements", new { value = "The spring exercise" })).EnsureSuccessStatusCode();
        Assert.Equal("PLACEHOLDER", await Code(await agent.PostAsJsonAsync($"/api/scenarios/{id}/proposals", new { questionId = "complements", value = "None", reason = "It stands alone." })));

        // A sentence that only opens with such a word is an answer, and a person may write what they like.
        (await Put(agent, id, "recording", new { value = "Nothing leaves the room: notes only", who = "proposed", reason = "The sponsor asked." })).EnsureSuccessStatusCode();
        (await Put(owner, id, "scopeDocuments", new { value = "None" })).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task The_agent_may_record_the_answer_the_question_recommends_whatever_its_shape()
    {
        using var factory = new ApiFactory();
        var owner = factory.Client();
        var agent = factory.Client(agent: true);
        var id = await CreateScenario(owner);
        SetStage(factory, id, 1);

        // The tabletop's framework question recommends "None", and the agent is told to offer what a question recommends.
        var recorded = await Put(agent, id, "framework", new { value = "None", who = "proposed", reason = "The scenario type recommends it." });
        Assert.Equal(HttpStatusCode.OK, recorded.StatusCode);
        Assert.DoesNotContain((await Progress(owner, id))["gate"]!["findings"]!.AsArray(), f => (string?)f!["code"] == "ANSWER_IS_PLACEHOLDER");
        // Any other placeholder for it is still one, and so is a line that says more.
        Assert.Equal("PLACEHOLDER", await Code(await Put(agent, id, "framework", new { value = "TBD", who = "proposed", reason = "Nobody said." })));
        (await Put(agent, id, "framework", new { value = "None, except the sponsor's own norms", who = "proposed", reason = "The sponsor asked." })).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task A_timeline_that_does_not_apply_has_no_events()
    {
        using var factory = new ApiFactory();
        var owner = factory.Client();
        var id = await CreateScenario(owner);
        SetStage(factory, id, 3);
        (await DoesNotApply(owner, id, "keyEvents", "A discussion with no injects.")).EnsureSuccessStatusCode();

        var doc = (await owner.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}"))!;

        Assert.Null(doc["scenario"]?["keyEvents"]);
        Assert.DoesNotContain(doc["findings"]!.AsArray(), f => (string?)f!["question"] == "keyEvents");
    }
}
