// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;

namespace Chronicle.Tests;

/// <summary>
/// schema/offsets.conformance.json, which every app that reads a planned event's offset runs: each accepted offset
/// reads as exactly its seconds, and each refused one is refused.
/// </summary>
public class OffsetTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);
    private static readonly Author Me = new() { App = "test", Via = Via.Person };
    private static readonly JsonNode Conformance = JsonNode.Parse(File.ReadAllText(Files.OffsetsConformance))!;
    private static readonly JsonSchema EntrySchema = JsonSchema.FromText(ChronicleSchema.Entry().ToJsonString().Replace("urn:ranger:chronicle:entry", "urn:test:offsets:entry"));

    public static TheoryData<string, double> Accepted()
    {
        var cases = new TheoryData<string, double>();
        foreach (var c in Conformance["accepted"]!.AsArray())
            cases.Add((string)c!["offset"]!, (double)c["seconds"]!);
        return cases;
    }

    public static TheoryData<string> Refused() => new(Conformance["refused"]!.AsArray().Select(c => (string)c!));

    private static ChronicleRecord Empty() => ChronicleRecord.Start("t", "Test", EventKind.Training, At);

    /// <summary>An entry as an app sends it, its planned event's offset the string given.</summary>
    private static string EntryJson(string offset, Guid? revises = null)
    {
        var planned = new PlannedEvent { Id = "pe-1", Title = "Phishing email", Inject = new() { Channel = "email", Content = "Click here." } };
        var entry = revises is { } r ? Entry.Revise("t", Part.Intent, planned, r, Me, At) : Entry.Add("t", Part.Intent, planned, Me, At);
        var json = JsonNode.Parse(ChronicleJson.Serialize(entry, indented: false))!;
        json["item"]!["offset"] = offset;
        return json.ToJsonString();
    }

    private static bool PassesSchema(string json) => EntrySchema.Evaluate(JsonDocument.Parse(json).RootElement).IsValid;

    [Theory]
    [MemberData(nameof(Accepted))]
    public void An_accepted_offset_reads_as_its_seconds_is_stored_and_round_trips(string offset, double seconds)
    {
        var json = EntryJson(offset);
        Assert.True(PassesSchema(json));
        var entry = ChronicleJson.Deserialize<Entry>(json);
        Assert.Equal(TimeSpan.FromSeconds(seconds), Assert.IsType<PlannedEvent>(entry.Item).Offset);

        var record = Projection.Append(Empty(), entry);
        Assert.DoesNotContain(Validation.Check(record), f => f.Severity == Severity.Error);
        var written = JsonNode.Parse(ChronicleJson.Serialize(record))!;
        Assert.Equal(offset, (string)written["intent"]![0]!["offset"]!);
        Assert.Equal(offset, (string)written["history"]![0]!["item"]!["offset"]!);
        Assert.Equal(TimeSpan.FromSeconds(seconds), Assert.IsType<PlannedEvent>(ChronicleJson.Deserialize<ChronicleRecord>(written.ToJsonString()).Intent[0]).Offset);
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public void A_refused_offset_is_refused_on_an_add_and_on_a_revise(string offset)
    {
        var add = ChronicleJson.Deserialize<Entry>(EntryJson("00:10:00"));
        var record = Projection.Append(Empty(), add);

        foreach (var (json, to) in new[] { (EntryJson(offset), Empty()), (EntryJson(offset, add.Id), record) })
        {
            Assert.False(PassesSchema(json));
            Entry entry;
            try
            {
                entry = ChronicleJson.Deserialize<Entry>(json);
            }
            catch (JsonException)
            {
                continue;   // unreadable
            }
            // Readable, so negative: never read as zero, and refused when it is written.
            Assert.True(Assert.IsType<PlannedEvent>(entry.Item).Offset < TimeSpan.Zero);
            Assert.Equal("PLANNED_EVENT_OFFSET_NEGATIVE", Assert.Throws<ChronicleException>(() => Projection.Append(to, entry)).Code);
        }
    }

    [Fact]
    public void A_record_holding_a_negative_offset_is_an_error()
    {
        var planned = new PlannedEvent { Id = "pe-1", Title = "x", Inject = new() { Channel = "email", Content = "c" }, Offset = TimeSpan.FromMinutes(-5) };
        var record = Empty() with { Intent = [planned] };
        var finding = Assert.Single(Validation.Check(record, isView: true));
        Assert.Equal((Severity.Error, "PLANNED_EVENT_OFFSET_NEGATIVE", "pe-1"), (finding.Severity, finding.Code, finding.ItemId));

        Assert.Empty(Validation.Check(record with { Intent = [planned with { Offset = TimeSpan.Zero }] }, isView: true));
    }

    [Fact]
    public void The_schemas_say_an_offset_is_never_negative()
    {
        foreach (var schema in new[] { ChronicleSchema.Record(), ChronicleSchema.Entry() })
        {
            var offset = schema["$defs"]!["PlannedEvent"]!["properties"]!["offset"]!;
            Assert.Contains("never negative", (string)offset["description"]!);
            Assert.StartsWith("^(", (string)offset["pattern"]!);
        }
    }
}
