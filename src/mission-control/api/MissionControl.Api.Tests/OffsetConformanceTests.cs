// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using Chronicle;
using MissionControl.Api.Domain;

namespace MissionControl.Api.Tests;

/// <summary>
/// Chronicle's schema/offsets.conformance.json (linked into Fixtures, not copied), which every app that reads a planned
/// event's offset runs: each accepted offset reads as exactly its seconds and is written to Chronicle as it was read,
/// and each refused one is refused, never read as zero. The file is about the strings that travel through Chronicle;
/// what a person may type besides (00:40, 1h30m, T+00:10) is TimelineEventTests'.
/// </summary>
public class OffsetConformanceTests
{
    private static readonly JsonNode Conformance =
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "offsets.conformance.json")))!;

    public static TheoryData<string, double> Accepted()
    {
        var cases = new TheoryData<string, double>();
        foreach (var c in Conformance["accepted"]!.AsArray())
            cases.Add((string)c!["offset"]!, (double)c["seconds"]!);
        return cases;
    }

    public static TheoryData<string> Refused()
    {
        var cases = new TheoryData<string>();
        foreach (var c in Conformance["refused"]!.AsArray())
            cases.Add((string)c!);
        return cases;
    }

    [Theory]
    [MemberData(nameof(Accepted))]
    public void An_accepted_offset_reads_as_its_seconds_and_is_written_to_Chronicle_unchanged(string offset, double seconds)
    {
        Assert.Equal(offset, TimelineEvents.Offset(offset, out var invalid));
        Assert.False(invalid);

        // As an answer stores it and reads it back.
        var stored = TimelineEvents.ToJson(new TimelineEvent("E1", "Phishing email", Offset: offset));
        var e = Assert.Single(TimelineEvents.Read(new JsonArray(stored)));
        Assert.Equal(offset, e.Offset);
        Assert.Equal(TimeSpan.FromSeconds(seconds), e.OffsetSpan);

        // As the record builder writes it, and as Chronicle reads that.
        var item = ChronicleRecordBuilder.ItemOf("plannedEvent", ChronicleRecordBuilder.PlannedEventId(e.Id),
            ChronicleRecordBuilder.PlannedEventFields(e, "excon", _ => null, [], null));
        Assert.Equal(offset, (string)item["offset"]!);
        var planned = Assert.IsType<PlannedEvent>(ChronicleJson.Deserialize<Item>(item.ToJsonString()));
        Assert.Equal(TimeSpan.FromSeconds(seconds), planned.Offset);
    }

    [Theory]
    [InlineData("00:05:30.5000000")]
    [InlineData("00:05:30.5")]
    public void An_event_another_app_wrote_with_a_fraction_of_a_second_keeps_its_time_on_an_executions_timeline(string offset)
    {
        var record = JsonNode.Parse($$"""
            {"intent":[
              {"kind":"plannedEvent","id":"pe-late","title":"Later","offset":"00:06:00","visibility":"participant"},
              {"kind":"plannedEvent","id":"pe-1","title":"Phishing email","offset":"{{offset}}","visibility":"participant"}]}
            """)!.AsObject();
        var now = new DateTime(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc);

        var (phases, next, _, _) = Timeline.ForExecution(record, 2, TimeSpan.FromMinutes(5), running: true, now);

        // It has a time (so it is ordered by it, and due by it), not "no time".
        Assert.Equal(["pe-1", "pe-late"], phases.SelectMany(p => p.Events).Select(e => e.Id));
        Assert.Equal(("pe-1", "00:05:30.5000000", now.AddSeconds(30.5)), (next!.Id, next.Offset, next.DueAt));
        Assert.DoesNotContain(ExecutionReadiness.Check(record, 2), f => f.Code == "EVENT_NO_TIME");
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public void A_refused_offset_is_refused_and_never_read_as_zero(string offset)
    {
        // Read as it travels through Chronicle, it is no time at all.
        Assert.Null(new TimelineEvent("E1", "x", Offset: offset).OffsetSpan);

        // Typed in, it is refused too, unless it is one of the friendlier forms a person may type (T+5m is five minutes
        // from the start); then what is written is a canonical offset, and not zero.
        var written = TimelineEvents.Offset(offset, out var invalid);
        if (written is null)
        {
            Assert.True(invalid);
            var answer = JsonNode.Parse($$"""[{"title":"x","offset":"{{offset}}"}]""");
            Assert.Contains(offset, TimelineEvents.Validate("keyEvents", answer, null, null, out _));
            Assert.Null(Assert.Single(TimelineEvents.Read(answer)).Offset);
            return;
        }
        Assert.False(offset.StartsWith('-'), "A negative offset is always refused.");
        Assert.True(new TimelineEvent("E1", "x", Offset: written).OffsetSpan > TimeSpan.Zero);
    }
}
