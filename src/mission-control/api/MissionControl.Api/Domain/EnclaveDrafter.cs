// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MissionControl.Api.Domain;

/// <summary>
/// What drafted GHOSTS clients are told (<c>Enclave:Ghosts</c>): the GHOSTS API they report to, and where to fetch the
/// client from. A site whose GHOSTS hosts are all on GraySpace's image with the client built in sets the second to
/// nothing, and it is then left out of the enclave.
/// </summary>
public sealed class EnclaveDraftOptions
{
    public const string Section = "Enclave";
    public GhostsOptions Ghosts { get; set; } = new();

    public sealed class GhostsOptions
    {
        public string ApiUrl { get; set; } = "http://ghosts-api.range.local:5000/api";
        public string ClientUrl { get; set; } = "http://ghosts-api.range.local/client/ghosts-client-universal.tar.gz";
    }
}

/// <summary>
/// Drafts a GraySpace enclave spec from a scenario's stage 3 answers and what GraySpace offers.
/// <list type="bullet">
/// <item><b>Sites:</b> one NAT site per segment, except a DMZ (a segment named or described as one), which joins the
/// site of the segment it shares a word with (vendor-dmz, "remote access into the plant", joins ot-control, "the
/// treatment plant's control network"), else the site before it. A site is named for the first friendly organization's
/// initials and its segment (kbwa-corp), or the shared word when a DMZ joined it (kbwa-plant).</item>
/// <item><b>Attachments:</b> the first site attaches at the attachment point nearest the scenario's place (a city, or a
/// region such as the Pacific Northwest); each other site at the nearest point of an ISP not used yet. Internet hosts
/// attach at the point nearest the place. Each is written as the point's ISP and location.</item>
/// <item><b>Hosts:</b> each parsed host (<see cref="WorldParser.Hosts"/>) on its segment: a VM image for a VM, an
/// LXC image otherwise, and GraySpace's desktop image (an LXC image with the <c>desktop</c> feature) for a user's
/// workstation, desktop or laptop when it takes the same roles; roles from what it does and the services it runs; public when it serves a website, mail or
/// remote access at an address. A service whose host is on no segment becomes an internet host (a news site on the
/// Pandora image). Every host is labelled with the World item it builds (<c>chronicle.of</c>) and the Chronicle
/// (<c>chronicle.id</c>); GHOSTS hosts get a <c>ghosts.pool</c>: the id of the scenario's one group of simulated users, when it has exactly one.</item>
/// <item><b>DNS and TLS:</b> each service address' domain, hosted round robin on GraySpace's DNS hosting servers;
/// an A record per named address and MX for mail; a certificate for each public website and remote access.</item>
/// </list>
/// </summary>
public static partial class EnclaveDrafter
{
    private static readonly Dictionary<string, string[]> Regions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pacific northwest"] = ["Portland", "Seattle", "Vancouver"],
        ["west coast"] = ["San Francisco", "Los Angeles", "Portland"],
        ["california"] = ["San Francisco", "Los Angeles"],
        ["new england"] = ["New York", "Boston"],
        ["northeast"] = ["New York", "Ashburn"],
        ["midwest"] = ["Chicago", "Kansas City"],
        ["gulf coast"] = ["Houston"],
        ["texas"] = ["Houston", "Dallas"],
        ["mid-atlantic"] = ["Ashburn", "New York"],
        ["east coast"] = ["New York", "Ashburn"],
        ["europe"] = ["Frankfurt", "London", "Paris"],
        ["east asia"] = ["Tokyo", "Seoul", "Hong Kong"]
    };

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "into", "from", "with", "network", "networks", "segment", "access", "remote", "corporate", "its", "for", "that", "this", "their", "where"
    };

    /// <summary>The network of a scenario with no Network Segments or Hosts answered: one office LAN.</summary>
    public static readonly string[] DefaultSegments = ["lan: the organization's office network"];

    /// <summary>Its hosts, written as stage 3's Hosts answer is: a domain controller, a file server and two staff workstations.</summary>
    public static readonly string[] DefaultHosts =
    [
        "lan: dc01, domain controller and DNS, Ubuntu, 1",
        "lan: files01, file share, Ubuntu, 1",
        "lan: staff workstations with GHOSTS clients, Ubuntu, 2"
    ];

    /// <summary>
    /// Makes every name in the spec one GraySpace takes: a site's, a segment's and a host's are lowercase letters,
    /// digits and hyphens ("IT Network" becomes <c>it-network</c>), at most 24 characters (40 for a host), and no two
    /// alike. What names them elsewhere follows: a host's segment, and the DNS records and certificates that name a
    /// host. Returns what it renamed, in words.
    /// </summary>
    public static List<string> Names(JsonObject spec)
    {
        var renamed = new List<string>();
        Dictionary<string, string> Fix(IEnumerable<JsonObject> named, int limit, string what, string? fallback = null)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var taken = new HashSet<string>();
            foreach (var item in named)
            {
                var name = (string?)item["name"] ?? "";
                // A name that only says there is none isn't one: an enclave drafted from such an answer loses it here.
                var stem = fallback is not null && NamedNone().Match(WorldParser.SlugOf(name, 60)) is { Success: true } none
                    ? WorldParser.SlugOf(name, 60)[..none.Index] is { Length: > 0 } before ? $"{before}-{fallback}" : fallback
                    : name.Length == 0 ? what : name;
                var label = WorldParser.SlugOf(stem, limit);
                for (var n = 2; !taken.Add(label); n++)
                {
                    var suffix = $"-{n}";
                    label = WorldParser.SlugOf(stem, limit - suffix.Length) + suffix;
                }
                if (label != name)
                {
                    item["name"] = label;
                    renamed.Add($"{what} \"{name}\" is {label} on GraySpace.");
                }
                map.TryAdd(name, label);
            }
            return map;
        }

        var sites = (spec["sites"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        Fix(sites, 24, "site", "main");
        var segments = Fix(sites.SelectMany(site => (site["segments"] as JsonArray ?? []).OfType<JsonObject>()), 24, "segment", "lan");
        var hosts = (spec["hosts"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var hostNames = Fix(hosts, 40, "host");
        foreach (var host in hosts)
            if ((string?)host["segment"] is { } on && segments.TryGetValue(on, out var segment))
                host["segment"] = segment;
        foreach (var named in (spec["dns"]?["records"] as JsonArray ?? []).Concat(spec["tls"] as JsonArray ?? []).OfType<JsonObject>())
            if ((string?)named["host"] is { } of && hostNames.TryGetValue(of, out var hostName))
                named["host"] = hostName;
        return renamed;
    }

    /// <summary>
    /// Makes a spec one GraySpace can build, wherever that takes no decision of the author's, by what GraySpace's
    /// capabilities offer. Names become ones GraySpace takes (<see cref="Names"/>). A host with no image, or one
    /// GraySpace doesn't have, gets its plain server image; a host whose roles can't run on its image moves to one
    /// they can (a domain controller on a container moves to a VM: the same kind and OS family where that works, and
    /// a desktop image only for a host already on one); roles GraySpace doesn't have, or that no image runs together,
    /// are dropped. A host on no segment, or one that isn't there, joins the first. More of a host than GraySpace
    /// makes, or than its segment holds, is cut to what fits. Domains under a TLD the core doesn't serve go, with
    /// their records; records and certificates naming a host that isn't there go; a certificate's CA and a domain's
    /// hosting server become ones the core has. A role's required settings are filled in where Mission Control knows
    /// them. What is left for the author is what <see cref="EnclaveChecker"/> then finds. Returns what it changed, in
    /// words.
    /// </summary>
    public static List<string> Repair(JsonObject spec, JsonObject capabilities, EnclaveDraftOptions? options = null, JsonArray? attachmentPoints = null)
    {
        static List<JsonObject> Objects(JsonNode? node) => (node as JsonArray ?? []).OfType<JsonObject>().ToList();
        var images = Objects(capabilities["images"]).Where(i => (string?)i["name"] is not null).ToList();
        var roles = Objects(capabilities["roles"]).Where(r => (string?)r["name"] is not null).ToDictionary(r => (string)r["name"]!, r => r);
        static bool Among(JsonNode? allowed, string? value) => allowed is not JsonArray { Count: > 0 } list || list.Any(a => (string?)a == value);
        static bool IsDesktop(JsonObject i) => (i["features"] as JsonArray ?? []).Any(f => (string?)f == "desktop");
        bool Runs(string role, JsonObject image) => (string?)image["type"] != "oci" && (!roles.TryGetValue(role, out var r)
            || (Among(r["os_families"], (string?)image["os_family"]) && Among(r["image_types"], (string?)image["type"])));
        static void Drop(JsonObject host, Func<string, bool> which) =>
            host["roles"] = new JsonArray((host["roles"] as JsonArray ?? []).Select(r => (string?)r).OfType<string>().Where(r => !which(r)).Select(r => (JsonNode)r).ToArray());

        var moved = Names(spec);
        // The lists a spec is made of are lists, whatever was saved in their place.
        foreach (var list in new[] { "sites", "hosts", "tls" })
            if (spec[list] is not JsonArray)
                spec[list] = new JsonArray((spec[list] as JsonArray ?? []).ToArray());
        if (spec["dns"] is not JsonObject)
            spec["dns"] = new JsonObject { ["domains"] = new JsonArray(), ["records"] = new JsonArray() };
        if (spec["role_vars"] is not JsonObject)
            spec["role_vars"] = new JsonObject();
        foreach (var junk in (spec["sites"] as JsonArray)!.Concat((spec["hosts"] as JsonArray)!).Where(n => n is not JsonObject).ToList())
        {
            (spec["sites"] as JsonArray)!.Remove(junk);
            (spec["hosts"] as JsonArray)!.Remove(junk);
        }
        var sites = Objects(spec["sites"]);

        // ---- Where a site or an internet host joins the core: somewhere the core has, when GraySpace says where that is ----
        if (attachmentPoints is not null && Objects(attachmentPoints) is { Count: > 0 } points)
        {
            bool There(JsonNode? attach) => attach is JsonObject at && (at["isp"] ?? at["location"] ?? at["router"]) is not null
                && points.Any(p => ((string?)at["router"] is not { } router || (string?)p["router"] == router)
                    && ((string?)at["isp"] is not { } isp || (string?)p["isp"] == isp) && ((string?)at["location"] is not { } location || (string?)p["location"] == location));
            // The routers with the most addresses left, one after another.
            var roomy = points.OrderByDescending(p => p["free_static_addresses"] is JsonValue f && f.TryGetValue(out int n) ? n : 0).ThenBy(p => (string?)p["router"]).ToList();
            var next = 0;
            JsonObject Somewhere() => Attach(roomy[next++ % roomy.Count]);
            foreach (var site in sites)
            {
                // A site behind one address joins at one place.
                if (site["attach"] is JsonArray several && !(site["routed"] is JsonValue v && v.TryGetValue(out bool routed) && routed))
                    site["attach"] = several.FirstOrDefault(There)?.DeepClone();
                if (site["attach"] is JsonArray { Count: > 0 } list ? list.All(There) : There(site["attach"]))
                    continue;
                site["attach"] = Somewhere();
                moved.Add($"Site {(string?)site["name"]} joins the core at {(string?)site["attach"]!["isp"]} in {(string?)site["attach"]!["location"]}: where it was to join isn't in this core.");
            }
            foreach (var host in Objects(spec["hosts"]).Where(h => h["internet"] is not null && (string?)h["segment"] is null or "" && !There(h["internet"])))
            {
                host["internet"] = Somewhere();
                moved.Add($"{(string?)host["name"]} joins the core at {(string?)host["internet"]!["isp"]} in {(string?)host["internet"]!["location"]}: where it was to join isn't in this core.");
            }
        }

        foreach (var site in sites.Where(site => site["segments"] is not JsonArray { Count: > 0 }))
        {
            var taken = sites.SelectMany(x => Objects(x["segments"])).Select(x => (string?)x["name"] ?? "").ToHashSet();
            site["segments"] = new JsonArray(new JsonObject { ["name"] = Unique("lan", taken) });
            moved.Add($"Site {(string?)site["name"]} had no segment: it has one now.");
        }
        // GraySpace gives each segment a /24 of its pool: the segments past what the pool holds go, last first, and
        // their hosts join the first segment below.
        if (((string?)capabilities["enclave_pool"] ?? (string?)capabilities["slice_pool"])?.Split('/') is [_, var length] && int.TryParse(length, out var bits) && bits <= 24)
        {
            var open = sites.Where(site => !(site["routed"] is JsonValue v && v.TryGetValue(out bool r) && r))
                .SelectMany(site => Objects(site["segments"]).Where(x => x["cidr"] is null).Select(x => (Site: site, Segment: x))).ToList();
            // Some of the pool is the core's own: a tenth is left for it.
            var holds = Math.Max(1, (1 << (24 - bits)) * 9 / 10);
            foreach (var (site, segment) in open.Skip(holds))
            {
                (site["segments"] as JsonArray)!.Remove(segment);
                if (site["segments"] is JsonArray { Count: 0 })
                    (spec["sites"] as JsonArray)!.Remove(site);
            }
            if (open.Count > holds)
            {
                moved.Add($"{open.Count - holds} segments were left out: GraySpace has addresses for {holds}.");
                sites = Objects(spec["sites"]);
            }
        }
        var segments = sites.SelectMany(site => Objects(site["segments"]).Select(x => (Name: (string?)x["name"] ?? "", Sized: x["cidr"] is not null || site["routed"] is JsonValue v && v.TryGetValue(out bool r) && r))).ToList();
        var hosts = Objects(spec["hosts"]);

        // ---- Each host: an image GraySpace has, roles that run on it, one place to be, no more of it than GraySpace makes ----
        var server = images.FirstOrDefault(i => (string?)i["type"] == "lxc" && (string?)i["os_family"] == "ubuntu" && !IsDesktop(i))
            ?? images.FirstOrDefault(i => (string?)i["type"] == "lxc" && !IsDesktop(i) && (string?)i["name"] != EnclaveChecker.EdgeImage)
            ?? images.FirstOrDefault(i => (string?)i["type"] != "oci");
        foreach (var host in hosts)
        {
            var name = (string?)host["name"];
            if (images.FirstOrDefault(i => (string?)i["name"] == (string?)host["image"]) is not { } current)
            {
                if (server is null)
                    continue;
                moved.Add((string?)host["image"] is { } gone ? $"{name} is on {(string?)server["name"]}: GraySpace has no image {gone}." : $"{name} is on {(string?)server["name"]}: it had no image.");
                host["image"] = (string?)server["name"];
                current = server;
            }
            var hostRoles = (host["roles"] as JsonArray ?? []).Select(r => (string?)r).OfType<string>().ToList();
            if (roles.Count > 0 && hostRoles.Where(r => !roles.ContainsKey(r)).ToList() is { Count: > 0 } unknown)
            {
                Drop(host, unknown.Contains);
                hostRoles = hostRoles.Except(unknown).ToList();
                moved.Add($"{name} lost {string.Join(" and ", unknown)}: GraySpace has no such role.");
            }
            var failing = hostRoles.Where(r => !Runs(r, current)).ToList();
            if (failing.Count > 0)
            {
                var better = (string?)current["type"] == "oci" ? null
                    : images.Where(i => hostRoles.All(r => Runs(r, i)))
                        .OrderByDescending(i => ((string?)i["type"] == (string?)current["type"] ? 2 : 0) + ((string?)i["os_family"] == (string?)current["os_family"] ? 2 : 0)
                            + ((string?)i["os_family"] == "ubuntu" ? 1 : 0) - (IsDesktop(i) && !IsDesktop(current) ? 3 : 0))
                        .FirstOrDefault();
                if (better is null)
                {
                    Drop(host, failing.Contains);
                    moved.Add($"{name} lost {string.Join(" and ", failing)}: {((string?)current["type"] == "oci" ? $"{(string?)current["name"]} is a container image, set up only by its environment" : "no image runs all its roles together")}.");
                }
                else
                {
                    host["image"] = (string)better["name"]!;
                    moved.Add($"{name} moved from {(string?)current["name"]} to {(string?)better["name"]}: {string.Join(" and ", failing)} can't run on {(string?)current["name"]}.");
                }
            }

            var internet = host["internet"] is JsonObject;
            if (internet && (string?)host["segment"] is { Length: > 0 })
                host.Remove("internet");
            else if (internet)
                host.Remove("segment");
            if (host["internet"] is JsonObject && host["publish"] is not null)
                host.Remove("publish");
            if (host["internet"] is not JsonObject && segments.Count > 0 && segments.All(x => x.Name != (string?)host["segment"]))
            {
                moved.Add((string?)host["segment"] is { Length: > 0 } missing ? $"{name} is on {segments[0].Name}: there is no segment {missing}." : $"{name} is on {segments[0].Name}: it was on no segment.");
                host["segment"] = segments[0].Name;
            }
            if (EnclaveChecker.Count(host) is { } count && count is < 1 or > EnclaveChecker.MostOfOne)
            {
                if (count < 1)
                    host.Remove("count");
                else
                {
                    host["count"] = EnclaveChecker.MostOfOne;
                    moved.Add($"{name} is {EnclaveChecker.MostOfOne} hosts, not {count}: that is the most GraySpace makes of one.");
                }
            }
        }

        // ---- A segment holds so many hosts: the ones that are several give way ----
        foreach (var segment in segments.Where(x => !x.Sized))
        {
            var on = hosts.Where(h => (string?)h["segment"] == segment.Name).ToList();
            var room = EnclaveChecker.SegmentHosts - on.Count(h => EnclaveChecker.Count(h) is null);
            if (on.Sum(h => EnclaveChecker.Count(h) ?? 0) <= room)
                continue;
            var several = on.Where(h => EnclaveChecker.Count(h) is not null).ToList();
            for (var i = 0; i < several.Count; i++)
            {
                // Each keeps at least one, and leaves one for each still to come.
                var was = EnclaveChecker.Count(several[i])!.Value;
                var now = Math.Max(1, Math.Min(was, room - (several.Count - i - 1)));
                room -= now;
                if (now == was)
                    continue;
                several[i]["count"] = now;
                moved.Add($"{(string?)several[i]["name"]} is {now} hosts, not {was}: segment {segment.Name} holds {EnclaveChecker.SegmentHosts}.");
            }
        }

        // ---- No two hostnames alike: a site's edge router and each copy of a host have one too ----
        var hostnames = sites.Select(site => $"{(string?)site["name"]}-edge").ToHashSet();
        var renamed = new Dictionary<string, string>();
        foreach (var host in hosts)
        {
            var name = (string?)host["name"] ?? "";
            for (var n = 2; EnclaveChecker.Expanded(host).Any(hostnames.Contains) && n < 100; n++)
                host["name"] = $"{WorldParser.SlugOf(name, 37)}-{n}";
            hostnames.UnionWith(EnclaveChecker.Expanded(host));
            if ((string?)host["name"] != name)
            {
                renamed[name] = (string)host["name"]!;
                moved.Add($"host \"{name}\" is {(string?)host["name"]} on GraySpace: another machine has its name.");
            }
        }

        // ---- DNS and certificates: only what the core serves, naming only hosts that are there ----
        var one = hosts.SelectMany(h => EnclaveChecker.Expanded(h)).ToHashSet();
        // A record or certificate names one machine: a host that is several is named by its first copy.
        string? Machine(string? named)
        {
            if (named is not null && renamed.TryGetValue(named, out var now))
                named = now;
            if (named is null || one.Contains(named))
                return named;
            return hosts.FirstOrDefault(h => (string?)h["name"] == named) is { } several ? EnclaveChecker.Expanded(several).FirstOrDefault() : null;
        }

        if (spec["dns"] is JsonObject dns)
        {
            var tlds = (capabilities["dns"]?["tlds"] as JsonArray ?? []).Select(t => (string?)t).OfType<string>().ToHashSet();
            var hosting = Objects(capabilities["dns"]?["hosting"]).Select(h => (string?)h["hostname"]).OfType<string>().ToList();
            var domains = new List<string>();
            foreach (var domain in Objects(dns["domains"]))
            {
                var name = ((string?)domain["domain"] ?? "").Trim().Trim('.').ToLowerInvariant();
                var why = !EnclaveChecker.Domain().IsMatch(name) ? "it is not a domain name"
                    : domains.Contains(name) ? "it was listed twice"
                    : !tlds.Contains(name[(name.LastIndexOf('.') + 1)..]) ? $"the core has no .{name[(name.LastIndexOf('.') + 1)..]}"
                    : hosting.Count == 0 ? "the core has no DNS server to host it" : null;
                if (why is not null)
                {
                    (dns["domains"] as JsonArray)!.Remove(domain);
                    moved.Add($"Domain {(string?)domain["domain"]} was left out: {why}.");
                    continue;
                }
                domain["domain"] = name;
                domains.Add(name);
                if (!hosting.Contains((string?)domain["hosting_server"] ?? ""))
                {
                    moved.Add($"Domain {name} is hosted on {hosting[0]}: the core has no {(string?)domain["hosting_server"] ?? "server named for it"}.");
                    domain["hosting_server"] = hosting[0];
                }
            }
            foreach (var record in Objects(dns["records"]))
            {
                var name = (string?)record["name"] ?? "";
                var names = (string?)record["host"];
                var why = !domains.Any(d => name == d || name.EndsWith("." + d)) ? "it is in no domain of the enclave"
                    : names is { Length: > 0 } && Machine(names) is null ? $"there is no host {names}" : null;
                if (why is not null)
                {
                    (dns["records"] as JsonArray)!.Remove(record);
                    moved.Add($"The DNS record {name} was left out: {why}.");
                }
                else if (names is { Length: > 0 } && Machine(names) != names)
                {
                    record["host"] = Machine(names);
                    moved.Add($"The DNS record {name} points at {Machine(names)}: {names} is several hosts.");
                }
            }
        }
        if (spec["dns"]?["records"] is JsonArray every && Distinct(every))
            moved.Add("DNS records that said the same thing twice are there once.");
        // A mailbox a mail server can't make would fail the build: only the ones it can are kept.
        if (spec["role_vars"]?["mail"]?["users"] is JsonArray mailboxes)
        {
            var kept = new HashSet<string>();
            foreach (var user in mailboxes.ToList())
            {
                var name = user is JsonObject u && u["name"] is JsonValue v && v.TryGetValue(out string? given) ? given : null;
                if (name is not null && MailboxName().IsMatch(name) && !SystemAccounts.Contains(name) && kept.Add(name))
                    continue;
                mailboxes.Remove(user);
                moved.Add($"The mailbox {(name is { Length: > 0 } ? name : "with no name")} was left out: {(name is not null && kept.Contains(name) ? "it was there twice" : "a mail server can't make it")}.");
            }
        }
        if (spec["tls"] is JsonArray tls)
        {
            var cas = Objects(capabilities["cas"]).Select(c => (string?)c["hostname"]).OfType<string>().ToList();
            var certified = new Dictionary<string, JsonObject>();
            foreach (var certificate in Objects(tls))
            {
                var names = (string?)certificate["host"];
                var machine = Machine(names);
                var image = machine is null ? null : images.FirstOrDefault(i => (string?)i["name"] == (string?)hosts.First(h => EnclaveChecker.Expanded(h).Contains(machine))["image"]);
                var why = machine is null ? $"there is no host {names}"
                    : cas.Count == 0 ? "the core has no certificate authority"
                    : (string?)image?["type"] == "oci" && (image!["features"] as JsonArray ?? []).All(f => (string?)f != "tls-kestrel") ? $"{(string?)image["name"]} can't take a certificate"
                    : certificate["names"] is not JsonArray { Count: > 0 } ? "it names nothing" : null;
                if (why is not null)
                {
                    tls.Remove(certificate);
                    moved.Add($"The certificate for {names} was left out: {why}.");
                    continue;
                }
                certificate["host"] = machine;
                if (!cas.Contains((string?)certificate["ca"] ?? ""))
                {
                    moved.Add($"The certificate for {machine} comes from {cas[0]}: the core has no {(string?)certificate["ca"] ?? "CA named for it"}.");
                    certificate["ca"] = cas[0];
                }
                // One certificate a host: a second one's names join the first.
                if (certified.TryAdd(machine!, certificate))
                    continue;
                var first = (certified[machine!]["names"] as JsonArray)!;
                foreach (var extra in (certificate["names"] as JsonArray)!.Select(n => (string?)n).Where(n => first.All(f => (string?)f != n)).ToList())
                    first.Add(extra);
                tls.Remove(certificate);
                moved.Add($"{machine} has one certificate with every name on it, not two.");
            }
        }

        // ---- A role's required settings ----
        var slug = (string?)spec["slug"] ?? "scenario";
        var ghosts = (options ?? new EnclaveDraftOptions()).Ghosts;
        var known = new Dictionary<string, JsonNode?>
        {
            ["ad-dc.realm"] = $"{slug}.internal",
            ["ad-dc.domain"] = (WorldParser.SlugOf(slug, 15).Replace("-", "") is { Length: > 0 } nb ? nb : "CORP").ToUpperInvariant(),
            ["ad-dc.admin_password"] = Secret(slug),
            ["ghosts-client.client_url"] = string.IsNullOrWhiteSpace(ghosts.ClientUrl) ? null : ghosts.ClientUrl,
            ["ghosts-client.api_url"] = ghosts.ApiUrl
        };
        foreach (var role in hosts.SelectMany(h => (h["roles"] as JsonArray ?? []).Select(r => (string?)r)).OfType<string>().Distinct().Order().ToList())
        {
            if (!roles.TryGetValue(role, out var offered) || offered["variables"] is not JsonObject variables)
                continue;
            foreach (var (name, meta) in variables)
            {
                if (meta?["required"] is not JsonValue required || !required.TryGetValue(out bool needed) || !needed || spec["role_vars"]?[role]?[name] is not null)
                    continue;
                var value = meta["default"]?.DeepClone() ?? known.GetValueOrDefault($"{role}.{name}")?.DeepClone();
                if (value is null)
                    continue;
                if (spec["role_vars"] is not JsonObject all)
                    spec["role_vars"] = all = new JsonObject();
                if (all[role] is not JsonObject settings)
                    all[role] = settings = new JsonObject();
                settings[name] = value;
                moved.Add($"{role} has a {name} now: it can't run without one.");
            }
        }
        return moved;
    }

    /// <summary>
    /// Changes a spec by what GraySpace's own check found, where the finding says what would work or leaves one thing
    /// to do: what only a deployment knows, so <see cref="Repair"/> couldn't. A site or internet host where the
    /// router has no address left goes to the router GraySpace suggests, or its hosts stop being published; a domain
    /// or record the deployment already has is left out; a segment with no range left goes; a host with more copies
    /// than fit has fewer. Returns what it changed, in words: nothing when no finding is one it can act on.
    /// </summary>
    public static List<string> Heed(JsonObject spec, JsonArray findings)
    {
        var changed = new List<string>();
        var remove = new List<(JsonArray From, JsonNode What)>();
        var fewer = new Dictionary<JsonObject, int>();
        foreach (var finding in findings.OfType<JsonObject>().Where(f => (string?)f["severity"] == "error"))
        {
            var code = (string?)finding["code"];
            var path = (string?)finding["path"] ?? "";
            var at = Regex.Match(path, @"^(sites|hosts|dns\.domains|dns\.records)\[(\d+)\](?:\.segments\[(\d+)\])?");
            if (!at.Success)
                continue;
            var list = at.Groups[1].Value switch { "sites" => spec["sites"], "hosts" => spec["hosts"], "dns.domains" => spec["dns"]?["domains"], _ => spec["dns"]?["records"] } as JsonArray;
            if (list is null || int.Parse(at.Groups[2].Value) is var index && index >= list.Count || list[index] is not JsonObject item)
                continue;
            var name = (string?)item["name"] ?? (string?)item["domain"];
            switch (code, at.Groups[1].Value)
            {
                case ("NO_STATIC_ADDRESSES" or "NO_CUSTOMER_NET" or "UNKNOWN_ROUTER", "sites" or "hosts"):
                    var key = at.Groups[1].Value == "sites" ? "attach" : "internet";
                    var published = at.Groups[1].Value == "sites"
                        ? (spec["hosts"] as JsonArray ?? []).OfType<JsonObject>().Where(h => h["publish"] is not null
                            && (item["segments"] as JsonArray ?? []).Any(x => (string?)x?["name"] == (string?)h["segment"])).ToList()
                        : [];
                    if ((string?)(finding["suggestion"] as JsonObject)?["router"] is { } router)
                    {
                        item[key] = new JsonObject { ["router"] = router };
                        changed.Add($"{name} joins the core at {router}: {(string?)finding["message"]}.");
                    }
                    else if (published.Count > 0)
                    {
                        // No router has room for the site and every host it publishes: the site's one address serves.
                        foreach (var host in published)
                            host.Remove("publish");
                        changed.Add($"{string.Join(", ", published.Select(h => (string?)h["name"]))} {(published.Count == 1 ? "has" : "have")} no public address of {(published.Count == 1 ? "its" : "their")} own: {(string?)finding["message"]}.");
                    }
                    else if (item[key] is JsonObject { Count: > 0 } where && (where.ContainsKey("router") || where.ContainsKey("location")) && where.ContainsKey("isp") && code != "UNKNOWN_ROUTER")
                    {
                        // Anywhere its ISP has room.
                        item[key] = new JsonObject { ["isp"] = (string?)where["isp"] };
                        changed.Add($"{name} joins the core wherever {(string?)where["isp"]} has room: {(string?)finding["message"]}.");
                    }
                    break;
                case ("DNS_NAME_TAKEN", "dns.domains" or "dns.records"):
                    remove.Add((list, item));
                    changed.Add($"{name} was left out: {(string?)finding["message"]}.");
                    break;
                case ("CIDR_OVERLAP", "sites") when at.Groups[3].Success && item["segments"] is JsonArray segments
                    && int.Parse(at.Groups[3].Value) is var j && j < segments.Count && segments[j] is JsonObject segment && segment["cidr"] is null:
                    remove.Add((segments, segment));
                    changed.Add($"Segment {(string?)segment["name"]} was left out: {(string?)finding["message"]}.");
                    break;
                case ("SEGMENT_FULL", "hosts") when EnclaveChecker.Count(item) is > 1:
                    fewer[item] = fewer.GetValueOrDefault(item) + 1;
                    break;
            }
        }
        foreach (var (from, what) in remove)
            from.Remove(what);
        foreach (var site in (spec["sites"] as JsonArray ?? []).OfType<JsonObject>().Where(site => site["segments"] is JsonArray { Count: 0 }).ToList())
            (spec["sites"] as JsonArray)!.Remove(site);
        foreach (var (host, by) in fewer)
        {
            var was = EnclaveChecker.Count(host)!.Value;
            host["count"] = Math.Max(1, was - by);
            changed.Add($"{(string?)host["name"]} is {Math.Max(1, was - by)} hosts, not {was}: its segment has no room for more.");
        }
        return changed;
    }

    /// <summary>
    /// Makes a spec something to deploy, however little it or its scenario says: drafted from the scenario when it has
    /// neither sites nor hosts, repaired (<see cref="Repair"/>), and, where it still has no site or no host, given the
    /// small office's. Returns what it changed, in words.
    /// </summary>
    public static List<string> Complete(ref JsonObject spec, JsonObject doc, JsonObject capabilities, JsonArray attachmentPoints, EnclaveDraftOptions options)
    {
        static bool Any(JsonNode? list) => list is JsonArray a && a.OfType<JsonObject>().Any();
        if (!Any(spec["sites"]) && !Any(spec["hosts"]))
            spec = Draft(doc, spec, capabilities, attachmentPoints, options);
        var changed = Repair(spec, capabilities, options, attachmentPoints);
        if (Any(spec["sites"]) && Any(spec["hosts"]))
            return changed;

        // Half an enclave: the other half is the small office's.
        var office = Draft(new JsonObject { ["name"] = Text(doc["name"]), ["slug"] = Text(doc["slug"]), ["scenario"] = doc["scenario"]?.DeepClone() }, spec, capabilities, attachmentPoints, options);
        if (!Any(spec["sites"]))
        {
            spec["sites"] = office["sites"]!.DeepClone();
            changed.Add("The enclave had no site: it has an office network now.");
        }
        if (!Any(spec["hosts"]))
        {
            var first = (string?)spec["sites"]![0]!["segments"]?[0]?["name"];
            spec["hosts"] = new JsonArray(office["hosts"]!.AsArray().Select(h => h!.DeepClone()).Select(h => { h["segment"] = first; return h; }).ToArray());
            if (spec["role_vars"] is not JsonObject settings)
                spec["role_vars"] = settings = new JsonObject();
            foreach (var (role, values) in office["role_vars"]!.AsObject())
                settings[role] ??= values?.DeepClone();
            changed.Add("The enclave had no hosts: it has a domain controller, a file server and two workstations now.");
        }
        changed.AddRange(Repair(spec, capabilities, options, attachmentPoints));
        return changed;
    }

    /// <param name="doc">The scenario's pull document.</param>
    /// <param name="current">The enclave as it is: its slug, prefix and description are kept.</param>
    /// <param name="capabilities">GraySpace's <c>GET /capabilities</c>.</param>
    /// <param name="attachmentPoints">GraySpace's <c>GET /attachment-points</c>.</param>
    public static JsonObject Draft(JsonObject doc, JsonObject current, JsonObject capabilities, JsonArray attachmentPoints, EnclaveDraftOptions options)
    {
        var net = doc["network"] as JsonObject ?? [];
        // An answer that says there is nothing ("None: no network segments") is no segment or host.
        var segmentLines = Lines(net["segments"]).Where(l => !SaysNone(l)).ToList();
        var hostLines = Lines(net["hosts"]).Where(l => !SaysNone(l)).ToList();
        // A scenario that says nothing about its network yet still gets one worth deploying: a small office.
        if (segmentLines.Count == 0 && hostLines.Count == 0)
            (segmentLines, hostLines) = (DefaultSegments.ToList(), DefaultHosts.ToList());
        // Segments and no hosts: the same small office, on the first of them.
        else if (hostLines.Count == 0 && Split(segmentLines[0]).Name is { Length: > 0 } first)
            hostLines = DefaultHosts.Select(l => $"{first}:{l[(l.IndexOf(':') + 1)..]}").ToList();
        // A line that names nothing ("🙂", ": , ,") is no host.
        var parsedHosts = WorldParser.Hosts(hostLines, segmentLines.Select(l => Split(l).Name).ToList()).Where(h => h.Name.Any(char.IsLetterOrDigit)).ToList();
        var services = WorldParser.Services(Lines(net["services"]).Where(l => !SaysNone(l)));
        var chronicleId = Text(doc["slug"]) ?? (string?)current["slug"] ?? "scenario";
        var org = FriendlyOrganization(doc);
        var orgTag = Initials(org);
        var onlyGroup = net["people"] is JsonObject people && People.Read(people).Groups is { Count: 1 } groups ? groups[0].Id : null;

        // ---- Sites ----
        var segments = segmentLines.Select(l => Split(l)).Where(s => s.Name.Length > 0).ToList();
        foreach (var h in parsedHosts.Where(h => h.Segment is not null && segments.All(s => !s.Name.Equals(h.Segment, StringComparison.OrdinalIgnoreCase))))
            segments.Add((h.Segment!, null));
        if (segments.Count == 0)
            segments.Add(("lan", null));
        var siteOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var siteSegments = new List<List<string>>();
        var siteWords = new List<string?>();
        for (var i = 0; i < segments.Count; i++)
        {
            var (name, about) = segments[i];
            if (IsDmz(name, about) && siteSegments.Count > 0)
            {
                var words = Words($"{name} {about}");
                var match = Enumerable.Range(0, i).Where(j => !IsDmz(segments[j].Name, segments[j].About))
                    .Select(j => (j, shared: Words($"{segments[j].Name} {segments[j].About}").Intersect(words).FirstOrDefault()))
                    .FirstOrDefault(x => x.shared is not null);
                var site = match.shared is not null ? siteOf[segments[match.j].Name] : siteSegments.Count - 1;
                siteSegments[site].Add(name);
                siteWords[site] ??= match.shared;
                siteOf[name] = site;
                continue;
            }
            siteOf[name] = siteSegments.Count;
            siteSegments.Add([name]);
            siteWords.Add(null);
        }

        var points = attachmentPoints.OfType<JsonObject>().ToList();
        var origin = Place(doc, points);
        var usedIsps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sites = new JsonArray();
        var siteNames = new List<string>();
        var takenSiteNames = new HashSet<string>();
        for (var s = 0; s < siteSegments.Count; s++)
        {
            var word = siteWords[s] ?? SiteWord(siteSegments[s][0]);
            var siteName = Unique(orgTag is null ? word : $"{orgTag}-{word}", takenSiteNames);
            siteNames.Add(siteName);
            sites.Add(new JsonObject
            {
                ["name"] = siteName,
                ["attach"] = new JsonObject(),
                ["routed"] = false,
                ["segments"] = new JsonArray(siteSegments[s].Select(n => (JsonNode)new JsonObject { ["name"] = n }).ToArray())
            });
        }
        // Where each site and internet host joins the core is settled once the hosts are known: a router has only so
        // many addresses, and a site takes one, and one more for each host it publishes.
        var room = points.ToDictionary(p => p, p => p["free_static_addresses"] is JsonValue f && f.TryGetValue(out int n) ? n : int.MaxValue);
        JsonObject? Take(int need, bool anotherIsp)
        {
            var point = Nearest(points, origin, p => room[p] >= need && (!anotherIsp || !usedIsps.Contains((string?)p["isp"] ?? "")));
            if (point is null)
                return null;
            room[point] -= need;
            usedIsps.Add((string?)point["isp"] ?? "");
            return point;
        }

        // ---- Hosts ----
        var images = (capabilities["images"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var roles = (capabilities["roles"] as JsonArray ?? []).OfType<JsonObject>().ToDictionary(r => (string)r["name"]!, r => r);
        bool Desktop(JsonObject i) => (i["features"] as JsonArray ?? []).Any(f => (string?)f == "desktop");
        // A server's image: Ubuntu's plain LXC image, never the desktop one, which is a workstation's.
        var lxc = images.FirstOrDefault(i => (string?)i["type"] == "lxc" && (string?)i["os_family"] == "ubuntu" && !Desktop(i))
            ?? images.FirstOrDefault(i => (string?)i["type"] == "lxc" && !Desktop(i))
            ?? images.FirstOrDefault(i => (string?)i["type"] == "lxc");
        var vm = images.FirstOrDefault(i => (string?)i["type"] == "vm" && (string?)i["os_family"] == "ubuntu") ?? images.FirstOrDefault(i => (string?)i["type"] == "vm") ?? lxc;
        var pandora = images.FirstOrDefault(i => ((string?)i["name"] ?? "").Contains("pandora", StringComparison.OrdinalIgnoreCase));
        var desktop = images.FirstOrDefault(i => (string?)i["type"] == "lxc" && (string?)i["os_family"] == "ubuntu" && Desktop(i))
            ?? images.FirstOrDefault(i => (string?)i["type"] == "lxc" && Desktop(i));
        var hosts = new JsonArray();
        var hostByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var usedRoles = new HashSet<string>();

        JsonArray RolesFor(string text, JsonObject? image)
        {
            var fits = Fits(text, image);
            usedRoles.UnionWith(fits);
            return new JsonArray(fits.Select(r => (JsonNode)r).ToArray());
        }

        List<string> Fits(string text, JsonObject? image)
        {
            var family = (string?)image?["os_family"];
            var type = (string?)image?["type"];
            var wanted = new List<string>();
            var t = text.ToLowerInvariant();
            if (t.Contains("domain controller") || t.Contains("active directory") || t.Contains("directory and dns")) wanted.AddRange(["ad-dc", "dns"]);
            if (Regex.IsMatch(t, @"\bdns\b")) wanted.Add("dns");
            if (t.Contains("file share") || t.Contains("file server")) wanted.Add("file");
            if (Regex.IsMatch(t, @"\bmail\b|email")) wanted.Add("mail");
            if (t.Contains("website") || t.Contains("web site") || t.Contains("web server") || t.Contains("hmi") || t.Contains("portal")) wanted.Add("web");
            if (t.Contains("ghosts")) wanted.Add("ghosts-client");
            return wanted.Distinct().Where(r => roles.TryGetValue(r, out var role)
                && (family is null || (role["os_families"] as JsonArray ?? []).Count == 0 || (role["os_families"] as JsonArray)!.Any(f => (string?)f == family))
                // A role may run only on some kinds of image: a domain controller on a VM, not a container.
                && (type is null || (role["image_types"] as JsonArray ?? []).Count == 0 || (role["image_types"] as JsonArray)!.Any(f => (string?)f == type))).ToList();
        }

        bool Public(IEnumerable<ParsedService> on) => on.Any(s => s.Address is not null && s.ServiceType is "Website" or "Email" or "Remote access" or "News website");

        foreach (var h in parsedHosts)
        {
            var on = services.Where(s => s.Host == h.Hostname).ToList();
            var image = h.Virtual || Regex.IsMatch(h.Role, @"\b(hmi|engineering workstation)\b", RegexOptions.IgnoreCase) ? vm : lxc;
            var roleText = $"{h.Role} {string.Join(' ', on.Select(s => $"{s.Name} {s.ServiceType}"))}";
            // A VM when that is what its roles run on, as a domain controller's does.
            if (image != vm && Fits(roleText, vm).Count > Fits(roleText, image).Count)
                image = vm;
            // A user's workstation gets GraySpace's desktop image, unless that would cost it a role the LXC image takes.
            if (image == lxc && desktop is not null && Workstation().IsMatch(h.Role)
                && Fits(roleText, desktop).Count >= Fits(roleText, lxc).Count)
                image = desktop;
            var hostRoles = RolesFor(roleText, image);
            var labels = new JsonObject { ["chronicle.of"] = h.Id, ["chronicle.id"] = chronicleId };
            // The one group the scenario has sits at every simulated user's machine; with several, nothing says which sits where.
            if (hostRoles.Any(r => (string?)r == "ghosts-client"))
                labels["ghosts.pool"] = onlyGroup ?? (orgTag is null ? h.Hostname.TrimEnd("0123456789".ToCharArray()) : $"{orgTag}-{h.Hostname.TrimEnd("0123456789".ToCharArray()).TrimEnd('-')}");
            var host = new JsonObject
            {
                ["name"] = h.Hostname,
                ["segment"] = h.Segment ?? segments[0].Name,
                ["image"] = (string?)image?["name"],
                ["roles"] = hostRoles,
                ["labels"] = labels
            };
            if (h.Count > 1)
                host["count"] = h.Count;
            if (Public(on))
                host["publish"] = true;
            hosts.Add(host);
            hostByName[h.Hostname] = h.Hostname;
        }
        foreach (var s in services.Where(s => s.Host is not null && !hostByName.ContainsKey(s.Host)))
        {
            var news = s.ServiceType == "News website" && pandora is not null;
            var image = news ? pandora : lxc;
            var host = new JsonObject
            {
                ["name"] = s.Host,
                ["internet"] = new JsonObject(),
                ["image"] = (string?)image?["name"],
                ["roles"] = news ? new JsonArray() : RolesFor($"{s.Name} {s.ServiceType}", image),
                ["labels"] = new JsonObject { ["chronicle.of"] = s.Id, ["chronicle.id"] = chronicleId }
            };
            if (news)
                host["env"] = new JsonObject { ["PANDORA_SITE_NAME"] = SiteTitle(s), ["PANDORA_THEME"] = "news" };
            hosts.Add(host);
            hostByName[s.Host!] = s.Host!;
        }

        for (var s = 0; s < siteSegments.Count; s++)
        {
            var publishes = hosts.OfType<JsonObject>().Where(h => h["publish"] is not null && siteSegments[s].Contains((string?)h["segment"] ?? "", StringComparer.OrdinalIgnoreCase))
                .Sum(h => EnclaveChecker.Expanded(h).Count);
            // A published host takes a public address of its site's router: where no router has that many, the hosts
            // that are the most copies stay behind the site's one address.
            var most = room.Count == 0 ? int.MaxValue : room.Values.Max();
            foreach (var crowd in hosts.OfType<JsonObject>().Where(h => h["publish"] is not null && siteSegments[s].Contains((string?)h["segment"] ?? "", StringComparer.OrdinalIgnoreCase))
                         .OrderByDescending(h => EnclaveChecker.Expanded(h).Count).ToList())
            {
                if (1 + publishes <= most)
                    break;
                crowd.Remove("publish");
                publishes -= EnclaveChecker.Expanded(crowd).Count;
            }
            sites[s]!["attach"] = Attach(Take(1 + publishes, true) ?? Take(1 + publishes, false) ?? Nearest(points, origin, _ => true));
        }
        foreach (var host in hosts.OfType<JsonObject>().Where(h => h["internet"] is not null))
            host["internet"] = Attach(Take(1, false) ?? Nearest(points, origin, _ => true));

        // ---- DNS and TLS ----
        var dnsCaps = capabilities["dns"] as JsonObject ?? [];
        var tlds = (dnsCaps["tlds"] as JsonArray ?? []).Select(t => (string?)t).ToHashSet();
        var hosting = (dnsCaps["hosting"] as JsonArray ?? []).OfType<JsonObject>().Select(h => (string)h["hostname"]!).ToList();
        var domains = new JsonArray();
        var domainNames = new List<string>();
        var records = new JsonArray();
        var tls = new JsonArray();
        var ca = (capabilities["cas"] as JsonArray ?? []).OfType<JsonObject>().Select(c => (string?)c["hostname"]).FirstOrDefault();
        foreach (var s in services.Where(s => s.Address is not null && s.Host is not null && hostByName.ContainsKey(s.Host)))
        {
            var domain = Registrable(s.Address!);
            if (domain is null || (tlds.Count > 0 && !tlds.Contains(domain[(domain.LastIndexOf('.') + 1)..])))
                continue;
            if (!domainNames.Contains(domain) && hosting.Count > 0)
            {
                domains.Add(new JsonObject { ["domain"] = domain, ["hosting_server"] = hosting[domainNames.Count % hosting.Count] });
                domainNames.Add(domain);
            }
            if (!domainNames.Contains(domain))
                continue;
            if (s.ServiceType == "Email")
            {
                records.Add(new JsonObject { ["name"] = $"mail.{domain}", ["type"] = "A", ["host"] = s.Host, ["ttl"] = 300 });
                records.Add(new JsonObject { ["name"] = domain, ["type"] = "MX", ["data"] = $"10 mail.{domain}.", ["ttl"] = 300 });
                continue;
            }
            if (s.Address != domain && s.ServiceType is "Website" or "News website" or "Remote access")
            {
                records.Add(new JsonObject { ["name"] = s.Address, ["type"] = "A", ["host"] = s.Host, ["ttl"] = 300 });
                if (ca is not null && (s.ServiceType is "Website" or "News website" or "Remote access"))
                    tls.Add(new JsonObject { ["host"] = s.Host, ["names"] = new JsonArray(s.Address), ["ca"] = ca });
            }
        }

        Distinct(records);

        // ---- Role settings ----
        var roleVars = new JsonObject();
        var identity = Text(net["identity"]) ?? "";
        var realm = DomainToken().Match(identity) is { Success: true } m ? m.Value.ToLowerInvariant()
            : domainNames.FirstOrDefault() is { } d ? $"corp.{d}" : $"{chronicleId}.internal";
        // A NetBIOS name: letters and digits, fifteen at most.
        var netbios = new string((NetBios().Match(identity) is { Success: true } nb ? nb.Groups[1].Value : realm.Split('.')[^2]).ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).Take(15).ToArray());
        if (netbios.Length == 0)
            netbios = "CORP";
        var secret = Secret(chronicleId);
        if (usedRoles.Contains("ad-dc"))
            roleVars["ad-dc"] = new JsonObject { ["realm"] = realm, ["domain"] = netbios, ["admin_password"] = secret };
        if (usedRoles.Contains("dns"))
            roleVars["dns"] = new JsonObject { ["zone"] = realm };
        if (usedRoles.Contains("file"))
        {
            var share = services.FirstOrDefault(s => s.ServiceType == "File share");
            var shareName = share is null ? "shared" : WorldParser.SlugOf(Regex.Replace(share.Name, @"^file share\s*", "", RegexOptions.IgnoreCase), 30);
            roleVars["file"] = new JsonObject { ["share_name"] = shareName == "x" ? "shared" : shareName, ["guest_ok"] = false };
        }
        if (usedRoles.Contains("mail"))
        {
            var mailDomain = services.Where(s => s.ServiceType == "Email" && s.Address is not null).Select(s => Registrable(s.Address!)).FirstOrDefault(x => x is not null) ?? domainNames.FirstOrDefault();
            var users = new JsonArray(NamedPeople(net).Select(Mailbox).OfType<string>().Distinct()
                .Select(u => (JsonNode)new JsonObject { ["name"] = u, ["password"] = secret }).ToArray());
            var mail = new JsonObject { ["users"] = users };
            if (mailDomain is not null)
                mail["domain"] = mailDomain;
            roleVars["mail"] = mail;
        }
        if (usedRoles.Contains("web") && org is not null)
            roleVars["web"] = new JsonObject { ["site_title"] = org };
        if (usedRoles.Contains("ghosts-client"))
        {
            var ghostsClient = new JsonObject { ["api_url"] = options.Ghosts.ApiUrl };
            if (!string.IsNullOrWhiteSpace(options.Ghosts.ClientUrl))
                ghostsClient["client_url"] = options.Ghosts.ClientUrl;
            roleVars["ghosts-client"] = ghostsClient;
        }

        var drafted = new JsonObject
        {
            ["apiVersion"] = (string?)current["apiVersion"] ?? "grayspace/v1",
            ["kind"] = "Enclave",
            ["slug"] = (string?)current["slug"],
            ["prefix"] = (string?)current["prefix"],
            ["description"] = $"{OneLine(Text(doc["name"]) ?? "", 120)}: drafted from the scenario's network answers",
            ["owner"] = (string?)current["owner"] ?? "mission-control",
            ["sites"] = sites,
            ["hosts"] = hosts,
            ["dns"] = new JsonObject { ["domains"] = domains, ["records"] = records },
            ["tls"] = tls,
            ["conditions"] = new JsonObject { ["links"] = new JsonObject() },
            ["role_vars"] = roleVars
        };
        // Answers are written for people ("IT Network"): the names GraySpace takes are made from them.
        Names(drafted);
        return drafted;
    }

    /// <summary>The domain a name is registered under: its last two labels (www.kbwa.org → kbwa.org).</summary>
    public static string? Registrable(string address)
    {
        var labels = address.Trim('.').ToLowerInvariant().Split('.');
        return labels.Length < 2 ? null : $"{labels[^2]}.{labels[^1]}";
    }

    private static bool IsDmz(string name, string? about) => Regex.IsMatch($"{name} {about}", @"\bdmz\b", RegexOptions.IgnoreCase) || name.EndsWith("-dmz", StringComparison.OrdinalIgnoreCase);

    private static HashSet<string> Words(string text) =>
        Regex.Matches(text.ToLowerInvariant(), @"[a-z]+(?:'s)?").Select(w => w.Value.EndsWith("'s") ? w.Value[..^2] : w.Value)
            .Where(w => w.Length >= 4 && !StopWords.Contains(w)).ToHashSet();

    /// <summary>A site named for its segment: corp-lan → corp.</summary>
    private static string SiteWord(string segment)
    {
        var s = Regex.Replace(WorldParser.SlugOf(segment, 20), "-(lan|net|network|segment|control|zone)$", "");
        return s.Length == 0 ? "site" : s;
    }

    /// <summary>An answer's lines as their author meant them: without list markers, emphasis or code marks, and without headings, table rows and lines that say nothing.</summary>
    internal static IEnumerable<string> Lines(JsonNode? node) => Texts(node)
        .SelectMany(t => t.Split('\n'))
        .Where(l => !Regex.IsMatch(l, @"^\s*(#|\||[-=_*\s]*$)"))
        .Select(l => Regex.Replace(Regex.Replace(l, @"^\s*(?:[-*+•]|\d+[.)])\s+", ""), @"\*\*|__|`", "").Trim())
        .Where(l => l.Any(char.IsLetterOrDigit));

    /// <summary>Text on one line, no longer than <paramref name="limit"/>.</summary>
    public static string OneLine(string text, int limit)
    {
        var line = Regex.Replace(new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray()), @"\s+", " ").Trim();
        return line.Length > limit ? line[..limit].TrimEnd() : line;
    }

    /// <summary>The names of the scenario's named simulated users, from its people answer or an older scenario's lines.</summary>
    private static IEnumerable<string> NamedPeople(JsonObject net) =>
        (net["people"] is JsonObject people ? People.Read(people) : People.Read(new JsonArray(Lines(net["personas"]).Select(l => (JsonNode)l).ToArray()))).Named.Select(p => p.Name);

    private static readonly HashSet<string> SystemAccounts =
        ["root", "daemon", "bin", "sys", "mail", "postfix", "dovecot", "nobody", "www-data", "ubuntu", "debian", "sshd", "postmaster", "admin", "administrator", "syslog", "games", "man", "news", "backup", "proxy", "list"];

    /// <summary>A person's mailbox name (dana.whitlock); null when their name makes none a mail server could create.</summary>
    public static string? Mailbox(string person)
    {
        // Letters with marks lose them (José → jose) before anything that isn't a letter or digit separates.
        var plain = new string(person.Normalize(System.Text.NormalizationForm.FormD).Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray());
        var name = WorldParser.Username(plain);
        if (name.Length > 32)
            name = name[..32].TrimEnd('.', '-', '_');
        return MailboxName().IsMatch(name) && !SystemAccounts.Contains(name) ? name : null;
    }

    /// <summary>Takes out records that say the same thing twice.</summary>
    private static bool Distinct(JsonArray records)
    {
        var seen = new HashSet<string>();
        var twice = records.OfType<JsonObject>().Where(r => !seen.Add($"{(string?)r["name"]}|{(string?)r["type"] ?? "A"}|{(string?)r["host"]}|{(string?)r["data"]}")).ToList();
        foreach (var record in twice)
            records.Remove(record);
        return twice.Count > 0;
    }

    /// <summary>A part of a section of the document; nothing when the section isn't one.</summary>
    private static JsonNode? In(JsonObject doc, string section, string part) => (doc[section] as JsonObject)?[part];

    private static string? FriendlyOrganization(JsonObject doc)
    {
        var unit = Text(In(doc, "engagement", "unit")) ?? "";
        return Texts(In(doc, "names", "organizations"))
            .Select(o => o.Split(':') is var p ? (Name: p[0].Trim(), Side: p.Length > 1 ? p[1].Trim().ToLowerInvariant() : "") : default)
            .Where(o => o.Side == "friendly" && !unit.Contains(o.Name, StringComparison.OrdinalIgnoreCase))
            .Select(o => o.Name).FirstOrDefault();
    }

    /// <summary>"Kessick Bay Water Authority" → kbwa.</summary>
    private static string? Initials(string? name)
    {
        if (name is null)
            return null;
        var words = Regex.Matches(name, "[A-Za-z0-9]+").Select(m => m.Value).Where(w => !StopWords.Contains(w) && w != "of").ToList();
        var tag = words.Count == 1 ? words[0].ToLowerInvariant() : string.Concat(words.Select(w => char.ToLowerInvariant(w[0])));
        return tag.Length == 0 ? null : tag.Length > 8 ? tag[..8] : tag;
    }

    private static string SiteTitle(ParsedService s) => Regex.Replace(s.Name, @"\b(news site|website|site)\b", "", RegexOptions.IgnoreCase).Trim() is { Length: > 0 } t && !t.Contains('.') ? t : s.Name;

    /// <summary>The scenario's place as a coordinate: a city an attachment point names, found in the place, setting or brief; else a region's cities.</summary>
    private static (double Lat, double Lon)? Place(JsonObject doc, List<JsonObject> points)
    {
        var text = string.Join(' ', new[] { Text(In(doc, "scenario", "placeAndTime")), Text(In(doc, "scenario", "description")), Text(In(doc, "network", "connectivity")) }.Where(t => t is not null));
        var cities = points.Select(p => (string?)p["location"]).Where(l => l is not null).Distinct().ToList();
        var city = cities.FirstOrDefault(c => text.Contains(c!, StringComparison.OrdinalIgnoreCase));
        city ??= Regions.Where(r => text.Contains(r.Key, StringComparison.OrdinalIgnoreCase)).SelectMany(r => r.Value)
            .FirstOrDefault(c => cities.Contains(c, StringComparer.OrdinalIgnoreCase));
        var at = points.FirstOrDefault(p => string.Equals((string?)p["location"], city, StringComparison.OrdinalIgnoreCase));
        return at?["latitude"] is JsonValue lat && at["longitude"] is JsonValue lon ? (lat.GetValue<double>(), lon.GetValue<double>()) : null;
    }

    private static JsonObject? Nearest(List<JsonObject> points, (double Lat, double Lon)? origin, Func<JsonObject, bool> allowed)
    {
        var candidates = points.Where(allowed).ToList();
        if (origin is not { } o)
            return candidates.FirstOrDefault();
        return candidates.OrderBy(p => p["latitude"] is JsonValue lat && p["longitude"] is JsonValue lon
            ? Math.Pow(lat.GetValue<double>() - o.Lat, 2) + Math.Pow((lon.GetValue<double>() - o.Lon) * Math.Cos(o.Lat * Math.PI / 180), 2)
            : double.MaxValue).FirstOrDefault();
    }

    /// <summary>A password for the drafted role settings, the same for the same scenario so redrafting doesn't make a new version.</summary>
    /// <summary>An attachment point as GraySpace's enclave spec takes it: its ISP and location; any point when there is none.</summary>
    private static JsonObject Attach(JsonObject? point)
    {
        var attach = new JsonObject();
        if ((string?)point?["isp"] is { } isp)
            attach["isp"] = isp;
        if ((string?)point?["location"] is { } location)
            attach["location"] = location;
        return attach;
    }

    private static string Secret(string seed) =>
        "Rng-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"ranger-enclave:{seed}")))[..10].ToLowerInvariant() + "!";

    private static string Unique(string stem, HashSet<string> taken)
    {
        var c = stem;
        for (var n = 2; !taken.Add(c); n++)
            c = $"{stem}-{n}";
        return c;
    }

    private static (string Name, string? About) Split(string line)
    {
        var colon = line.IndexOf(':');
        return colon < 0 ? (line.Trim(), null) : (line[..colon].Trim(), line[(colon + 1)..].Trim());
    }

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue(out string? s) && s.Trim().Length > 0 ? s : (string?)(node as JsonObject)?["text"];

    private static IEnumerable<string> Texts(JsonNode? node) => node switch
    {
        JsonArray a => a.Select(e => e is JsonObject o ? (string?)o["text"] : e is JsonValue v && v.TryGetValue(out string? s) ? s : null).Where(s => !string.IsNullOrWhiteSpace(s))!,
        JsonValue v when v.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s) => [s],
        _ => []
    };

    [GeneratedRegex(@"\b[a-z0-9-]+(?:\.[a-z0-9-]+)+\.(?:org|com|net|gov|mil|io|local|internal|lan)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DomainToken();

    /// <summary>
    /// Whether a line is a placeholder, which says there is nothing or that nobody has said yet: "None", "None (no
    /// network segments)", "N/A (tabletop)", "TBD", "Not specified", "No network segments needed". Only the bare
    /// placeholder counts, with at most a parenthesis after it, or the same said twice ("None: no network segments").
    /// A line that goes on to say what there is ("None, except DC01", "N/A for the lab, see the range guide") is a
    /// real answer, and so is a sentence that only opens with such a word ("None of the hosts are patched"). The
    /// drafter reads a placeholder as no answer, and the scenario checks report one
    /// (<see cref="ScenarioChecks.AnswerIsPlaceholder"/>): both ask here, so they always agree.
    /// </summary>
    public static bool SaysNone(string line)
    {
        if (Placeholder().Match(line) is not { Success: true } match)
            return false;
        // What follows a colon, a dash or a comma must itself say nothing: otherwise it is the answer.
        var rest = match.Groups["rest"].Value.Trim();
        return rest.Length == 0 || NothingNamed().IsMatch(rest) || SaysNone(rest);
    }

    // The placeholder words, then only what such an answer goes on to say: the thing there is none of ("None network
    // segments"), "needed", "yet", "for this scenario"; then the end, a parenthesis, or more after punctuation (rest).
    [GeneratedRegex(@"^\W*(?:
            (?:tbd|tbc|to\s+be\s+(?:determined|decided|confirmed|defined))\b.*
          | (?: (?:none|n/?a|nil|nothing|not\s+(?:applicable|required|needed|used|specified|defined|decided|known|determined|set))
                (?:\s+(?:network|networks?|segments?|hosts?|enclaves?|topology|infrastructure|range|machines?|servers?|systems?|services?))*
              | no\s+(?:(?:additional|other|specific|separate|dedicated|live|real|notional|network)\s+)*
                (?:networks?|segments?|hosts?|enclaves?|topology|infrastructure|range|machines?|servers?|systems?|services?)
                (?:\s+(?:networks?|segments?|hosts?|enclaves?|topology|infrastructure|range|machines?|servers?|systems?|services?))*
                (?:\s+(?:is|are))? )
            (?:\s+(?:yet|needed|required|used|specified|planned|defined|identified|apply|applicable|at\s+all|at\s+this\s+time|(?:for|in)\s+(?:this|the)\s+[\w-]+))*
            \s*(?: [.!?…]* | [(\[].*[)\]]\s*[.!?…]* | [:;,/|–—-]\s*(?<rest>.*) )
        )$", RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace | RegexOptions.Singleline)]
    private static partial Regex Placeholder();

    // "network segments", "the hosts": the thing there is none of, said after "None:" or "None -".
    [GeneratedRegex(@"^(?:the\s+)?(?:networks?|segments?|hosts?|enclaves?|topology|infrastructure|range|machines?|servers?|systems?|services?)(?:\s+(?:networks?|segments?|hosts?|enclaves?|topology|infrastructure|range|machines?|servers?|systems?|services?))*\W*$", RegexOptions.IgnoreCase)]
    private static partial Regex NothingNamed();

    /// <summary>A site's or segment's name made from an answer that said there was none ("none-network-segments").</summary>
    [GeneratedRegex(@"^[a-z][a-z0-9._-]{0,31}$")]
    private static partial Regex MailboxName();

    [GeneratedRegex(@"(^|-)(none|n-a|nil|nothing|tbd|not-applicable|no-networks?|no-segments?|no-hosts?)(-|$)")]
    private static partial Regex NamedNone();

    [GeneratedRegex(@"\b(workstations?|desktops?|laptops?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Workstation();

    [GeneratedRegex(@"\(([A-Z][A-Z0-9-]{1,14})\)")]
    private static partial Regex NetBios();
}
