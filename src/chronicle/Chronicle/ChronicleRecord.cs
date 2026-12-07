// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

namespace Chronicle;

/// <summary>A scenario type, by the id and version Mission Control gives it, such as crucible-tabletop 0.3.0.</summary>
public sealed record ScenarioTypeRef
{
    /// <summary>The scenario type's id.</summary>
    public required string Id { get; init; }

    /// <summary>The version of the scenario type the scenario was built from.</summary>
    public string? Version { get; init; }
}

/// <summary>What a record is the record of.</summary>
public enum ChronicleRole
{
    /// <summary>A scenario: the plan for a training, an exercise or an experiment. Records are scenarios unless they say otherwise.</summary>
    Scenario,

    /// <summary>
    /// One execution of a scenario. It starts with a copy of the scenario record's World, Intent and assignments, and
    /// nothing it holds afterwards reaches the scenario's record or another execution's.
    /// </summary>
    Execution
}

/// <summary>
/// One Chronicle: the whole record of one event. Its parts are what is true now; its history is every entry that
/// made them so, in order. The parts can always be rebuilt from the history, so the history is the record and the parts
/// are its current view.
/// </summary>
public sealed record ChronicleRecord
{
    /// <summary>The schema version this library writes and reads.</summary>
    public const string CurrentSchemaVersion = "0.4.0";

    /// <summary>The schema version the record follows, as semantic versioning: a change that alters an existing field's meaning is a major version.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The Chronicle's id. Letters, digits, '.', '_' and '-'; it never changes.</summary>
    public required string Id { get; init; }

    /// <summary>The event's name.</summary>
    public required string Name { get; init; }

    /// <summary>What kind of event it is.</summary>
    public required EventKind Kind { get; init; }

    /// <summary>
    /// Whether the record is a scenario (the plan, absent means scenario) or one execution of a scenario. An execution's
    /// record starts as a copy of its scenario's and is its own from then on.
    /// </summary>
    public ChronicleRole Role { get; init; } = ChronicleRole.Scenario;

    /// <summary>The scenario type the event was designed from, as Mission Control names it. Absent if it had none.</summary>
    public ScenarioTypeRef? ScenarioType { get; init; }

    /// <summary>The event in a sentence or two.</summary>
    public string? Description { get; init; }

    /// <summary>When the Chronicle was started.</summary>
    public required DateTimeOffset Created { get; init; }

    /// <summary>
    /// The Chronicles this one was seeded from: for an execution, its scenario's record; for a scenario, earlier
    /// Chronicles whose lessons seeded it.
    /// </summary>
    public IReadOnlyList<string> SeededFrom { get; init; } = [];

    /// <summary>What the world looks like.</summary>
    public IReadOnlyList<Item> World { get; init; } = [];

    /// <summary>What the event must achieve, and how it is planned to unfold.</summary>
    public IReadOnlyList<Item> Intent { get; init; } = [];

    /// <summary>What was built.</summary>
    public IReadOnlyList<Item> AsBuilt { get; init; } = [];

    /// <summary>What happened.</summary>
    public IReadOnlyList<Item> AsRun { get; init; } = [];

    /// <summary>What was learned.</summary>
    public IReadOnlyList<Item> Lessons { get; init; } = [];

    /// <summary>Every entry, in sequence order. Empty in an export that carries only the current view.</summary>
    public IReadOnlyList<Entry> History { get; init; } = [];

    /// <summary>The items in one part.</summary>
    public IReadOnlyList<Item> this[Part part] => part switch
    {
        Part.World => World,
        Part.Intent => Intent,
        Part.AsBuilt => AsBuilt,
        Part.AsRun => AsRun,
        Part.Lessons => Lessons,
        _ => throw new ArgumentOutOfRangeException(nameof(part), part, null)
    };

    /// <summary>Every item, with its part.</summary>
    public IEnumerable<(Part Part, Item Item)> Items =>
        Enum.GetValues<Part>().SelectMany(p => this[p].Select(i => (p, i)));

    /// <summary>A new, empty Chronicle.</summary>
    public static ChronicleRecord Start(string id, string name, EventKind kind, DateTimeOffset created) => new()
    {
        SchemaVersion = CurrentSchemaVersion,
        Id = id,
        Name = name,
        Kind = kind,
        Created = created
    };

    /// <summary>
    /// A new execution of <paramref name="scenario"/>: a record of its own, with <see cref="Role"/> execution and
    /// <see cref="SeededFrom"/> the scenario's id, holding the scenario's World and Intent items and its As Built
    /// assignments as they stand now. Each copy is an add in the new record's history that keeps the item's id, and the
    /// author and time of the entry that last wrote it. Nothing else of the scenario's comes along, and nothing later
    /// written to either record reaches the other.
    /// </summary>
    /// <param name="scenario">The scenario, with its history: the copies keep their authors from it.</param>
    /// <param name="id">The new record's id.</param>
    /// <param name="name">The execution's name.</param>
    /// <param name="created">When the execution was started.</param>
    /// <exception cref="ArgumentException"><paramref name="scenario"/> is an execution itself.</exception>
    public static ChronicleRecord StartExecution(ChronicleRecord scenario, string id, string name, DateTimeOffset created)
    {
        if (scenario.Role != ChronicleRole.Scenario)
            throw new ArgumentException($"'{scenario.Id}' is an execution, not a scenario.", nameof(scenario));

        // The entry that last wrote each current item: its author and its time stay with the copy.
        var wrote = new Dictionary<string, Entry>();
        foreach (var entry in scenario.History)
            if (entry.Op == Operation.Retract)
                wrote.Remove(entry.ItemId);
            else
                wrote[entry.ItemId] = entry;

        var record = Start(id, name, scenario.Kind, created) with
        {
            Role = ChronicleRole.Execution,
            ScenarioType = scenario.ScenarioType,
            Description = scenario.Description,
            SeededFrom = [scenario.Id]
        };
        var copied = scenario.World.Select(i => (Part.World, i))
            .Concat(scenario.Intent.Select(i => (Part.Intent, i)))
            .Concat(scenario.AsBuilt.OfType<Assignment>().Select(i => (Part.AsBuilt, (Item)i)));
        foreach (var (part, item) in copied)
        {
            var from = wrote.GetValueOrDefault(item.Id);
            var author = from?.Author ?? new Author { App = "chronicle", Via = Via.App };
            var reason = from is null
                ? $"Copied from scenario '{scenario.Id}'."
                : $"Copied from scenario '{scenario.Id}', entry {from.Sequence}{(from.Reason is { } why ? $": {why}" : ".")}";
            var copy = Entry.Add(id, part, item, author, from?.RecordedAt ?? created, reason) with { Id = Guid.CreateVersion7(created) };
            record = Projection.Append(record, copy);
        }
        return record;
    }
}

/// <summary>
/// One change to a Chronicle, and what apps publish. An entry adds, revises or retracts one item in one part, and says
/// who did it, when and why. Entries are never changed or removed once stored.
/// </summary>
public sealed record Entry
{
    /// <summary>The entry's id, chosen by the publisher; a UUID, version 7 recommended so ids sort by time.</summary>
    public required Guid Id { get; init; }

    /// <summary>The Chronicle it changes.</summary>
    public required string ChronicleId { get; init; }

    /// <summary>Its place in the Chronicle's history, from 1, assigned when it is stored. Absent on an entry not yet stored.</summary>
    public long? Sequence { get; init; }

    /// <summary>When the author made the change.</summary>
    public required DateTimeOffset RecordedAt { get; init; }

    /// <summary>The part it changes.</summary>
    public required Part Part { get; init; }

    /// <summary>The item's kind, so a subscriber can route the entry without reading the item, a retraction included.</summary>
    public required string Kind { get; init; }

    /// <summary>What it does.</summary>
    public required Operation Op { get; init; }

    /// <summary>The item's id.</summary>
    public required string ItemId { get; init; }

    /// <summary>The item, in full: the new item for an add, its new version for a revise. Absent for a retract.</summary>
    public Item? Item { get; init; }

    /// <summary>
    /// For a revise or a retract, the entry that wrote the version it replaces. A store refuses the entry if a later one
    /// has replaced that version, so two authors can't silently overwrite each other.
    /// </summary>
    public Guid? Revises { get; init; }

    /// <summary>Who made the change.</summary>
    public required Author Author { get; init; }

    /// <summary>Why, in words.</summary>
    public string? Reason { get; init; }

    /// <summary>An entry that adds <paramref name="item"/> to <paramref name="part"/>.</summary>
    public static Entry Add(string chronicleId, Part part, Item item, Author author, DateTimeOffset at, string? reason = null) => new()
    {
        Id = Guid.CreateVersion7(at),
        ChronicleId = chronicleId,
        RecordedAt = at,
        Part = part,
        Kind = item.Kind,
        Op = Operation.Add,
        ItemId = item.Id,
        Item = item,
        Author = author,
        Reason = reason
    };

    /// <summary>An entry that replaces the version <paramref name="revises"/> wrote with <paramref name="item"/>.</summary>
    public static Entry Revise(string chronicleId, Part part, Item item, Guid revises, Author author, DateTimeOffset at, string? reason = null) =>
        Add(chronicleId, part, item, author, at, reason) with { Op = Operation.Revise, Revises = revises };

    /// <summary>An entry that withdraws the item whose version <paramref name="revises"/> wrote.</summary>
    public static Entry Retract(string chronicleId, Part part, string kind, string itemId, Guid revises, Author author, DateTimeOffset at, string? reason = null) => new()
    {
        Id = Guid.CreateVersion7(at),
        ChronicleId = chronicleId,
        RecordedAt = at,
        Part = part,
        Kind = kind,
        Op = Operation.Retract,
        ItemId = itemId,
        Revises = revises,
        Author = author,
        Reason = reason
    };
}
