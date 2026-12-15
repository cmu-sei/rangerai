// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using static MissionControl.Api.Tests.TestApi;

namespace MissionControl.Api.Tests;

/// <summary>How a scenario's network is built is not for a Participant: the enclave, its instance, and an execution's job, log and manifest.</summary>
public partial class ExecutionTests
{
    [Fact]
    public async Task A_participant_is_refused_the_enclave_and_gets_an_execution_without_how_its_network_is_built()
    {
        using var factory = new ApiFactory { Local = true, Roles = new() { ["pat"] = [], ["ed"] = [] } };
        using var app = With(factory, new FakeServer());
        var (client, id) = await Ready(app);
        (await client.PutAsJsonAsync($"/api/scenarios/{id}/members/pat", new { role = "Participant" })).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync($"/api/scenarios/{id}/members/ed", new { role = "Editor" })).EnsureSuccessStatusCode();
        var execution = (int)(await Start(client, id))["id"]!;
        await Step(app);
        var pat = ApiFactory.SignedIn(app, "pat");
        var ed = ApiFactory.SignedIn(app, "ed");

        foreach (var route in new[] { "enclave", "enclave/instance" })
        {
            var refused = await pat.GetAsync($"/api/scenarios/{id}/{route}");
            Assert.Equal((HttpStatusCode.Forbidden, "NOT_FOR_PARTICIPANTS"), (refused.StatusCode, await Code(refused)));
            Assert.Equal(HttpStatusCode.OK, (await ed.GetAsync($"/api/scenarios/{id}/{route}")).StatusCode);
        }
        // Whether there is a Player view says nothing of the network.
        Assert.Equal(HttpStatusCode.OK, (await pat.GetAsync($"/api/scenarios/{id}/enclave/player")).StatusCode);

        var theirs = (await pat.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/executions/{execution}"))!;
        var editors = (await ed.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/executions/{execution}"))!;
        Assert.Equal((int)editors["execution"]!["id"]!, (int)theirs["execution"]!["id"]!);
        Assert.Equal((string)editors["execution"]!["status"]!, (string)theirs["execution"]!["status"]!);
        Assert.NotNull(editors["job"]);
        Assert.NotNull(editors["log"]);
        Assert.Null(theirs["job"]);
        Assert.Null(theirs["log"]);
        Assert.Null(theirs["instance"]);
    }
}
