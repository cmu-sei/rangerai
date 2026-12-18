// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;

namespace MissionControl.Api.Domain;

/// <summary>
/// Many simulated users described once: "4 office staff". Chronicle records it as a persona pool, and whatever plays
/// the people (GHOSTS) makes up the members a named person doesn't already fill, new for each execution.
/// </summary>
public sealed record PersonGroup(string Id, string Name, int Count, string? Role = null, string? Organization = null, string? Description = null);

/// <summary>A simulated user the story needs by name, the same person in every execution. <see cref="Group"/> is the id of the group they are one of.</summary>
public sealed record NamedPerson(string Id, string Name, string? Role = null, string? Organization = null, string? Description = null, string? Group = null);

/// <summary>
/// A scenario's simulated users: its groups and its named people. <see cref="Unstructured"/> is what an older scenario
/// said of its groups in a sentence, kept until someone turns it into groups: nobody is made from it.
/// </summary>
public sealed record PeopleAnswer(IReadOnlyList<PersonGroup> Groups, IReadOnlyList<NamedPerson> Named, string? Unstructured = null)
{
    public static readonly PeopleAnswer None = new([], []);

    /// <summary>How many simulated users there are: each group's count (a group holds at least its named members) and the named people in no group.</summary>
    public int Total => Groups.Sum(g => Math.Max(g.Count, Named.Count(n => n.Group == g.Id))) + Named.Count(n => n.Group is null || Groups.All(g => g.Id != n.Group));
}

/// <summary>
/// The people answer (<see cref="AnswerType.People"/>): reading it in any form it was stored in, checking a new one,
/// and writing it. A list of strings is the older "Name: role, organization, what they do" answer, each a named person.
/// </summary>
public static class People
{
    public const int NameLength = 120;
    public const int TextLength = 300;

    /// <summary>The most people one group can hold: more than a range seats, and a slip of the hand (4000 for 40) is caught.</summary>
    public const int MaxCount = 1000;

    /// <summary>A group's id is this and letters and digits that don't say its name (<see cref="GroupId"/>).</summary>
    public const string GroupPrefix = "pool-";
    public const string PersonPrefix = "persona-";

    /// <summary>
    /// The people in a stored answer, whatever its form. An organization is the one of <paramref name="organizations"/> a
    /// line names, when it is a list of lines. Never throws; what isn't a group or a person is skipped.
    /// </summary>
    public static PeopleAnswer Read(JsonNode? value, IReadOnlyCollection<string>? organizations = null)
    {
        if (value is JsonArray lines)
            return new PeopleAnswer([], WorldParser.Personas(lines.Select(Text).OfType<string>().Where(l => !EnclaveDrafter.SaysNone(l.Trim())), organizations ?? [])
                .Select(p => new NamedPerson(p.Id, p.Name, p.Role, p.Organization, p.Description)).ToList());
        if (value is not JsonObject answer)
            return PeopleAnswer.None;

        var groups = new List<PersonGroup>();
        var groupIds = new HashSet<string>();
        foreach (var g in (answer["groups"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (Text(g["name"]) is not { } name)
                continue;
            var count = g["count"] is JsonValue n && n.TryGetValue(out int c) ? c : 0;
            groups.Add(new PersonGroup(Id(Text(g["id"]), GroupPrefix, name, groupIds), name, count, Text(g["role"]), Text(g["organization"]), Text(g["description"])));
        }
        var named = new List<NamedPerson>();
        var personIds = new HashSet<string>();
        foreach (var p in (answer["named"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (Text(p["name"]) is not { } name)
                continue;
            var group = Text(p["group"]) is { } given
                ? groups.FirstOrDefault(g => g.Id == given)?.Id ?? groups.FirstOrDefault(g => g.Name.Equals(given, StringComparison.OrdinalIgnoreCase))?.Id
                : null;
            named.Add(new NamedPerson(Id(Text(p["id"]), PersonPrefix, name, personIds), name, Text(p["role"]), Text(p["organization"]), Text(p["description"]), group));
        }
        return new PeopleAnswer(groups, named, Text(answer["unstructured"]));
    }

    /// <summary>
    /// Null when <paramref name="value"/> is a people answer, with <paramref name="canonical"/> as it is stored;
    /// otherwise what it takes, worded for the agent. A group or person given no id keeps the one it has in
    /// <paramref name="previous"/> under the same name, so a record that follows the scenario sees the same person; a
    /// new one's id is made from its name.
    /// </summary>
    public static string? Validate(string questionId, JsonNode? value, JsonNode? previous, out JsonObject? canonical)
    {
        canonical = null;
        var shape = $"'{questionId}' takes {{\"groups\": [{{\"name\": \"Office staff\", \"count\": 4, \"role\": \"office worker\", \"organization\": \"…\", \"description\": \"what they do\"}}], "
                    + "\"named\": [{\"name\": \"Dana Whitlock\", \"role\": \"…\", \"organization\": \"…\", \"description\": \"…\", \"group\": \"Office staff\"}]}: "
                    + "a group for people described together, with how many; a named person only when the story needs them by name.";
        // The older answer, a line for each named person, is still one.
        if (value is JsonArray lines)
        {
            if (lines.Count == 0 || lines.Any(l => string.IsNullOrWhiteSpace(Text(l))))
                return shape;
            canonical = ToJson(Read(value));
            return null;
        }
        if (value is not JsonObject answer)
            return shape;
        foreach (var (key, _) in answer)
            if (key is not ("groups" or "named" or "unstructured"))
                return $"'{questionId}' has no '{key}'. {shape}";
        if ((answer["groups"] is not null and not JsonArray) || (answer["named"] is not null and not JsonArray))
            return shape;

        var before = Read(previous);
        var groups = new List<PersonGroup>();
        var groupIds = new HashSet<string>();
        foreach (var node in answer["groups"] as JsonArray ?? [])
        {
            if (node is not JsonObject g || Text(g["name"]) is not { } name)
                return $"Every group of '{questionId}' needs a name. {shape}";
            if (Unknown(g, "id", "name", "count", "role", "organization", "description") is { } extra)
                return $"A group of '{questionId}' has no '{extra}'. {shape}";
            if (name.Length > NameLength)
                return $"The group name “{name[..40]}…” is longer than {NameLength} characters.";
            if (groups.Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                return $"'{questionId}' has two groups called “{name}”. Give each group its own name.";
            if (g["count"] is not JsonValue n || !n.TryGetValue(out int count) || count < 1 || count > MaxCount)
                return $"The group “{name}” needs a count: how many people, a whole number from 1 to {MaxCount}.";
            if (TooLong(g, "role", "organization", "description") is { } longField)
                return $"The {longField} of the group “{name}” is longer than {TextLength} characters.";
            var kept = Text(g["id"]) ?? before.Groups.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Id;
            groups.Add(new PersonGroup(Id(kept, GroupPrefix, name, groupIds), name, count, Text(g["role"]), Text(g["organization"]), Text(g["description"])));
        }

        var named = new List<NamedPerson>();
        var personIds = new HashSet<string>();
        foreach (var node in answer["named"] as JsonArray ?? [])
        {
            if (node is not JsonObject p || Text(p["name"]) is not { } name)
                return $"Every named person of '{questionId}' needs a name. {shape}";
            if (Unknown(p, "id", "name", "role", "organization", "description", "group") is { } extra)
                return $"A named person of '{questionId}' has no '{extra}'. {shape}";
            if (name.Length > NameLength)
                return $"The name “{name[..40]}…” is longer than {NameLength} characters.";
            if (TooLong(p, "role", "organization", "description") is { } longField)
                return $"The {longField} of “{name}” is longer than {TextLength} characters.";
            string? group = null;
            if (Text(p["group"]) is { } given)
            {
                group = groups.FirstOrDefault(g => g.Id == given)?.Id ?? groups.FirstOrDefault(g => g.Name.Equals(given, StringComparison.OrdinalIgnoreCase))?.Id;
                if (group is null)
                    return $"“{name}” is in the group “{given}”, which '{questionId}' doesn't have. Its groups: {(groups.Count == 0 ? "none" : string.Join(", ", groups.Select(g => g.Name)))}.";
            }
            var kept = Text(p["id"]) ?? before.Named.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Id;
            named.Add(new NamedPerson(Id(kept, PersonPrefix, name, personIds), name, Text(p["role"]), Text(p["organization"]), Text(p["description"]), group));
        }

        var unstructured = Text(answer["unstructured"]);
        if (groups.Count == 0 && named.Count == 0 && unstructured is null)
            return $"'{questionId}' needs at least one group or one named person. If the scenario has no simulated users, record that the question doesn't apply. {shape}";
        canonical = ToJson(new PeopleAnswer(groups, named, unstructured));
        return null;
    }

    public static JsonObject ToJson(PeopleAnswer people)
    {
        var answer = new JsonObject
        {
            ["groups"] = new JsonArray(people.Groups.Select(g => (JsonNode)Fields(("id", g.Id), ("name", g.Name), ("count", g.Count), ("role", g.Role),
                ("organization", g.Organization), ("description", g.Description))).ToArray()),
            ["named"] = new JsonArray(people.Named.Select(p => (JsonNode)Fields(("id", p.Id), ("name", p.Name), ("role", p.Role),
                ("organization", p.Organization), ("description", p.Description), ("group", p.Group))).ToArray())
        };
        if (people.Unstructured is not null)
            answer["unstructured"] = people.Unstructured;
        return answer;
    }

    /// <summary>
    /// What participants read of the people: those the story names, as they meet them. The groups, which named person
    /// is one of which, and the older sentence are how the exercise is staffed, for exercise control and the designers.
    /// </summary>
    public static PeopleAnswer ForParticipants(PeopleAnswer people) => new([], people.Named.Select(p => p with { Group = null }).ToList());

    /// <summary>A stored people answer as participants read it (<see cref="ForParticipants(PeopleAnswer)"/>); what isn't one is left as it is.</summary>
    public static JsonNode? ForParticipants(JsonNode? value) => value is JsonObject or JsonArray ? ToJson(ForParticipants(Read(value))) : value;

    /// <summary>One line for each group and person, for a reader of the scenario as text.</summary>
    public static IEnumerable<string> Lines(PeopleAnswer people)
    {
        foreach (var g in people.Groups)
            yield return $"{g.Count} × {g.Name}{About(g.Role, g.Organization, g.Description)}";
        foreach (var p in people.Named)
            yield return $"{p.Name}{About(p.Role, p.Organization, p.Description)}{(people.Groups.FirstOrDefault(g => g.Id == p.Group) is { } g ? $" (one of {g.Name})" : "")}";
        if (people.Unstructured is not null)
            yield return $"Not yet groups: {people.Unstructured}";
    }

    private static string About(params string?[] parts) =>
        string.Join(", ", parts.Where(p => p is not null)) is { Length: > 0 } about ? $": {about}" : "";

    private static JsonObject Fields(params (string Name, object? Value)[] fields)
    {
        var item = new JsonObject();
        foreach (var (name, value) in fields)
            if (value is not null)
                item[name] = value is int number ? JsonValue.Create(number) : JsonValue.Create((string)value);
        return item;
    }

    /// <summary>The id given when it is one and isn't taken; else one made from the name, with a number when that is taken too.</summary>
    private static string Id(string? given, string prefix, string name, HashSet<string> taken)
    {
        if (given is not null && System.Text.RegularExpressions.Regex.IsMatch(given, "^[a-z0-9][a-z0-9-]{0,63}$") && taken.Add(given))
            return given;
        var slug = prefix == GroupPrefix ? Opaque(name) : WorldParser.SlugOf(name);
        var made = prefix + slug;
        for (var n = 2; !taken.Add(made); n++)
            made = $"{prefix}{slug}-{n}";
        return made;
    }

    /// <summary>The id a group called <paramref name="name"/> is given when it is first stored.</summary>
    public static string GroupId(string name) => GroupPrefix + Opaque(name);

    /// <summary>
    /// What a group's id is made of: the same for the same name, and not readable as it. A group is exercise control's,
    /// and its id is on what participants read (a named person's record, a host's), where the name would give it away.
    /// </summary>
    private static string Opaque(string name) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name.Trim().ToLowerInvariant())))[..10];

    private static string? Unknown(JsonObject item, params string[] known) => item.Select(f => f.Key).FirstOrDefault(k => !known.Contains(k));

    private static string? TooLong(JsonObject item, params string[] fields) => fields.FirstOrDefault(f => Text(item[f]) is { Length: > TextLength });

    private static string? Text(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;
}
