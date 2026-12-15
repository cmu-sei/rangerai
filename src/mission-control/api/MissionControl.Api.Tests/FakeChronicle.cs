// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace MissionControl.Api.Tests;

/// <summary>
/// Stands in for the Chronicle API: records in memory, entries applied to their part, members and subscribers kept, and
/// an execution's record started from a scenario's, as Chronicle 0.4 does: the World, the Intent and the assignments
/// copied, each with the entry that last wrote it, keeping its author and time.
/// </summary>
public sealed class FakeChronicle : HttpMessageHandler
{
    public Dictionary<string, JsonObject> Records { get; } = [];
    public Dictionary<string, JsonObject> Subscribers { get; } = [];
    public bool HasSubscribers { get; set; } = true;

    /// <summary>Whether it has PUT /header; a Chronicle from before it answers 404.</summary>
    public bool HasHeaderRoute { get; set; } = true;
    public List<string> Calls { get; } = [];

    /// <summary>Each record's members, as the last PUT /members named them.</summary>
    public Dictionary<string, JsonArray> Members { get; } = [];

    /// <summary>Answers a request before the fake does, when it returns one: a refusal, say.</summary>
    public Func<HttpRequestMessage, HttpResponseMessage?>? Before { get; set; }

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>One request at a time: the home page reads several records at once, and the fake's lists aren't made for that.</summary>
    private readonly SemaphoreSlim turn = new(1, 1);

    /// <summary>How long each answer takes, as a slow Chronicle's would.</summary>
    public TimeSpan Delay { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (Delay > TimeSpan.Zero)
            await Task.Delay(Delay, ct);
        await turn.WaitAsync(ct);
        try
        {
            return await Answer(request, ct);
        }
        finally
        {
            turn.Release();
        }
    }

    private async Task<HttpResponseMessage> Answer(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri!.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);   // api chronicles {id} ...
        Calls.Add($"{request.Method} {request.RequestUri.AbsolutePath}");
        if (Before?.Invoke(request) is { } early)
            return early;
        var node = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(ct));
        var body = node as JsonObject;
        switch (request.Method.Method, path.Length)
        {
            case ("POST", 2):
                var id = (string)body!["id"]!;
                if (Records.ContainsKey(id))
                    return Json("""{"title":"exists","code":"CHRONICLE_EXISTS"}""", HttpStatusCode.Conflict);
                Records[id] = body;
                return Json(body.ToJsonString(), HttpStatusCode.Created);
            case ("GET", 3):
                return Records.TryGetValue(path[2], out var record) ? Json(record.ToJsonString()) : Json("{}", HttpStatusCode.NotFound);
            case ("POST", 4) when path[3] == "executions":
                return Execution(path[2], body!);
            case ("POST", 4) when path[3] == "entries":
                if (!Records.TryGetValue(path[2], out var target))
                    return Json("{}", HttpStatusCode.NotFound);
                var history = target["history"]!.AsArray();
                body!["sequence"] = history.Count + 1;
                history.Add(body.DeepClone());
                target[(string)body["part"]!] ??= new JsonArray();
                var part = target[(string)body["part"]!]!.AsArray();
                if ((string?)body["op"] == "retract")
                {
                    if (part.FirstOrDefault(x => (string?)x!["id"] == (string?)body["itemId"]) is not { } withdrawn)
                        return Json("""{"code":"UNKNOWN_ITEM"}""", HttpStatusCode.UnprocessableEntity);
                    part.Remove(withdrawn);
                    return Json(body.ToJsonString(), HttpStatusCode.Created);
                }
                var item = body["item"]!.AsObject();
                var at = part.Select((x, i) => (x, i)).FirstOrDefault(p => (string?)p.x!["id"] == (string?)item["id"]).i;
                if (part.Any(x => (string?)x!["id"] == (string?)item["id"]))
                    part[at] = item.DeepClone();
                else
                    part.Add(item.DeepClone());
                return Json(body.ToJsonString(), HttpStatusCode.Created);
            case ("PUT", 4) when path[3] == "header":
                if (!HasHeaderRoute || !Records.TryGetValue(path[2], out var headed))
                    return Json("{}", HttpStatusCode.NotFound);
                foreach (var field in new[] { "name", "kind", "scenarioType", "description" })
                {
                    headed.Remove(field);
                    if (body![field] is { } value)
                        headed[field] = value.DeepClone();
                }
                return Json("{}");
            case ("PUT", 4) when path[3] == "members":
                Members[path[2]] = node!.AsArray();
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            case ("PUT", 5) when path[3] == "subscribers":
                if (!HasSubscribers)
                    return Json("{}", HttpStatusCode.NotFound);
                Subscribers[path[4]] = body!;
                return Json(body!.ToJsonString());
        }
        return Json("{}", HttpStatusCode.NotFound);
    }

    private HttpResponseMessage Execution(string scenarioId, JsonObject body)
    {
        if (!Records.TryGetValue(scenarioId, out var scenario))
            return Json("""{"code":"NOT_FOUND"}""", HttpStatusCode.NotFound);
        var id = (string)body["id"]!;
        if (Records.ContainsKey(id))
            return Json("""{"code":"CHRONICLE_EXISTS"}""", HttpStatusCode.Conflict);
        var latest = new Dictionary<string, JsonObject>();
        foreach (var e in scenario["history"]!.AsArray().OfType<JsonObject>())
            latest[(string)e["itemId"]!] = e;
        var record = new JsonObject
        {
            ["schemaVersion"] = "0.4.0", ["id"] = id, ["name"] = (string?)body["name"] ?? (string?)scenario["name"], ["kind"] = scenario["kind"]?.DeepClone(),
            ["scenarioType"] = scenario["scenarioType"]?.DeepClone(), ["role"] = "execution", ["seededFrom"] = new JsonArray(scenarioId), ["created"] = DateTime.UtcNow.ToString("O"),
            ["world"] = scenario["world"]?.DeepClone() ?? new JsonArray(), ["intent"] = scenario["intent"]?.DeepClone() ?? new JsonArray(),
            ["asBuilt"] = new JsonArray((scenario["asBuilt"] as JsonArray ?? []).OfType<JsonObject>().Where(i => (string?)i["kind"] == "assignment").Select(i => (JsonNode)i.DeepClone()).ToArray()),
            ["asRun"] = new JsonArray(), ["lessons"] = new JsonArray(), ["history"] = new JsonArray()
        };
        var history = record["history"]!.AsArray();
        foreach (var part in new[] { "world", "intent", "asBuilt" })
            foreach (var item in record[part]!.AsArray().OfType<JsonObject>())
                if (latest.TryGetValue((string)item["id"]!, out var e))
                {
                    var copy = (JsonObject)e.DeepClone();
                    copy["id"] = Guid.NewGuid().ToString();
                    copy["chronicleId"] = id;
                    copy["op"] = "add";
                    copy.Remove("revises");
                    copy["sequence"] = history.Count + 1;
                    copy["reason"] = $"Copied from scenario '{scenarioId}'";
                    history.Add(copy);
                }
        Records[id] = record;
        if (Members.TryGetValue(scenarioId, out var members))
            Members[id] = (JsonArray)members.DeepClone();
        return Json(record.ToJsonString(), HttpStatusCode.Created);
    }

    public List<JsonObject> Entries(string id) => Records[id]["history"]!.AsArray().OfType<JsonObject>().ToList();

    public JsonObject Item(string id, string itemId) =>
        new[] { "world", "intent", "asBuilt", "asRun" }.SelectMany(p => (Records[id][p] as JsonArray ?? []).OfType<JsonObject>()).Single(i => (string?)i["id"] == itemId);

    public bool Has(string id, string itemId) =>
        new[] { "world", "intent", "asBuilt", "asRun" }.SelectMany(p => (Records[id][p] as JsonArray ?? []).OfType<JsonObject>()).Any(i => (string?)i["id"] == itemId);

    /// <summary>Publishes an item as another app would, such as GHOSTS' assignment.</summary>
    public void Publish(string id, string part, JsonObject item, string app, string? revises = null)
    {
        var record = Records[id];
        var history = record["history"]!.AsArray();
        var entry = new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString(), ["chronicleId"] = id, ["sequence"] = history.Count + 1, ["recordedAt"] = DateTime.UtcNow.ToString("O"),
            ["part"] = part, ["kind"] = (string)item["kind"]!, ["op"] = revises is null ? "add" : "revise", ["itemId"] = (string)item["id"]!,
            ["item"] = item.DeepClone(), ["author"] = new JsonObject { ["app"] = app, ["via"] = "app" }
        };
        if (revises is not null)
            entry["revises"] = revises;
        history.Add(entry);
        record[part] ??= new JsonArray();
        var items = record[part]!.AsArray();
        var at = items.Select((x, i) => (x, i)).FirstOrDefault(p => (string?)p.x!["id"] == (string?)item["id"]);
        if (at.x is not null)
            items[at.i] = item.DeepClone();
        else
            items.Add(item.DeepClone());
    }
}
