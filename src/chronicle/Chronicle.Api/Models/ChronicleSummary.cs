// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

namespace Chronicle.Api.Models;

/// <summary>
/// What a list of Chronicles shows for each, and what the stream of Chronicles sends. Archived ones are listed too,
/// marked, for the list to hide.
/// </summary>
/// <remarks>
/// Role says whether it is a scenario or an execution; an execution's SeededFrom is its scenario's id (left out when
/// empty, as every empty list is). YourRung is the caller's rung on it: the highest audience they read, which the UI's
/// controls follow.
/// </remarks>
public sealed record ChronicleSummary(
    string Id, string Name, EventKind Kind, ChronicleRole Role, IReadOnlyList<string> SeededFrom, ScenarioTypeRef? ScenarioType,
    DateTimeOffset Created, long Entries, bool Archived, Audience? YourRung = null)
{
    public static ChronicleSummary From(ChronicleRecord record, bool archived, Audience? yourRung = null) =>
        new(record.Id, record.Name, record.Kind, record.Role, record.SeededFrom, record.ScenarioType, record.Created,
            record.History.Count, archived, yourRung);
}

/// <summary>The body of <c>POST /api/chronicles/{scenarioId}/executions</c>: the new record's id, and its name (the scenario's when absent).</summary>
public sealed record PostExecution(string Id, string? Name = null);

/// <summary>A member of a record, as the members API reads and writes it.</summary>
public sealed record MemberView(string Username, Audience Rung);

/// <summary>The body of <c>PUT /api/chronicles/{id}/members/{username}</c>.</summary>
public sealed record PutMember(Audience Rung);

/// <summary>The body of <c>PUT /api/chronicles/{id}/archive</c>: true archives the Chronicle, false brings it back.</summary>
public sealed record PutArchive(bool Archived);

/// <summary>
/// The body of <c>PUT /api/chronicles/{id}/header</c>: what a record says about itself beside its items. All of it is
/// set, so a scenario type or a description left out is cleared.
/// </summary>
public sealed record PutHeader(string Name, EventKind Kind, ScenarioTypeRef? ScenarioType = null, string? Description = null);
