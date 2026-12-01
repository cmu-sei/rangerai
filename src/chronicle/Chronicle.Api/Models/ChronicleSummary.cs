// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

namespace Chronicle.Api.Models;

/// <summary>What a list of Chronicles shows for each. Archived ones are listed too, marked, for the list to hide.</summary>
/// <remarks>YourRung is the caller's rung on it: the highest audience they read, which the UI's controls follow.</remarks>
public sealed record ChronicleSummary(
    string Id, string Name, EventKind Kind, ScenarioTypeRef? ScenarioType, DateTimeOffset Created, long Entries, bool Archived, Audience? YourRung = null)
{
    public static ChronicleSummary From(ChronicleRecord record, bool archived, Audience? yourRung = null) =>
        new(record.Id, record.Name, record.Kind, record.ScenarioType, record.Created, record.History.Count, archived, yourRung);
}

/// <summary>A member of a record, as the members API reads and writes it.</summary>
public sealed record MemberView(string Username, Audience Rung);

/// <summary>The body of <c>PUT /api/chronicles/{id}/members/{username}</c>.</summary>
public sealed record PutMember(Audience Rung);

/// <summary>The body of <c>PUT /api/chronicles/{id}/archive</c>: true archives the Chronicle, false brings it back.</summary>
public sealed record PutArchive(bool Archived);
