// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;
using static MissionControl.Api.Tests.TestApi;

namespace MissionControl.Api.Tests;

/// <summary>The people answer: a scenario's simulated users as groups with a head count and people by name.</summary>
public class PeopleAnswerTests
{
    private static JsonNode Node(object value) => JsonSerializer.SerializeToNode(value, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    private static PeopleAnswer Stored(object value, JsonNode? previous = null)
    {
        Assert.Null(People.Validate("personas", Node(value), previous, out var canonical));
        return People.Read(canonical);
    }

    [Fact]
    public void Groups_and_named_people_are_stored_with_ids_made_from_their_names_and_a_person_joins_a_group_by_its_name()
    {
        var people = Stored(new
        {
            groups = new[] { new { name = "Office staff", count = 4, role = "office worker", organization = "City Power", description = "browse and mail" } },
            named = new[] { new { name = "Dana Whitlock", role = "press officer", group = "office staff" } }
        });

        var group = Assert.Single(people.Groups);
        Assert.Equal(("Office staff", 4, "office worker", "City Power", "browse and mail"), (group.Name, group.Count, group.Role, group.Organization, group.Description));
        // A group's id says nothing of it; a person's is made from their name.
        Assert.Matches("^pool-[0-9a-f]{10}$", group.Id);
        var dana = Assert.Single(people.Named);
        Assert.Equal(("persona-dana-whitlock", "Dana Whitlock", "press officer", group.Id), (dana.Id, dana.Name, dana.Role, dana.Group));
        // Dana is one of the four.
        Assert.Equal(4, people.Total);
    }

    [Fact]
    public void A_group_or_person_renamed_by_its_id_keeps_the_id_so_the_record_sees_the_same_one()
    {
        var first = People.ToJson(Stored(new { groups = new[] { new { name = "Office staff", count = 4 } }, named = new[] { new { name = "Dana Whitlock" } } }));
        var staff = (string)first["groups"]![0]!["id"]!;

        var renamed = Stored(new
        {
            groups = new[] { new { id = staff, name = "Billing office", count = 5 } },
            named = new[] { new { id = "persona-dana-whitlock", name = "Dana Reyes" } }
        }, first);
        Assert.Equal((staff, "Billing office", 5), (renamed.Groups[0].Id, renamed.Groups[0].Name, renamed.Groups[0].Count));
        Assert.Equal(("persona-dana-whitlock", "Dana Reyes"), (renamed.Named[0].Id, renamed.Named[0].Name));

        // Given again with no ids, as the agent gives it, each keeps the id it had under the same name.
        var again = Stored(new { groups = new[] { new { name = "office staff", count = 6 } }, named = new[] { new { name = "Dana Whitlock" }, new { name = "Sam Ortega" } } }, first);
        Assert.Equal(staff, again.Groups[0].Id);
        Assert.Equal(["persona-dana-whitlock", "persona-sam-ortega"], again.Named.Select(n => n.Id));
    }

    [Theory]
    [InlineData("""{"groups":[{"name":"Office staff"}]}""", "needs a count")]
    [InlineData("""{"groups":[{"name":"Office staff","count":0}]}""", "needs a count")]
    [InlineData("""{"groups":[{"name":"Office staff","count":"four"}]}""", "needs a count")]
    [InlineData("""{"groups":[{"name":"Office staff","count":4},{"name":"office staff","count":2}]}""", "two groups")]
    [InlineData("""{"groups":[{"count":4}]}""", "needs a name")]
    [InlineData("""{"named":[{"name":"Dana Whitlock","group":"Night shift"}]}""", "doesn't have")]
    [InlineData("""{"named":[{"name":"Dana Whitlock","rank":"Captain"}]}""", "has no 'rank'")]
    [InlineData("""{"groups":[],"named":[]}""", "at least one")]
    [InlineData("\"Four office staff\"", "takes")]
    public void What_isnt_a_people_answer_is_refused_with_what_it_takes(string value, string says)
    {
        var problem = People.Validate("personas", JsonNode.Parse(value), null, out var canonical);

        Assert.Contains(says, problem);
        Assert.Null(canonical);
    }

    [Fact]
    public void The_older_answer_a_line_for_each_named_person_is_still_one()
    {
        var people = Stored(new[] { "Dana Whitlock: press officer, City Power, takes the calls", "None" });

        var dana = Assert.Single(people.Named);
        Assert.Equal(("persona-dana-whitlock", "Dana Whitlock", "Press officer"), (dana.Id, dana.Name, dana.Role));
        Assert.Empty(people.Groups);
    }

    private const string Sentence = "Four office staff browsing and mailing during the day.";

    /// <summary>
    /// A scenario of a type as every network one was before (a sentence for the groups, for exercise control, and a line
    /// for each named person), with the sentence answered; <see cref="Update"/> moves it to the type that asks for people.
    /// </summary>
    private static async Task<int> Old(ApiFactory factory, HttpClient owner)
    {
        var now = ScenarioTypeOf(SmallUnitType) with { Id = "old-small-unit", Version = "0.0.0", Name = "Old Small Unit" };
        var old = now with
        {
            Stages = now.Stages.Select(s => s with
            {
                Questions = s.Questions.SelectMany(q => q.Id != "personas" ? [q] : new[]
                {
                    new ScenarioTypeQuestion("simulatedUsers", "Which simulated users?", "w", null, AnswerType.Text, null, "/network/simulatedUsers", Visibility: "excon", Label: "Simulated Users"),
                    q with { Answer = AnswerType.List, Path = "/network/personas", Label = "Named Simulated Users" }
                }).ToList()
            }).ToList()
        };
        (await owner.PostAsJsonAsync("/api/admin/scenario-types", new { name = "Old Small Unit" })).EnsureSuccessStatusCode();
        (await owner.PutAsJsonAsync("/api/admin/scenario-types/old-small-unit", JsonSerializer.SerializeToNode(old, ScenarioTypeCatalog.Json))).EnsureSuccessStatusCode();
        (await owner.PostAsync("/api/admin/scenario-types/old-small-unit/publish", null)).EnsureSuccessStatusCode();
        var id = await CreateScenario(owner, "Old Hunt", "old-small-unit");
        SetStage(factory, id, 4);
        (await Put(owner, id, "organizations", new { value = new[] { "Kessick Bay Water Authority: friendly" } })).EnsureSuccessStatusCode();
        (await Put(owner, id, "simulatedUsers", new { value = Sentence })).EnsureSuccessStatusCode();
        return id;
    }

    private static async Task Update(HttpClient owner, int id)
    {
        var now = ScenarioTypeOf(SmallUnitType) with { Id = "old-small-unit", Version = "0.0.0", Name = "Old Small Unit" };
        (await owner.PutAsJsonAsync("/api/admin/scenario-types/old-small-unit", JsonSerializer.SerializeToNode(now, ScenarioTypeCatalog.Json))).EnsureSuccessStatusCode();
        (await owner.PostAsync("/api/admin/scenario-types/old-small-unit/publish", null)).EnsureSuccessStatusCode();
        var preview = (await owner.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/scenario-type-update"))!;
        Assert.Contains(preview["dropped"]!.AsArray(), c => (string)c!["id"]! == "simulatedUsers");
        (await owner.PostAsJsonAsync($"/api/scenarios/{id}/scenario-type-update", new { version = (string)preview["to"]! })).EnsureSuccessStatusCode();
    }

    private static async Task<PeopleAnswer> PeopleOf(HttpClient client, int id) =>
        People.Read((await Progress(client, id))["answered"]!.AsArray().Single(a => (string)a!["id"]! == "personas")!["value"]);

    [Fact]
    public async Task A_scenario_moved_to_the_version_that_asks_for_people_keeps_its_named_people_and_its_sentence_about_groups_until_someone_makes_groups_of_it()
    {
        using var factory = new ApiFactory();
        var owner = factory.Client();
        var id = await Old(factory, owner);
        (await Put(owner, id, "personas", new { value = new[] { "Dana Whitlock: night-shift plant operator, Kessick Bay Water Authority, messages IT about the readings" } })).EnsureSuccessStatusCode();

        await Update(owner, id);

        var people = await PeopleOf(owner, id);
        var dana = Assert.Single(people.Named);
        Assert.Equal(("persona-dana-whitlock", "Dana Whitlock", "Night-shift plant operator", "Kessick Bay Water Authority"), (dana.Id, dana.Name, dana.Role, dana.Organization));
        Assert.Empty(people.Groups);
        Assert.Equal(Sentence, people.Unstructured);
        // Nobody is made from the sentence, and the scenario says so.
        Assert.Contains((await Progress(owner, id))["gate"]!["findings"]!.AsArray(), f => (string)f!["code"]! == ScenarioChecks.PeopleNotGroups);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_sentence_about_groups_is_kept_when_nobody_was_named_or_naming_was_said_not_to_apply(bool notApplicable)
    {
        using var factory = new ApiFactory();
        var owner = factory.Client();
        var id = await Old(factory, owner);
        if (notApplicable)
            (await Put(owner, id, "personas", new { notApplicable = true, reason = "Nobody matters by name." })).EnsureSuccessStatusCode();

        await Update(owner, id);

        var people = await PeopleOf(owner, id);
        Assert.Equal((0, 0, Sentence), (people.Groups.Count, people.Named.Count, people.Unstructured));
        // Whose answer it is and why are the sentence's, not those of saying that naming doesn't apply.
        Assert.Null((await Progress(owner, id))["answered"]!.AsArray().Single(a => (string)a!["id"]! == "personas")!["reason"]);
        Assert.Contains((await Progress(owner, id))["gate"]!["findings"]!.AsArray(), f => (string)f!["code"]! == ScenarioChecks.PeopleNotGroups);
    }

    [Fact]
    public async Task A_participant_reads_the_named_people_and_nothing_of_the_groups_or_the_sentence_that_was_exercise_controls()
    {
        using var factory = new ApiFactory { Local = true, Roles = new() { ["pat"] = [], ["ed"] = [] } };
        var owner = factory.Client();
        var id = await Old(factory, owner);
        (await Put(owner, id, "personas", new { value = new[] { "Dana Whitlock: night-shift plant operator, Kessick Bay Water Authority" } })).EnsureSuccessStatusCode();
        await Update(owner, id);
        (await owner.PutAsJsonAsync($"/api/scenarios/{id}/members/pat", new { role = "Participant" })).EnsureSuccessStatusCode();
        (await owner.PutAsJsonAsync($"/api/scenarios/{id}/members/ed", new { role = "Editor" })).EnsureSuccessStatusCode();
        // A group and who is one of it, stated; and the agent's proposal of another.
        var night = new { name = "Night crew", count = 3, description = "Two of them are moles" };
        (await Put(owner, id, "personas", new { value = new { groups = new[] { night }, named = new[] { new { name = "Dana Whitlock", group = "Night crew" } }, unstructured = Sentence }, reason = "The moles work nights." })).EnsureSuccessStatusCode();
        (await factory.Client(agent: true).PostAsJsonAsync($"/api/scenarios/{id}/proposals", new
        {
            questionId = "personas", reason = "The brief names a second shift.",
            value = new { groups = new object[] { night, new { name = "Swing crew", count = 2 } }, named = new[] { new { name = "Dana Whitlock", group = "Night crew" } } }
        })).EnsureSuccessStatusCode();

        var nightId = (await PeopleOf(owner, id)).Groups.Single().Id;
        foreach (var route in new[] { "", "/export", "/export?format=markdown", "/log", "/progress", "/proposals" })
        {
            var participant = await factory.Client("pat").GetStringAsync($"/api/scenarios/{id}{route}");
            Assert.DoesNotContain("office staff", participant, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Night crew", participant);
            Assert.DoesNotContain(nightId, participant);
            Assert.DoesNotContain("work nights", participant);
            Assert.DoesNotContain("moles", participant);
            Assert.DoesNotContain("Swing crew", participant);
            var editor = await factory.Client("ed").GetStringAsync($"/api/scenarios/{id}{route}");
            Assert.Contains(route == "/proposals" ? "Swing crew" : "Night crew", editor);
        }
        // The person the story names is theirs to read.
        Assert.Contains("Dana Whitlock", await factory.Client("pat").GetStringAsync($"/api/scenarios/{id}/progress"));
        Assert.Contains("Dana Whitlock", await factory.Client("pat").GetStringAsync($"/api/scenarios/{id}/export?format=markdown"));
        Assert.Contains("Dana Whitlock", await factory.Client("pat").GetStringAsync($"/api/scenarios/{id}/export"));
    }
}
