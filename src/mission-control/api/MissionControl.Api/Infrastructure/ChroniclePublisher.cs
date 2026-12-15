// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using MissionControl.Api.Domain;

namespace MissionControl.Api.Infrastructure;

/// <summary>
/// Something the person making an execution should know about the scenario's record, which only the record shows: an
/// item the scenario no longer has that stays because another app's item names it (<see cref="KeepsRemoved"/>), or
/// another app's item that names an event taken off the timeline (<see cref="NamesRemoved"/>), or the record's own name,
/// kind, scenario type or description left as it was because this Chronicle can't set them (<see cref="HeaderNotUpdated"/>).
/// </summary>
public sealed record RecordNote(string Code, string Message)
{
    public const string KeepsRemoved = "RECORD_KEEPS_REMOVED";
    public const string NamesRemoved = "RECORD_NAMES_REMOVED";
    public const string HeaderNotUpdated = "RECORD_HEADER_NOT_UPDATED";

    /// <summary>
    /// The notes as the scenario keeps them (<see cref="Scenario.ChronicleNotes"/>). A record with nothing to note is
    /// kept as an empty list, so a scenario with null there is one whose record was never looked at for them.
    /// </summary>
    public static string Write(IReadOnlyList<RecordNote> notes) => System.Text.Json.JsonSerializer.Serialize(notes);

    public static List<RecordNote> Read(string? notes) => notes is null ? [] : System.Text.Json.JsonSerializer.Deserialize<List<RecordNote>>(notes) ?? [];

    /// <summary>The kept notes as one string to compare, null when there are none: never looked for, and looked for and not found, show a person the same.</summary>
    public static string? Shown(string? notes) => Read(notes) is { Count: > 0 } any ? Write(any) : null;
}

/// <summary>
/// What a publish did: the Chronicle, how many entries it holds now, its World and Intent counts, how many entries this
/// publish added, and what it found that a person should know (<see cref="RecordNote"/>).
/// </summary>
public sealed record PublishResult(string ChronicleId, int Entries, int World, int Intent, int Published, int Subscribers, string Url)
{
    public IReadOnlyList<RecordNote> Notes { get; init; } = [];
}

/// <summary>
/// Publishes a scenario's World and Intent to its Chronicle, whose id is the scenario's slug. The first publish
/// creates the record with its whole history; after that only what changed is published: the record's own name, kind,
/// scenario type and description when one of them did, an add for each new item,
/// a revise (naming the entry it replaces) for each changed one, and a retract for each World or Intent item Mission
/// Control wrote last that the scenario no longer has (an answer changed, removed, or recorded as not applying), so the
/// next execution doesn't copy it. A planned event always goes, with every assignment of it, so nothing carries out
/// what the designer removed. Any other item is left while another app's item still names it, and the publish says so
/// (<see cref="PublishResult.Notes"/>). Nothing else another app or a person wrote last is retracted.
/// </summary>
public sealed class ChroniclePublisher(ChronicleClient chronicle)
{
    /// <summary>
    /// Publishes the scenario, then names its <paramref name="members"/> as the record's: Owners are Designers, Deployers
    /// Excon and Participants Participants, so each person reads their own rung in Chronicle without anyone setting it twice.
    /// <paramref name="scenarioType"/> is the scenario's, whose questions say who reads each answer.
    /// </summary>
    public async Task<PublishResult> Publish(JsonObject doc, string chronicleId, string owner, DateTime created, DateTime updated,
        IReadOnlyList<Membership> members, ScenarioType scenarioType, CancellationToken ct)
    {
        var record = ChronicleRecordBuilder.Build(doc, chronicleId, owner, created, updated, scenarioType);
        var existing = await chronicle.Get(chronicleId, ct);
        if (existing is null)
        {
            await chronicle.Create(record, ct);
            await chronicle.SetMembers(chronicleId, Rungs(members), ct);
            return Result(record, record["history"]!.AsArray().Count, await Register(record, doc, ct));
        }

        // An execution's record ({slug}-x{n}) can carry the id a scenario's slug comes to; it is never the scenario's to write.
        if ((string?)existing["role"] == "execution")
            throw new ChronicleException(StatusCodes.Status409Conflict,
                $"Chronicle's record {chronicleId} is an execution's, not this scenario's, so the scenario can't be published under that id. Rename the scenario's record by making the scenario again under another name.");

        // What the record says about itself: a rename, or a newer version of the scenario type, is no item's change.
        // An older Chronicle can't take it: the items are still written, and the person is told what wasn't.
        var headerKept = !ChronicleRecordBuilder.Same(Header(existing), Header(record)) && !await chronicle.SetHeader(chronicleId, Header(record), ct);

        var have = ChronicleRecordBuilder.ItemsOf(existing).ToDictionary(x => (string)x.Item["id"]!, x => x.Item);
        var latest = new Dictionary<string, string>();
        foreach (var e in (existing["history"] as JsonArray ?? []).OfType<JsonObject>())
            if ((string?)e["itemId"] is { } itemId && (string?)e["id"] is { } entryId)
                latest[itemId] = entryId;

        var published = 0;
        foreach (var built in record["history"]!.AsArray().OfType<JsonObject>())
        {
            var item = built["item"]!.AsObject();
            var id = (string)item["id"]!;
            var author = built["author"]!.DeepClone().AsObject();
            var reason = (string?)built["reason"];
            JsonObject? entry = null;
            if (!have.TryGetValue(id, out var current))
                entry = ChronicleRecordBuilder.Entry(chronicleId, (string)built["part"]!, item, DateTime.UtcNow, null, author, reason);
            else if (!ChronicleRecordBuilder.Same(current, item))
                entry = ChronicleRecordBuilder.Entry(chronicleId, (string)built["part"]!, item, DateTime.UtcNow, null, author, reason, "revise",
                    latest.GetValueOrDefault(id));
            if (entry is null)
                continue;
            await chronicle.Append(chronicleId, entry, ct);
            published++;
        }
        // Last, when nothing Mission Control wrote names them any more.
        var (retracts, notes) = Removed(existing, record, latest, chronicleId, new JsonObject { ["app"] = ChronicleClient.App, ["via"] = "app" });
        foreach (var retract in retracts)
        {
            await chronicle.Append(chronicleId, retract, ct);
            published++;
        }
        await chronicle.SetMembers(chronicleId, Rungs(members), ct);
        if (headerKept)
            notes.Add(new RecordNote(RecordNote.HeaderNotUpdated,
                $"Chronicle's record {chronicleId} still has the name, kind, scenario type and description it had before: this Chronicle is an older one that can't change them. Everything else in the record is up to date."));
        return Result(await chronicle.Get(chronicleId, ct) ?? existing, published, await Register(record, doc, ct)) with { Notes = notes };
    }

    /// <summary>A record's name, kind, scenario type and description: what an execution's record takes from it beside the items.</summary>
    private static JsonObject Header(JsonObject record)
    {
        var header = new JsonObject();
        foreach (var field in new[] { "name", "kind", "scenarioType", "description" })
            if (record[field] is { } value)
                header[field] = value.DeepClone();
        return header;
    }

    /// <summary>
    /// Retracts for what the scenario no longer has: each World or Intent item Mission Control wrote last that the new
    /// build doesn't have, and each planned event it added, whoever revised it since (an event another app added is
    /// that app's). A planned event always goes, and before it each assignment of it, by whichever app or person:
    /// an event the designer took off the timeline must not be carried out. Any other item is left while something that
    /// stays, and isn't Mission Control's to rewrite, still names it, since a record that names what isn't there can't
    /// seed an execution; each one left is a note. So is another app's item that names an event taken off the timeline,
    /// now or before: Chronicle refuses to seed from the record until that app lets go of it.
    /// </summary>
    private static (List<JsonObject> Retracts, List<RecordNote> Notes) Removed(JsonObject existing, JsonObject built, Dictionary<string, string> latest,
        string chronicleId, JsonObject author)
    {
        var keep = built["history"]!.AsArray().OfType<JsonObject>().Select(e => (string?)e["itemId"]).OfType<string>().ToHashSet();
        var wroteLast = new Dictionary<string, string?>();
        // The app that added each item: an event stays Mission Control's to take off whoever revised it since.
        var added = new Dictionary<string, string?>();
        // The events taken off the timeline before, with their titles.
        var offTimeline = new Dictionary<string, string>();
        var titles = new Dictionary<string, string>();
        foreach (var e in (existing["history"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if ((string?)e["itemId"] is not { } itemId)
                continue;
            wroteLast[itemId] = (string?)e["author"]?["app"];
            if ((string?)e["op"] == "add")
                added[itemId] = (string?)e["author"]?["app"];
            if ((string?)e["op"] != "retract")
            {
                offTimeline.Remove(itemId);
                titles[itemId] = Label(e["item"] as JsonObject, itemId);
            }
            else if ((string?)e["kind"] == "plannedEvent")
                offTimeline[itemId] = titles.GetValueOrDefault(itemId, itemId);
        }
        // What an execution copies: the World, the Intent and the assignments.
        var copied = ChronicleRecordBuilder.ItemsOf(existing)
            .Where(x => (string?)x.Item["id"] is not null && (x.Part is "world" or "intent" || (x.Part == "asBuilt" && (string?)x.Item["kind"] == "assignment")))
            .Select(x => (x.Part, Id: (string)x.Item["id"]!, x.Item)).ToList();
        var gone = copied.Where(x => x.Part != "asBuilt" && !keep.Contains(x.Id)
            && ((string?)x.Item["kind"] == "plannedEvent" ? added : wroteLast).GetValueOrDefault(x.Id) == ChronicleClient.App).ToDictionary(x => x.Id);
        bool Assigns(JsonObject item) => (string?)item["kind"] == "assignment" && (string?)item["of"] is { } of && gone.ContainsKey(of);
        // What stays and isn't Mission Control's to rewrite. Any string one holds may be a reference.
        var staying = () => copied.Where(x => !gone.ContainsKey(x.Id) && !keep.Contains(x.Id) && !Assigns(x.Item)).Select(x => (x.Id, Names: Strings(x.Item).ToHashSet())).ToList();
        string App(string id) => wroteLast.GetValueOrDefault(id) ?? "another app";
        var notes = new List<RecordNote>();
        while (true)
        {
            var others = staying();
            var kept = gone.Values.Where(g => (string?)g.Item["kind"] != "plannedEvent")
                .Select(g => (Gone: g, By: others.FirstOrDefault(o => o.Names.Contains(g.Id)).Id)).Where(k => k.By is not null).ToList();
            if (kept.Count == 0)
                break;
            foreach (var (g, by) in kept)
            {
                gone.Remove(g.Id);
                notes.Add(new RecordNote(RecordNote.KeepsRemoved,
                    $"“{Label(g.Item, g.Id)}” is no longer in the scenario, but stays in its Chronicle record and in executions made from it: {App(by)}'s {by} still names it."));
            }
        }
        var now = DateTime.UtcNow;
        var retracts = new List<JsonObject>();
        foreach (var (part, id, item) in copied.Where(x => gone.ContainsKey(x.Id)))
        {
            var kind = (string)item["kind"]!;
            var title = (string?)item["title"] ?? id;
            foreach (var assignment in copied.Where(a => (string?)a.Item["kind"] == "assignment" && (string?)a.Item["of"] == id))
                retracts.Add(ChronicleRecordBuilder.Retract(chronicleId, "asBuilt", "assignment", assignment.Id, latest.GetValueOrDefault(assignment.Id), now,
                    author.DeepClone().AsObject(), $"The event it carries out, {title}, is no longer on the timeline."));
            retracts.Add(ChronicleRecordBuilder.Retract(chronicleId, part, kind, id, latest.GetValueOrDefault(id), now, author.DeepClone().AsObject(),
                kind == "plannedEvent" ? $"Taken off the timeline: {title}." : "No longer in the scenario."));
            if (kind == "plannedEvent")
                offTimeline[id] = title;
        }
        foreach (var (id, names) in staying())
            foreach (var (removed, title) in offTimeline.Where(e => !keep.Contains(e.Key) && names.Contains(e.Key)))
                notes.Add(new RecordNote(RecordNote.NamesRemoved,
                    $"“{title}” was taken off the timeline, but {App(id)}'s {id} still names it. Chronicle won't start an execution from the record until {App(id)} lets go of it; from Mission Control, putting the event back on the timeline is the way round."));
        return (retracts, notes);
    }

    /// <summary>What a person calls an item: its name, title or text, cut short; its id when it has none.</summary>
    private static string Label(JsonObject? item, string id)
    {
        var label = (string?)item?["name"] ?? (string?)item?["title"] ?? (string?)item?["text"] ?? id;
        return label.Length > 60 ? label[..60] + "…" : label;
    }

    private static IEnumerable<string> Strings(JsonNode? node) => node switch
    {
        JsonObject o => o.SelectMany(p => Strings(p.Value)),
        JsonArray a => a.SelectMany(Strings),
        JsonValue v when v.TryGetValue(out string? s) => [s],
        _ => []
    };

    /// <summary>
    /// Each member's Chronicle rung. Editors have none: the design gives them none, and Designer would show them the ground
    /// truth that Owners hold; an Owner adds them in Chronicle if they need it.
    /// </summary>
    public static IReadOnlyList<global::Chronicle.Client.ChronicleMember> Rungs(IEnumerable<Membership> members) =>
    [
        .. members.Select(m => m.Role switch
            {
                MembershipRole.Owner => global::Chronicle.Client.ChronicleMember.Designer,
                MembershipRole.Deployer => global::Chronicle.Client.ChronicleMember.Excon,
                MembershipRole.Participant => global::Chronicle.Client.ChronicleMember.Participant,
                _ => null
            } is { } rung ? new global::Chronicle.Client.ChronicleMember(m.Username, rung) : null)
            .OfType<global::Chronicle.Client.ChronicleMember>()
    ];

    /// <summary>Registers the downstream agents the record calls for; none when the Chronicle API has no subscribers.</summary>
    private async Task<int> Register(JsonObject record, JsonObject doc, CancellationToken ct)
    {
        var registered = 0;
        foreach (var subscriber in ChronicleSubscribers.Derive(record, doc))
        {
            try
            {
                if (!await chronicle.PutSubscriber((string)record["id"]!, subscriber.Id, subscriber.Body, ct))
                    return registered;
            }
            catch (ChronicleException)
            {
                return registered;   // the record is published; agents can be registered on the next publish
            }
            registered++;
        }
        return registered;
    }

    private PublishResult Result(JsonObject record, int published, int subscribers) => new(
        (string)record["id"]!,
        (record["history"] as JsonArray)?.Count ?? 0,
        (record["world"] as JsonArray)?.Count ?? 0,
        (record["intent"] as JsonArray)?.Count ?? 0,
        published,
        subscribers,
        chronicle.UiLink((string)record["id"]!));
}
