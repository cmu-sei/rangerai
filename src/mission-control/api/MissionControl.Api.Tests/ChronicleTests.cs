// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using MissionControl.Api.Domain;
using static MissionControl.Api.Tests.TestApi;

namespace MissionControl.Api.Tests;

/// <summary>Publishing to the Chronicle, drafting the enclave from the network answers, and relaying what GraySpace built.</summary>
public class ChronicleTests
{
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    private static readonly JsonObject Salt = JsonNode.Parse(Fixture("salt-lantern.answers.json"))!.AsObject();
    private static JsonObject Capabilities() => JsonNode.Parse(Fixture("grayspace-capabilities.json"))!.AsObject();
    private static JsonArray AttachmentPoints() => JsonNode.Parse(Fixture("grayspace-attachment-points.json"))!.AsArray();

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>Stands in for GraySpace at http://gs.test:8000/deployments/abc: answers "METHOD /path?query" as told.</summary>
    private sealed class FakeGraySpace : HttpMessageHandler
    {
        public const string Base = "/deployments/abc/api/v1";
        public Dictionary<string, Func<HttpResponseMessage>> Routes { get; } = new()
        {
            ["GET /api/v1/deployments/abc"] = () => Json("""{"id":"abc"}"""),
            [$"GET {Base}/capabilities"] = () => Json(Capabilities().ToJsonString()),
            [$"GET {Base}/attachment-points"] = () => Json(AttachmentPoints().ToJsonString())
        };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(Routes.TryGetValue($"{request.Method.Method} {request.RequestUri!.PathAndQuery}", out var answer) ? answer() : Json("""{"detail":"Not Found"}""", HttpStatusCode.NotFound));
    }

    private static WebApplicationFactory<Program> With(ApiFactory factory, FakeChronicle chronicle, FakeGraySpace? grayspace = null) =>
        factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddHttpClient("chronicle").ConfigurePrimaryHttpMessageHandler(() => chronicle);
            s.AddHttpClient("grayspace").ConfigurePrimaryHttpMessageHandler(() => grayspace ?? new FakeGraySpace());
        }));

    private static HttpClient Client(WebApplicationFactory<Program> app, bool agent = false)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Add("X-Forwarded-User", "dev");
        if (agent)
            client.DefaultRequestHeaders.Add("X-Via", "agent");
        return client;
    }

    /// <summary>SALT LANTERN, every question answered as the designer, the summary drafted, and GraySpace connected.</summary>
    private static async Task<(HttpClient Client, int Scenario)> SaltLantern(ApiFactory factory, WebApplicationFactory<Program> app)
    {
        var client = Client(app);
        (await client.PutAsJsonAsync("/api/grayspace", new { url = "http://gs.test:8000/deployments/abc", token = "t" })).EnsureSuccessStatusCode();
        var id = await CreateScenario(client, "SALT LANTERN", SmallUnitType);
        SetStage(factory, id, 4);
        foreach (var (question, value) in Salt["answers"]!.AsObject())
            if (question != "exerciseName")
                (await Put(client, id, question, new { value = value!.DeepClone() })).EnsureSuccessStatusCode();
        (await Draft(client, id, (string)Salt["executiveSummary"]!)).EnsureSuccessStatusCode();
        return (client, id);
    }

    [Fact]
    public void Hosts_services_and_personas_parse_from_the_answers_forms()
    {
        var hosts = WorldParser.Hosts(Salt["answers"]!["hosts"]!.AsArray().Select(h => (string)h!), ["corp-lan", "ot-control", "vendor-dmz"]);
        Assert.Equal(["dc01", "files01", "mail01", "www", "staff-ws", "hmi01", "historian01", "eng-ws01", "jump01"], hosts.Select(h => h.Hostname));
        Assert.Equal(("Mail", "The public website"), (Cap(hosts.Single(h => h.Hostname == "mail01").Role), Cap(hosts.Single(h => h.Hostname == "www").Role)));
        var staff = hosts.Single(h => h.Hostname == "staff-ws");
        Assert.Equal(("host-staff-ws", "Staff workstations", 4, "corp-lan"), (staff.Id, staff.Name, staff.Count, staff.Segment));
        Assert.True(hosts.Single(h => h.Hostname == "hmi01").Virtual);
        Assert.False(hosts.Single(h => h.Hostname == "dc01").Virtual);

        var services = WorldParser.Services(Salt["answers"]!["services"]!.AsArray().Select(s => (string)s!));
        Assert.Contains(services, s => s is { ServiceType: "News website", Address: "www.kessickledger.com", Host: "ledger" });
        Assert.Contains(services, s => s is { ServiceType: "Email", Address: "kbwa.org", Host: "mail01" });
        Assert.Contains(services, s => s is { ServiceType: "Remote access", Address: "remote.kbwa.org", Host: "jump01" });
        Assert.Contains(services, s => s is { ServiceType: "File share", Name: "File share plant-engineering" });

        var dana = WorldParser.Personas(["Dana Whitlock: night-shift plant operator, Kessick Bay Water Authority, twelve years at the plant"], ["Kessick Bay Water Authority", "VOLT HERON"]).Single();
        Assert.Equal(("persona-dana-whitlock", "Dana Whitlock", "Night-shift plant operator", "Kessick Bay Water Authority"), (dana.Id, dana.Name, dana.Role, dana.Organization));
        Assert.Equal("dana.whitlock", WorldParser.Username(dana.Name));

        // Free text that follows no form still becomes one host per line.
        Assert.Equal(["a-big-database-box"], WorldParser.Hosts(["a big database box"], []).Select(h => h.Hostname));

        static string Cap(string s) => char.ToUpperInvariant(s[0]) + s[1..];
    }

    [Theory]
    [InlineData("experiment", "experiment")]
    [InlineData("individual-lab", "training")]
    [InlineData(TestApi.SmallUnitType, "exercise")]
    public async Task A_Chronicle_takes_its_kind_from_the_scenario_type(string scenarioTypeId, string kind)
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, chronicle);
        var client = Client(app);

        await Synced(app, await CreateScenario(client, "Harbor Blackout", scenarioTypeId));

        var record = chronicle.Records["harbor-blackout"];
        Assert.Equal(kind, (string)record["kind"]!);
        Assert.Equal(scenarioTypeId, (string)record["scenarioType"]!["id"]!);
        Assert.Null(record["scenarioType"]!["kind"]);
    }

    [Fact]
    public async Task The_record_names_the_scenarios_members_as_the_records_with_their_rungs()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, chronicle);
        var client = Client(app);
        var id = await CreateScenario(client, "Harbor Blackout");
        foreach (var (user, role) in new[] { ("lee", "Owner"), ("pat", "Editor"), ("ro", "Deployer"), ("sam", "Participant") })
            (await client.PutAsJsonAsync($"/api/scenarios/{id}/members/{user}", new { role })).EnsureSuccessStatusCode();

        await Synced(app, id);

        var members = chronicle.Members["harbor-blackout"].Select(m => ((string)m!["username"]!, (string)m["rung"]!)).ToHashSet();
        // Editors get no rung: an Owner gives them one in Chronicle if they need it.
        Assert.Equal(new HashSet<(string, string)> { ("dev", "designer"), ("lee", "designer"), ("ro", "excon"), ("sam", "participant") }, members);
        Assert.Contains("PUT /api/chronicles/harbor-blackout/members", chronicle.Calls);
    }

    [Theory]
    [InlineData("pool-3f9a1c2b7e", "pool-3f9a1c2b7e")]   // the group's id, as the draft labels a host
    [InlineData("plant operators", "pool-3f9a1c2b7e")]   // its name, as a person types it
    [InlineData("kbwa-staff-ws", null)]                  // no group of the record
    [InlineData("pool-gone", null)]
    public void A_built_hosts_record_names_its_pool_by_id_only_when_its_label_is_one_of_the_records_pools(string label, string? pool)
    {
        var items = new Dictionary<string, JsonObject> { ["pool-3f9a1c2b7e"] = new() { ["kind"] = "personaPool", ["id"] = "pool-3f9a1c2b7e", ["name"] = "Plant operators" } };
        var host = new JsonObject { ["name"] = "ws", ["hostname"] = "ws", ["roles"] = new JsonArray("ghosts-client"), ["labels"] = new JsonObject { ["chronicle.of"] = "host-ws", ["ghosts.pool"] = label } };

        var realization = Infrastructure.AsBuiltRelay.Realization(host, new JsonObject { ["hosts"] = new JsonArray(host.DeepClone()) }, "dep", items);

        Assert.Equal(pool, (string?)realization!["identifiers"]!["pool"]);
    }

    /// <summary>The id of the scenario's one group of simulated users.</summary>
    private static async Task<string> GroupId(HttpClient client, int id) =>
        People.Read((await Progress(client, id))["answered"]!.AsArray().Single(a => (string)a!["id"]! == "personas")!["value"]).Groups.Single().Id;

    [Fact]
    public async Task The_record_is_made_with_the_World_from_the_answers_then_only_what_changed_is_written()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, chronicle);
        var (client, id) = await SaltLantern(factory, app);

        var first = await Synced(app, id);

        Assert.Equal("salt-lantern", first.ChronicleId);
        Assert.Equal("http://localhost:4320/events/salt-lantern", first.Url);
        var entries = first.Entries;
        Assert.Equal(chronicle.Entries("salt-lantern").Count, entries);
        Assert.Equal(2, first.Subscribers);
        var record = chronicle.Records["salt-lantern"];
        Assert.Equal(first.World, record["world"]!.AsArray().Count);
        var dc01 = chronicle.Item("salt-lantern", "host-dc01");
        Assert.Equal(("device", "net-corp-lan"), ((string)dc01["kind"]!, (string)dc01["relatedObjects"]![0]!["objectId"]!));
        var dana = chronicle.Item("salt-lantern", "persona-dana-whitlock");
        Assert.Equal(("org-kessick-bay-water-authority", "dana.whitlock@kbwa.org"), ((string)dana["organizationId"]!, (string)dana["accounts"]![0]!["username"]!));
        Assert.Equal(("Night-shift plant operator", "authored", null), ((string)dana["role"]!, (string)dana["origin"]!, (string?)dana["poolId"]));
        // A group is a pool, with how many people and who they work for: what GHOSTS makes its NPCs from.
        var staff = chronicle.Item("salt-lantern", await GroupId(client, id));
        // Its id says nothing of it: a named person's record and a host's carry it, and participants read those.
        Assert.Matches("^pool-[0-9a-f]{10}$", (string)staff["id"]!);
        Assert.Equal(("personaPool", "Office staff", 4, "Office worker", "org-kessick-bay-water-authority", "excon"),
            ((string)staff["kind"]!, (string)staff["name"]!, (int)staff["count"]!, (string)staff["role"]!, (string)staff["organizationId"]!, (string)staff["visibility"]!));
        Assert.DoesNotContain(record["world"]!.AsArray(), i => (string?)i!["topic"] == "simulatedUsers");
        Assert.Equal(["persona-dana-whitlock"], chronicle.Item("salt-lantern", "pe-e1")["knownBy"]!.AsArray().Select(k => (string)k!));
        Assert.Equal(["org-kessick-valley-ledger"], chronicle.Item("salt-lantern", "pe-e3")["knownBy"]!.AsArray().Select(k => (string)k!));
        Assert.Equal("excon", (string)chronicle.Item("salt-lantern", "gt-gt1")["visibility"]!);
        Assert.All(chronicle.Entries("salt-lantern"), e => Assert.Equal("mission-control", (string)e["author"]!["app"]!));

        // Again, unchanged: nothing new. Then one answer changes: one revise, naming the entry it replaces.
        Assert.Equal(entries, (await Synced(app, id)).Entries);
        var replaced = chronicle.Entries("salt-lantern").Last(e => (string)e["itemId"]! == "audience-3");
        (await Put(client, id, "proficiency", new { value = "New to OT." })).EnsureSuccessStatusCode();
        var changed = await Synced(app, id);

        Assert.Equal(entries + 1, changed.Entries);
        var revise = chronicle.Entries("salt-lantern").Last();
        Assert.Equal(("revise", "audience-3", (string)replaced["id"]!), ((string)revise["op"]!, (string)revise["itemId"]!, (string)revise["revises"]!));
        Assert.Equal("New to OT.", (string)chronicle.Item("salt-lantern", "audience-3")["text"]!);
    }

    [Fact]
    public async Task The_record_registers_a_newsroom_and_the_exercise_control_assistant_but_no_GHOSTS_users()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, chronicle);
        var (client, id) = await SaltLantern(factory, app);
        await Synced(app, id);

        // GHOSTS follows the records and assigns itself its NPCs' events; Mission Control registers no simulated user for it.
        Assert.Equal(["excon-assistant", "pandora-kessick-valley-ledger"], chronicle.Subscribers.Keys.Order());

        var news = chronicle.Subscribers["pandora-kessick-valley-ledger"];
        Assert.Equal(["org-kessick-valley-ledger"], news["viewers"]!.AsArray().Select(v => (string)v!));
        var story = news["agent"]!["output"]!["item"]!;
        Assert.Equal(("content", "pe-e3", "Kessick Valley Ledger", "svc-news-site-www-kessickledger-com"),
            ((string)story["kind"]!, (string)story["plannedEventId"]!, (string)story["attributedTo"]!, (string)story["serviceId"]!));

        var excon = chronicle.Subscribers["excon-assistant"];
        Assert.Equal(("excon", 4), ((string)excon["audience"]!, excon["parts"]!.AsArray().Count));
        Assert.Equal("excon", (string)excon["agent"]!["output"]!["item"]!["visibility"]!);
    }

    [Fact]
    public async Task A_Chronicle_API_without_subscribers_still_takes_the_record()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle { HasSubscribers = false };
        using var app = With(factory, chronicle);
        var (client, id) = await SaltLantern(factory, app);

        var written = await Synced(app, id);

        Assert.Equal((0, true), (written.Subscribers, chronicle.Records.ContainsKey("salt-lantern")));
    }

    [Fact]
    public async Task The_enclave_is_drafted_from_the_network_answers_and_what_GraySpace_offers()
    {
        using var factory = new ApiFactory();
        using var app = With(factory, new FakeChronicle());
        var (client, id) = await SaltLantern(factory, app);

        var spec = (await Body(await client.PostAsync($"/api/scenarios/{id}/enclave/draft", null)))["spec"]!.AsObject();

        Assert.Equal("salt-lantern", (string)spec["slug"]!);
        var sites = spec["sites"]!.AsArray();
        Assert.Equal(["kbwa-corp", "kbwa-plant"], sites.Select(s => (string)s!["name"]!));
        Assert.Equal(["ot-control", "vendor-dmz"], sites[1]!["segments"]!.AsArray().Select(g => (string)g!["name"]!));
        Assert.Equal(("Comcast", "Portland"), ((string)sites[0]!["attach"]!["isp"]!, (string)sites[0]!["attach"]!["location"]!));   // Portland, for the Pacific Northwest
        Assert.Null(sites[0]!["attach"]!["router"]);
        Assert.NotEqual((string)sites[0]!["attach"]!["isp"]!, (string)sites[1]!["attach"]!["isp"]!);

        var hosts = spec["hosts"]!.AsArray().OfType<JsonObject>().ToDictionary(h => (string)h["name"]!);
        Assert.Equal(["dc01", "files01", "mail01", "www", "staff-ws", "hmi01", "historian01", "eng-ws01", "jump01", "ledger", "tidewell-portal"], hosts.Keys);
        Assert.Equal(["ad-dc", "dns"], hosts["dc01"]["roles"]!.AsArray().Select(r => (string)r!));
        // The scenario has one group of simulated users: its machines are labelled with the group's id, which GHOSTS seats by.
        Assert.Equal((4, "ghosts-client", await GroupId(client, id)), ((int)hosts["staff-ws"]["count"]!, (string)hosts["staff-ws"]["roles"]![0]!, (string)hosts["staff-ws"]["labels"]!["ghosts.pool"]!));
        Assert.Equal("ubuntu-24.04-vm", (string)hosts["hmi01"]["image"]!);
        Assert.Equal(["mail01", "www", "jump01"], hosts.Values.Where(h => (bool?)h["publish"] == true).Select(h => (string)h["name"]!));
        Assert.Equal(("ghosts-pandora", "svc-news-site-www-kessickledger-com"), ((string)hosts["ledger"]["image"]!, (string)hosts["ledger"]["labels"]!["chronicle.of"]!));
        Assert.NotNull(hosts["ledger"]["internet"]);
        Assert.All(hosts.Values, h => Assert.Equal("salt-lantern", (string)h["labels"]!["chronicle.id"]!));
        Assert.Equal("host-dc01", (string)hosts["dc01"]["labels"]!["chronicle.of"]!);

        Assert.Equal(["kbwa.org", "kessickledger.com", "tidewellcontrols.com"], spec["dns"]!["domains"]!.AsArray().Select(d => (string)d!["domain"]!));
        Assert.Contains(spec["dns"]!["records"]!.AsArray(), r => (string)r!["type"]! == "MX" && (string)r["name"]! == "kbwa.org");
        Assert.Contains(spec["dns"]!["records"]!.AsArray(), r => (string)r!["name"]! == "remote.kbwa.org" && (string)r["host"]! == "jump01");
        Assert.Equal(["www", "jump01", "ledger", "tidewell-portal"], spec["tls"]!.AsArray().Select(t => (string)t!["host"]!));
        Assert.Equal(("corp.kbwa.org", "KBWA"), ((string)spec["role_vars"]!["ad-dc"]!["realm"]!, (string)spec["role_vars"]!["ad-dc"]!["domain"]!));
        Assert.Equal("plant-engineering", (string)spec["role_vars"]!["file"]!["share_name"]!);

        // The draft is saved: the page reads it back.
        Assert.Equal(11, (await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/enclave"))!["spec"]!["hosts"]!.AsArray().Count);
    }

    [Fact]
    public async Task A_workstation_gets_the_desktop_image_when_GraySpace_offers_one()
    {
        var capabilities = Capabilities();
        capabilities["images"]!.AsArray().Add(JsonNode.Parse("""
            {"name":"grayspace-desktop","type":"lxc","os_family":"ubuntu","features":["desktop"],"description":"Fluxbox desktop over noVNC"}
            """));
        var grayspace = new FakeGraySpace();
        grayspace.Routes[$"GET {FakeGraySpace.Base}/capabilities"] = () => Json(capabilities.ToJsonString());
        using var factory = new ApiFactory();
        using var app = With(factory, new FakeChronicle(), grayspace);
        var (client, id) = await SaltLantern(factory, app);

        var spec = (await Body(await client.PostAsync($"/api/scenarios/{id}/enclave/draft", null)))["spec"]!.AsObject();

        var hosts = spec["hosts"]!.AsArray().OfType<JsonObject>().ToDictionary(h => (string)h["name"]!);
        Assert.Equal(("grayspace-desktop", "ghosts-client"), ((string)hosts["staff-ws"]["image"]!, (string)hosts["staff-ws"]["roles"]![0]!));
        Assert.Equal("ubuntu-24.04-vm", (string)hosts["eng-ws01"]["image"]!);   // an engineering workstation stays a VM
        Assert.NotEqual("grayspace-desktop", (string)hosts["dc01"]["image"]!);
    }

    [Fact]
    public async Task Without_attachment_points_the_draft_attaches_at_the_routers_on_the_map()
    {
        var points = AttachmentPoints();
        var map = new JsonObject
        {
            ["type"] = "FeatureCollection",
            ["features"] = new JsonArray(points.OfType<JsonObject>().Select(p => (JsonNode)new JsonObject
            {
                ["type"] = "Feature",
                ["id"] = (string)p["router"]!,
                ["geometry"] = new JsonObject { ["type"] = "Point", ["coordinates"] = new JsonArray(p["longitude"]!.DeepClone(), p["latitude"]!.DeepClone()) },
                ["properties"] = new JsonObject { ["id"] = (string)p["router"]!, ["kind"] = "router", ["isp"] = (string)p["isp"]!, ["asn"] = p["asn"]!.DeepClone(), ["location"] = (string?)p["location"] }
            }).ToArray())
        };
        var grayspace = new FakeGraySpace();
        grayspace.Routes.Remove($"GET {FakeGraySpace.Base}/attachment-points");
        grayspace.Routes[$"GET {FakeGraySpace.Base}/map"] = () => Json(map.ToJsonString());
        using var factory = new ApiFactory();
        using var app = With(factory, new FakeChronicle(), grayspace);
        var (client, id) = await SaltLantern(factory, app);

        var spec = (await Body(await client.PostAsync($"/api/scenarios/{id}/enclave/draft", null)))["spec"]!.AsObject();

        var site = spec["sites"]![0]!;
        Assert.Equal(("Comcast", "Portland"), ((string)site["attach"]!["isp"]!, (string)site["attach"]!["location"]!));
    }

    [Fact]
    public async Task With_no_network_answers_the_draft_is_a_small_office_ready_to_deploy()
    {
        using var factory = new ApiFactory();
        using var app = With(factory, new FakeChronicle());
        var client = Client(app);
        (await client.PutAsJsonAsync("/api/grayspace", new { url = "http://gs.test:8000/deployments/abc", token = "t" })).EnsureSuccessStatusCode();
        var id = await CreateScenario(client, "Empty", SmallUnitType);

        var response = await client.PostAsync($"/api/scenarios/{id}/enclave/draft", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var spec = JsonNode.Parse(await response.Content.ReadAsStringAsync())!["spec"]!;
        var site = Assert.Single(spec["sites"]!.AsArray())!;
        Assert.Equal("lan", (string)Assert.Single(site["segments"]!.AsArray())!["name"]!);
        var hosts = spec["hosts"]!.AsArray();
        Assert.Equal(3, hosts.Count);
        Assert.All(hosts, h => Assert.Equal("lan", (string)h!["segment"]!));
        Assert.All(hosts, h => Assert.False(string.IsNullOrEmpty((string?)h!["image"])));
        Assert.Contains(hosts, h => (int?)h!["count"] == 2);
    }

    [Fact]
    public async Task A_role_goes_on_an_image_it_runs_on_and_servers_never_on_the_desktop_image()
    {
        var capabilities = JsonNode.Parse("""
            {"images":[{"name":"grayspace-desktop","type":"lxc","os_family":"ubuntu","features":["desktop"]},
                       {"name":"grayspace-rocky-vm","type":"vm","os_family":"rocky","features":[]},
                       {"name":"grayspace-ubuntu-lxc","type":"lxc","os_family":"ubuntu","features":[]},
                       {"name":"grayspace-ubuntu-vm","type":"vm","os_family":"ubuntu","features":[]}],
             "roles":[{"name":"ad-dc","os_families":["ubuntu","debian"],"image_types":["vm"]},{"name":"dns","os_families":["ubuntu"],"image_types":null},
                      {"name":"file","os_families":["ubuntu"],"image_types":null},{"name":"ghosts-client","os_families":["ubuntu"],"image_types":null}]}
            """)!.AsObject();
        var current = new JsonObject { ["slug"] = "beep-boop", ["prefix"] = "beepboop" };

        var spec = EnclaveDrafter.Draft([], current, capabilities, [], new EnclaveDraftOptions());   // a blank scenario: the small office
        await Task.CompletedTask;

        var hosts = spec["hosts"]!.AsArray().ToDictionary(h => (string)h!["name"]!, h => h!);
        Assert.Equal("grayspace-ubuntu-vm", (string)hosts["dc01"]["image"]!);   // ad-dc runs on VMs only
        Assert.Equal(["ad-dc", "dns"], hosts["dc01"]["roles"]!.AsArray().Select(r => (string)r!));
        Assert.Equal("grayspace-ubuntu-lxc", (string)hosts["files01"]["image"]!);
        Assert.Equal("grayspace-desktop", (string)hosts["staff-ws"]["image"]!);   // workstations are what the desktop image is for
        Assert.Equal(["ghosts-client"], hosts["staff-ws"]["roles"]!.AsArray().Select(r => (string)r!));
    }

    [Fact]
    public void An_answer_that_says_there_is_no_network_drafts_the_small_office_not_a_site_named_after_it()
    {
        var doc = JsonNode.Parse("""{"name":"Continent","network":{"segments":["None: no network segments in this tabletop"],"hosts":["N/A"]}}""")!.AsObject();
        var named = JsonNode.Parse("""{"name":"Continent","network":{"segments":["No-fly zone ops: the air cell"],"hosts":[]}}""")!.AsObject();
        var current = new JsonObject { ["slug"] = "continent", ["prefix"] = "continen" };

        var spec = EnclaveDrafter.Draft(doc, current, [], [], new EnclaveDraftOptions());
        var kept = EnclaveDrafter.Draft(named, current.DeepClone().AsObject(), [], [], new EnclaveDraftOptions());

        Assert.Equal("lan", (string)Assert.Single(Assert.Single(spec["sites"]!.AsArray())!["segments"]!.AsArray())!["name"]!);
        Assert.Equal(3, spec["hosts"]!.AsArray().Count);
        Assert.Equal("no-fly-zone-ops", (string)kept["sites"]![0]!["segments"]![0]!["name"]!);   // a real segment whose name starts with No
    }

    [Fact]
    public void Names_written_for_people_become_names_GraySpace_takes_and_what_refers_to_them_follows()
    {
        var spec = JsonNode.Parse("""
            {"sites":[{"name":"KBWA Corp","segments":[{"name":"IT Network"},{"name":"DMZ"}]},{"name":"Plant","segments":[{"name":"it network"}]}],
             "hosts":[{"name":"DC01","segment":"IT Network","image":"x"},{"name":"Jump Host #1","segment":"DMZ","image":"x"},{"name":"files01","segment":"it network","image":"x"}],
             "dns":{"records":[{"name":"dc.kbwa.org","type":"A","host":"DC01"}]},"tls":[{"host":"Jump Host #1","names":["jump.kbwa.org"]}]}
            """)!.AsObject();

        var renamed = EnclaveDrafter.Names(spec);
        var again = EnclaveDrafter.Names(spec);

        var label = new System.Text.RegularExpressions.Regex("^[a-z0-9]([a-z0-9-]*[a-z0-9])?$");
        var segments = spec["sites"]!.AsArray().SelectMany(x => x!["segments"]!.AsArray()).Select(x => (string)x!["name"]!).ToList();
        Assert.Equal(["it-network", "dmz", "it-network-2"], segments);
        Assert.Equal(["kbwa-corp", "plant"], spec["sites"]!.AsArray().Select(x => (string)x!["name"]!));
        Assert.Equal(["dc01", "jump-host-1", "files01"], spec["hosts"]!.AsArray().Select(x => (string)x!["name"]!));
        Assert.All(segments, n => Assert.Matches(label, n));
        Assert.Equal(["it-network", "dmz", "it-network"], spec["hosts"]!.AsArray().Select(x => (string)x!["segment"]!));
        Assert.Equal("dc01", (string)spec["dns"]!["records"]![0]!["host"]!);
        Assert.Equal("jump-host-1", (string)spec["tls"]![0]!["host"]!);
        Assert.NotEmpty(renamed);
        Assert.Empty(again);
    }

    [Fact]
    public void An_enclave_drafted_onto_the_wrong_images_is_repaired_and_one_that_is_right_is_left_alone()
    {
        var capabilities = JsonNode.Parse("""
            {"images":[{"name":"ghosts-pandora","type":"oci","os_family":"oci","features":[]},
                       {"name":"grayspace-desktop","type":"lxc","os_family":"ubuntu","features":["desktop"]},
                       {"name":"grayspace-rocky-vm","type":"vm","os_family":"rocky","features":[]},
                       {"name":"grayspace-ubuntu-lxc","type":"lxc","os_family":"ubuntu","features":[]},
                       {"name":"grayspace-ubuntu-vm","type":"vm","os_family":"ubuntu","features":[]}],
             "roles":[{"name":"ad-dc","os_families":["ubuntu","debian"],"image_types":["vm"]},{"name":"dns","os_families":["ubuntu"],"image_types":null},
                      {"name":"file","os_families":["ubuntu"],"image_types":null},{"name":"ghosts-client","os_families":["ubuntu"],"image_types":null}]}
            """)!.AsObject();
        // As an earlier drafter left it: every host on the desktop image, the domain controller too.
        var spec = JsonNode.Parse("""
            {"hosts":[{"name":"dc01","image":"grayspace-desktop","roles":["ad-dc","dns"]},
                      {"name":"files01","image":"grayspace-desktop","roles":["file"]},
                      {"name":"staff-ws","image":"grayspace-desktop","roles":["ghosts-client"],"count":2}]}
            """)!.AsObject();

        var moved = EnclaveDrafter.Repair(spec, capabilities);
        var again = EnclaveDrafter.Repair(spec, capabilities);

        Assert.Equal("grayspace-ubuntu-vm", (string)spec["hosts"]![0]!["image"]!);
        Assert.Equal("grayspace-desktop", (string)spec["hosts"]![1]!["image"]!);   // it can run there: left as somebody made it
        Assert.Equal("grayspace-desktop", (string)spec["hosts"]![2]!["image"]!);
        Assert.Contains("dc01 moved from grayspace-desktop to grayspace-ubuntu-vm", Assert.Single(moved));
        Assert.Empty(again);
    }

    [Fact]
    public async Task What_GraySpace_builds_is_relayed_to_the_Chronicle_once()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        var grayspace = new FakeGraySpace();
        using var app = With(factory, chronicle, grayspace);
        var (client, id) = await SaltLantern(factory, app);
        await Synced(app, id);
        (await client.PostAsync($"/api/scenarios/{id}/enclave/draft", null)).EnsureSuccessStatusCode();
        var published = chronicle.Entries("salt-lantern").Count;

        const string Base = FakeGraySpace.Base;
        grayspace.Routes[$"PUT {Base}/enclaves/salt-lantern"] = () => Json("""{"slug":"salt-lantern","version":"sha256:abc","created":true,"findings":[]}""");
        grayspace.Routes[$"POST {Base}/instances"] = () => Json("""{"instance":"saltlan","job":{"id":"j1","state":"queued"}}""", HttpStatusCode.Accepted);
        (await client.PostAsJsonAsync($"/api/scenarios/{id}/enclave/instance", new { })).EnsureSuccessStatusCode();

        var building = chronicle.Entries("salt-lantern").Last();
        Assert.Equal(("asBuilt", "dep-grayspace-salt-lantern", "building", "grayspace"),
            ((string)building["part"]!, (string)building["itemId"]!, (string)building["item"]!["state"]!, (string)building["author"]!["app"]!));

        // The job is still running: nothing more. Then it succeeds with the manifest.
        grayspace.Routes[$"GET {Base}/jobs/j1"] = () => Json("""{"id":"j1","kind":"create_instance","state":"running","stage":"apply"}""");
        grayspace.Routes[$"GET {Base}/jobs/j1/log?follow=false"] = () => Json("");
        grayspace.Routes[$"GET {Base}/instances/saltlan"] = () => Json("""{"id":"saltlan","state":"creating","hosts":[]}""");
        (await client.GetAsync($"/api/scenarios/{id}/enclave/instance")).EnsureSuccessStatusCode();
        Assert.Equal(published + 1, chronicle.Entries("salt-lantern").Count);

        grayspace.Routes[$"GET {Base}/jobs/j1"] = () => Json("""{"id":"j1","kind":"create_instance","state":"succeeded","finished":"2026-11-13T12:00:00Z","slice":{"slug":"salt-lantern","version":"sha256:abc"}}""");
        grayspace.Routes[$"GET {Base}/instances/saltlan"] = () => Json("""
            {"id":"saltlan","state":"ready","hosts":[
              {"name":"dc01","hostname":"saltlan-dc01","site":"kbwa-corp","segment":"corp-lan","ip":"192.168.0.10","public_ip":null,"fqdns":[],"labels":{"chronicle.of":"host-dc01"},"image":"ubuntu-22.04-lxc","status":"running"},
              {"name":"www","hostname":"saltlan-www","site":"kbwa-corp","segment":"corp-lan","ip":"192.168.0.13","public_ip":"98.245.128.4","fqdns":["www.kbwa.org"],"labels":{},"image":"ubuntu-22.04-lxc","status":"running"},
              {"name":"staff-ws-01","hostname":"saltlan-staff-ws-01","site":"kbwa-corp","segment":"corp-lan","ip":"192.168.0.14","fqdns":[],"labels":{},"image":"ubuntu-22.04-lxc","status":"running"}]}
            """);
        (await client.GetAsync($"/api/scenarios/{id}/enclave/instance")).EnsureSuccessStatusCode();

        var www = chronicle.Item("salt-lantern", "rz-www");
        Assert.Equal(("host-www", "saltlan-www", "98.245.128.4", "www.kbwa.org"),
            ((string)www["of"]!, (string)www["identifiers"]!["hostname"]!, (string)www["identifiers"]!["publicIp"]!, (string)www["identifiers"]!["fqdn"]!));
        Assert.Equal(("host-staff-ws", "01"), ((string)chronicle.Item("salt-lantern", "rz-staff-ws-01")["of"]!, (string)chronicle.Item("salt-lantern", "rz-staff-ws-01")["identifiers"]!["copy"]!));
        // What runs on it and whose it is, from the enclave: the simulated users' machines say they run a GHOSTS client, for
        // the one group, by an id that doesn't say its name (participants read this).
        Assert.Equal(("ghosts-client", await GroupId(client, id)),
            ((string)chronicle.Item("salt-lantern", "rz-staff-ws-01")["identifiers"]!["roles"]!, (string)chronicle.Item("salt-lantern", "rz-staff-ws-01")["identifiers"]!["pool"]!));
        var ready = chronicle.Entries("salt-lantern").Last();
        Assert.Equal(("revise", "ready", (string)building["id"]!), ((string)ready["op"]!, (string)ready["item"]!["state"]!, (string)ready["revises"]!));
        Assert.Equal(["host-dc01", "host-www", "host-staff-ws"], ready["item"]!["builds"]!.AsArray().Select(b => (string)b!));

        // Following again publishes nothing more.
        var count = chronicle.Entries("salt-lantern").Count;
        (await client.GetAsync($"/api/scenarios/{id}/enclave/instance")).EnsureSuccessStatusCode();
        Assert.Equal(count, chronicle.Entries("salt-lantern").Count);
    }

    [Fact]
    public async Task A_scenario_not_in_Chronicle_yet_relays_nothing()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        var grayspace = new FakeGraySpace();
        using var app = With(factory, chronicle, grayspace);
        var (client, id) = await SaltLantern(factory, app);
        (await client.PostAsync($"/api/scenarios/{id}/enclave/draft", null)).EnsureSuccessStatusCode();
        grayspace.Routes[$"PUT {FakeGraySpace.Base}/enclaves/salt-lantern"] = () => Json("""{"slug":"salt-lantern","version":"sha256:abc"}""");
        grayspace.Routes[$"POST {FakeGraySpace.Base}/instances"] = () => Json("""{"instance":"saltlan","job":{"id":"j1"}}""");

        (await client.PostAsJsonAsync($"/api/scenarios/{id}/enclave/instance", new { })).EnsureSuccessStatusCode();

        Assert.Empty(chronicle.Records);
    }
}
