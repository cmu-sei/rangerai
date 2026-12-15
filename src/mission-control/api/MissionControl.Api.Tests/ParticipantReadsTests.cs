// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using MissionControl.Api.Domain;
using static MissionControl.Api.Tests.TestApi;

namespace MissionControl.Api.Tests;

/// <summary>
/// A Participant member reads what participants may read, on every route that gives a scenario's answers: an answer
/// or draft for exercise control (the ground truth) reaches them on none. An Editor still gets everything. One test
/// for each route.
/// </summary>
public class ParticipantReadsTests
{
    private const string Secret = "The harbor master sold the pass codes";
    private const string Proposed = "A contractor sold the pass codes";
    private const string Summary = "It was the harbor master all along.";
    private const string Shown = "Harbor operators";
    private const string Starter = "crucible-tabletop-basics";

    /// <summary>
    /// A scenario with an answer participants read, the ground truth (exercise control's), the agent's proposal to
    /// change it, and the executive summary (exercise control's); pat is its Participant and ed its Editor.
    /// </summary>
    private static async Task<int> Scenario(ApiFactory factory)
    {
        var admin = factory.Client();
        var id = await CreateScenario(admin);
        (await admin.PutAsJsonAsync($"/api/scenarios/{id}/members/pat", new { role = "Participant" })).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync($"/api/scenarios/{id}/members/ed", new { role = "Editor" })).EnsureSuccessStatusCode();
        (await Put(admin, id, "participants", new { value = Shown })).EnsureSuccessStatusCode();
        var stage = ScenarioTypeOf(TabletopType).Find("groundTruth")!.Value.Stage;
        SetStage(factory, id, stage);
        await AnswerStage(admin, id, stage);   // the summary is due once its stage is answered
        (await Put(admin, id, "groundTruth", new { value = new[] { Secret } })).EnsureSuccessStatusCode();
        (await Draft(admin, id, Summary)).EnsureSuccessStatusCode();
        var proposal = await factory.Client(agent: true).PostAsJsonAsync($"/api/scenarios/{id}/proposals",
            new { questionId = "groundTruth", value = new[] { Proposed }, reason = "The report says so." });
        Assert.Equal(HttpStatusCode.Created, proposal.StatusCode);
        return id;
    }

    private static ApiFactory Factory() => new() { Local = true, Roles = new() { ["pat"] = [], ["ed"] = [] } };

    /// <summary>What <paramref name="route"/> gives the Participant and the Editor, as text.</summary>
    private static async Task<(string Participant, string Editor)> Read(string route)
    {
        using var factory = Factory();
        var id = await Scenario(factory);
        var path = $"/api/scenarios/{id}{route}";
        return (await factory.Client("pat").GetStringAsync(path), await factory.Client("ed").GetStringAsync(path));
    }

    private static void HoldsNothingOfExerciseControl(string text)
    {
        Assert.DoesNotContain(Secret, text);
        Assert.DoesNotContain(Proposed, text);
        Assert.DoesNotContain(Summary, text);
    }

    [Fact]
    public async Task The_pull_document_gives_a_participant_what_participants_read()
    {
        var (participant, editor) = await Read("");

        HoldsNothingOfExerciseControl(participant);
        var pulled = JsonNode.Parse(participant)!;
        Assert.Equal(Shown, (string)pulled["engagement"]!["participants"]!);
        Assert.Null(pulled["groundTruth"]);
        // Still the document, with nothing in its ledger: who decided what, and why, is the designers'.
        Assert.Empty(pulled["decisions"]!.AsArray());
        Assert.Empty(pulled["findings"]!.AsArray());
        Assert.True(PullTests.Schema.Evaluate(System.Text.Json.JsonSerializer.SerializeToElement(pulled)).IsValid);
        Assert.NotNull(pulled["chronicle"]);
        Assert.Contains(Secret, editor);
        Assert.Contains(Summary, editor);
        Assert.Contains(JsonNode.Parse(editor)!["decisions"]!.AsArray(), d => (string)d!["question"]! == "groundTruth");
    }

    [Fact]
    public async Task The_json_export_gives_a_participant_what_participants_read()
    {
        var (participant, editor) = await Read("/export");

        HoldsNothingOfExerciseControl(participant);
        Assert.Equal(Shown, (string)JsonNode.Parse(participant)!["engagement"]!["participants"]!);
        Assert.Empty(JsonNode.Parse(participant)!["decisions"]!.AsArray());
        Assert.Contains(Secret, editor);
    }

    [Fact]
    public async Task The_markdown_export_gives_a_participant_what_participants_read()
    {
        var (participant, editor) = await Read("/export?format=markdown");

        HoldsNothingOfExerciseControl(participant);
        Assert.Contains(Shown, participant);
        // A question for exercise control isn't listed at all, so it doesn't read as unanswered; nor who answered what.
        Assert.DoesNotContain("**Ground Truth:**", participant);
        Assert.DoesNotContain("### Executive Summary", participant);
        Assert.Contains("**Ground Truth:**", editor);
        Assert.DoesNotContain("Stated by", participant);
        Assert.Contains(Secret, editor);
        Assert.Contains(Summary, editor);
        Assert.Contains("Stated by", editor);
    }

    [Fact]
    public async Task The_log_gives_a_participant_the_changes_to_what_participants_read()
    {
        var (participant, editor) = await Read("/log");

        HoldsNothingOfExerciseControl(participant);
        var targets = JsonNode.Parse(participant)!.AsArray().Select(e => (string)e!["target"]!).ToList();
        Assert.Contains("participants", targets);
        Assert.DoesNotContain("groundTruth", targets);
        Assert.DoesNotContain("executiveSummary", targets);
        Assert.Equal(["answer", "answer", "draft", "proposal"], JsonNode.Parse(editor)!.AsArray().Where(e => (string)e!["target"]! is "groundTruth" or "executiveSummary")
            .Select(e => (string)e!["type"]!).Order());
        Assert.Contains(Secret, editor);
    }

    [Fact]
    public async Task Progress_gives_a_participant_the_answers_participants_read()
    {
        var (participant, editor) = await Read("/progress");

        HoldsNothingOfExerciseControl(participant);
        var answered = JsonNode.Parse(participant)!["answered"]!.AsArray().Select(a => (string)a!["id"]!).ToList();
        Assert.Contains("participants", answered);
        Assert.DoesNotContain("groundTruth", answered);
        Assert.Equal("Participant", (string)JsonNode.Parse(participant)!["yourRole"]!);
        Assert.Contains(Secret, editor);
    }

    [Fact]
    public async Task Proposals_give_a_participant_those_about_what_participants_read()
    {
        using var factory = Factory();
        var id = await Scenario(factory);
        (await Put(factory.Client(), id, "audienceType", new { value = "Civilian" })).EnsureSuccessStatusCode();
        (await factory.Client(agent: true).PostAsJsonAsync($"/api/scenarios/{id}/proposals", new { questionId = "audienceType", value = "Mixed", reason = "Both." }))
            .EnsureSuccessStatusCode();

        var participant = await factory.Client("pat").GetStringAsync($"/api/scenarios/{id}/proposals");
        var editor = await factory.Client("ed").GetStringAsync($"/api/scenarios/{id}/proposals");

        HoldsNothingOfExerciseControl(participant);
        Assert.Equal(["audienceType"], JsonNode.Parse(participant)!.AsArray().Select(p => (string)p!["questionId"]!));
        Assert.Equal(["groundTruth", "audienceType"], JsonNode.Parse(editor)!.AsArray().Select(p => (string)p!["questionId"]!));
        Assert.Contains(Proposed, editor);
    }

    [Fact]
    public async Task Documents_give_a_participant_the_ones_written_for_participants()
    {
        using var factory = Factory();
        var id = await Scenario(factory);
        var pat = factory.Client("pat");
        var ed = factory.Client("ed");
        string Path(string template) => $"/api/scenarios/{id}/documents/{Starter}/{template}";

        // The list names only what they can open.
        Assert.Equal(["participant-read-in"], (await pat.GetFromJsonAsync<JsonArray>($"/api/scenarios/{id}/documents"))!.Select(d => (string)d!["template"]!));
        Assert.Equal(3, (await ed.GetFromJsonAsync<JsonArray>($"/api/scenarios/{id}/documents"))!.Count);

        var readIn = await pat.GetAsync(Path("participant-read-in"));
        Assert.Equal(HttpStatusCode.OK, readIn.StatusCode);
        HoldsNothingOfExerciseControl(await readIn.Content.ReadAsStringAsync());
        foreach (var template in new[] { "design-summary", "executive-brief" })
        {
            var refused = await pat.GetAsync(Path(template));
            Assert.Equal((HttpStatusCode.Forbidden, "NOT_FOR_PARTICIPANTS"), (refused.StatusCode, await Code(refused)));
            HoldsNothingOfExerciseControl(await refused.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, (await ed.GetAsync(Path(template))).StatusCode);
        }
        Assert.Contains(Secret, await ed.GetStringAsync(Path("design-summary")));
    }

    [Theory]
    [InlineData("dee", "Deployer")]
    [InlineData("ro", null)]   // a Range Operator
    [InlineData("lee", "Owner")]
    public async Task Those_who_may_execute_the_scenario_still_read_everything(string user, string? role)
    {
        using var factory = new ApiFactory { Local = true, Roles = new() { ["ro"] = [Infrastructure.AppRoles.RangeOperator], ["pat"] = [], ["ed"] = [], ["dee"] = [] } };
        var id = await Scenario(factory);
        if (role is not null)
            (await factory.Client().PutAsJsonAsync($"/api/scenarios/{id}/members/{user}", new { role })).EnsureSuccessStatusCode();
        var client = factory.Client(user);

        foreach (var route in new[] { "", "/export", "/export?format=markdown", "/log", "/progress" })
            Assert.Contains(Secret, await client.GetStringAsync($"/api/scenarios/{id}{route}"));
        Assert.Contains(Proposed, await client.GetStringAsync($"/api/scenarios/{id}/proposals"));
        Assert.Equal(3, (await client.GetFromJsonAsync<JsonArray>($"/api/scenarios/{id}/documents"))!.Count);
        Assert.Contains(Secret, await client.GetStringAsync($"/api/scenarios/{id}/documents/{Starter}/design-summary"));
    }

    // ---- A question and a draft of one name, and a stage with only a draft to show ----

    private static ScenarioTypeQuestion Q(string id, string? visibility = null) => new(id, $"{id}?", "w", null, AnswerType.Text, null, $"/q/{id}", Visibility: visibility);

    /// <summary>A question participants read and a draft for exercise control, both named brief; and a question named as the log names a delegation.</summary>
    private static readonly Domain.ScenarioType Clashing = new("clashing", "1", "Clashing",
        [new ScenarioTypeStage(0, "Only", [Q("brief"), Q("shown"), Q("hidden", "excon"), Q("delegation", "excon")])],
        [new DraftedField("brief", 0, "/drafts/brief", "excon"), new DraftedField("shown", 0, "/drafts/shown"), new DraftedField("readIn", 0, "/drafts/readIn")]);

    [Fact]
    public void A_log_entry_whose_name_is_both_a_question_and_a_draft_is_read_only_when_both_are()
    {
        bool Edit(string target) => AudienceFilter.SeesEntry(Clashing, Audience.Participants, target);
        bool Proposal(string target) => AudienceFilter.SeesEntry(Clashing, Audience.Participants, target, proposal: true);

        // An edit doesn't say whether it changed the answer or the draft: the draft is exercise control's, so neither is given.
        Assert.False(Edit("brief"));
        Assert.True(Edit("shown"));    // both are participants'
        Assert.True(Edit("readIn"));   // a draft alone
        Assert.False(Edit("hidden"));
        Assert.False(Edit("gone"));    // a question the scenario type no longer has
        // A proposal is always about a question.
        Assert.True(Proposal("brief"));
        Assert.False(Proposal("hidden"));
        // A question named as the log names a delegation is still a question.
        Assert.False(Edit("delegation"));
        Assert.True(AudienceFilter.SeesEntry(ScenarioTypeOf(TabletopType), Audience.Participants, "delegation"));
        Assert.True(AudienceFilter.SeesEntry(ScenarioTypeOf(TabletopType), Audience.Participants, "scenario type version"));
        Assert.True(AudienceFilter.SeesEntry(Clashing, Audience.Designers, "brief"));
    }

    [Fact]
    public void A_scenario_type_may_not_name_a_draft_as_a_question_or_either_as_the_log_names_its_own_entries()
    {
        Assert.Equal([Endpoints.Scenarios.DelegationEndpoint.Target, Endpoints.Scenarios.ScenarioTypeUpdateApplyEndpoint.Target], Domain.ScenarioType.LogNames);
        Assert.Contains("'brief'", ScenarioTypeCatalog.Problem(Clashing with { Stages = [new ScenarioTypeStage(0, "Only", [Q("brief")])] }));
        var delegation = Clashing with { Drafts = [] };
        Assert.Contains("'delegation'", ScenarioTypeCatalog.Problem(delegation));
        var update = Clashing with { Stages = [new ScenarioTypeStage(0, "Only", [Q("shown")])], Drafts = [new DraftedField("scenario type version", 0, "/drafts/v")] };
        Assert.Contains("'scenario type version'", ScenarioTypeCatalog.Problem(update));
        Assert.Null(ScenarioTypeCatalog.Problem(update with { Drafts = [new DraftedField("readIn", 0, "/drafts/readIn")] }));
    }

    [Fact]
    public void A_scenario_type_kept_from_before_the_rule_still_loads_and_its_ambiguous_entries_are_hidden()
    {
        const string file = """
            {"id":"kept","version":"1","name":"Kept","stages":[{"number":0,"title":"S","questions":[
              {"id":"brief","text":"Brief?","why":"","answer":"text","path":"/brief"},
              {"id":"delegation","text":"Who?","why":"","answer":"text","path":"/who","visibility":"excon"}]}],
             "drafts":[{"field":"brief","dueAfterStage":0,"path":"/drafts/brief","visibility":"excon"}]}
            """;

        var kept = ScenarioTypeCatalog.Read(file, "kept.scenario-type.json");
        var stored = Infrastructure.ScenarioTypeStore.Read(file);

        // Saving, publishing or importing it now is refused.
        Assert.Contains("'delegation'", ScenarioTypeCatalog.Problem(kept));
        foreach (var type in new[] { kept, stored })
        {
            Assert.False(AudienceFilter.SeesEntry(type, Audience.Participants, "brief"));
            Assert.False(AudienceFilter.SeesEntry(type, Audience.Participants, "delegation"));
            Assert.True(AudienceFilter.SeesEntry(type, Audience.Participants, "brief", proposal: true));
        }
    }

    [Fact]
    public void The_markdown_export_keeps_a_stage_whose_only_thing_to_show_is_a_draft()
    {
        var type = new Domain.ScenarioType("drafted", "1", "Drafted",
            [new ScenarioTypeStage(0, "Open", [Q("shown")]), new ScenarioTypeStage(1, "Closed to players", [Q("hidden", "excon")])],
            [new DraftedField("readIn", 1, "/drafts/readIn"), new DraftedField("notes", 1, "/drafts/notes", "excon")]);
        var scenario = new Scenario { Name = "Harbor Blackout", Stage = 1, Drafts = """{"readIn":"Welcome to the harbor.","notes":"The master did it."}""" };
        var decisions = new List<Decision>
        {
            new() { QuestionId = "hidden", Stage = 1, Value = "\"The secret\"", Who = Who.Stated, DecidedBy = "dev", Via = Via.Person }
        };

        var markdown = ScenarioMarkdown.Build(type, scenario, decisions, null, listFindings: false, Audience.Participants);

        Assert.Contains("## Stage 1: Closed to players", markdown);
        Assert.Contains("Welcome to the harbor.", markdown);
        Assert.DoesNotContain("The secret", markdown);
        Assert.DoesNotContain("The master did it.", markdown);
    }
}
