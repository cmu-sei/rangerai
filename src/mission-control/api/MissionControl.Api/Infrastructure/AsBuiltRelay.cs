// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MissionControl.Api.Domain;

namespace MissionControl.Api.Infrastructure;

/// <summary>
/// Relays what GraySpace builds to Chronicle, until GraySpace publishes it itself. An execution's network goes to the
/// execution's own record (<see cref="Execution"/>). The Topology page's instance goes to the scenario's: a deployment when an
/// instance is asked for (building), then, once the instance job has succeeded, one realization per manifest host
/// (what it became: hostname, addresses, name) and the deployment revised to ready. Each item is published once, so
/// following the job again changes nothing. A scenario that hasn't been published to a Chronicle is skipped, and a
/// Chronicle that can't be reached never fails the GraySpace call it rides on.
/// </summary>
public sealed partial class AsBuiltRelay(ChronicleClient chronicle, ILogger<AsBuiltRelay> log)
{
    private static readonly JsonObject Author = new() { ["app"] = "grayspace", ["via"] = "app" };

    public static string DeploymentId(string enclaveSlug) => $"dep-grayspace-{WorldParser.SlugOf(enclaveSlug, 50)}";

    /// <summary>An instance was asked for: the deployment, building.</summary>
    public async Task Building(string chronicleId, JsonObject spec, string? version, string? instanceId, CancellationToken ct)
    {
        try
        {
            if (await chronicle.Get(chronicleId, ct) is not { } record)
                return;
            var slug = (string?)spec["slug"] ?? chronicleId;
            var items = Items(record);
            if (items.ContainsKey(DeploymentId(slug)))
                return;
            await chronicle.Append(chronicleId, ChronicleRecordBuilder.Entry(chronicleId, "asBuilt", Deployment(slug, version, "building", []), DateTime.UtcNow, null,
                Author.DeepClone().AsObject(), $"GraySpace is building instance {instanceId ?? (string?)spec["prefix"]} of enclave {slug}."), ct);
        }
        catch (ChronicleException e)
        {
            log.LogWarning("As Built not relayed to Chronicle {Chronicle}: {Message}", chronicleId, e.Message);
        }
    }

    /// <summary>What GraySpace says of the instance and its job; once the create job has succeeded, what it built.</summary>
    public async Task Followed(string chronicleId, JsonObject spec, string? version, JsonNode? instance, JsonNode? job, CancellationToken ct)
    {
        if ((string?)job?["kind"] != "create_instance" || (string?)job?["state"] != "succeeded" || instance?["hosts"] is not JsonArray { Count: > 0 } hosts)
            return;
        try
        {
            if (await chronicle.Get(chronicleId, ct) is not { } record)
                return;
            var slug = (string?)spec["slug"] ?? chronicleId;
            var items = Items(record);
            var latest = Latest(record);
            var depId = DeploymentId(slug);
            var builds = new List<string>();
            foreach (var host in hosts.OfType<JsonObject>())
            {
                var realization = Realization(host, spec, depId, items);
                if (realization is null)
                    continue;
                if (!builds.Contains((string)realization["of"]!))
                    builds.Add((string)realization["of"]!);
                if (items.ContainsKey((string)realization["id"]!))
                    continue;
                await chronicle.Append(chronicleId, ChronicleRecordBuilder.Entry(chronicleId, "asBuilt", realization, DateTime.UtcNow, null, Author.DeepClone().AsObject(), null), ct);
            }
            var ready = Deployment(slug, version ?? (string?)(instance?["enclave"] ?? instance?["slice"])?["version"] ?? (string?)(job?["enclave"] ?? job?["slice"])?["version"], "ready", builds);
            ready["at"] = (string?)job?["finished"] ?? DateTime.UtcNow.ToString("O");
            if (!items.TryGetValue(depId, out var current))
                await chronicle.Append(chronicleId, ChronicleRecordBuilder.Entry(chronicleId, "asBuilt", ready, DateTime.UtcNow, null, Author.DeepClone().AsObject(),
                    $"Instance {(string?)instance?["id"]} is ready: {hosts.Count} hosts running."), ct);
            else if ((string?)current["state"] != "ready")
                await chronicle.Append(chronicleId, ChronicleRecordBuilder.Entry(chronicleId, "asBuilt", ready, DateTime.UtcNow, null, Author.DeepClone().AsObject(),
                    $"Instance {(string?)instance?["id"]} is ready: {hosts.Count} hosts running.", "revise", latest.GetValueOrDefault(depId)), ct);
        }
        catch (ChronicleException e)
        {
            log.LogWarning("As Built not relayed to Chronicle {Chronicle}: {Message}", chronicleId, e.Message);
        }
    }

    /// <summary>An execution's GraySpace deployment in its record: named for the deployment, which no other execution has.</summary>
    public static string ExecutionDeploymentId(Run run) => $"dep-grayspace-{run.Deployment}";

    /// <summary>
    /// Relays an execution's network to its own record: the deployment at <paramref name="state"/> (building, ready, failed
    /// or destroyed), and once it is ready one realization per manifest host in <paramref name="instance"/>, each id
    /// carrying the GraySpace deployment's, so two executions' never meet. Each is published once; a state already
    /// relayed publishes nothing. A record that isn't there is nothing to relay to. Throws a ChronicleException the
    /// caller decides about.
    /// </summary>
    public async Task Execution(Run run, string state, JsonNode? instance, CancellationToken ct)
    {
        if (run.ChronicleId is not { } chronicleId || await chronicle.Get(chronicleId, ct) is not { } record)
            return;
        var items = Items(record);
        var latest = Latest(record);
        var depId = ExecutionDeploymentId(run);
        var spec = JsonNode.Parse(run.Spec) as JsonObject ?? [];
        var builds = new List<string>();
        var hosts = (instance?["hosts"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        if (state == "ready")
            foreach (var host in hosts)
            {
                if (Realization(host, spec, depId, items) is not { } realization)
                    continue;
                realization["id"] = $"rz-{run.Deployment}-{WorldParser.SlugOf((string)host["name"]!, 50)}";
                if (!builds.Contains((string)realization["of"]!))
                    builds.Add((string)realization["of"]!);
                if (!items.ContainsKey((string)realization["id"]!))
                    await chronicle.Append(chronicleId, ChronicleRecordBuilder.Entry(chronicleId, "asBuilt", realization, DateTime.UtcNow, null, Author.DeepClone().AsObject(), null), ct);
            }
        var deployment = Deployment(run.Enclave, run.EnclaveVersion, state, builds);
        deployment["id"] = depId;
        deployment["at"] = DateTime.UtcNow.ToString("O");
        var reason = state switch
        {
            "building" => $"GraySpace is building the execution's network in deployment {run.Deployment}.",
            "ready" => $"The execution's network is live in deployment {run.Deployment}: {hosts.Count} hosts running.",
            "failed" => $"Building the execution's network failed: {run.Problem}",
            _ => $"The execution's network was torn down, and deployment {run.Deployment} removed."
        };
        if (!items.TryGetValue(depId, out var current))
            await chronicle.Append(chronicleId, ChronicleRecordBuilder.Entry(chronicleId, "asBuilt", deployment, DateTime.UtcNow, null, Author.DeepClone().AsObject(), reason), ct);
        else if ((string?)current["state"] != state)
        {
            if (builds.Count == 0 && current["builds"] is JsonArray kept)
                deployment["builds"] = kept.DeepClone();   // destroyed: what it had built stays said
            await chronicle.Append(chronicleId, ChronicleRecordBuilder.Entry(chronicleId, "asBuilt", deployment, DateTime.UtcNow, null, Author.DeepClone().AsObject(), reason,
                "revise", latest.GetValueOrDefault(depId)), ct);
        }
    }

    private static JsonObject Deployment(string slug, string? version, string state, List<string> builds)
    {
        var item = new JsonObject
        {
            ["kind"] = "deployment", ["id"] = DeploymentId(slug), ["builder"] = "grayspace", ["reference"] = slug, ["state"] = state, ["visibility"] = "excon"
        };
        if (version is not null)
            item["version"] = version;
        if (builds.Count > 0)
            item["builds"] = new JsonArray(builds.Select(b => (JsonNode)b).ToArray());
        return item;
    }

    /// <summary>One manifest host as what it became; null when nothing says which World item it builds.</summary>
    public static JsonObject? Realization(JsonObject host, JsonObject spec, string deploymentId, IReadOnlyDictionary<string, JsonObject> items)
    {
        var name = (string?)host["name"];
        if (name is null)
            return null;
        var specHosts = (spec["hosts"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var copy = Copy().Match(name);
        var specHost = specHosts.FirstOrDefault(h => (string?)h["name"] == name)
            ?? (copy.Success ? specHosts.FirstOrDefault(h => (string?)h["name"] == copy.Groups[1].Value) : null);
        var of = (string?)host["labels"]?["chronicle.of"] ?? (string?)specHost?["labels"]?["chronicle.of"];
        if (of is null)
            return null;
        var identifiers = new JsonObject();
        void Put(string key, string? value) { if (!string.IsNullOrEmpty(value)) identifiers[key] = value; }
        Put("hostname", (string?)host["hostname"]);
        Put("ip", (string?)host["ip"]);
        Put("publicIp", (string?)host["public_ip"]);
        Put("fqdn", (host["fqdns"] as JsonArray)?.Select(f => (string?)f).FirstOrDefault(f => f is not null));
        Put("site", (string?)host["site"]);
        Put("segment", (string?)host["segment"]);
        Put("image", (string?)host["image"]);
        // What runs on it and whose desk it is, for the apps that put something there (GHOSTS seats its NPCs by these).
        // The pool is one of the record's, by the id or the name the host's label gives (a person labelling a host knows
        // the group by its name); any other label is no pool, and is left out. Participants read this, so it is the id,
        // which says nothing of the group.
        var roles = (host["roles"] as JsonArray ?? specHost?["roles"] as JsonArray ?? []).Select(r => (string?)r).Where(r => !string.IsNullOrEmpty(r));
        Put("roles", string.Join(", ", roles));
        var pool = (string?)host["labels"]?["ghosts.pool"] ?? (string?)specHost?["labels"]?["ghosts.pool"];
        Put("pool", pool is null ? null : (string?)items.Values.FirstOrDefault(i => (string?)i["kind"] == "personaPool"
            && ((string?)i["id"] == pool || string.Equals((string?)i["name"], pool.Trim(), StringComparison.OrdinalIgnoreCase)))?["id"]);
        if (copy.Success && specHost is not null && (string?)specHost["name"] != name)
            Put("copy", copy.Groups[2].Value);
        return new JsonObject
        {
            ["kind"] = "realization", ["id"] = $"rz-{WorldParser.SlugOf(name, 50)}", ["of"] = of, ["deploymentId"] = deploymentId,
            ["identifiers"] = identifiers, ["visibility"] = "participant"
        };
    }

    private static Dictionary<string, JsonObject> Items(JsonObject record) =>
        ChronicleRecordBuilder.ItemsOf(record).GroupBy(x => (string)x.Item["id"]!).ToDictionary(g => g.Key, g => g.Last().Item);

    private static Dictionary<string, string> Latest(JsonObject record)
    {
        var latest = new Dictionary<string, string>();
        foreach (var e in (record["history"] as JsonArray ?? []).OfType<JsonObject>())
            if ((string?)e["itemId"] is { } itemId && (string?)e["id"] is { } entryId)
                latest[itemId] = entryId;
        return latest;
    }

    [GeneratedRegex(@"^(.+)-(\d{2,3})$")]
    private static partial Regex Copy();
}
