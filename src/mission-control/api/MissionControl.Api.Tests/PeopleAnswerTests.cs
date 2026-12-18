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
        Assert.Equal(("pool-office-staff", "Office staff", 4, "office worker", "City Power", "browse and mail"),
            (group.Id, group.Name, group.Count, group.Role, group.Organization, group.Description));
        var dana = Assert.Single(people.Named);
        Assert.Equal(("persona-dana-whitlock", "Dana Whitlock", "press officer", "pool-office-staff"), (dana.Id, dana.Name, dana.Role, dana.Group));
        // Dana is one of the four.
        Assert.Equal(4, people.Total);
    }

    [Fact]
    public void A_group_or_person_renamed_by_its_id_keeps_the_id_so_the_record_sees_the_same_one()
    {
        var first = People.ToJson(Stored(new { groups = new[] { new { name = "Office staff", count = 4 } }, named = new[] { new { name = "Dana Whitlock" } } }));

        var renamed = Stored(new
        {
            groups = new[] { new { id = "pool-office-staff", name = "Billing office", count = 5 } },
            named = new[] { new { id = "persona-dana-whitlock", name = "Dana Reyes" } }
        }, first);
        Assert.Equal(("pool-office-staff", "Billing office", 5), (renamed.Groups[0].Id, renamed.Groups[0].Name, renamed.Groups[0].Count));
        Assert.Equal(("persona-dana-whitlock", "Dana Reyes"), (renamed.Named[0].Id, renamed.Named[0].Name));

        // Given again with no ids, as the agent gives it, each keeps the id it had under the same name.
        var again = Stored(new { groups = new[] { new { name = "office staff", count = 6 } }, named = new[] { new { name = "Dana Whitlock" }, new { name = "Sam Ortega" } } }, first);
        Assert.Equal("pool-office-staff", again.Groups[0].Id);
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

    [Fact]
    public async Task A_scenario_moved_to_the_version_that_asks_for_people_keeps_its_named_people_and_its_sentence_about_groups_until_someone_makes_groups_of_it()
    {
        using var factory = new ApiFactory();
        var owner = factory.Client();
        // A scenario type as every network one was before: a sentence for the groups, and a line for each named person.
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
        (await Put(owner, id, "simulatedUsers", new { value = "Four office staff browsing and mailing during the day." })).EnsureSuccessStatusCode();
        (await Put(owner, id, "personas", new { value = new[] { "Dana Whitlock: night-shift plant operator, Kessick Bay Water Authority, messages IT about the readings" } })).EnsureSuccessStatusCode();

        (await owner.PutAsJsonAsync("/api/admin/scenario-types/old-small-unit", JsonSerializer.SerializeToNode(now, ScenarioTypeCatalog.Json))).EnsureSuccessStatusCode();
        (await owner.PostAsync("/api/admin/scenario-types/old-small-unit/publish", null)).EnsureSuccessStatusCode();
        var preview = (await owner.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/scenario-type-update"))!;
        Assert.Contains(preview["carried"]!.AsArray(), c => (string)c!["id"]! == "personas");
        Assert.Contains(preview["dropped"]!.AsArray(), c => (string)c!["id"]! == "simulatedUsers");
        (await owner.PostAsJsonAsync($"/api/scenarios/{id}/scenario-type-update", new { version = (string)preview["to"]! })).EnsureSuccessStatusCode();

        var progress = await Progress(owner, id);
        var people = People.Read(progress["answered"]!.AsArray().Single(a => (string)a!["id"]! == "personas")!["value"]);
        var dana = Assert.Single(people.Named);
        Assert.Equal(("persona-dana-whitlock", "Dana Whitlock", "Night-shift plant operator", "Kessick Bay Water Authority"), (dana.Id, dana.Name, dana.Role, dana.Organization));
        Assert.Empty(people.Groups);
        Assert.Equal("Four office staff browsing and mailing during the day.", people.Unstructured);
        // Nobody is made from the sentence, and the scenario says so.
        Assert.Contains(progress["gate"]!["findings"]!.AsArray(), f => (string)f!["code"]! == ScenarioChecks.PeopleNotGroups);
    }
}
