// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Chronicle.Api.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Chronicle.Api.Tests;

/// <summary>The API on a fresh database, seeded with the sample Chronicles.</summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    private readonly string db = Path.Combine(Path.GetTempPath(), $"chronicle-{Guid.NewGuid():N}.db");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:Chronicle", $"Data Source={db};Pooling=false");
        builder.UseSetting("Samples:Directory", Path.Combine(Root(), "samples"));
        builder.UseSetting("Samples:Seed", "true");
    }

    private static string Root([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, ".."));

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        File.Delete(db);
    }
}

public class ApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static readonly Author Me = new() { App = "test", Via = Via.App };
    private readonly HttpClient http = factory.CreateClient();

    private static StringContent Json<T>(T value) => new(ChronicleJson.Serialize(value), Encoding.UTF8, "application/json");

    private async Task<string> NewChronicle()
    {
        var id = $"t-{Guid.NewGuid():N}";
        var response = await http.PostAsync("/api/chronicles", Json(ChronicleRecord.Start(id, "Test", EventKind.Training, DateTimeOffset.UtcNow)));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return id;
    }

    [Fact]
    public async Task The_version_is_the_csprojs_number_alone()
    {
        var version = (string)JsonNode.Parse(await http.GetStringAsync("/api/version"))!["version"]!;
        Assert.Equal(typeof(Program).Assembly.GetName().Version!.ToString(3), version);
    }

    [Fact]
    public async Task The_sample_is_seeded_and_listed()
    {
        var list = JsonNode.Parse(await http.GetStringAsync("/api/chronicles"))!.AsArray();
        Assert.Contains(list, c => (string)c!["id"]! == "harbor-ttx");
    }

    [Fact]
    public async Task A_Chronicle_is_archived_and_restored_and_stays_readable_and_publishable()
    {
        var id = await NewChronicle();
        async Task<JsonNode> Listed() =>
            JsonNode.Parse(await http.GetStringAsync("/api/chronicles"))!.AsArray().Single(c => (string)c!["id"]! == id)!;
        Assert.False((bool)(await Listed())["archived"]!);

        var archived = await http.PutAsync($"/api/chronicles/{id}/archive", new StringContent("""{ "archived": true }""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
        Assert.True((bool)JsonNode.Parse(await archived.Content.ReadAsStringAsync())!["archived"]!);
        Assert.True((bool)(await Listed())["archived"]!);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"/api/chronicles/{id}")).StatusCode);
        var add = Entry.Add(id, Part.World, new Fact { Id = "f", Text = "one" }, Me, DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.Created, (await http.PostAsync($"/api/chronicles/{id}/entries", Json(add))).StatusCode);
        var reloaded = new ChronicleStore(factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("Chronicle")!, NullLogger<ChronicleStore>.Instance);
        reloaded.Load();
        Assert.True(reloaded.All().Single(c => c.Record.Id == id).Archived);

        (await http.PutAsync($"/api/chronicles/{id}/archive", new StringContent("""{ "archived": false }""", Encoding.UTF8, "application/json"))).EnsureSuccessStatusCode();
        Assert.False((bool)(await Listed())["archived"]!);
        Assert.Equal(HttpStatusCode.NotFound,
            (await http.PutAsync("/api/chronicles/nope/archive", new StringContent("""{ "archived": true }""", Encoding.UTF8, "application/json"))).StatusCode);
    }

    [Theory]
    [InlineData(""" "name": "x", "kind": "nope" """)]
    [InlineData(""" "name": "x" """)]
    [InlineData(""" "kind": "training" """)]
    [InlineData(""" "name": "x", "kind": "training", "scenarioType": {} """)]
    [InlineData(""" "name": "x", "kind": "training", "scenarioType": { "version": "1.0" } """)]
    public async Task A_name_kind_or_scenario_type_a_new_record_is_refused_for_is_refused_the_same_when_set_later(string header)
    {
        var id = await NewChronicle();
        StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");

        var create = await http.PostAsync("/api/chronicles", Body($$"""{ "schemaVersion": "0.1.0", "id": "t-{{Guid.NewGuid():N}}", "created": "2026-01-01T00:00:00Z", {{header}} }"""));
        var set = await http.PutAsync($"/api/chronicles/{id}/header", Body($$"""{ {{header}} }"""));

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (create.StatusCode, set.StatusCode));
        Assert.Equal("Test", (string)JsonNode.Parse(await http.GetStringAsync($"/api/chronicles/{id}"))!["name"]!);
    }

    [Fact]
    public async Task A_records_name_kind_scenario_type_and_description_are_set_and_its_next_execution_copies_them()
    {
        var id = await NewChronicle();
        var add = Entry.Add(id, Part.World, new Fact { Id = "f", Text = "one" }, Me, DateTimeOffset.UtcNow);
        (await http.PostAsync($"/api/chronicles/{id}/entries", Json(add))).EnsureSuccessStatusCode();
        StringContent Header(string json) => new(json, Encoding.UTF8, "application/json");

        var set = await http.PutAsync($"/api/chronicles/{id}/header",
            Header("""{ "name": "Harbor Blackout II", "kind": "exercise", "scenarioType": { "id": "tabletop", "version": "2.0" }, "description": "A port loses power." }"""));

        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        Assert.Equal("Harbor Blackout II", (string)JsonNode.Parse(await set.Content.ReadAsStringAsync())!["name"]!);
        var record = JsonNode.Parse(await http.GetStringAsync($"/api/chronicles/{id}"))!;
        Assert.Equal(("Harbor Blackout II", "exercise", "tabletop", "2.0", "A port loses power."),
            ((string)record["name"]!, (string)record["kind"]!, (string)record["scenarioType"]!["id"]!, (string)record["scenarioType"]!["version"]!, (string)record["description"]!));
        // Nothing else of the record changes, and it is the same after a restart.
        Assert.Single(record["world"]!.AsArray());
        Assert.Single(record["history"]!.AsArray());
        var reloaded = new ChronicleStore(factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("Chronicle")!, NullLogger<ChronicleStore>.Instance);
        reloaded.Load();
        Assert.Equal(("Harbor Blackout II", EventKind.Exercise, "2.0", 1), (reloaded.Get(id)!.Name, reloaded.Get(id)!.Kind, reloaded.Get(id)!.ScenarioType!.Version, reloaded.Get(id)!.World.Count));

        var execution = await http.PostAsync($"/api/chronicles/{id}/executions", Header($$"""{ "id": "{{id}}-x1" }"""));
        var copy = JsonNode.Parse(await execution.Content.ReadAsStringAsync())!;
        Assert.Equal(("Harbor Blackout II", "exercise", "2.0"), ((string)copy["name"]!, (string)copy["kind"]!, (string)copy["scenarioType"]!["version"]!));

        // Left out, the scenario type and the description are cleared; a name is required; an execution's record keeps its own.
        (await http.PutAsync($"/api/chronicles/{id}/header", Header("""{ "name": "Harbor Blackout II", "kind": "training" }"""))).EnsureSuccessStatusCode();
        var cleared = JsonNode.Parse(await http.GetStringAsync($"/api/chronicles/{id}"))!;
        Assert.Null(cleared["scenarioType"]);
        Assert.Null(cleared["description"]);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PutAsync($"/api/chronicles/{id}/header", Header("""{ "name": " ", "kind": "training" }"""))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PutAsync("/api/chronicles/nope/header", Header("""{ "name": "x", "kind": "training" }"""))).StatusCode);
        Assert.Equal("2.0", (string)JsonNode.Parse(await http.GetStringAsync($"/api/chronicles/{id}-x1"))!["scenarioType"]!["version"]!);
    }

    [Fact]
    public async Task A_read_is_the_audience_asked_for_and_otherwise_the_callers_rung()
    {
        // Without a sign-in the caller is an Administrator, a Designer on every record.
        Assert.Contains("patient-zero", await http.GetStringAsync("/api/chronicles/harbor-ttx"));
        var participant = await http.GetStringAsync("/api/chronicles/harbor-ttx?audience=participant");
        Assert.DoesNotContain("patient-zero", participant);
        Assert.Contains("patient-zero", await http.GetStringAsync("/api/chronicles/harbor-ttx?audience=excon"));
        Assert.Contains("harbor-master-away", await http.GetStringAsync("/api/chronicles/harbor-ttx?audience=participant&viewers=office-staff"));
    }

    [Fact]
    public async Task Entries_are_published_and_a_stale_revise_is_a_conflict()
    {
        var id = await NewChronicle();
        var add = Entry.Add(id, Part.World, new Fact { Id = "f", Text = "one", Visibility = Audience.Participant }, Me, DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.Created, (await http.PostAsync($"/api/chronicles/{id}/entries", Json(add))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync($"/api/chronicles/{id}/entries", Json(add))).StatusCode);

        var revise = Entry.Revise(id, Part.World, new Fact { Id = "f", Text = "two" }, add.Id, Me, DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.Created, (await http.PostAsync($"/api/chronicles/{id}/entries", Json(revise))).StatusCode);

        var stale = Entry.Revise(id, Part.World, new Fact { Id = "f", Text = "three" }, add.Id, Me, DateTimeOffset.UtcNow);
        var conflict = await http.PostAsync($"/api/chronicles/{id}/entries", Json(stale));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("STALE", (string)JsonNode.Parse(await conflict.Content.ReadAsStringAsync())!["code"]!);

        var history = JsonNode.Parse(await http.GetStringAsync($"/api/chronicles/{id}/entries?audience=designer"))!.AsArray();
        Assert.Equal([1L, 2L], history.Select(e => (long)e!["sequence"]!));
    }

    [Fact]
    public async Task A_bad_entry_is_refused_with_its_rule()
    {
        var id = await NewChronicle();
        var misplaced = Entry.Add(id, Part.Lessons, new Fact { Id = "f", Text = "x" }, Me, DateTimeOffset.UtcNow);
        var response = await http.PostAsync($"/api/chronicles/{id}/entries", Json(misplaced));
        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Contains("KIND_NOT_IN_PART", await response.Content.ReadAsStringAsync());

        var malformed = new StringContent("""{ "id": "nope" }""", Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsync($"/api/chronicles/{id}/entries", malformed)).StatusCode);
    }

    [Fact]
    public async Task An_import_must_match_its_history()
    {
        var sample = ChronicleJson.Deserialize<ChronicleRecord>(await http.GetStringAsync("/api/chronicles/harbor-ttx?audience=designer"));
        var tampered = sample with { Id = "tampered", History = [], };
        var response = await http.PostAsync("/api/chronicles", Json(tampered));
        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await http.PostAsync("/api/chronicles", Json(sample))).StatusCode);
    }

    [Fact]
    public async Task A_subscriber_gets_the_history_then_live_entries_it_may_see()
    {
        var id = await NewChronicle();
        var secret = Entry.Add(id, Part.World, new Fact { Id = "secret", Text = "ground truth" }, Me, DateTimeOffset.UtcNow);
        await http.PostAsync($"/api/chronicles/{id}/entries", Json(secret));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var stream = await http.GetStreamAsync($"/api/chronicles/{id}/entries/stream?audience=participant&parts=world", cts.Token);
        using var reader = new StreamReader(stream);
        // Nothing in the history is the participant's, so the stream is ready at once, caught up to entry 1.
        Assert.Equal(("ready", "1"), await NextEvent(reader, cts.Token));

        var open = Entry.Add(id, Part.World, new Fact { Id = "open", Text = "public", Visibility = Audience.Participant }, Me, DateTimeOffset.UtcNow);
        await http.PostAsync($"/api/chronicles/{id}/entries", Json(open));
        var (type, data) = await NextEvent(reader, cts.Token);
        Assert.Equal("entry", type);
        var entry = ChronicleJson.Deserialize<Entry>(data);
        Assert.Equal(("open", 2L), (entry.ItemId, entry.Sequence!.Value));
    }

    /// <summary>The next server-sent event: its type and data.</summary>
    private static async Task<(string Type, string Data)> NextEvent(StreamReader reader, CancellationToken ct)
    {
        string type = "message", data = "";
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line.Length == 0)
                return (type, data);
            if (line.StartsWith("event: "))
                type = line["event: ".Length..];
            else if (line.StartsWith("data: "))
                data = line["data: ".Length..];
        }
        throw new EndOfStreamException();
    }

    [Fact]
    public async Task A_published_entry_has_its_own_address_and_hidden_ones_are_not_found()
    {
        var id = await NewChronicle();
        var open = Entry.Add(id, Part.World, new Fact { Id = "open", Text = "x", Visibility = Audience.Participant }, Me, DateTimeOffset.UtcNow);
        var created = await http.PostAsync($"/api/chronicles/{id}/entries", Json(open));
        Assert.Equal($"/api/chronicles/{id}/entries/1", created.Headers.Location!.AbsolutePath);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"/api/chronicles/{id}/entries/1")).StatusCode);

        var secret = Entry.Add(id, Part.World, new Fact { Id = "secret", Text = "x" }, Me, DateTimeOffset.UtcNow);
        await http.PostAsync($"/api/chronicles/{id}/entries", Json(secret));
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/api/chronicles/{id}/entries/2?audience=participant")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"/api/chronicles/{id}/entries/2?audience=excon")).StatusCode);
    }

    [Fact]
    public async Task Entries_filter_by_repeated_parts_and_kinds()
    {
        var history = JsonNode.Parse(await http.GetStringAsync(
            "/api/chronicles/harbor-ttx/entries?audience=designer&parts=world&parts=intent&kinds=fact&kinds=rule"))!.AsArray();
        Assert.NotEmpty(history);
        Assert.All(history, e => Assert.Contains((string)e!["kind"]!, new[] { "fact", "rule" }));
    }

    [Fact]
    public async Task Validate_checks_without_storing()
    {
        var record = ChronicleRecord.Start("never-stored", "x", EventKind.Training, DateTimeOffset.UtcNow);
        var findings = JsonNode.Parse(await (await http.PostAsync("/api/chronicles/validate", Json(record))).Content.ReadAsStringAsync())!.AsArray();
        Assert.Empty(findings);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/chronicles/never-stored")).StatusCode);
    }

    [Fact]
    public async Task Unknown_chronicles_and_bad_audiences_are_refused()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/chronicles/nope")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync("/api/chronicles/harbor-ttx?audience=everyone")).StatusCode);
    }

    [Fact]
    public async Task The_openapi_document_lists_each_controller()
    {
        var paths = JsonNode.Parse(await http.GetStringAsync("/openapi/v1.json"))!["paths"]!.AsObject().Select(p => p.Key).ToList();
        Assert.Contains("/api/chronicles", paths);
        Assert.Contains("/api/chronicles/{chronicleId}/entries/stream", paths);
        Assert.Contains("/api/schema/record", paths);
    }

    [Fact]
    public async Task The_schemas_are_served()
    {
        var schema = JsonNode.Parse(await http.GetStringAsync("/api/schema/entry"))!;
        Assert.Equal("urn:ranger:chronicle:entry:v0", (string)schema["$id"]!);
    }

    [Fact]
    public async Task The_Ranger_apps_are_listed_as_appsettings_lists_them()
    {
        var apps = JsonNode.Parse(await http.GetStringAsync("/api/apps"))!.AsArray();
        Assert.Equal(["mission-control", "grayspace", "chronicle", "ghosts"], apps.Select(a => (string)a!["id"]!));
        Assert.Equal(["Mission Control", "GraySpace", "Chronicle", "GHOSTS"], apps.Select(a => (string)a!["name"]!));
        Assert.Equal("http://localhost:4320", (string)apps[2]!["url"]!);
        Assert.Equal("http://localhost:8080/", (string)apps[1]!["url"]!);
        Assert.Null(apps[3]!["url"]);
    }
}
