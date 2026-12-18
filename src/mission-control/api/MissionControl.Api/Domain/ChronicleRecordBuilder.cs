// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MissionControl.Api.Domain;

/// <summary>
/// A scenario's World and Intent as a Chronicle record (src/chronicle, schema 0.4.0), built from the pull document
/// (<see cref="ScenarioDocument"/>). Each item carries the decision that set it: its time, who made it, person or
/// agent, whether it is still proposed, and the reason. Devices, services and personas come from the Hosts, Services
/// and Named Simulated Users answers (<see cref="WorldParser"/>). The adversary fact and the escalation ceiling are
/// for whoever their question's visibility says, given the scenario type; the adversary is ground truth only where
/// participants do not read it.
/// </summary>
/// <remarks>
/// Who knows what: a planned event whose text names an organization or a persona gets <c>knownBy</c> that item, so the
/// newspaper knows the story it runs and the operator knows the message she sends; nothing else is inferred.
/// </remarks>
public static partial class ChronicleRecordBuilder
{
    public const string SchemaVersion = "0.4.0";

    private sealed record Pending(string Part, JsonObject Item, JsonObject? Decision);

    public static JsonObject Build(JsonObject doc, string chronicleId, string owner, DateTime created, DateTime updated, ScenarioType? scenarioType = null)
    {
        var decisions = new Dictionary<string, JsonObject>();
        foreach (var d in (doc["decisions"] as JsonArray ?? []).OfType<JsonObject>())
            decisions[(string)d["question"]!] = d;
        var items = new List<Pending>();
        var ids = new HashSet<string>();

        string Add(string part, string kind, string baseId, string question, params (string Key, JsonNode? Value)[] fields)
        {
            var id = baseId;
            for (var n = 2; !ids.Add(id); n++)
                id = $"{baseId}-{n}";
            var item = new JsonObject { ["kind"] = kind, ["id"] = id };
            foreach (var (key, value) in fields)
                if (!Empty(value))
                    item[key] = value;
            item["visibility"] ??= "participant";
            decisions.TryGetValue(question, out var decision);
            item["standing"] = (string?)decision?["who"] == "proposed" ? "proposed" : "stated";
            items.Add(new Pending(part, item, decision));
            return id;
        }
        string? Fact(string topic, string? text, string question, string visibility = "participant", JsonArray? knownBy = null) =>
            string.IsNullOrWhiteSpace(text) ? null
                : Add("world", "fact", WorldParser.SlugOf(Camel().Replace(topic, "-")), question, ("topic", topic), ("text", text), ("visibility", visibility), ("knownBy", knownBy));

        // Who reads an answer is its question's to say (the question at the answer's place in the document); without the
        // scenario type, or where it asks no such question, what the item has always been given.
        string Visibility(string path, string otherwise) =>
            scenarioType?.AllQuestions.FirstOrDefault(q => q.Path == path) is { } asked ? asked.Visibility ?? "participant" : otherwise;

        var eng = doc["engagement"] as JsonObject ?? [];
        var sc = doc["scenario"] as JsonObject ?? [];
        var net = doc["network"] as JsonObject ?? [];
        var names = doc["names"] as JsonObject ?? [];
        var vocab = doc["vocabulary"] as JsonObject ?? [];

        // ---- World ----
        var sides = new Dictionary<string, string>();
        var orgs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Texts(names["organizations"]))
        {
            var (name, stance) = Split(entry);
            string? key = stance?.ToLowerInvariant() switch { "friendly" => "blue", "adversary" or "hostile" => "red", _ => null };
            if (key is not null && !sides.ContainsKey(key))
                sides[key] = Add("world", "side", key, "organizations", ("name", key == "blue" ? "Friendly" : "Adversary"), ("visibility", key == "blue" ? "participant" : "excon"));
            orgs[name] = Add("world", "organization", $"org-{WorldParser.SlugOf(name)}", "organizations",
                ("name", name), ("sideId", key is null ? null : sides[key]), ("visibility", key == "red" ? "excon" : "participant"));
        }
        if (sides.ContainsKey("blue") && sides.ContainsKey("red"))
            foreach (var p in items.Where(i => (string?)i.Item["kind"] == "side"))
                p.Item["relations"] = new JsonArray(new JsonObject { ["sideId"] = (string)p.Item["id"]! == "blue" ? "red" : "blue", ["stance"] = "hostile" });

        Fact("situation", Text(sc["placeAndTime"]), "placeAndTime");
        Fact("audience", Text(eng["unit"]), "unit");
        Fact("audience", Text(eng["teamSize"]), "teamSize");
        Fact("audience", Text(eng["proficiency"]), "proficiency");
        Fact("network", Text(net["connectivity"]), "connectivity");
        Fact("identity", Text(net["identity"]), "identity");
        // Who is on the network: groups and named people (an older scenario's are a line each, and its groups a sentence).
        var people = net["people"] is JsonObject structured
            ? People.Read(structured)
            : People.Read(new JsonArray(Texts(net["personas"]).Select(t => (JsonNode)t).ToArray()), orgs.Keys.ToList());
        // What nobody has turned into groups yet is still told to exercise control, as a fact: nobody is made from it.
        Fact("simulatedUsers", people.Unstructured ?? Text(net["simulatedUsers"]), net["people"] is null ? "simulatedUsers" : "personas", "excon");
        foreach (var e in Items(sc["groundTruth"]).Concat(Items(doc["groundTruth"])))
            Add("world", "fact", $"gt-{WorldParser.SlugOf(e.Id ?? e.Text)}", "groundTruth", ("topic", "groundTruth"), ("text", e.Text), ("visibility", e.Visibility));
        // Ground truth is a fact for exercise control, and an app following the record may take the topic to mean so. An
        // adversary that participants are told of is a fact of its own; the ground-truth one is then no longer built.
        var adversaryFor = Visibility("/scenario/adversary", "excon");
        Fact(adversaryFor == "participant" ? "adversary" : "groundTruth", Text(sc["adversary"]), "adversary", adversaryFor);
        // An id that ATT&CK doesn't have, or has revoked, is never published as a fact: the scenario's findings say why.
        foreach (var e in Items(sc["attackTechniques"]).Where(e => !ScenarioChecks.BadTechnique(e.Text)))
            Fact("attackTechnique", e.Text, "attackTechniques", e.Visibility);
        foreach (var e in Items(net["planted"]))
            Fact("planted", e.Text, "planted", e.Visibility);
        foreach (var e in Texts(net["monitoring"]))
            Add("world", "defense", $"def-{WorldParser.SlugOf(e, 30)}", "monitoring", ("description", e));

        var segments = new List<string>();
        foreach (var e in Texts(net["segments"]))
        {
            var (name, about) = Split(e);
            segments.Add(name);
            Add("world", "network", $"net-{WorldParser.SlugOf(name)}", "segments", ("name", name), ("description", about));
        }
        foreach (var h in WorldParser.Hosts(Texts(net["hosts"]), segments))
            Add("world", "device", h.Id, "hosts", ("name", h.Name), ("description", Sentence(h.Role)), ("role", Sentence(h.Role)),
                ("deviceTypes", new JsonArray("ComputerNode")), ("isVirtual", true),
                ("relatedObjects", h.Segment is null || !segments.Contains(h.Segment) ? null
                    : new JsonArray(new JsonObject { ["objectId"] = $"net-{WorldParser.SlugOf(h.Segment)}", ["relationship"] = "connectedTo" })));
        var services = WorldParser.Services(Texts(net["services"]));
        foreach (var s in services)
            Add("world", "service", s.Id, "services", ("name", s.Name), ("serviceType", s.ServiceType), ("address", s.Address));
        var mail = services.FirstOrDefault(s => s.ServiceType == "Email");
        // A group is a pool: how many, who they are and who they work for. Whatever plays the people makes up its members.
        // How many background users there are, and what they do, is exercise control's to know.
        foreach (var g in people.Groups)
            Add("world", "personaPool", g.Id, "personas", ("name", g.Name), ("description", g.Description), ("role", g.Role),
                ("count", Math.Max(g.Count, people.Named.Count(n => n.Group == g.Id))),
                ("organizationId", g.Organization is not null && orgs.TryGetValue(g.Organization, out var employer) ? employer : null), ("visibility", "excon"));
        // The mailbox is the one the range's mail server is given (EnclaveDrafter.Mailbox), at the mail service's domain.
        var mailDomain = mail?.Address is { } mailAddress ? EnclaveDrafter.Registrable(mailAddress) : null;
        var personas = people.Named;
        foreach (var p in personas)
            Add("world", "persona", p.Id, "personas", ("name", p.Name), ("description", p.Description), ("role", p.Role),
                ("organizationId", p.Organization is not null && orgs.TryGetValue(p.Organization, out var employer) ? employer : null),
                ("poolId", p.Group), ("origin", "authored"),
                ("accounts", mail is null || (EnclaveDrafter.Mailbox(p.Name) ?? WorldParser.Username(p.Name)) is not { Length: > 0 } mailbox ? null
                    : new JsonArray(new JsonObject { ["serviceId"] = mail.Id, ["username"] = mailDomain is null ? mailbox : $"{mailbox}@{mailDomain}" })));

        // ---- Intent ----
        var measures = Texts(sc["standards"]).ToList();
        var objectives = (doc["objectives"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        // An event names an objective by the id the scenario gives it (O1); the record by the objective item's.
        var objectiveIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < objectives.Count; i++)
        {
            var given = (string?)objectives[i]["id"] ?? (i + 1).ToString();
            objectiveIds[given] = Add("intent", "objective", $"obj-{WorldParser.SlugOf(given)}", "tasks",
                ("text", (string?)objectives[i]["text"]), ("measures", measures.Count == objectives.Count ? new JsonArray(measures[i]) : null));
        }
        foreach (var e in Items(doc["teachingPoints"]))
            Add("intent", "teachingPoint", $"tp-{WorldParser.SlugOf(e.Text, 30)}", "teachingPoints", ("text", e.Text), ("visibility", e.Visibility));
        foreach (var (field, category) in new[] { ("rulesOfEngagement", "conduct"), ("escalationCeiling", "scope"), ("deadline", "timing") })
            if ((Text(eng[field]) ?? Text(sc[field])) is { } value)
                Add("intent", "rule", $"rule-{category}", field, ("text", value), ("category", category),
                    ("visibility", Visibility(Text(eng[field]) is not null ? $"/engagement/{field}" : $"/scenario/{field}", field == "escalationCeiling" ? "excon" : "participant")));
        foreach (var (usage, question) in new[] { ("fixed", "fixedTerms"), ("banned", "bannedTerms") })
            foreach (var term in Texts(vocab[usage]).Where(t => t.Trim().Length > 0 && !t.Trim().Equals("none", StringComparison.OrdinalIgnoreCase)))
                Add("intent", "term", $"term-{WorldParser.SlugOf(term, 30)}", question, ("text", term), ("usage", usage));
        var knowers = orgs.Select(o => (Name: o.Key, Id: o.Value)).Concat(personas.Select(p => (p.Name, p.Id))).ToList();
        string? previous = null;
        foreach (var (e, visibility) in Events(sc["keyEvents"]))
        {
            var fields = PlannedEventFields(e, visibility, given => objectiveIds.GetValueOrDefault(given), knowers,
                e.Offset is null ? previous : null);
            previous = Add("intent", "plannedEvent", PlannedEventId(e.Id), "keyEvents", fields);
        }
        var steps = Items(sc["escalationSteps"]).ToList();
        for (var i = 0; i < steps.Count; i++)
            Add("intent", "summary", $"esc-{i + 1}", "escalationSteps", ("title", $"Escalation step {i + 1}"), ("text", steps[i].Text), ("visibility", steps[i].Visibility));
        if (Text(sc["branching"]) is { } branching)
            Add("intent", "summary", "branching", "branching", ("title", "Branching"), ("text", branching), ("visibility", "excon"));
        if (Text(sc["description"]) is { } description)
            Add("intent", "summary", "participant-description", "description", ("title", "What the team is told"), ("text", description));
        if (Text(sc["executiveSummary"]) is { } summary)
            Add("intent", "summary", "executive-summary", "executiveSummary", ("title", "Executive summary"), ("text", summary), ("visibility", "excon"));

        // ---- History: each item in the order its decision was made ----
        var history = new JsonArray();
        var ordered = items.Select((p, i) => (p, i, at: Time(p.Decision) ?? updated)).OrderBy(x => x.at).ThenBy(x => x.i).ToList();
        for (var n = 0; n < ordered.Count; n++)
        {
            var (p, _, at) = ordered[n];
            history.Add(Entry(chronicleId, p.Part, p.Item, at, n + 1, Author(p.Decision, owner), (string?)p.Decision?["reason"]));
        }
        JsonArray Part(string name) => new(history.OfType<JsonObject>().Where(e => (string?)e["part"] == name).Select(e => e["item"]!.DeepClone()).ToArray());

        var record = new JsonObject
        {
            ["schemaVersion"] = SchemaVersion,
            ["id"] = chronicleId,
            ["name"] = (string?)doc["name"],
            ["kind"] = (string?)doc["scenarioType"]?["kind"] ?? ScenarioType.DefaultKind,
            ["scenarioType"] = doc["scenarioType"] is JsonObject type ? new JsonObject { ["id"] = type["id"]?.DeepClone(), ["version"] = type["version"]?.DeepClone() } : null,
            ["created"] = created.ToUniversalTime().ToString("O"),
            ["world"] = Part("world"),
            ["intent"] = Part("intent"),
            ["asBuilt"] = new JsonArray(),
            ["asRun"] = new JsonArray(),
            ["lessons"] = new JsonArray(),
            ["history"] = history
        };
        // What the record says of itself is read by everyone on it: the intent only where participants read the intent.
        if ((Text(sc["description"]) ?? (Visibility("/engagement/intent", "participant") == "participant" ? Text(eng["intent"]) : null)) is { } summaryText)
            record["description"] = summaryText;
        return record;
    }

    /// <summary>The planned event an answer's event becomes: pe- and its id, which never changes, so neither does this.</summary>
    public static string PlannedEventId(string eventId) => $"pe-{WorldParser.SlugOf(eventId)}";

    /// <summary>
    /// A timeline event's fields as a plannedEvent's: title, phase, offset, objectiveIds (as the record's objective ids,
    /// those it has), expectedResponse, an inject when it has a channel, content, a sender or recipients (channel "other"
    /// and the title as content when either is missing), the planned event before it when given, and knownBy: the organizations and
    /// personas its words name.
    /// </summary>
    public static (string Key, JsonNode? Value)[] PlannedEventFields(TimelineEvent e, string visibility, Func<string, string?> objectiveId,
        IReadOnlyList<(string Name, string Id)> knowers, string? after)
    {
        JsonObject? inject = null;
        if (e.Channel is not null || e.Content is not null || e.From is not null || e.To.Count > 0)
        {
            inject = new JsonObject { ["channel"] = e.Channel ?? "other" };
            if (e.From is not null)
                inject["from"] = e.From;
            if (e.To.Count > 0)
                inject["to"] = new JsonArray(e.To.Select(t => (JsonNode)t).ToArray());
            inject["content"] = e.Content ?? e.Title;
        }
        var words = string.Join("\n", new[] { e.Title, e.Content, e.From }.Concat(e.To).OfType<string>());
        var knownBy = new JsonArray(knowers.Where(k => words.Contains(k.Name, StringComparison.OrdinalIgnoreCase)).Select(k => (JsonNode)k.Id).Distinct().ToArray());
        var objectives = e.ObjectiveIds.Select(objectiveId).OfType<string>().Distinct().Select(o => (JsonNode)o).ToArray();
        return
        [
            ("title", e.Title), ("phase", e.Phase), ("offset", e.Offset), ("visibility", visibility),
            ("after", after is null ? null : new JsonArray(after)),
            ("objectiveIds", new JsonArray(objectives)), ("inject", inject), ("expectedResponse", e.ExpectedResponse), ("knownBy", knownBy)
        ];
    }

    /// <summary>The fields as an item, leaving out those that are empty.</summary>
    public static JsonObject ItemOf(string kind, string id, IEnumerable<(string Key, JsonNode? Value)> fields)
    {
        var item = new JsonObject { ["kind"] = kind, ["id"] = id };
        foreach (var (key, value) in fields)
            if (!Empty(value))
                item[key] = value;
        return item;
    }

    /// <summary>The organizations and personas in a record's World, by name, for <see cref="PlannedEventFields"/>' knownBy.</summary>
    public static List<(string Name, string Id)> Knowers(JsonObject record) =>
        (record["world"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(i => (string?)i["kind"] is "organization" or "persona" && (string?)i["name"] is { Length: > 0 })
            .Select(i => ((string)i["name"]!, (string)i["id"]!)).ToList();

    /// <summary>
    /// The timeline events in the document, with their visibility: events, items with text, or plain strings. A plain
    /// string (a list question with no id prefix) is identified by its text, as before events had ids.
    /// </summary>
    private static IEnumerable<(TimelineEvent Event, string Visibility)> Events(JsonNode? node)
    {
        var list = node is JsonArray a ? a.ToList() : node is null ? [] : [node];
        foreach (var element in list)
        {
            if (element is JsonValue v && v.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text))
                yield return (new TimelineEvent(text, text), "participant");
            else if (element is JsonObject o && TimelineEvents.Read(new JsonArray(o.DeepClone())).FirstOrDefault() is { } e)
                yield return (o["id"] is null ? e with { Id = e.Title } : e, (string?)o["visibility"] ?? "participant");
        }
    }

    /// <summary>One entry adding <paramref name="item"/>; with no sequence, as an app publishes it.</summary>
    public static JsonObject Entry(string chronicleId, string part, JsonObject item, DateTime at, long? sequence, JsonObject author, string? reason,
        string op = "add", string? revises = null)
    {
        var entry = new JsonObject
        {
            ["id"] = Guid.CreateVersion7(new DateTimeOffset(at.ToUniversalTime())).ToString(),
            ["chronicleId"] = chronicleId,
            ["recordedAt"] = at.ToUniversalTime().ToString("O"),
            ["part"] = part,
            ["kind"] = (string?)item["kind"],
            ["op"] = op,
            ["itemId"] = (string?)item["id"],
            ["item"] = item.DeepClone(),
            ["author"] = author
        };
        if (sequence is { } s)
            entry["sequence"] = s;
        if (revises is not null)
            entry["revises"] = revises;
        if (!string.IsNullOrWhiteSpace(reason))
            entry["reason"] = reason;
        return entry;
    }

    /// <summary>An entry that withdraws an item from the record: it names the item and the entry that last wrote it, and carries no item.</summary>
    public static JsonObject Retract(string chronicleId, string part, string kind, string itemId, string? revises, DateTime at, JsonObject author, string? reason)
    {
        var entry = new JsonObject
        {
            ["id"] = Guid.CreateVersion7(new DateTimeOffset(at.ToUniversalTime())).ToString(),
            ["chronicleId"] = chronicleId,
            ["recordedAt"] = at.ToUniversalTime().ToString("O"),
            ["part"] = part,
            ["kind"] = kind,
            ["op"] = "retract",
            ["itemId"] = itemId,
            ["author"] = author
        };
        if (revises is not null)
            entry["revises"] = revises;
        if (!string.IsNullOrWhiteSpace(reason))
            entry["reason"] = reason;
        return entry;
    }

    /// <summary>The record's items by id, with the part each is in.</summary>
    public static IEnumerable<(string Part, JsonObject Item)> ItemsOf(JsonObject record) =>
        new[] { "world", "intent", "asBuilt", "asRun", "lessons" }
            .SelectMany(p => (record[p] as JsonArray ?? []).OfType<JsonObject>().Select(i => (p, i)));

    /// <summary>Two versions of an item are the same when they say the same thing, whatever the order and the defaults left out.</summary>
    public static bool Same(JsonNode? a, JsonNode? b) => Canonical(a) == Canonical(b);

    private static string Canonical(JsonNode? node) => node switch
    {
        null => "null",
        JsonObject o => "{" + string.Join(",", o.Where(p => !Empty(p.Value) && !(p.Key == "standing" && (string?)p.Value == "stated"))
            .OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{JsonSerializer.Serialize(p.Key)}:{Canonical(p.Value)}")) + "}",
        JsonArray a => "[" + string.Join(",", a.Select(Canonical)) + "]",
        _ => node.ToJsonString()
    };

    private static bool Empty(JsonNode? value) => value switch
    {
        null => true,
        JsonValue v when v.TryGetValue(out string? s) => string.IsNullOrWhiteSpace(s),
        JsonArray a => a.Count == 0,
        JsonObject o => o.Count == 0,
        _ => false
    };

    private static JsonObject Author(JsonObject? decision, string owner)
    {
        var author = new JsonObject { ["app"] = "mission-control", ["actor"] = (string?)decision?["by"] ?? owner };
        author["via"] = (string?)decision?["via"] switch { "agent" => "agent", "person" => "person", _ => "app" };
        return author;
    }

    private static DateTime? Time(JsonObject? decision) =>
        decision?["time"] is JsonValue v && v.TryGetValue(out DateTime t) ? t : decision?["time"] is JsonValue s && DateTime.TryParse(s.ToString(), out var p) ? p : null;

    private static string? Text(JsonNode? node) => node switch
    {
        JsonValue v when v.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s) => s,
        JsonObject o => (string?)o["text"],
        _ => null
    };

    private static IEnumerable<string> Texts(JsonNode? node) => Items(node).Select(i => i.Text);

    private sealed record ListItem(string? Id, string Text, string Visibility);

    private static IEnumerable<ListItem> Items(JsonNode? node)
    {
        if (node is JsonValue single && single.TryGetValue(out string? one) && !string.IsNullOrWhiteSpace(one))
        {
            yield return new ListItem(null, one, "participant");
            yield break;
        }
        if (node is not JsonArray list)
            yield break;
        foreach (var e in list)
        {
            if (e is JsonObject o && (string?)o["text"] is { Length: > 0 } text)
                yield return new ListItem((string?)o["id"], text, (string?)o["visibility"] ?? "participant");
            else if (e is JsonValue v && v.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s))
                yield return new ListItem(null, s, "participant");
        }
    }

    private static (string Name, string? About) Split(string text)
    {
        var colon = text.IndexOf(':');
        return colon < 0 ? (text.Trim(), null) : (text[..colon].Trim(), text[(colon + 1)..].Trim() is { Length: > 0 } r ? r : null);
    }

    private static string Sentence(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    [GeneratedRegex("(?<=[a-z])(?=[A-Z])")]
    private static partial Regex Camel();
}
