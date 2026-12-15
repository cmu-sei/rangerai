// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Chronicle.Api.Tests;

/// <summary>
/// schema/offsets.conformance.json through the API: an accepted offset is stored and read back as it was sent; a
/// refused one, negative or unreadable, is answered 4xx and never stored.
/// </summary>
public class OffsetTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static readonly Author Me = new() { App = "test", Via = Via.App };
    private static readonly JsonNode Conformance = JsonNode.Parse(File.ReadAllText(Path.Combine(Root(), "schema", "offsets.conformance.json")))!;
    private readonly HttpClient http = factory.CreateClient();

    private static string Root([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, ".."));

    public static TheoryData<string, double> Accepted()
    {
        var cases = new TheoryData<string, double>();
        foreach (var c in Conformance["accepted"]!.AsArray())
            cases.Add((string)c!["offset"]!, (double)c["seconds"]!);
        return cases;
    }

    public static TheoryData<string> Refused() => new(Conformance["refused"]!.AsArray().Select(c => (string)c!));

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private async Task<string> NewChronicle()
    {
        var id = $"t-{Guid.NewGuid():N}";
        var record = ChronicleRecord.Start(id, "Test", EventKind.Training, DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.Created, (await http.PostAsync("/api/chronicles", Json(ChronicleJson.Serialize(record)))).StatusCode);
        return id;
    }

    /// <summary>An entry as an app sends it, its planned event's offset the string given.</summary>
    private static (Guid Id, string Json) EntryJson(string chronicleId, string offset, Guid? revises = null)
    {
        var planned = new PlannedEvent { Id = "pe-1", Title = "Phishing email", Inject = new() { Channel = "email", Content = "Click here." } };
        var entry = revises is { } r
            ? Entry.Revise(chronicleId, Part.Intent, planned, r, Me, DateTimeOffset.UtcNow)
            : Entry.Add(chronicleId, Part.Intent, planned, Me, DateTimeOffset.UtcNow);
        var json = JsonNode.Parse(ChronicleJson.Serialize(entry, indented: false))!;
        json["item"]!["offset"] = offset;
        return (entry.Id, json.ToJsonString());
    }

    private async Task<JsonNode> Record(string id) => JsonNode.Parse(await http.GetStringAsync($"/api/chronicles/{id}?audience=designer"))!;

    [Theory]
    [MemberData(nameof(Accepted))]
    public async Task An_accepted_offset_is_stored_and_read_back_as_sent(string offset, double seconds)
    {
        var id = await NewChronicle();
        var response = await http.PostAsync($"/api/chronicles/{id}/entries", Json(EntryJson(id, offset).Json));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(offset, (string)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["item"]!["offset"]!);

        var record = await Record(id);
        Assert.Equal(offset, (string)record["intent"]![0]!["offset"]!);
        var read = ChronicleJson.Deserialize<ChronicleRecord>(record.ToJsonString());
        Assert.Equal(TimeSpan.FromSeconds(seconds), Assert.IsType<PlannedEvent>(read.Intent[0]).Offset);
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task A_refused_offset_is_refused_on_an_add_and_on_a_revise_and_never_stored(string offset)
    {
        var id = await NewChronicle();
        var refused = await http.PostAsync($"/api/chronicles/{id}/entries", Json(EntryJson(id, offset).Json));
        await AssertRefused(refused, offset);
        Assert.Null((await Record(id))["intent"]);

        var (added, add) = EntryJson(id, "00:10:00");
        Assert.Equal(HttpStatusCode.Created, (await http.PostAsync($"/api/chronicles/{id}/entries", Json(add))).StatusCode);
        refused = await http.PostAsync($"/api/chronicles/{id}/entries", Json(EntryJson(id, offset, added).Json));
        await AssertRefused(refused, offset);

        var record = await Record(id);
        Assert.Equal("00:10:00", (string)record["intent"]![0]!["offset"]!);
        Assert.Single(record["history"]!.AsArray());
    }

    [Fact]
    public async Task An_import_holding_a_negative_offset_is_refused()
    {
        var id = $"t-{Guid.NewGuid():N}";
        var planned = new PlannedEvent { Id = "pe-1", Title = "x", Offset = TimeSpan.FromMinutes(10), Inject = new() { Channel = "email", Content = "c" } };
        var record = Projection.Append(ChronicleRecord.Start(id, "Test", EventKind.Training, DateTimeOffset.UtcNow),
            Entry.Add(id, Part.Intent, planned, Me, DateTimeOffset.UtcNow));
        var json = ChronicleJson.Serialize(record).Replace("\"00:10:00\"", "\"-00:10:00\"");

        var response = await http.PostAsync("/api/chronicles", Json(json));
        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Contains("PLANNED_EVENT_OFFSET_NEGATIVE", await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/api/chronicles/{id}")).StatusCode);
    }

    /// <summary>422 with the rule for a negative offset; 400 for one that can't be read.</summary>
    private static async Task AssertRefused(HttpResponseMessage response, string offset)
    {
        var body = await response.Content.ReadAsStringAsync();
        if (offset.StartsWith('-'))
        {
            Assert.Equal((HttpStatusCode)422, response.StatusCode);
            Assert.Equal("PLANNED_EVENT_OFFSET_NEGATIVE", (string)JsonNode.Parse(body)!["code"]!);
        }
        else
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("offset", body);
        }
    }
}
