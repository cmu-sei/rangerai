// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MissionControl.Api.Domain;

/// <summary>Why GraySpace would refuse an enclave: its finding code where it has one, where in the spec, and why in words.</summary>
public sealed record EnclaveProblem(string Code, string Path, string Message);

/// <summary>
/// GraySpace's rules for an enclave spec, as far as they can be told without a deployment: the shapes its model
/// takes (GraySpace's <c>models/slices.py</c>) and what its planner refuses (<c>services/slices/plan.py</c>), checked
/// against what its <c>GET /capabilities</c> offers. An enclave with a problem here is one GraySpace can't build, so
/// Mission Control doesn't send it. What only a deployment knows (names and addresses already taken, routers out of
/// addresses, Proxmox's capacity) is GraySpace's own check to find: <c>POST /enclaves/{slug}/validate</c>.
/// </summary>
public static partial class EnclaveChecker
{
    /// <summary>GraySpace's edge router image, which every site needs.</summary>
    public const string EdgeImage = "grayspace-alpine";

    /// <summary>The hosts a segment holds: a /24 less its network, gateway and broadcast, and the first addresses GraySpace keeps.</summary>
    public const int SegmentHosts = 245;

    /// <summary>The most of one host GraySpace makes.</summary>
    public const int MostOfOne = 500;

    private static readonly string[] InternalRoles = ["grayspace-host", "edge-nat", "edge-bgp"];

    /// <summary>A host's names on GraySpace: itself, or <c>name-01</c>… when it is several.</summary>
    public static List<string> Expanded(JsonObject host)
    {
        var name = (string?)host["name"] ?? "";
        if (Count(host) is not { } count)
            return [name];
        var width = Math.Max(2, count.ToString().Length);
        return Enumerable.Range(1, Math.Max(count, 0)).Select(i => $"{name}-{i.ToString().PadLeft(width, '0')}").ToList();
    }

    public static int? Count(JsonObject host) => host["count"] is JsonValue v && v.TryGetValue(out int n) ? n : null;

    public static List<EnclaveProblem> Problems(JsonObject spec, JsonObject capabilities)
    {
        var problems = new List<EnclaveProblem>();
        void Error(string code, string path, string message) => problems.Add(new EnclaveProblem(code, path, message));
        static List<JsonObject> Objects(JsonNode? node) => (node as JsonArray ?? []).OfType<JsonObject>().ToList();
        static List<string> Strings(JsonNode? node) => (node as JsonArray ?? []).Select(n => n is JsonValue v && v.TryGetValue(out string? s) ? s : null).OfType<string>().ToList();

        var images = Objects(capabilities["images"]).Where(i => (string?)i["name"] is not null).ToDictionary(i => (string)i["name"]!, i => i);
        var roles = Objects(capabilities["roles"]).Where(r => (string?)r["name"] is not null).ToDictionary(r => (string)r["name"]!, r => r);
        var features = capabilities["enclave_features"] as JsonArray ?? capabilities["slice_features"] as JsonArray;
        var isps = Objects(capabilities["isps"]);
        var tlds = Strings(capabilities["dns"]?["tlds"]).ToHashSet();
        var hosting = Objects(capabilities["dns"]?["hosting"]).Select(h => (string?)h["hostname"]).OfType<string>().ToHashSet();
        var cas = Objects(capabilities["cas"]).Select(c => (string?)c["hostname"]).OfType<string>().ToHashSet();
        var prefix = (string?)spec["prefix"] ?? "";

        void Feature(string name, string path, string what)
        {
            if (features is not null && features.All(f => (string?)f != name))
                Error("UNSUPPORTED_FEATURE", path, $"{what} ({name}) is not supported by this GraySpace");
        }

        void Attachment(JsonNode? attach, string path)
        {
            if (attach is not JsonObject at || ((string?)at["isp"] is null or "" && (string?)at["location"] is null or "" && (string?)at["router"] is null or ""))
            {
                Error("INVALID_SPEC", path, "Give an ISP, a location, or a router: the core offered nowhere to attach");
                return;
            }
            if (isps.Count == 0)
                return;
            var isp = (string?)at["isp"];
            var location = (string?)at["location"];
            var named = isp is null ? null : isps.FirstOrDefault(i => (string?)i["name"] == isp);
            if (isp is not null && named is null)
                Error("UNKNOWN_ROUTER", $"{path}.isp", $"No ISP '{isp}' in the core");
            else if (location is not null && named is not null && !Strings(named["locations"]).Contains(location))
                Error("UNKNOWN_ROUTER", path, $"{isp} has no router in {location}");
            else if (location is not null && named is null && !isps.Any(i => Strings(i["locations"]).Contains(location)))
                Error("UNKNOWN_ROUTER", $"{path}.location", $"No routers in '{location}' in the core");
        }

        if (!Slug().IsMatch((string?)spec["slug"] ?? ""))
            Error("INVALID_SPEC", "slug", "An enclave's name is lowercase letters, digits and hyphens");
        if (!Prefix().IsMatch(prefix))
            Error("INVALID_SPEC", "prefix", "A hostname prefix is a lowercase letter, then up to seven lowercase letters and digits");

        // ---- Sites and segments ----
        var hostnames = new Dictionary<string, string>();
        void Hostname(string name, string path)
        {
            var hostname = $"{prefix}-{name}";
            if (hostname.Length > 63)
                Error("INVALID_SPEC", path, $"Hostname '{hostname}' is longer than 63 characters");
            if (!hostnames.TryAdd(hostname, path))
                Error("DUPLICATE_NAME", path, $"Hostname '{hostname}' is also {hostnames[hostname]}");
        }

        var sites = Objects(spec["sites"]);
        // GraySpace 1.37: an instance's vnets are its sites' segments, and GraySpace can't build one without any.
        if (sites.Count == 0)
            Error("NO_SITE", "sites", "An enclave needs at least one site; internet hosts are added beside a site, not instead of one");
        var siteNames = new HashSet<string>();
        var segmentRoom = new Dictionary<string, int>();
        var routedSegments = new HashSet<string>();
        var free = 0;
        for (var i = 0; i < sites.Count; i++)
        {
            var site = sites[i];
            var path = $"sites[{i}]";
            var name = (string?)site["name"] ?? "";
            if (!Label().IsMatch(name) || name.Length > 24)
                Error("INVALID_SPEC", $"{path}.name", $"A site's name is up to 24 lowercase letters, digits and hyphens, not '{name}'");
            if (!siteNames.Add(name))
                Error("DUPLICATE_NAME", $"{path}.name", $"Site '{name}' is defined twice");
            var routed = site["routed"] is JsonValue r && r.TryGetValue(out bool isRouted) && isRouted;
            var attachments = site["attach"] is JsonArray list ? list.ToList() : [site["attach"]];
            if (attachments.Count == 0)
                Error("INVALID_SPEC", $"{path}.attach", "Give at least one attachment");
            for (var a = 0; a < attachments.Count; a++)
                Attachment(attachments[a], site["attach"] is JsonArray ? $"{path}.attach[{a}]" : $"{path}.attach");
            if (attachments.Count > 1 && !routed)
                Error("UNSUPPORTED_FEATURE", $"{path}.attach", "Dual-homing needs a routed site: a NAT site has one WAN address");
            Feature(routed ? "routed-site" : "nat-site", path, routed ? "Routed sites" : "NAT sites");
            Hostname($"{name}-edge", $"{path}.name");
            var segments = Objects(site["segments"]);
            if (segments.Count == 0)
                Error("INVALID_SPEC", $"{path}.segments", "A site has at least one segment");
            if (routed && segments.Count > 16)
                Error("SEGMENT_FULL", $"{path}.segments", "A routed site has at most 16 segments in its /24");
            for (var j = 0; j < segments.Count; j++)
            {
                var segment = (string?)segments[j]["name"] ?? "";
                if (!Label().IsMatch(segment) || segment.Length > 24)
                    Error("INVALID_SPEC", $"{path}.segments[{j}].name", $"A segment's name is up to 24 lowercase letters, digits and hyphens, not '{segment}'");
                if (!segmentRoom.TryAdd(segment, Room((string?)segments[j]["cidr"], routed, segments.Count)))
                    Error("DUPLICATE_NAME", $"{path}.segments[{j}].name", $"Segment '{segment}' is defined twice");
                if (routed)
                    routedSegments.Add(segment);
                else if (segments[j]["cidr"] is null)
                    free++;
            }
        }
        if (sites.Count > 0 && images.Count > 0 && !images.ContainsKey(EdgeImage))
            Error("UNKNOWN_IMAGE", "sites", $"The edge router image '{EdgeImage}' is not in the image catalog");
        if (Pool((string?)capabilities["enclave_pool"] ?? (string?)capabilities["slice_pool"]) is { } pool && free > pool)
            Error("CIDR_OVERLAP", "sites", $"{free} segments want a /24 each and the enclave address pool has {pool}");

        // ---- Hosts ----
        var hosts = Objects(spec["hosts"]);
        var byName = new Dictionary<string, JsonObject>();
        var expanded = new Dictionary<string, List<string>>();
        for (var k = 0; k < hosts.Count; k++)
        {
            var host = hosts[k];
            var path = $"hosts[{k}]";
            var name = (string?)host["name"] ?? "";
            if (!Label().IsMatch(name) || name.Length > 40)
                Error("INVALID_SPEC", $"{path}.name", $"A host's name is up to 40 lowercase letters, digits and hyphens, not '{name}'");
            if (Count(host) is { } count && count is < 1 or > MostOfOne)
                Error("INVALID_SPEC", $"{path}.count", $"GraySpace makes between 1 and {MostOfOne} of a host, not {count}");
            var imageName = (string?)host["image"];
            var image = imageName is null ? null : images.GetValueOrDefault(imageName);
            if (image is null)
                Error("UNKNOWN_IMAGE", $"{path}.image", imageName is null ? "The host has no image: GraySpace offered none" : $"No image '{imageName}' in the catalog");
            var type = (string?)image?["type"];
            if (type == "vm") Feature("vm-host", $"{path}.image", "VM hosts");
            if (type == "oci") Feature("oci-host", $"{path}.image", "OCI hosts");
            var hostRoles = Strings(host["roles"]);
            for (var r = 0; r < hostRoles.Count; r++)
            {
                var role = hostRoles[r];
                if (!roles.TryGetValue(role, out var known) || InternalRoles.Contains(role))
                    Error("UNKNOWN_ROLE", $"{path}.roles[{r}]", $"No role '{role}'");
                else if (image is not null && (type == "oci" || !Strings(known["os_families"]).Contains((string?)image["os_family"] ?? "")))
                    Error("INCOMPATIBLE_ROLE", $"{path}.roles[{r}]", $"Role '{role}' supports {string.Join(", ", Strings(known["os_families"]))}, not {imageName} ({(string?)image["os_family"]})");
                else if (image is not null && Strings(known["image_types"]) is { Count: > 0 } types && !types.Contains(type ?? ""))
                    Error("INCOMPATIBLE_ROLE", $"{path}.roles[{r}]", $"Role '{role}' runs on {string.Join(" or ", types)} images, not {imageName} ({type})");
            }

            var segment = (string?)host["segment"];
            var internet = host["internet"] as JsonObject;
            var published = host["publish"] is JsonValue p && p.TryGetValue(out bool isPublished) && isPublished;
            if ((segment is { Length: > 0 }) == (internet is not null))
                Error("INVALID_SPEC", path, "Give exactly one of segment or internet");
            else if (internet is not null)
            {
                Attachment(internet, $"{path}.internet");
                Feature("internet-host", $"{path}.internet", "Internet hosts");
                if (published)
                    Error("INVALID_SPEC", $"{path}.publish", "Internet hosts are public already; publish applies to site hosts");
            }
            else if (!segmentRoom.ContainsKey(segment!))
                Error("UNKNOWN_SEGMENT", $"{path}.segment", $"No segment '{segment}'");
            else if (published && !routedSegments.Contains(segment!))
                Feature("published-host", $"{path}.publish", "Published hosts");

            var names = Expanded(host);
            expanded[name] = names;
            byName.TryAdd(name, host);
            foreach (var each in names)
            {
                Hostname(each, $"{path}.name");
                if (segment is not null && segmentRoom.TryGetValue(segment, out var room))
                {
                    if (room == 0)
                    {
                        Error("SEGMENT_FULL", host["count"] is null ? $"{path}.segment" : $"{path}.count", $"Segment '{segment}' has no address left for {each}: it holds {Held(segment)} hosts");
                        break;
                    }
                    segmentRoom[segment] = room - 1;
                }
            }
        }
        int Held(string segment) => hosts.Where(h => (string?)h["segment"] == segment).Sum(h => Expanded(h).Count) - 1;

        // A record or certificate names one host: a host that is several is named by one of its copies.
        JsonObject? Find(string? name, string path)
        {
            if (name is not null && byName.TryGetValue(name, out var one) && expanded[name].Count == 1 && expanded[name][0] == name)
                return one;
            if (name is not null && expanded.FirstOrDefault(e => e.Value.Contains(name)).Key is { } of)
                return byName[of];
            if (name is not null && byName.ContainsKey(name))
                Error("UNKNOWN_HOST", path, $"'{name}' is {expanded[name].Count} hosts; name one, e.g. {expanded[name].FirstOrDefault()}");
            else
                Error("UNKNOWN_HOST", path, $"No host '{name}'");
            return null;
        }

        // ---- DNS ----
        var domains = new HashSet<string>();
        var dns = spec["dns"] as JsonObject ?? [];
        foreach (var (domain, d) in Objects(dns["domains"]).Select((domain, d) => (domain, d)))
        {
            var path = $"dns.domains[{d}]";
            var name = (string?)domain["domain"] ?? "";
            if (!Domain().IsMatch(name) || name.Length > 253)
                Error("INVALID_SPEC", $"{path}.domain", $"'{name}' is not a domain name");
            if (!domains.Add(name))
                Error("DUPLICATE_NAME", $"{path}.domain", $"Domain '{name}' is listed twice");
            if (!tlds.Contains(name[(name.LastIndexOf('.') + 1)..]))
                Error("UNKNOWN_TLD", $"{path}.domain", $"The core has no TLD server for .{name[(name.LastIndexOf('.') + 1)..]}");
            if (!hosting.Contains((string?)domain["hosting_server"] ?? ""))
                Error("UNKNOWN_HOSTING_SERVER", $"{path}.hosting_server", $"No hosting DNS server '{(string?)domain["hosting_server"]}'");
        }
        foreach (var (record, r) in Objects(dns["records"]).Select((record, r) => (record, r)))
        {
            var path = $"dns.records[{r}]";
            var name = (string?)record["name"] ?? "";
            var type = (string?)record["type"] ?? "A";
            var host = (string?)record["host"];
            var data = (string?)record["data"];
            if (!Fqdn().IsMatch(name) || name.Length > 253)
                Error("INVALID_SPEC", $"{path}.name", $"'{name}' is not a fully qualified name");
            if (type is not ("A" or "CNAME" or "TXT" or "MX"))
                Error("INVALID_SPEC", $"{path}.type", $"A record is A, CNAME, TXT or MX, not {type}");
            if (record["ttl"] is JsonValue t && t.TryGetValue(out int ttl) && ttl is < 60 or > 604800)
                Error("INVALID_SPEC", $"{path}.ttl", "A TTL is between 60 seconds and a week");
            if (string.IsNullOrEmpty(host) == string.IsNullOrEmpty(data))
                Error("INVALID_SPEC", path, "Give exactly one of host or data");
            else if (host is { Length: > 0 } && type != "A")
                Error("INVALID_SPEC", $"{path}.host", "host applies to A records");
            else if (data is not null && DataProblem(type, data) is { } problem)
                Error("INVALID_SPEC", $"{path}.data", problem);
            if (!domains.Any(d => name == d || name.EndsWith("." + d)))
                Error("UNKNOWN_DOMAIN", $"{path}.name", $"'{name}' is not inside a domain of the enclave");
            if (host is { Length: > 0 })
                Find(host, $"{path}.host");
        }

        // ---- Certificates ----
        var certified = new Dictionary<string, int>();
        foreach (var (tls, t) in Objects(spec["tls"]).Select((tls, t) => (tls, t)))
        {
            var path = $"tls[{t}]";
            var host = (string?)tls["host"];
            var found = Find(host, $"{path}.host");
            if (found is not null && !certified.TryAdd(host!, t))
                Error("DUPLICATE_NAME", $"{path}.host", $"{host} already has a certificate (tls[{certified[host!]}]); put every name on one entry");
            if (!cas.Contains((string?)tls["ca"] ?? ""))
                Error("UNKNOWN_CA", $"{path}.ca", $"No CA '{(string?)tls["ca"]}' in the core");
            if (found is not null && images.GetValueOrDefault((string?)found["image"] ?? "") is { } image && (string?)image["type"] == "oci"
                && !Strings(image["features"]).Contains("tls-kestrel"))
                Error("UNSUPPORTED_FEATURE", $"{path}.host", $"Image {(string?)image["name"]} can't take a certificate");
            var names = Strings(tls["names"]);
            if (names.Count == 0)
                Error("INVALID_SPEC", $"{path}.names", "A certificate has at least one name");
            foreach (var name in names.Where(n => n.Length > 253 || !Fqdn().IsMatch(n)))
                Error("INVALID_SPEC", $"{path}.names", $"'{name}' is not a fully qualified name");
        }

        // ---- Role settings ----
        foreach (var role in hosts.SelectMany(h => Strings(h["roles"])).Distinct().Order())
            if (roles.TryGetValue(role, out var known) && known["variables"] is JsonObject variables)
                foreach (var (name, meta) in variables)
                    if (meta?["required"] is JsonValue required && required.TryGetValue(out bool needed) && needed && spec["role_vars"]?[role]?[name] is null)
                        Error("MISSING_ROLE_VAR", $"role_vars.{role}.{name}", $"Role '{role}' needs {name}: {(string?)meta["description"]}");

        return problems;
    }

    /// <summary>The hosts a segment has room for: GraySpace's /24 when it picks the range, a share of the site's /24 on a routed site.</summary>
    private static int Room(string? cidr, bool routed, int segments)
    {
        var bits = cidr?.Split('/') is [_, var length] && int.TryParse(length, out var n) && n is >= 8 and <= 30 ? n
            : routed ? 24 + (int)Math.Ceiling(Math.Log2(Math.Max(segments, 1))) : 24;
        return Math.Max(0, (1 << (32 - bits)) - 11);
    }

    /// <summary>The /24s in GraySpace's address pool for segments, when it says what the pool is.</summary>
    private static int? Pool(string? cidr) =>
        cidr?.Split('/') is [_, var length] && int.TryParse(length, out var bits) ? bits > 24 ? 0 : 1 << (24 - bits) : null;

    private static string? DataProblem(string type, string data)
    {
        if (data.Contains('\n') || data.Contains('\r') || data.Length > 1024)
            return "Record data must be a single line";
        return type switch
        {
            "A" when !System.Net.IPAddress.TryParse(data, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || data.Split('.').Length != 4
                => $"'{data}' is not an IPv4 address",
            "CNAME" when !Host().IsMatch(data) => $"'{data}' is not a host name",
            "MX" when !Mx().IsMatch(data) => $"'{data}' is not 'preference host', e.g. '10 mail.example.com.'",
            "TXT" when data.Trim('"').Contains('"') || data.Contains(';') => "TXT data can't contain quotes or semicolons",
            _ => null
        };
    }

    // GraySpace's patterns (models/slices.py), as it writes them.
    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]*[a-z0-9])?$")]
    public static partial Regex Label();

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$")]
    private static partial Regex Slug();

    [GeneratedRegex(@"^[a-z][a-z0-9]{0,7}$")]
    private static partial Regex Prefix();

    [GeneratedRegex(@"^([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$")]
    public static partial Regex Domain();

    [GeneratedRegex(@"^(\*\.)?([a-z0-9_]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$")]
    public static partial Regex Fqdn();

    [GeneratedRegex(@"^([a-z0-9_]([a-z0-9-]{0,61}[a-z0-9])?\.)*[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.?$")]
    private static partial Regex Host();

    [GeneratedRegex(@"^\d{1,5} ([a-z0-9_]([a-z0-9-]{0,61}[a-z0-9])?\.)*[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.?$")]
    private static partial Regex Mx();
}
