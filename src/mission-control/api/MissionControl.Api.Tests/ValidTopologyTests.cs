// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using MissionControl.Api.Domain;

namespace MissionControl.Api.Tests;

/// <summary>
/// Whatever a scenario says about its network, or doesn't, what Mission Control sends GraySpace is an enclave
/// GraySpace can build. Each case is a scenario's network answers, drafted (<see cref="EnclaveDrafter.Draft"/>) and
/// repaired (<see cref="EnclaveDrafter.Repair"/>) as Deploy everything does, then checked three ways:
/// <list type="bullet">
/// <item>against GraySpace's published enclave schema (Fixtures/grayspace-enclave-v1.json, contract 1.35);</item>
/// <item>against the rules GraySpace's planner applies that need no deployment (<see cref="EnclaveChecker"/>), with
/// what GraySpace 1.35 offers (Fixtures/grayspace-1.35-*.json);</item>
/// <item>by GraySpace itself, when one is given: set <c>GRAYSPACE_LIVE_URL</c> to a deployment's base URL
/// (<c>http://localhost:8010/deployments/dev2</c>) and <c>GRAYSPACE_LIVE_TOKEN</c> to its token, and every case is
/// sent to its <c>POST /enclaves/{slug}/validate</c>, which must find no error. Without them those tests pass
/// unrun.</item>
/// </list>
/// </summary>
public class ValidTopologyTests
{
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    /// <summary>Built once: JsonSchema.Net registers a schema's $id globally and refuses a second registration.</summary>
    private static readonly JsonSchema EnclaveSchema = JsonSchema.FromText(Fixture("grayspace-enclave-v1.json"));

    private static JsonObject Capabilities() => JsonNode.Parse(Fixture("grayspace-1.35-capabilities.json"))!.AsObject();
    private static JsonArray AttachmentPoints() => JsonNode.Parse(Fixture("grayspace-1.35-attachment-points.json"))!.AsArray();

    private static string Lines(params string[] lines) => new JsonArray(lines.Select(l => (JsonNode)l).ToArray()).ToJsonString();

    private static string Many(int count, Func<int, string> line) => Lines(Enumerable.Range(1, count).Select(line).ToArray());

    /// <summary>A scenario's pull document with these network answers; anything left out isn't answered.</summary>
    private static JsonObject Doc(string? segments = null, string? hosts = null, string? services = null, string? identity = null, string? place = null,
        string name = "Harbor Blackout", string? organizations = null)
    {
        var network = new JsonObject();
        if (segments is not null) network["segments"] = JsonNode.Parse(segments);
        if (hosts is not null) network["hosts"] = JsonNode.Parse(hosts);
        if (services is not null) network["services"] = JsonNode.Parse(services);
        if (identity is not null) network["identity"] = identity;
        var doc = new JsonObject { ["name"] = name, ["slug"] = "harbor-blackout", ["network"] = network };
        if (place is not null) doc["scenario"] = new JsonObject { ["placeAndTime"] = place };
        if (organizations is not null) doc["names"] = new JsonObject { ["organizations"] = JsonNode.Parse(organizations) };
        return doc;
    }

    /// <summary>Scenarios as people leave them: unanswered, half answered, answered in prose, and answered at length.</summary>
    public static TheoryData<string, string> Scenarios => new()
    {
        { "nothing answered", Doc().ToJsonString() },
        { "an empty network", Doc("[]", "[]", "[]").ToJsonString() },
        { "answers that say there is none", Doc(Lines("None: this is a tabletop"), Lines("N/A"), Lines("none")).ToJsonString() },
        { "segments only", Doc(Lines("corp-lan: the corporate network", "ot: the plant floor")).ToJsonString() },
        { "hosts only", Doc(hosts: Lines("dc01, domain controller, Ubuntu, 1", "staff workstations, Ubuntu, 3")).ToJsonString() },
        { "names written for people", Doc(Lines("IT Network: Corporate services", "DMZ: Jump hosts", "OT / SCADA (Plant #2): the control network"),
            Lines("IT Network: DC01, Domain Controller and DNS, Ubuntu, 1", "DMZ: Jump Host #1, remote access, Ubuntu, 1",
                "OT / SCADA (Plant #2): HMI_01, the plant HMI, Ubuntu VM, 1")).ToJsonString() },
        { "a host on a segment nobody listed", Doc(Lines("corp-lan: the corporate network"), Lines("lab-net: scope01, an oscilloscope host, Ubuntu, 1")).ToJsonString() },
        { "names too long for GraySpace", Doc(Lines("the-very-long-corporate-headquarters-network-of-the-authority: headquarters"),
            Lines("the-very-long-corporate-headquarters-network-of-the-authority: the-primary-domain-controller-for-the-whole-water-authority-01, domain controller, Ubuntu, 1")).ToJsonString() },
        { "the same names twice", Doc(Lines("lan: one", "LAN: two", "Lan: three"), Lines("lan: web, web server, Ubuntu, 1", "LAN: web, web server, Ubuntu, 1")).ToJsonString() },
        { "more workstations than a segment holds", Doc(Lines("corp-lan: the corporate network"), Lines("corp-lan: staff workstations with GHOSTS clients, Ubuntu, 400")).ToJsonString() },
        { "more hosts than GraySpace takes of one", Doc(Lines("corp-lan: the corporate network"), Lines("corp-lan: sensors, telemetry sensors, Ubuntu, 5000")).ToJsonString() },
        { "many segments", Doc(Many(30, i => $"segment-{i}: network {i}"), Many(30, i => $"segment-{i}: srv{i:00}, file share, Ubuntu, 1")).ToJsonString() },
        { "operating systems GraySpace has no image of", Doc(Lines("corp-lan: the corporate network"),
            Lines("corp-lan: ws01, Windows 11 workstation with GHOSTS clients, Windows, 2", "corp-lan: mac01, a designer's laptop, macOS, 1",
                "corp-lan: plc01, a Siemens S7 PLC, VxWorks, 1")).ToJsonString() },
        { "a domain controller on every kind of host", Doc(Lines("corp-lan: the corporate network"),
            Lines("corp-lan: dc01, domain controller and DNS, Ubuntu, 1", "corp-lan: dc02, Active Directory domain controller, Rocky VM, 1",
                "corp-lan: dc-ws, a workstation that is also the domain controller, Ubuntu, 1")).ToJsonString() },
        { "websites and mail on domains the core has no TLD for", Doc(Lines("corp-lan: the corporate network"),
            Lines("corp-lan: www, the public website, Ubuntu, 1", "corp-lan: mail01, mail, Ubuntu, 1"),
            Lines("Website www.kbwa.org: www", "Email for kbwa.org: mail01", "Website portal.kbwa.zz: www", "Website intranet: www")).ToJsonString() },
        { "services on hosts nobody listed", Doc(Lines("corp-lan: the corporate network"), Lines("corp-lan: www, the public website, Ubuntu, 1"),
            Lines("Website www.kbwa.com: www", "Email for kbwa.com: mailhost", "News site www.kessickledger.com: ledger")).ToJsonString() },
        { "an identity answer with a realm", Doc(Lines("corp-lan: the corporate network"), Lines("corp-lan: dc01, domain controller and DNS, Ubuntu, 1"),
            identity: "Active Directory domain corp.kbwa.org (KBWA) on dc01").ToJsonString() },
        { "a place GraySpace has no router in", Doc(Lines("corp-lan: the corporate network"), Lines("corp-lan: files01, file share, Ubuntu, 1"),
            place: "McMurdo Station, Antarctica, in winter").ToJsonString() },
        { "prose, not lists", Doc(Lines("We have a corporate network and then there's the plant which is separate, plus a DMZ"),
            Lines("There are about a dozen PCs and a couple of servers, one of which does email")).ToJsonString() },
        { "punctuation and other alphabets", Doc(Lines("Büro-Netz: das Büro", "研究室: lab", "---: ???"), Lines("Büro-Netz: Größe, Dateiserver, Ubuntu, 1", "研究室: 服务器, file share, Ubuntu, 1")).ToJsonString() },
        { "a long organization name", Doc(Lines("corp-lan: the corporate network"), Lines("corp-lan: files01, file share, Ubuntu, 1"),
            organizations: Lines("Kessick Bay Water Authority and Regional Sanitation District of the Greater Northwest")).ToJsonString() },
        // ---- Red team: what an author, or a model writing for one, can do to the answers ----
        { "a web farm that is published", Doc(Lines("dmz: public servers"), Lines("dmz: web, web server, Ubuntu, 40"), Lines("Website www.harbor.com: web")).ToJsonString() },
        { "two websites and remote access on one host", Doc(Lines("dmz: public servers"), Lines("dmz: web01, web server, Ubuntu, 1"),
            Lines("Website www.harbor.com: web01", "Website shop.harbor.com: web01", "Remote access vpn.harbor.com: web01", "Website www.harbor.com: web01")).ToJsonString() },
        { "the same address served by two hosts", Doc(Lines("dmz: public servers"), Lines("dmz: web01, web server, Ubuntu, 1", "dmz: web02, web server, Ubuntu, 1"),
            Lines("Website www.harbor.com: web01", "Website www.harbor.com: web02")).ToJsonString() },
        { "addresses written as people write them", Doc(Lines("dmz: public servers"), Lines("dmz: web01, web server, Ubuntu, 1", "dmz: mail01, mail, Ubuntu, 1"),
            Lines("Website https://WWW.Harbor.COM/login?x=1: web01", "Email for info@harbor.com: mail01", "Website 10.0.0.5: web01", "Website harbor.com.: web01",
                "Website *.apps.harbor.com: web01", "Website www.harbor_port.com: web01", "Website münchen.com: web01", "Website a.b.c.d.e.harbor.com:8443: web01",
                $"Website {new string('a', 70)}.com: web01", "Website harbor.co.uk: web01", "Website localhost: web01")).ToJsonString() },
        { "a domain the internet already has", Doc(Lines("dmz: public servers"), Lines("dmz: web01, web server, Ubuntu, 1"),
            Lines("Website www.google.com: web01", "Website www.cloudflare.com: web01", "Website www.aws.com: web01")).ToJsonString() },
        { "thirty news sites on the internet", Doc(Lines("lan: office"), Lines("lan: files01, file share, Ubuntu, 1"),
            Many(30, i => $"News site www.ledger{i}.com: ledger{i}")).ToJsonString() },
        { "sixty sites", Doc(Many(60, i => $"branch-{i}: branch office {i}"), Many(60, i => $"branch-{i}: pc{i}, staff workstation, Ubuntu, 1")).ToJsonString() },
        { "three hundred segments", Doc(Many(300, i => $"vlan-{i}: vlan {i}"), Lines("vlan-1: files01, file share, Ubuntu, 1")).ToJsonString() },
        { "every segment a DMZ", Doc(Lines("dmz: one", "web-dmz: two", "DMZ 3: three"), Lines("dmz: web01, web server, Ubuntu, 1")).ToJsonString() },
        { "one host that does everything", Doc(Lines("lan: office"),
            Lines("lan: box, domain controller and DNS and file share and mail and web server and staff workstation with GHOSTS clients, Ubuntu, 1")).ToJsonString() },
        { "several domain controllers that do everything", Doc(Lines("lan: office"),
            Lines("lan: dc, domain controller with mail and website and GHOSTS, Rocky, 3", "lan: kali, attacker workstation with GHOSTS, Kali, 2")).ToJsonString() },
        { "counts nobody means", Doc(Lines("lan: office"), Lines("lan: a, file share, Ubuntu, 0", "lan: b, file share, Ubuntu, -4", "lan: c, file share, Ubuntu, 1,000",
            "lan: d, file share, Ubuntu, 99999999999", "lan: e, file share, Ubuntu, 2.5", "lan: f, file share, Ubuntu, many")).ToJsonString() },
        { "the same host on two segments", Doc(Lines("lan: office", "ot: plant"), Lines("lan: files01, file share, Ubuntu, 1", "ot: files01, file share, Ubuntu, 1",
            "lan: files01-01, file share, Ubuntu, 1", "ot: files01, file share, Ubuntu, 3")).ToJsonString() },
        { "hosts named like the machinery", Doc(Lines("lan: office"), Lines("lan: lan-edge, router, Ubuntu, 1", "lan: edge, firewall, Ubuntu, 1", "lan: ws, staff workstations, Ubuntu, 2",
            "lan: ws-01, staff workstation, Ubuntu, 1", "lan: ws-02, staff workstation, Ubuntu, 1")).ToJsonString() },
        { "hostnames that are addresses and numbers", Doc(Lines("lan: office"), Lines("lan: www.harbor.com, web server, Ubuntu, 1", "lan: 10.0.0.5, file share, Ubuntu, 1",
            "lan: 42, file share, Ubuntu, 1", "lan: -dash-, file share, Ubuntu, 1", "lan: 🙂, file share, Ubuntu, 1", "lan: DC01.CORP.LOCAL and DC02.CORP.LOCAL, domain controllers, Ubuntu, 1")).ToJsonString() },
        { "host lines with colons in the wrong places", Doc(Lines("lan: office"), Lines("dc01: domain controller", "web01, serves http://x:8080, Ubuntu, 1",
            "lan:", ":", "lan: , , ,", "lan: files01: the file server: really, Ubuntu, 1")).ToJsonString() },
        { "an identity answer that isn't a realm", Doc(Lines("lan: office"), Lines("lan: dc01, domain controller and DNS, Ubuntu, 1"),
            identity: "Active Directory domain THEVERYLONGNETBIOSNAMEOFTHEAUTHORITY (it's on dc01.local, see 10.0.0.1)").ToJsonString() },
        { "an identity answer under a TLD the core lacks", Doc(Lines("lan: office"), Lines("lan: dc01, domain controller and DNS, Ubuntu, 1"),
            identity: "corp.harbor.local").ToJsonString() },
        { "a scenario name nothing takes", Doc(Lines("lan: office"), Lines("lan: files01, file share, Ubuntu, 1"),
            name: "Operation \"Harbor\"\n<script>alert(1)</script> — 港口停电 " + new string('x', 400)).ToJsonString() },
        { "answers that aren't lists of text", new JsonObject { ["name"] = "Harbor Blackout", ["slug"] = "harbor-blackout", ["network"] = new JsonObject {
            ["segments"] = "lan: office", ["hosts"] = new JsonArray(new JsonObject { ["text"] = "lan: files01, file share, Ubuntu, 1" }, 7, null, new JsonArray("x"), new JsonObject()),
            ["services"] = new JsonObject { ["text"] = "Website www.harbor.com: files01" }, ["identity"] = new JsonArray("corp.harbor.com"), ["personas"] = 5 } }.ToJsonString() },
        { "no network section at all", new JsonObject { ["name"] = "Harbor Blackout" }.ToJsonString() },
        { "a network section that is text", new JsonObject { ["name"] = "Harbor Blackout", ["slug"] = "harbor-blackout", ["network"] = "we will figure it out" }.ToJsonString() },
        { "mail with people nobody could log in as", new JsonObject { ["name"] = "Harbor Blackout", ["slug"] = "harbor-blackout", ["network"] = new JsonObject {
            ["segments"] = new JsonArray("lan: office"), ["hosts"] = new JsonArray("lan: mail01, mail, Ubuntu, 1"), ["services"] = new JsonArray("Email for harbor.com: mail01"),
            ["personas"] = new JsonArray("Dr. José Ñ. O'Brien-Smith III: CEO", "José O'Brien-Smith: his son", "🙂: mascot", ": nobody", "root: admin", new string('z', 200) + ": long") } }.ToJsonString() },
        { "a markdown answer", Doc(Lines("- **Corporate LAN**: the office", "* `OT`: the plant", "1. DMZ: public", "| seg | about |"),
            Lines("- **Corporate LAN**: dc01, domain controller, Ubuntu, 1", "* `OT`: hmi01, HMI, Ubuntu VM, 1", "## Hosts")).ToJsonString() },
        { "everything, answered well", SaltLantern().ToJsonString() }
    };

    /// <summary>The Salt Lantern fixture's network answers, as a scenario with every answer given writes them.</summary>
    private static JsonObject SaltLantern()
    {
        var answers = JsonNode.Parse(Fixture("salt-lantern.answers.json"))!["answers"]!.AsObject();
        var doc = Doc(answers["segments"]!.ToJsonString(), answers["hosts"]!.ToJsonString(), answers["services"]!.ToJsonString(), (string?)answers["identity"],
            (string?)answers["placeAndTime"], "Salt Lantern", answers["organizations"]!.ToJsonString());
        doc["network"]!["connectivity"] = (string?)answers["connectivity"];
        doc["network"]!["personas"] = answers["personas"]!.DeepClone();
        return doc;
    }

    private static JsonObject Drafted(string doc, JsonObject capabilities, JsonArray points)
    {
        var current = new JsonObject { ["apiVersion"] = "grayspace/v1", ["kind"] = "Enclave", ["slug"] = "harbor-blackout", ["prefix"] = "harborbl", ["owner"] = "mission-control" };
        var spec = EnclaveDrafter.Draft(JsonNode.Parse(doc)!.AsObject(), current, capabilities, points, new EnclaveDraftOptions());
        EnclaveDrafter.Repair(spec, capabilities);
        return spec;
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void A_drafted_enclave_is_a_valid_GraySpace_enclave_spec(string scenario, string doc)
    {
        var spec = Drafted(doc, Capabilities(), AttachmentPoints());

        using var json = JsonDocument.Parse(spec.ToJsonString());
        var result = EnclaveSchema.Evaluate(json.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
        var errors = result.IsValid ? [] : (result.Details ?? []).Where(d => d.Errors is { Count: > 0 })
            .Select(d => $"{d.InstanceLocation}: {string.Join("; ", d.Errors!.Values)}").Distinct().ToList();

        Assert.True(errors.Count == 0, $"{scenario}: not GraySpace's enclave schema:\n{string.Join('\n', errors)}\n{spec.ToJsonString()}");
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void A_drafted_enclave_breaks_none_of_GraySpaces_rules_and_is_something_to_deploy(string scenario, string doc)
    {
        var capabilities = Capabilities();
        var spec = Drafted(doc, capabilities, AttachmentPoints());

        var problems = EnclaveChecker.Problems(spec, capabilities);

        Assert.True(problems.Count == 0, $"{scenario}: GraySpace would refuse it:\n{string.Join('\n', problems.Select(p => $"{p.Code} {p.Path}: {p.Message}"))}\n{spec.ToJsonString()}");
        // Limited, perhaps, but a topology: a site with a segment, and a host on it.
        Assert.NotEmpty(spec["sites"]!.AsArray());
        Assert.NotEmpty(spec["hosts"]!.AsArray());
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void Drafting_twice_gives_the_same_enclave_and_repair_has_nothing_left_to_do(string scenario, string doc)
    {
        var capabilities = Capabilities();
        var spec = Drafted(doc, capabilities, AttachmentPoints());

        var again = Drafted(doc, capabilities, AttachmentPoints());
        var repairs = EnclaveDrafter.Repair(spec, capabilities);

        Assert.True(JsonNode.DeepEquals(spec, again), $"{scenario}: drafted differently the second time");
        Assert.True(repairs.Count == 0, $"{scenario}: the draft still needed repair: {string.Join(' ', repairs)}");
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task GraySpace_itself_finds_no_error_in_a_drafted_enclave(string scenario, string doc)
    {
        if (Environment.GetEnvironmentVariable("GRAYSPACE_LIVE_URL") is not { Length: > 0 } url)
            return;   // no GraySpace given: the checks above stand in for it
        using var http = new HttpClient { BaseAddress = new Uri(url.TrimEnd('/') + "/api/v1/"), Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Environment.GetEnvironmentVariable("GRAYSPACE_LIVE_TOKEN") ?? "dev-token");
        var version = Environment.GetEnvironmentVariable("GRAYSPACE_LIVE_CORE") ?? "grayspace/2026.11";
        var target = $"version={Uri.EscapeDataString(version)}&scope=tier1";
        var capabilities = (await http.GetFromJsonAsync<JsonObject>($"capabilities?{target}"))!;
        var points = (await http.GetFromJsonAsync<JsonArray>($"attachment-points?{target}"))!;

        var spec = Drafted(doc, capabilities, points);
        var answer = await http.PostAsJsonAsync($"enclaves/harbor-blackout/validate?core={Uri.EscapeDataString(version)}&scope=tier1", spec);
        var body = await answer.Content.ReadAsStringAsync();

        Assert.True(answer.IsSuccessStatusCode, $"{scenario}: GraySpace refused the spec outright ({(int)answer.StatusCode}): {body}\n{spec.ToJsonString()}");
        var errors = (JsonNode.Parse(body)!["findings"] as JsonArray ?? []).Where(f => (string?)f!["severity"] == "error")
            .Select(f => $"{(string?)f!["code"]} {(string?)f["path"]}: {(string?)f["message"]}").ToList();
        Assert.True(errors.Count == 0, $"{scenario}: GraySpace can't build it:\n{string.Join('\n', errors)}\n{spec.ToJsonString()}");
    }

    // The same lines the placeholder check is tested with, so the drafter and the check can't drift apart.
    [Theory]
    [MemberData(nameof(ScenarioChecksTests.Placeholders), MemberType = typeof(ScenarioChecksTests))]
    public void An_answer_that_says_there_is_no_network_never_names_anything_on_GraySpace(string answer)
    {
        var capabilities = Capabilities();
        var spec = Drafted(Doc(Lines(answer), Lines(answer)).ToJsonString(), capabilities, AttachmentPoints());
        var office = Drafted(Doc().ToJsonString(), capabilities, AttachmentPoints());

        // It is the blank scenario's small office, with nothing named for the answer.
        Assert.True(JsonNode.DeepEquals(office, spec), spec.ToJsonString());
        Assert.DoesNotContain("none", spec.ToJsonString().Replace("ghosts-pandora", ""), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_enclave_already_drafted_from_such_an_answer_loses_those_names_when_it_is_next_deployed()
    {
        var capabilities = Capabilities();
        var spec = Drafted(Doc().ToJsonString(), capabilities, AttachmentPoints());
        spec["sites"]![0]!["name"] = "hc-none-no-network-segm";
        spec["sites"]![0]!["segments"]![0]!["name"] = "none-network-segments";
        foreach (var host in spec["hosts"]!.AsArray())
            host!["segment"] = "none-network-segments";

        EnclaveDrafter.Repair(spec, capabilities);

        Assert.Equal(("hc-main", "lan"), ((string)spec["sites"]![0]!["name"]!, (string)spec["sites"]![0]!["segments"]![0]!["name"]!));
        Assert.All(spec["hosts"]!.AsArray(), h => Assert.Equal("lan", (string)h!["segment"]!));
        Assert.Empty(EnclaveChecker.Problems(spec, capabilities));
    }

    // ---- Red team: not only valid, but what was meant ----

    private static JsonObject Drafted(JsonObject doc) => Drafted(doc.ToJsonString(), Capabilities(), AttachmentPoints());
    private static List<string> HostNames(JsonObject spec) => spec["hosts"]!.AsArray().Select(h => (string)h!["name"]!).ToList();
    private static List<string> SegmentNames(JsonObject spec) => spec["sites"]!.AsArray().SelectMany(s => s!["segments"]!.AsArray()).Select(g => (string)g!["name"]!).ToList();

    [Fact]
    public void A_scenario_answered_in_full_is_built_as_answered_not_as_the_default_office()
    {
        var spec = Drafted(SaltLantern());

        Assert.Equal(["corp-lan", "ot-control", "vendor-dmz"], SegmentNames(spec));
        Assert.Contains("hmi01", HostNames(spec));
        Assert.Contains("jump01", HostNames(spec));
        Assert.Equal("corp.kbwa.org", (string)spec["role_vars"]!["ad-dc"]!["realm"]!);
        Assert.Equal("KBWA", (string)spec["role_vars"]!["ad-dc"]!["domain"]!);
        Assert.Contains(spec["dns"]!["domains"]!.AsArray(), d => (string)d!["domain"]! == "kbwa.org");
        Assert.Equal("dana.whitlock", (string)spec["role_vars"]!["mail"]!["users"]![0]!["name"]!);
    }

    [Fact]
    public void Markdown_in_an_answer_is_not_part_of_the_network()
    {
        var spec = Drafted(Doc(Lines("## Segments", "- **Corporate LAN**: the office", "* `OT`: the plant", "1. DMZ: public", "| seg | about |", "|-----|-------|", "---"),
            Lines("## Hosts", "- **Corporate LAN**: dc01, domain controller, Ubuntu, 1", "* `OT`: hmi01, HMI, Ubuntu VM, 1", "", "***")));

        Assert.Equal(["corporate-lan", "ot", "dmz"], SegmentNames(spec));
        Assert.Equal(["dc01", "hmi01"], HostNames(spec));
        Assert.Equal(["corporate-lan", "ot"], spec["hosts"]!.AsArray().Select(h => (string)h!["segment"]!));
    }

    [Fact]
    public void A_line_that_names_nothing_is_no_host()
    {
        var spec = Drafted(Doc(Lines("lan: office"), Lines("lan: files01, file share, Ubuntu, 1", "lan: 🙂, file share, Ubuntu, 1", ":", "lan: , , ,", "lan:")));

        Assert.Equal(["files01"], HostNames(spec));
    }

    [Fact]
    public void Mailboxes_are_only_ones_a_mail_server_can_make()
    {
        var doc = Doc(Lines("lan: office"), Lines("lan: mail01, mail, Ubuntu, 1"), Lines("Email for harbor.com: mail01"));
        doc["network"]!["personas"] = new JsonArray("Dr. José Ñ. O'Brien-Smith III: CEO", "José O'Brien-Smith: his son", "Jose O'Brien Smith: his nephew", "🙂: mascot", ": nobody", "root: admin",
            "42 Wallaby Way: an address", new string('z', 200) + ": long", "Dana Whitlock: operator");
        var spec = Drafted(doc);

        var users = spec["role_vars"]!["mail"]!["users"]!.AsArray().Select(u => (string)u!["name"]!).ToList();
        Assert.Equal(["dr.jose.n.o.brien.smith.iii", "jose.o.brien.smith", new string('z', 32), "dana.whitlock"], users);

        // And one saved with mailboxes nobody could have loses them at the next deploy.
        spec["role_vars"]!["mail"]!["users"]!.AsArray().Add(new JsonObject { ["name"] = "", ["password"] = "x" });
        spec["role_vars"]!["mail"]!["users"]!.AsArray().Add(new JsonObject { ["name"] = "root", ["password"] = "x" });
        spec["role_vars"]!["mail"]!["users"]!.AsArray().Add(new JsonObject { ["name"] = "dana.whitlock", ["password"] = "x" });
        spec["role_vars"]!["mail"]!["users"]!.AsArray().Add("not a mailbox");
        EnclaveDrafter.Repair(spec, Capabilities());
        Assert.Equal(users, spec["role_vars"]!["mail"]!["users"]!.AsArray().Select(u => (string)u!["name"]!));
    }

    [Fact]
    public void A_name_served_twice_by_one_host_is_one_record_and_one_certificate()
    {
        var spec = Drafted(Doc(Lines("dmz: public servers"), Lines("dmz: web01, web server, Ubuntu, 1"),
            Lines("Website www.harbor.com: web01", "Website shop.harbor.com: web01", "Website www.harbor.com: web01")));

        Assert.Equal(["www.harbor.com", "shop.harbor.com"], spec["dns"]!["records"]!.AsArray().Select(r => (string)r!["name"]!));
        Assert.Equal(["www.harbor.com", "shop.harbor.com"], spec["tls"]!.AsArray().Single()!["names"]!.AsArray().Select(n => (string)n!));
    }

    [Fact]
    public void A_directory_gets_a_NetBIOS_name_a_directory_takes()
    {
        var long_ = Drafted(Doc(Lines("lan: office"), Lines("lan: dc01, domain controller, Ubuntu, 1"), identity: "Active Directory domain corp.water-authority-of-kessick.org"));
        var none = Drafted(Doc(Lines("lan: office"), Lines("lan: dc01, domain controller, Ubuntu, 1")));

        Assert.Equal("WATERAUTHORITYO", (string)long_["role_vars"]!["ad-dc"]!["domain"]!);
        Assert.Matches("^[A-Z0-9]{1,15}$", (string)none["role_vars"]!["ad-dc"]!["domain"]!);
    }

    [Fact]
    public void Hosts_are_published_only_where_a_router_has_the_addresses()
    {
        var farm = Drafted(Doc(Lines("dmz: public servers"), Lines("dmz: web, web server, Ubuntu, 40", "dmz: vpn01, remote access, Ubuntu, 1"),
            Lines("Website www.harbor.com: web", "Remote access vpn.harbor.com: vpn01")));

        // Forty copies want forty public addresses, and no router has them: they sit behind the site's one. The one host keeps its own.
        Assert.Null(farm["hosts"]![0]!["publish"]);
        Assert.True((bool)farm["hosts"]![1]!["publish"]!);
        Assert.Equal("web-01", (string)farm["dns"]!["records"]![0]!["host"]!);
    }

    [Fact]
    public void A_name_GraySpace_is_given_is_one_line_it_can_show()
    {
        var name = "Operation \"Harbor\"\r\n\t<b>Blackout</b>   港口 " + new string('x', 400);

        var deployment = MissionControl.Api.Infrastructure.GraySpaceClient.NewDeployment("s123", name, "Mission Control scenario 1", null);
        var player = MissionControl.Api.Infrastructure.GraySpaceClient.PlayerDraft(name, "harborbl");
        var spec = Drafted(Doc(name: name));

        Assert.StartsWith("Operation \"Harbor\" <b>Blackout</b> 港口 xxx", (string)deployment["name"]!);
        Assert.Equal(80, ((string)deployment["name"]!).Length);
        Assert.Equal((string)deployment["name"]!, (string)player["view_name"]!);
        Assert.Equal("s123", (string)MissionControl.Api.Infrastructure.GraySpaceClient.NewDeployment("s123", " \n ", "x", null)["name"]!);
        Assert.DoesNotContain('\n', (string)spec["description"]!);
        Assert.True(((string)spec["description"]!).Length < 200);
    }

    // ---- What only GraySpace knows: its findings are acted on, and it is asked again ----

    private static JsonObject Finding(string code, string path, string message, JsonNode? suggestion = null) =>
        new() { ["code"] = code, ["severity"] = "error", ["path"] = path, ["message"] = message, ["suggestion"] = suggestion };

    [Fact]
    public void What_GraySpace_finds_that_leaves_one_thing_to_do_is_done()
    {
        var spec = Drafted(Doc(Lines("dmz: public servers", "lab: the lab"), Lines("dmz: web01, web server, Ubuntu, 1", "dmz: ws, staff workstations, Ubuntu, 20", "lab: files01, file share, Ubuntu, 1"),
            Lines("Website www.google.com: web01", "Website www.harbor.com: web01", "News site www.ledger.com: ledger")));
        var internet = spec["hosts"]!.AsArray().Select((h, k) => (h, k)).First(x => x.h!["internet"] is not null).k;

        var changed = EnclaveDrafter.Heed(spec, new JsonArray(
            Finding("DNS_NAME_TAKEN", "dns.domains[0].domain", "'google.com' already exists in this deployment"),
            Finding("NO_STATIC_ADDRESSES", "sites[0].attach", "The routers matching have at most 0 free static addresses; 2 needed", new JsonObject { ["router"] = "ntt-chi" }),
            Finding("NO_STATIC_ADDRESSES", $"hosts[{internet}].internet", "lum-sfr has no free static address"),
            Finding("CIDR_OVERLAP", "sites[1].segments[0]", "No free /24 left in the enclave address pool"),
            Finding("SEGMENT_FULL", "hosts[1].count", "Segment 'dmz' has no address left for ws-19"),
            Finding("SEGMENT_FULL", "hosts[1].count", "Segment 'dmz' has no address left for ws-20"),
            Finding("CAPACITY", "hosts", "Proxmox has 4 GiB of memory free; the enclave needs 64"),
            new JsonObject { ["code"] = "UNREACHABLE_RECORD", ["severity"] = "warning", ["path"] = "dns.records[0].host", ["message"] = "only a warning" }));
        EnclaveDrafter.Repair(spec, Capabilities());

        Assert.Equal(5, changed.Count);   // one for each, the two copies that didn't fit said once; nothing for the capacity Mission Control can't make, or for the warning
        Assert.Equal(["harbor.com", "ledger.com"], spec["dns"]!["domains"]!.AsArray().Select(d => (string)d!["domain"]!));
        Assert.DoesNotContain(spec["dns"]!["records"]!.AsArray(), r => ((string)r!["name"]!).EndsWith("google.com"));
        Assert.Equal("""{"router":"ntt-chi"}""", spec["sites"]![0]!["attach"]!.ToJsonString());
        Assert.Equal("""{"isp":"Lumen"}""", spec["hosts"]!.AsArray().First(h => h!["internet"] is not null)!["internet"]!.ToJsonString());
        Assert.Equal(["dmz"], SegmentNames(spec));
        Assert.Equal("dmz", (string)spec["hosts"]!.AsArray().First(h => (string)h!["name"]! == "files01")!["segment"]!);
        Assert.Equal(18, (int)spec["hosts"]![1]!["count"]!);
        Assert.Empty(EnclaveChecker.Problems(spec, Capabilities()));
    }

    [Fact]
    public void A_site_no_router_has_room_to_publish_for_keeps_its_hosts_behind_its_one_address()
    {
        var spec = Drafted(Doc(Lines("dmz: public servers"), Lines("dmz: web01, web server, Ubuntu, 1"), Lines("Website www.harbor.com: web01")));

        var changed = EnclaveDrafter.Heed(spec, new JsonArray(Finding("NO_STATIC_ADDRESSES", "sites[0].attach", "The routers matching have at most 1 free static addresses; 2 needed")));

        Assert.Single(changed);
        Assert.Null(spec["hosts"]![0]!["publish"]);
        Assert.Empty(EnclaveDrafter.Heed(spec, new JsonArray(Finding("CAPACITY", "hosts", "no room"), Finding("UNKNOWN_IMAGE", "hosts[9].image", "gone"))));
    }

    [Fact]
    public async Task GraySpace_itself_takes_an_enclave_once_its_own_findings_are_heeded()
    {
        if (Live() is not { } live)
            return;
        using var http = live.Http;
        var capabilities = (await http.GetFromJsonAsync<JsonObject>($"capabilities?{live.Target}"))!;
        var points = (await http.GetFromJsonAsync<JsonArray>($"attachment-points?{live.Target}"))!;
        // Saved by hand: forty published hosts, a site and an internet host on a router with no room for them.
        var spec = Drafted(Doc(Lines("dmz: public servers"), Lines("dmz: web, web server, Ubuntu, 40"), Lines("Website www.harbor.com: web", "News site www.ledger.com: ledger")).ToJsonString(), capabilities, points);
        spec["hosts"]![0]!["publish"] = true;

        var (_, errors, _) = await Validate(http, live.Query, spec);
        Assert.Contains(errors, e => e.StartsWith("NO_STATIC_ADDRESSES"));
        for (var round = 0; round < 3 && errors.Count > 0; round++)
        {
            var body = JsonNode.Parse((await Validate(http, live.Query, spec)).Body)!;
            Assert.NotEmpty(EnclaveDrafter.Heed(spec, body["findings"]!.AsArray()));
            EnclaveDrafter.Repair(spec, capabilities);
            (_, errors, _) = await Validate(http, live.Query, spec);
        }

        Assert.True(errors.Count == 0, string.Join("; ", errors));
    }

    // ---- An enclave somebody changed by hand, or saved before GraySpace's rules were kept ----

    private static JsonObject Host(JsonObject spec, Func<JsonObject, bool> which) => spec["hosts"]!.AsArray().OfType<JsonObject>().First(which);
    private static bool Several(JsonObject host) => host["count"] is not null;
    private static bool Controller(JsonObject host) => host["roles"]!.AsArray().Any(r => (string?)r == "ad-dc");

    private static void Domain(JsonObject spec, string domain = "harbor.com", string server = "dns-aws") =>
        spec["dns"]!["domains"]!.AsArray().Add(new JsonObject { ["domain"] = domain, ["hosting_server"] = server });

    private static void Record(JsonObject spec, string name, string host) =>
        spec["dns"]!["records"]!.AsArray().Add(new JsonObject { ["name"] = name, ["type"] = "A", ["host"] = host, ["ttl"] = 300 });

    private static void Certificate(JsonObject spec, string host, string name, string ca = "ca-cyberlock") =>
        spec["tls"]!.AsArray().Add(new JsonObject { ["host"] = host, ["names"] = new JsonArray(name), ["ca"] = ca });

    /// <summary>What goes wrong with the blank scenario's small office, GraySpace's code for it, and whether Mission Control puts it right itself.</summary>
    private static readonly Dictionary<string, (string Code, bool Repaired, Action<JsonObject> Break)> Faults = new()
    {
        ["a host on an image GraySpace doesn't have"] = ("UNKNOWN_IMAGE", true, s => Host(s, _ => true)["image"] = "windows-11"),
        ["a host with no image"] = ("UNKNOWN_IMAGE", true, s => Host(s, _ => true).Remove("image")),
        ["a role GraySpace doesn't have"] = ("UNKNOWN_ROLE", true, s => Host(s, _ => true)["roles"]!.AsArray().Add("sharepoint")),
        ["a domain controller on a container"] = ("INCOMPATIBLE_ROLE", true, s => Host(s, Controller)["image"] = "grayspace-ubuntu-lxc"),
        ["a role on an image set up only by its environment"] = ("INCOMPATIBLE_ROLE", true, s => Host(s, Controller)["image"] = "ghosts-pandora"),
        ["a host on a segment that isn't there"] = ("UNKNOWN_SEGMENT", true, s => Host(s, _ => true)["segment"] = "plant-floor"),
        ["a host on no segment"] = ("INVALID_SPEC", true, s => Host(s, _ => true).Remove("segment")),
        ["600 of a host"] = ("INVALID_SPEC", true, s => Host(s, Several)["count"] = 600),
        ["more of a host than its segment holds"] = ("SEGMENT_FULL", true, s => Host(s, Several)["count"] = 300),
        ["a host named as a copy of another"] = ("DUPLICATE_NAME", true, s => Host(s, h => !Several(h) && !Controller(h))["name"] = EnclaveChecker.Expanded(Host(s, Several))[1]),
        ["a host named as the site's router"] = ("DUPLICATE_NAME", true, s => Host(s, h => !Several(h) && !Controller(h))["name"] = $"{(string)s["sites"]![0]!["name"]!}-edge"),
        ["a domain under a TLD the core doesn't serve"] = ("UNKNOWN_TLD", true, s => { Domain(s, "harbor.zz"); Record(s, "www.harbor.zz", "files01"); }),
        ["a domain on a DNS server the core doesn't have"] = ("UNKNOWN_HOSTING_SERVER", true, s => Domain(s, server: "dns-nowhere")),
        ["a record outside the enclave's domains"] = ("UNKNOWN_DOMAIN", true, s => { Domain(s); Record(s, "www.elsewhere.com", "files01"); }),
        ["a record for a host that isn't there"] = ("UNKNOWN_HOST", true, s => { Domain(s); Record(s, "www.harbor.com", "web01"); }),
        ["a record naming a host that is several"] = ("UNKNOWN_HOST", true, s => { Domain(s); Record(s, "ws.harbor.com", (string)Host(s, Several)["name"]!); }),
        ["a certificate from a CA the core doesn't have"] = ("UNKNOWN_CA", true, s => { Domain(s); Record(s, "www.harbor.com", "files01"); Certificate(s, "files01", "www.harbor.com", "ca-letsencrypt"); }),
        ["two certificates for one host"] = ("DUPLICATE_NAME", true, s => { Domain(s); Record(s, "www.harbor.com", "files01"); Record(s, "files.harbor.com", "files01");
            Certificate(s, "files01", "www.harbor.com"); Certificate(s, "files01", "files.harbor.com"); }),
        ["a role without the settings it needs"] = ("MISSING_ROLE_VAR", true, s => s["role_vars"] = new JsonObject()),
        ["names written for people"] = ("INVALID_SPEC", true, s => s["sites"]![0]!["name"] = "Head Office (Main St.)"),
        ["a site with no segment"] = ("INVALID_SPEC", true, s => s["sites"]!.AsArray().Add(new JsonObject { ["name"] = "annex", ["attach"] = new JsonObject { ["isp"] = "NTT" }, ["segments"] = new JsonArray() })),
        // What only the author can settle: Mission Control says so and sends nothing.
        ["a site attached to an ISP the core doesn't have"] = ("UNKNOWN_ROUTER", false, s => s["sites"]![0]!["attach"] = new JsonObject { ["isp"] = "Comcast" }),
        ["a site attached nowhere"] = ("INVALID_SPEC", false, s => s["sites"]![0]!["attach"] = new JsonObject()),
        ["a hostname prefix GraySpace won't take"] = ("INVALID_SPEC", false, s => s["prefix"] = "Harbor-1"),
        ["no site"] = ("NO_SITE", false, s => { s["sites"] = new JsonArray(); s["hosts"] = new JsonArray(); })
    };

    public static TheoryData<string> FaultNames => new(Faults.Keys);

    private static JsonObject Broken(string fault, JsonObject capabilities, JsonArray points)
    {
        var spec = Drafted(Doc().ToJsonString(), capabilities, points);
        Faults[fault].Break(spec);
        return spec;
    }

    [Fact]
    public void Internet_hosts_without_a_site_are_refused_as_no_site()
    {
        var capabilities = Capabilities();
        var spec = Drafted(Doc().ToJsonString(), capabilities, AttachmentPoints());
        spec["sites"] = new JsonArray();
        spec["hosts"] = new JsonArray(new JsonObject { ["name"] = "news", ["internet"] = new JsonObject { ["isp"] = "Lumen" }, ["image"] = "ghosts-pandora" });

        Assert.Contains(EnclaveChecker.Problems(spec, capabilities), p => p.Code == "NO_SITE" && p.Path == "sites");
    }

    [Theory]
    [MemberData(nameof(FaultNames))]
    public void An_enclave_GraySpace_would_refuse_is_caught_before_it_is_sent_and_put_right_where_that_takes_no_decision(string fault)
    {
        var capabilities = Capabilities();
        var spec = Broken(fault, capabilities, AttachmentPoints());
        var (code, repaired, _) = Faults[fault];

        // As it stands, Mission Control knows GraySpace would refuse it, and by which rule.
        Assert.Contains(EnclaveChecker.Problems(spec, capabilities), p => p.Code == code);

        var repairs = EnclaveDrafter.Repair(spec, capabilities);
        var left = EnclaveChecker.Problems(spec, capabilities);
        if (!repaired)
        {
            // Not Mission Control's to decide: it is still refused, so it isn't sent.
            Assert.Contains(left, p => p.Code == code);
            return;
        }
        Assert.NotEmpty(repairs);
        Assert.True(left.Count == 0, $"{fault}: still refused after repair:\n{string.Join('\n', left.Select(p => $"{p.Code} {p.Path}: {p.Message}"))}");
        using var json = JsonDocument.Parse(spec.ToJsonString());
        Assert.True(EnclaveSchema.Evaluate(json.RootElement).IsValid, $"{fault}: not GraySpace's enclave schema after repair:\n{spec.ToJsonString()}");
        Assert.Empty(EnclaveDrafter.Repair(spec, capabilities));
    }

    /// <summary>Mission Control's copy of GraySpace's rules is checked against GraySpace: it refuses what Mission Control says it will, and takes what Mission Control repaired.</summary>
    [Theory]
    [MemberData(nameof(FaultNames))]
    public async Task GraySpace_itself_refuses_what_Mission_Control_refuses_and_takes_what_it_repaired(string fault)
    {
        if (Live() is not { } live)
            return;
        using var http = live.Http;
        var capabilities = (await http.GetFromJsonAsync<JsonObject>($"capabilities?{live.Target}"))!;
        var points = (await http.GetFromJsonAsync<JsonArray>($"attachment-points?{live.Target}"))!;
        var spec = Broken(fault, capabilities, points);
        var (code, repaired, _) = Faults[fault];

        var (status, errors, body) = await Validate(http, live.Query, spec);
        // Refused outright (the spec isn't one at all) or found unbuildable by the same rule.
        Assert.True(status == 422 || errors.Any(e => e.StartsWith(code + " ")), $"{fault}: GraySpace took what Mission Control refuses as {code}: {body}");

        if (!repaired)
            return;
        EnclaveDrafter.Repair(spec, capabilities);
        (status, errors, body) = await Validate(http, live.Query, spec);
        Assert.True(status == 200 && errors.Count == 0, $"{fault}: GraySpace can't build the repaired enclave ({status}): {string.Join("; ", errors)} {(status == 200 ? "" : body)}\n{spec.ToJsonString()}");
    }

    private static (HttpClient Http, string Target, string Query)? Live()
    {
        if (Environment.GetEnvironmentVariable("GRAYSPACE_LIVE_URL") is not { Length: > 0 } url)
            return null;
        var http = new HttpClient { BaseAddress = new Uri(url.TrimEnd('/') + "/api/v1/"), Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Environment.GetEnvironmentVariable("GRAYSPACE_LIVE_TOKEN") ?? "dev-token");
        var version = Uri.EscapeDataString(Environment.GetEnvironmentVariable("GRAYSPACE_LIVE_CORE") ?? "grayspace/2026.11");
        return (http, $"version={version}&scope=tier1", $"core={version}&scope=tier1");
    }

    private static async Task<(int Status, List<string> Errors, string Body)> Validate(HttpClient http, string query, JsonObject spec)
    {
        var answer = await http.PostAsJsonAsync($"enclaves/harbor-blackout/validate?{query}", spec);
        var body = await answer.Content.ReadAsStringAsync();
        var errors = answer.IsSuccessStatusCode
            ? (JsonNode.Parse(body)!["findings"] as JsonArray ?? []).Where(f => (string?)f!["severity"] == "error").Select(f => $"{(string?)f!["code"]} {(string?)f["path"]}: {(string?)f["message"]}").ToList()
            : [];
        return ((int)answer.StatusCode, errors, body);
    }
}
