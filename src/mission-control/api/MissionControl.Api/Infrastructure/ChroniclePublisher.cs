// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using MissionControl.Api.Domain;

namespace MissionControl.Api.Infrastructure;

/// <summary>What a publish did: the Chronicle, how many entries it holds now, its World and Intent counts, and how many entries this publish added.</summary>
public sealed record PublishResult(string ChronicleId, int Entries, int World, int Intent, int Published, int Subscribers, string Url);

/// <summary>
/// Publishes a scenario's World and Intent to its Chronicle, whose id is the scenario's slug. The first publish
/// creates the record with its whole history; after that only what changed is published: the record's own name, kind,
/// scenario type and description when one of them did, an add for each new item,
/// a revise (naming the entry it replaces) for each changed one, and a retract for each World or Intent item Mission
/// Control wrote last that the scenario no longer has (an answer changed, removed, or recorded as not applying), so the
/// next execution doesn't copy it. A planned event goes with every assignment of it. An item another app's still names
/// is left. Nothing another app or a person wrote last is retracted.
/// </summary>
public sealed class ChroniclePublisher(ChronicleClient chronicle)
{
    /// <summary>
    /// Publishes the scenario, then names its <paramref name="members"/> as the record's: Owners are Designers, Deployers
    /// Excon and Participants Participants, so each person reads their own rung in Chronicle without anyone setting it twice.
    /// </summary>
    public async Task<PublishResult> Publish(JsonObject doc, string chronicleId, string owner, DateTime created, DateTime updated,
        IReadOnlyList<Membership> members, CancellationToken ct)
    {
        var record = ChronicleRecordBuilder.Build(doc, chronicleId, owner, created, updated);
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
        if (!ChronicleRecordBuilder.Same(Header(existing), Header(record)))
            await chronicle.SetHeader(chronicleId, Header(record), ct);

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
        foreach (var retract in Removed(existing, record, latest, chronicleId, new JsonObject { ["app"] = ChronicleClient.App, ["via"] = "app" }))
        {
            await chronicle.Append(chronicleId, retract, ct);
            published++;
        }
        await chronicle.SetMembers(chronicleId, Rungs(members), ct);
        return Result(await chronicle.Get(chronicleId, ct) ?? existing, published, await Register(record, doc, ct));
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
    /// build doesn't have. Before a planned event, each assignment of it, by whichever app or person, since an assignment
    /// of an event that isn't there would leave the record unable to seed an execution. For the same reason an item is
    /// left when something that stays, and isn't Mission Control's to rewrite, still names it.
    /// </summary>
    private static List<JsonObject> Removed(JsonObject existing, JsonObject built, Dictionary<string, string> latest, string chronicleId, JsonObject author)
    {
        var keep = built["history"]!.AsArray().OfType<JsonObject>().Select(e => (string?)e["itemId"]).OfType<string>().ToHashSet();
        var wroteLast = new Dictionary<string, string?>();
        foreach (var e in (existing["history"] as JsonArray ?? []).OfType<JsonObject>())
            if ((string?)e["itemId"] is { } itemId)
                wroteLast[itemId] = (string?)e["author"]?["app"];
        // What an execution copies: the World, the Intent and the assignments.
        var copied = ChronicleRecordBuilder.ItemsOf(existing)
            .Where(x => (string?)x.Item["id"] is not null && (x.Part is "world" or "intent" || (x.Part == "asBuilt" && (string?)x.Item["kind"] == "assignment")))
            .Select(x => (x.Part, Id: (string)x.Item["id"]!, x.Item)).ToList();
        var gone = copied.Where(x => x.Part != "asBuilt" && !keep.Contains(x.Id) && wroteLast.GetValueOrDefault(x.Id) == ChronicleClient.App).ToDictionary(x => x.Id);
        bool Assigns(JsonObject item) => (string?)item["kind"] == "assignment" && (string?)item["of"] is { } of && gone.ContainsKey(of);
        while (true)
        {
            // Any string a staying item holds may be a reference: one that is an item's id keeps that item.
            var named = copied.Where(x => !gone.ContainsKey(x.Id) && !keep.Contains(x.Id) && !Assigns(x.Item)).SelectMany(x => Strings(x.Item)).ToHashSet();
            var stay = gone.Keys.Where(named.Contains).ToList();
            if (stay.Count == 0)
                break;
            foreach (var id in stay)
                gone.Remove(id);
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
        }
        return retracts;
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
