// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;

namespace Chronicle.Api.Tests;

/// <summary>Executions started from a scenario's record, and the stream of records, on the seeded sample.</summary>
public class ExecutionTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Scenario = "harbor-ttx";
    private static readonly Author Me = new() { App = "test", Via = Via.App };
    private readonly HttpClient http = factory.CreateClient();

    private static StringContent Json<T>(T value) => new(ChronicleJson.Serialize(value), Encoding.UTF8, "application/json");

    private static string NewId() => $"x-{Guid.NewGuid():N}";

    private async Task<HttpResponseMessage> StartExecution(string scenario, string id, string? name = "First run") =>
        await http.PostAsJsonAsync($"/api/chronicles/{scenario}/executions", new { id, name });

    private async Task<ChronicleRecord> Read(string id) =>
        ChronicleJson.Deserialize<ChronicleRecord>(await http.GetStringAsync($"/api/chronicles/{id}?audience=designer"));

    private static async Task<string?> Code(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())?["code"]?.GetValue<string>();

    [Fact]
    public async Task An_execution_copies_the_scenarios_world_intent_and_assignments_with_their_ids_and_authors()
    {
        var id = NewId();
        var response = await StartExecution(Scenario, id);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal($"/api/chronicles/{id}", response.Headers.Location!.AbsolutePath);

        var scenario = await Read(Scenario);
        var execution = await Read(id);
        Assert.Equal((ChronicleRole.Execution, "First run"), (execution.Role, execution.Name));
        Assert.Equal([Scenario], execution.SeededFrom);
        Assert.Equal(scenario.World.Select(i => i.Id), execution.World.Select(i => i.Id));
        Assert.Equal(scenario.Intent.Select(i => i.Id), execution.Intent.Select(i => i.Id));
        Assert.Equal(scenario.AsBuilt.OfType<Assignment>().Select(i => i.Id), execution.AsBuilt.Select(i => i.Id));
        Assert.All(execution.AsBuilt, i => Assert.IsType<Assignment>(i));
        Assert.Empty(execution.AsRun);
        Assert.Empty(execution.Lessons);

        // The original author, not the caller.
        var phish = execution.History.Single(e => e.ItemId == "pe-phish");
        Assert.Equal(("scenario-builder", "designer@example.org"), (phish.Author.App, phish.Author.Actor));
        Assert.Equal("ghosts", execution.History.Single(e => e.ItemId == "as-ghosts-pe-phish").Author.App);
        Assert.Empty(JsonNode.Parse(await http.GetStringAsync($"/api/chronicles/{id}/findings"))!.AsArray());
    }

    [Fact]
    public async Task Later_changes_to_either_record_stay_in_that_record()
    {
        // A scenario of its own, so changing it doesn't disturb the other tests.
        var scenarioId = NewId();
        var start = await http.PostAsync("/api/chronicles", Json(ChronicleRecord.Start(scenarioId, "Scenario", EventKind.Exercise, DateTimeOffset.UtcNow)));
        Assert.Equal(HttpStatusCode.Created, start.StatusCode);
        var fact = Entry.Add(scenarioId, Part.World, new Fact { Id = "f", Text = "before" }, Me, DateTimeOffset.UtcNow);
        (await http.PostAsync($"/api/chronicles/{scenarioId}/entries", Json(fact))).EnsureSuccessStatusCode();

        var id = NewId();
        Assert.Equal(HttpStatusCode.Created, (await StartExecution(scenarioId, id, name: null)).StatusCode);
        Assert.Equal("Scenario", (await Read(id)).Name);

        var revise = Entry.Revise(scenarioId, Part.World, new Fact { Id = "f", Text = "after" }, fact.Id, Me, DateTimeOffset.UtcNow);
        (await http.PostAsync($"/api/chronicles/{scenarioId}/entries", Json(revise))).EnsureSuccessStatusCode();
        var added = Entry.Add(scenarioId, Part.Intent, new Rule { Id = "r", Text = "new rule" }, Me, DateTimeOffset.UtcNow);
        (await http.PostAsync($"/api/chronicles/{scenarioId}/entries", Json(added))).EnsureSuccessStatusCode();
        Assert.Equal("before", ((Fact)Assert.Single((await Read(id)).World)).Text);
        Assert.Empty((await Read(id)).Intent);

        var milestone = Entry.Add(id, Part.AsRun, new Milestone { Id = "start", At = DateTimeOffset.UtcNow, Type = MilestoneType.Start }, Me, DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.Created, (await http.PostAsync($"/api/chronicles/{id}/entries", Json(milestone))).StatusCode);
        Assert.Empty((await Read(scenarioId)).AsRun);
    }

    [Fact]
    public async Task An_execution_needs_a_scenario_and_an_id_of_its_own()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await StartExecution("no-such-scenario", NewId())).StatusCode);

        var id = NewId();
        Assert.Equal(HttpStatusCode.Created, (await StartExecution(Scenario, id)).StatusCode);
        var again = await StartExecution(Scenario, id);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("CHRONICLE_EXISTS", await Code(again));
        Assert.Equal(HttpStatusCode.Conflict, (await StartExecution(Scenario, Scenario)).StatusCode);

        var ofAnExecution = await StartExecution(id, NewId());
        Assert.Equal((HttpStatusCode)422, ofAnExecution.StatusCode);
        Assert.Equal("NOT_A_SCENARIO", await Code(ofAnExecution));

        var noId = await http.PostAsJsonAsync($"/api/chronicles/{Scenario}/executions", new { id = " " });
        Assert.Equal(HttpStatusCode.BadRequest, noId.StatusCode);
        Assert.Equal("BAD_ID", await Code(noId));
        var badId = await StartExecution(Scenario, "not an id");
        Assert.Equal((HttpStatusCode)422, badId.StatusCode);
        Assert.Contains("ID_FORMAT", await badId.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_list_says_each_records_role_and_what_it_was_seeded_from()
    {
        var id = NewId();
        (await StartExecution(Scenario, id)).EnsureSuccessStatusCode();
        var list = JsonNode.Parse(await http.GetStringAsync("/api/chronicles"))!.AsArray();

        var scenario = list.Single(c => (string)c!["id"]! == Scenario)!;
        Assert.Equal("scenario", (string)scenario["role"]!);
        var execution = list.Single(c => (string)c!["id"]! == id)!;
        Assert.Equal("execution", (string)execution["role"]!);
        Assert.Equal([Scenario], execution["seededFrom"]!.AsArray().Select(s => (string)s!));
    }

    [Fact]
    public async Task The_stream_lists_the_records_then_says_ready_then_sends_each_new_one()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var stream = await http.GetStreamAsync("/api/chronicles/stream", cts.Token);
        using var reader = new StreamReader(stream);

        var listed = new List<JsonNode>();
        var (type, data) = await Sse.Next(reader, cts.Token);
        while (type == "chronicle")
        {
            listed.Add(JsonNode.Parse(data)!);
            (type, data) = await Sse.Next(reader, cts.Token);
        }
        Assert.Equal("ready", type);
        Assert.Equal(listed.Count.ToString(), data);
        var harbor = listed.Single(c => (string)c["id"]! == Scenario);
        Assert.Equal(("scenario", "designer", false), ((string)harbor["role"]!, (string)harbor["yourRung"]!, (bool)harbor["archived"]!));
        Assert.Equal(JsonNode.Parse(await http.GetStringAsync("/api/chronicles"))!.AsArray().Count, listed.Count);

        var started = NewId();
        (await http.PostAsync("/api/chronicles", Json(ChronicleRecord.Start(started, "New", EventKind.Training, DateTimeOffset.UtcNow)))).EnsureSuccessStatusCode();
        (type, data) = await Sse.Next(reader, cts.Token);
        Assert.Equal(("chronicle", started), (type, (string)JsonNode.Parse(data)!["id"]!));

        var execution = NewId();
        (await StartExecution(Scenario, execution)).EnsureSuccessStatusCode();
        (type, data) = await Sse.Next(reader, cts.Token);
        var heard = JsonNode.Parse(data)!;
        Assert.Equal(("chronicle", execution, "execution"), (type, (string)heard["id"]!, (string)heard["role"]!));
        Assert.Equal([Scenario], heard["seededFrom"]!.AsArray().Select(s => (string)s!));
        Assert.True((long)heard["entries"]! > 0);
    }

    [Fact]
    public async Task The_openapi_document_lists_the_new_routes()
    {
        var paths = JsonNode.Parse(await http.GetStringAsync("/openapi/v1.json"))!["paths"]!.AsObject().Select(p => p.Key).ToList();
        Assert.Contains("/api/chronicles/{scenarioId}/executions", paths);
        Assert.Contains("/api/chronicles/stream", paths);
    }
}

/// <summary>Reads server-sent events off a stream.</summary>
public static class Sse
{
    /// <summary>The next event: its type and data.</summary>
    public static async Task<(string Type, string Data)> Next(StreamReader reader, CancellationToken ct)
    {
        string type = "message", data = "";
        var any = false;
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line.Length == 0)
            {
                if (any)
                    return (type, data);
                continue;
            }
            any = true;
            if (line.StartsWith("event: "))
                type = line["event: ".Length..];
            else if (line.StartsWith("data: "))
                data = line["data: ".Length..];
            else if (line == "data:")
                data = "";
        }
        throw new EndOfStreamException();
    }
}
