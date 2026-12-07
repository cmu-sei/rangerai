// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json;

namespace Chronicle.Tests;

/// <summary>What spec 0.4 adds: a record's role, executions started from a scenario, phases, and assignments.</summary>
public class ExecutionTests
{
    private static readonly ChronicleRecord Sample = HarborSample.Build();
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_record_is_a_scenario_unless_it_says_otherwise()
    {
        Assert.Equal(ChronicleRole.Scenario, ChronicleRecord.Start("t", "Test", EventKind.Training, Now).Role);
        var json = ChronicleJson.Serialize(ChronicleRecord.Start("t", "Test", EventKind.Training, Now)).Replace("\"role\": \"scenario\",", "");
        Assert.DoesNotContain("\"role\"", json);
        Assert.Equal(ChronicleRole.Scenario, ChronicleJson.Deserialize<ChronicleRecord>(json).Role);
        Assert.Contains("\"role\": \"execution\"", ChronicleJson.Serialize(ChronicleRecord.Start("t", "Test", EventKind.Training, Now) with { Role = ChronicleRole.Execution }));
    }

    [Fact]
    public void An_execution_copies_world_intent_and_assignments_and_nothing_else()
    {
        var execution = ChronicleRecord.StartExecution(Sample, "harbor-ttx-x1", "Harbor, first run", Now);

        Assert.Equal((ChronicleRole.Execution, "harbor-ttx-x1", "Harbor, first run"), (execution.Role, execution.Id, execution.Name));
        Assert.Equal(["harbor-ttx"], execution.SeededFrom);
        Assert.Equal((Sample.Kind, Sample.ScenarioType, Sample.Description), (execution.Kind, execution.ScenarioType, execution.Description));
        Assert.Equal(Now, execution.Created);

        Assert.Equal(Sample.World.Select(i => i.Id), execution.World.Select(i => i.Id));
        Assert.Equal(Sample.Intent.Select(i => i.Id), execution.Intent.Select(i => i.Id));
        Assert.Equal(["as-ghosts-pe-phish", "as-ghosts-pe-news"], execution.AsBuilt.Select(i => i.Id));
        Assert.Empty(execution.AsRun);
        Assert.Empty(execution.Lessons);
        // The items as they stand: the revised twist, and not the retracted rule.
        Assert.Contains("two weeks before play", ((Fact)execution.World.Single(i => i.Id == "patient-zero")).Text);
        Assert.DoesNotContain(execution.Intent, i => i.Id == "rule-press");
        Assert.Equal(ChronicleJson.Serialize(Sample.World), ChronicleJson.Serialize(execution.World));

        Assert.Empty(Validation.Check(execution));
    }

    [Fact]
    public void An_executions_copies_keep_their_authors_and_times_in_a_history_of_their_own()
    {
        var execution = ChronicleRecord.StartExecution(Sample, "harbor-ttx-x1", "Harbor, first run", Now);

        Assert.All(execution.History, e => Assert.Equal((Operation.Add, "harbor-ttx-x1"), (e.Op, e.ChronicleId)));
        Assert.Equal(Enumerable.Range(1, execution.History.Count).Select(n => (long)n), execution.History.Select(e => e.Sequence!.Value));
        Assert.Empty(execution.History.Select(e => e.Id).Intersect(Sample.History.Select(e => e.Id)));

        var lastWrite = Sample.History.Last(e => e.ItemId == "patient-zero");
        var copy = execution.History.Single(e => e.ItemId == "patient-zero");
        Assert.Equal((lastWrite.Author, lastWrite.RecordedAt), (copy.Author, copy.RecordedAt));
        Assert.StartsWith($"Copied from scenario 'harbor-ttx', entry {lastWrite.Sequence}", copy.Reason);

        var pool = execution.History.Single(e => e.ItemId == "office-staff");
        Assert.Equal(Via.Agent, pool.Author.Via);
        Assert.Equal("ghosts", execution.History.Single(e => e.ItemId == "as-ghosts-pe-news").Author.App);
    }

    [Fact]
    public void An_execution_is_started_from_a_scenario_only()
    {
        var execution = ChronicleRecord.StartExecution(Sample, "x1", "x", Now);
        Assert.Throws<ArgumentException>(() => ChronicleRecord.StartExecution(execution, "x2", "x", Now));
    }

    [Fact]
    public void An_execution_round_trips_exactly()
    {
        var execution = ChronicleRecord.StartExecution(Sample, "harbor-ttx-x1", "Harbor, first run", Now);
        var json = ChronicleJson.Serialize(execution);
        Assert.Equal(json, ChronicleJson.Serialize(ChronicleJson.Deserialize<ChronicleRecord>(json)));
        Assert.Contains("\"role\": \"execution\"", json);
    }

    [Fact]
    public void Planned_events_group_by_phase_ordered_by_their_earliest_event()
    {
        PlannedEvent E(string id, string? phase, int? minutes) =>
            new() { Id = id, Title = id, Phase = phase, Offset = minutes is { } m ? TimeSpan.FromMinutes(m) : null };
        var events = new[]
        {
            E("a", "Escalation", 60), E("b", "Initial access", 10), E("c", "Escalation", 30),
            E("d", null, 5), E("e", "Wrap up", null), E("f", "Initial access", 20)
        };

        var phases = PlannedEvent.ByPhase(events);

        Assert.Equal([null, "Initial access", "Escalation", "Wrap up"], phases.Select(p => p.Phase));
        Assert.Equal(["b", "f"], phases[1].Events.Select(e => e.Id));
        Assert.Equal(["a", "c"], phases[2].Events.Select(e => e.Id));
        Assert.Empty(PlannedEvent.ByPhase([]));
    }

    [Fact]
    public void A_phase_is_written_and_read_as_a_plain_string()
    {
        var item = ChronicleJson.Deserialize<Item>("""{ "kind": "plannedEvent", "id": "pe", "title": "t", "phase": "Initial access" }""");
        Assert.Equal("Initial access", Assert.IsType<PlannedEvent>(item).Phase);
    }
}

public class AssignmentTests
{
    private static readonly ChronicleRecord Sample = HarborSample.Build();

    private static ChronicleRecord With(params Item[] asBuilt) => Sample with { History = [], AsBuilt = [.. Sample.AsBuilt, .. asBuilt] };

    [Fact]
    public void An_assignment_reads_and_writes_its_fields()
    {
        var item = ChronicleJson.Deserialize<Item>("""
            { "kind": "assignment", "id": "as-excon-pe-news", "of": "pe-news", "by": "excon", "how": "Phone the communications lead",
              "reference": "call-sheet-4", "state": "needsApproval" }
            """);
        var assignment = Assert.IsType<Assignment>(item);
        Assert.Equal(("pe-news", "excon", AssignmentState.NeedsApproval), (assignment.Of, assignment.By, assignment.State));
        Assert.Equal([Part.AsBuilt], assignment.Parts);
        Assert.Contains("\"state\": \"needsApproval\"", ChronicleJson.Serialize<Item>(assignment));
    }

    [Theory]
    [InlineData("""{ "kind": "assignment", "id": "a", "by": "ghosts", "state": "confirmed" }""")]
    [InlineData("""{ "kind": "assignment", "id": "a", "of": "pe-news", "state": "confirmed" }""")]
    [InlineData("""{ "kind": "assignment", "id": "a", "of": "pe-news", "by": "ghosts" }""")]
    [InlineData("""{ "kind": "assignment", "id": "a", "of": "pe-news", "by": "ghosts", "state": "maybe" }""")]
    [InlineData("""{ "kind": "assignment", "id": "a", "of": "pe-news", "by": "ghosts", "state": 1 }""")]
    public void An_assignment_needs_of_by_and_a_known_state(string json) =>
        Assert.ThrowsAny<JsonException>(() => ChronicleJson.Deserialize<Item>(json));

    [Fact]
    public void An_assignment_of_an_event_that_isnt_there_is_an_error()
    {
        var finding = Assert.Single(Validation.Check(With(new Assignment { Id = "as-ghosts-pe-gone", Of = "pe-gone", By = "ghosts", State = AssignmentState.Confirmed })));
        Assert.Equal(("UNRESOLVED_REFERENCE", Severity.Error, "as-ghosts-pe-gone"), (finding.Code, finding.Severity, finding.ItemId));
    }

    [Fact]
    public void An_assignment_of_something_other_than_a_planned_event_is_an_error()
    {
        var finding = Assert.Single(Validation.Check(With(new Assignment { Id = "as-x", Of = "mail-01", By = "ghosts", State = AssignmentState.Confirmed })));
        Assert.Equal(("ASSIGNMENT_NOT_PLANNED_EVENT", Severity.Error), (finding.Code, finding.Severity));
    }

    [Fact]
    public void An_assignment_says_who_and_has_a_known_state()
    {
        var codes = Validation.Check(With(
            new Assignment { Id = "as-blank", Of = "pe-news", By = " ", State = AssignmentState.Confirmed },
            new Assignment { Id = "as-odd", Of = "pe-news", By = "ghosts", State = (AssignmentState)7 })).Select(f => f.Code).ToList();
        Assert.Equal(["ASSIGNMENT_BY_MISSING", "ASSIGNMENT_STATE"], codes);
    }

    [Fact]
    public void Several_apps_may_assign_themselves_to_one_event()
    {
        var record = With(new Assignment { Id = "as-excon-pe-news", Of = "pe-news", By = "excon", State = AssignmentState.Confirmed });
        Assert.Empty(Validation.Check(record));
    }

    [Fact]
    public void An_assignment_belongs_in_the_as_built()
    {
        var entry = Entry.Add("harbor-ttx", Part.Intent, new Assignment { Id = "as-x", Of = "pe-news", By = "ghosts", State = AssignmentState.Proposed },
            new Author { App = "ghosts", Via = Via.App }, DateTimeOffset.UtcNow);
        Assert.Equal("KIND_NOT_IN_PART", Assert.Throws<ChronicleException>(() => Projection.Append(Sample, entry)).Code);
    }

    [Fact]
    public void A_view_may_name_an_event_it_cannot_see()
    {
        var view = AudienceView.For(Sample, Audience.Participant);
        var withAssignment = view with { AsBuilt = [.. view.AsBuilt, new Assignment { Id = "as-x", Of = "pe-news", By = "ghosts", State = AssignmentState.Confirmed, Visibility = Audience.Participant }] };
        Assert.DoesNotContain(Validation.Check(withAssignment, isView: true), f => f.Severity == Severity.Error);
    }
}
