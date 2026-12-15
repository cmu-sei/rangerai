// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using MissionControl.Api.Domain;
using static MissionControl.Api.Tests.TestApi;

namespace MissionControl.Api.Tests;

/// <summary>The ATT&amp;CK index built into the API, the technique lookup, and what a bad id never becomes in Chronicle.</summary>
public class AttackIndexTests
{
    private static async Task<JsonArray> Lookup(HttpClient client, string q) =>
        (await client.GetFromJsonAsync<JsonObject>($"/api/attack/techniques?q={Uri.EscapeDataString(q)}"))!["techniques"]!.AsArray();

    [Fact]
    public void Index_records_its_source_commit()
    {
        var index = AttackIndex.Default;

        Assert.Matches("^[0-9a-f]{40}$", index.SourceCommit);
        Assert.NotNull(index.SourceDate);
        Assert.NotNull(index.BuiltAt);
        // Enterprise, ICS and mobile, with what MITRE has withdrawn kept and flagged.
        Assert.True(index.Techniques.Count > 1000);
        Assert.Contains(index.Techniques, t => t.Domains.Contains("ics"));
        Assert.Contains(index.Techniques, t => t.Domains.Contains("mobile"));
        Assert.Equal(("Phishing", false, false), (index.Find("t1566")!.Name, index.Find("T1566")!.Revoked, index.Find("T1566")!.Deprecated));
        Assert.True(index.Find("T1192")!.Revoked);
        Assert.Null(index.Find("T9999"));
    }

    [Fact]
    public async Task Exact_id_comes_first()
    {
        using var factory = new ApiFactory();
        var client = factory.Client();

        // The id itself, then its sub-techniques: ids that start with it.
        var byId = await Lookup(client, "t1566");
        Assert.Equal("T1566", (string)byId[0]!["id"]!);
        Assert.Equal("Phishing", (string)byId[0]!["name"]!);
        Assert.Equal(["enterprise"], byId[0]!["domains"]!.AsArray().Select(d => (string)d!));
        Assert.All(byId.Skip(1), t => Assert.StartsWith("T1566.", (string)t!["id"]!));

        // By name: the technique named so, before names that only contain the words.
        var byName = await Lookup(client, "  phishing ");
        Assert.Equal("T1566", (string)byName[0]!["id"]!);
        Assert.Contains(byName, t => (string)t!["name"]! == "Spearphishing Link");
        Assert.Contains(await Lookup(client, "lsass memory"), t => (string)t!["id"]! == "T1003.001");
        Assert.Empty(await Lookup(client, "no such technique at all"));
    }

    [Fact]
    public async Task Revoked_techniques_are_returned_with_their_flag()
    {
        using var factory = new ApiFactory();
        var client = factory.Client(agent: true);   // it only reads, so the agent may

        var revoked = (await Lookup(client, "T1192"))[0]!;
        Assert.Equal(("Spearphishing Link", true), ((string)revoked["name"]!, (bool)revoked["revoked"]!));
        // By name, the one still in use comes before the one MITRE revoked.
        var named = (await Lookup(client, "Spearphishing Link")).Select(t => ((string)t!["id"]!, (bool)t["revoked"]!)).ToList();
        Assert.Equal(("T1566.002", false), named[0]);
        Assert.Contains(("T1192", true), named);
    }

    [Fact]
    public async Task A_lookup_needs_a_query_and_says_which_build_of_attack_it_read()
    {
        using var factory = new ApiFactory();
        var client = factory.Client();

        var empty = await client.GetAsync("/api/attack/techniques?q=");
        Assert.Equal((HttpStatusCode.BadRequest, "QUERY_REQUIRED"), (empty.StatusCode, await Code(empty)));
        var answer = (await client.GetFromJsonAsync<JsonObject>("/api/attack/techniques?q=T1&limit=3"))!;
        Assert.Equal(3, answer["techniques"]!.AsArray().Count);
        Assert.Equal(AttackIndex.Default.SourceCommit, (string)answer["sourceCommit"]!);
    }

    [Fact]
    public void An_unknown_or_revoked_id_is_never_published_as_a_fact()
    {
        var doc = JsonNode.Parse("""
            {"name":"Harbor Blackout","scenario":{"attackTechniques":[
              {"text":"T1566 Phishing","visibility":"excon"},{"text":"T9999 Made Up","visibility":"excon"},
              {"text":"T1192 Spearphishing Link","visibility":"excon"},{"text":"credential theft","visibility":"excon"},
              {"text":"Spearphishing (T9999)","visibility":"excon"},{"text":"MITRE T9999 Foo","visibility":"excon"},{"text":"T1566, T9999","visibility":"excon"},
              {"text":"LSASS Memory (t1003.001)","visibility":"excon"}]},
             "decisions":[]}
            """)!.AsObject();

        var record = ChronicleRecordBuilder.Build(doc, "harbor-blackout", "dev", DateTime.UtcNow, DateTime.UtcNow);

        var facts = record["world"]!.AsArray().Where(i => (string?)i!["topic"] == "attackTechnique").Select(i => (string)i!["text"]!);
        // What its author wrote without an id is still theirs to publish; the findings say it has none.
        // An id that ATT&CK doesn't have keeps its item out wherever in the item it is.
        Assert.Equal(["T1566 Phishing", "credential theft", "LSASS Memory (t1003.001)"], facts);
    }
}
