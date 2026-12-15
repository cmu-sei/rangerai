// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net.Http.Json;
using System.Text.Json.Nodes;
using MissionControl.Api.Infrastructure;
using static MissionControl.Api.Tests.TestApi;

namespace MissionControl.Api.Tests;

/// <summary>
/// What the checks found quotes the answers, ground truth included: it is for the scenario's designers and those who
/// may execute it. A Participant is told whether the gate passes, and none of the findings. The same goes for the
/// preview's list of what changed, which carries each answer whole.
/// </summary>
public class FindingsAccessTests
{
    [Theory]
    [InlineData("dev", null, true)]            // an Administrator
    [InlineData("lee", "Owner", true)]
    [InlineData("ed", "Editor", true)]
    [InlineData("dee", "Deployer", true)]
    [InlineData("ro", null, true)]             // a Range Operator may execute it
    [InlineData("pat", "Participant", false)]
    public async Task Findings_are_given_to_designers_and_those_who_may_execute_and_not_to_a_participant(string user, string? role, bool given)
    {
        using var factory = new ApiFactory { Local = true, Roles = new() { ["ro"] = [AppRoles.RangeOperator], ["pat"] = [], ["dee"] = [], ["ed"] = [] } };
        var admin = factory.Client();
        var id = await CreateScenario(admin);
        if (role is not null)
            (await admin.PutAsJsonAsync($"/api/scenarios/{id}/members/{user}", new { role })).EnsureSuccessStatusCode();
        // A finding that quotes its answer: a technique ATT&CK doesn't have.
        var tabletop = ScenarioTypeOf(TabletopType);
        SetStage(factory, id, tabletop.Find("attackTechniques")!.Value.Stage);
        (await Put(admin, id, "attackTechniques", new { value = new[] { "T9999 Made Up" } })).EnsureSuccessStatusCode();
        var client = factory.Client(user);

        var gate = (await Progress(client, id))["gate"]!;
        var pulled = (await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}"))!;
        var exported = JsonNode.Parse(await client.GetStringAsync($"/api/scenarios/{id}/export"))!;
        var markdown = await client.GetStringAsync($"/api/scenarios/{id}/export?format=markdown");
        var preview = (await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/executions/preview"))!;

        Assert.False((bool)gate["passes"]!);   // everyone is told whether the stage can close
        Assert.False((bool)preview["canExecute"]!);   // and whether it can be executed
        foreach (var findings in new[] { gate["findings"]!.AsArray(), pulled["findings"]!.AsArray(), exported["findings"]!.AsArray(), preview["stops"]!.AsArray() })
        {
            if (given)
                Assert.Contains(findings, f => (string)f!["code"]! == "ATTACK_UNKNOWN_TECHNIQUE" && ((string)f["message"]!).Contains("T9999"));
            else
                Assert.Empty(findings);
        }
        Assert.Equal(given, markdown.Contains("## Open Findings"));
        // What changed since the last execution carries each answer whole, so it goes to the same people; the version doesn't.
        Assert.Equal(given, preview["changes"]!.AsArray().Any(c => (string)c!["target"]! == "attackTechniques" && c["after"]!.ToJsonString().Contains("T9999")));
        if (!given)
            Assert.Empty(preview["changes"]!.AsArray());
        Assert.Equal(1, (int)preview["version"]!);
        Assert.True(PullTests.Schema.Evaluate(System.Text.Json.JsonSerializer.SerializeToElement(pulled)).IsValid);
    }
}
