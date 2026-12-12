// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using MissionControl.Api.Endpoints;
using MissionControl.Api.Infrastructure;
using static MissionControl.Api.Tests.TestApi;

namespace MissionControl.Api.Tests;

/// <summary>Who may do what: app-wide roles, scenario members, and the endpoint table that ties them together.</summary>
public class AccessTests
{
    /// <summary>
    /// Local mode with a user per role: dev (Administrator), lee (Content Developer), ro (Range Operator), and pat and eve
    /// with no role, who get in through memberships only.
    /// </summary>
    private static ApiFactory Factory(string? database = null) => new(database)
    {
        Local = true,
        Roles = new()
        {
            ["lee"] = [AppRoles.ContentDeveloper],
            ["ro"] = [AppRoles.RangeOperator],
            ["pat"] = [],
            ["eve"] = []
        }
    };

    private static Task<HttpResponseMessage> Member(HttpClient client, int id, string username, string role) =>
        client.PutAsJsonAsync($"/api/scenarios/{id}/members/{username}", new { role });

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        response.Content.Headers.ContentLength == 0 ? null : (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync())?["code"];

    private static async Task Refused(HttpResponseMessage response, string code)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(code, await CodeOf(response));
    }

    private static async Task Allowed(HttpResponseMessage response)
    {
        Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        await Task.CompletedTask;
    }

    [Fact]
    public void Every_endpoint_says_what_it_needs_or_that_it_is_open()
    {
        using var factory = new ApiFactory();
        factory.CreateClient();
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api", StringComparison.Ordinal) == true)
            .ToList();
        Assert.True(endpoints.Count > 60, $"Only {endpoints.Count} /api endpoints were found.");
        var unmarked = endpoints
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is null && e.Metadata.GetMetadata<Requirement>() is null)
            .Select(e => $"{string.Join(",", e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [])} {e.RoutePattern.RawText}")
            .ToList();
        Assert.Empty(unmarked);
        // The open ones are exactly these.
        Assert.Equal(["/api/apps", "/api/auth/login", "/api/auth/login", "/api/version"],
            endpoints.Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null).Select(e => e.RoutePattern.RawText!).Order());
    }

    [Fact]
    public async Task Administrator_rows_libraries_scenario_types_plugins_GraySpace_and_users()
    {
        using var factory = Factory();
        var admin = factory.Client();
        var lee = factory.Client("lee");
        var ro = factory.Client("ro");
        foreach (var path in new[] { "/api/admin/libraries", "/api/admin/scenario-types", "/api/users" })
        {
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(path)).StatusCode);
            await Refused(await lee.GetAsync(path), "NOT_ADMIN");
            await Refused(await ro.GetAsync(path), "NOT_ADMIN");
        }
        await Allowed(await admin.PutAsJsonAsync("/api/plugins/cite", new { url = "https://cite.local" }));
        await Refused(await lee.PutAsJsonAsync("/api/plugins/cite", new { url = "https://cite.local" }), "NOT_ADMIN");
        await Refused(await lee.PutAsJsonAsync("/api/grayspace", new { url = "http://gs.invalid", token = "t" }), "NOT_ADMIN");
        await Refused(await lee.GetAsync("/api/grayspace/calls"), "NOT_ADMIN");   // what was said to GraySpace is an administrator's to read
        // The agent acting for an Administrator still doesn't manage the app.
        await Refused(await factory.Client(agent: true).GetAsync("/api/admin/libraries"), "NOT_ADMIN");
    }

    [Fact]
    public async Task Content_Developers_create_scenarios_and_Range_Operators_dont()
    {
        using var factory = Factory();
        var created = await factory.Client("lee").PostAsJsonAsync("/api/scenarios", new { name = "Lee's", scenarioTypeId = TabletopType });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("Owner", (string)(await Body(created))["yourRole"]!);
        await Refused(await factory.Client("ro").PostAsJsonAsync("/api/scenarios", new { name = "Ro's", scenarioTypeId = TabletopType }), "CANNOT_CREATE");
        await Refused(await factory.Client("pat").PostAsJsonAsync("/api/scenarios", new { name = "Pat's", scenarioTypeId = TabletopType }), "CANNOT_CREATE");
    }

    [Fact]
    public async Task The_list_shows_your_scenarios_with_your_role_and_every_one_to_Administrators_and_Range_Operators()
    {
        using var factory = Factory();
        var lee = factory.Client("lee");
        var mine = await CreateScenario(lee, "Mine");
        var theirs = await CreateScenario(factory.Client(), "Theirs");
        await Member(factory.Client(), theirs, "pat", "Participant");

        async Task<Dictionary<int, string?>> List(HttpClient client) =>
            (await client.GetFromJsonAsync<JsonArray>("/api/scenarios"))!.ToDictionary(s => (int)s!["id"]!, s => (string?)s!["yourRole"]);

        Assert.Equal(new Dictionary<int, string?> { [mine] = "Owner" }, await List(lee));
        Assert.Equal(new Dictionary<int, string?> { [theirs] = "Participant" }, await List(factory.Client("pat")));
        Assert.Empty(await List(factory.Client("eve")));
        Assert.Equal(new Dictionary<int, string?> { [mine] = null, [theirs] = null }, await List(factory.Client("ro")));
        Assert.Equal(new Dictionary<int, string?> { [mine] = null, [theirs] = "Owner" }, await List(factory.Client()));
    }

    [Fact]
    public async Task Reading_a_scenario_takes_a_membership_or_Range_Operator()
    {
        using var factory = Factory();
        var id = await CreateScenario(factory.Client("lee"));
        await Member(factory.Client("lee"), id, "pat", "participant");

        var progress = await factory.Client("pat").GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/progress");
        Assert.Equal("Participant", (string)progress!["yourRole"]!);
        await Allowed(await factory.Client("ro").GetAsync($"/api/scenarios/{id}"));
        await Allowed(await factory.Client().GetAsync($"/api/scenarios/{id}/sources"));
        // Someone who may not see it is told exactly what they'd be told if it weren't there, whatever the endpoint needs.
        var eve = factory.Client("eve");
        var missing = await eve.GetAsync("/api/scenarios/999/progress");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        var body = await missing.Content.ReadAsStringAsync();
        foreach (var hidden in new[]
                 {
                     await eve.GetAsync($"/api/scenarios/{id}/progress"),
                     await eve.GetAsync($"/api/scenarios/{id}/members"),
                     await eve.PostAsJsonAsync($"/api/scenarios/{id}/sources/text", new { name = "x", text = "y" }),
                     await eve.PutAsJsonAsync($"/api/scenarios/{id}/name", new { name = "Mine now" }),
                     await eve.DeleteAsync($"/api/scenarios/{id}/enclave/instance")
                 })
        {
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
            Assert.Equal(body.Replace("999", id.ToString()), await hidden.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task Changing_a_scenario_takes_an_Owner_or_Editor()
    {
        using var factory = Factory();
        var id = await CreateScenario(factory.Client("lee"));
        await Member(factory.Client("lee"), id, "pat", "Editor");
        await Member(factory.Client("lee"), id, "eve", "Deployer");

        var source = new { name = "Brief", text = "The harbor." };
        Assert.Equal(HttpStatusCode.Created, (await factory.Client("pat").PostAsJsonAsync($"/api/scenarios/{id}/sources/text", source)).StatusCode);
        await Refused(await factory.Client("eve").PostAsJsonAsync($"/api/scenarios/{id}/sources/text", source), "NOT_AN_EDITOR");
        await Refused(await factory.Client("ro").PostAsJsonAsync($"/api/scenarios/{id}/sources/text", source), "NOT_AN_EDITOR");
        await Allowed(await factory.Client().PostAsJsonAsync($"/api/scenarios/{id}/sources/text", source));
    }

    [Fact]
    public async Task Renaming_archiving_and_members_take_an_Owner()
    {
        using var factory = Factory();
        var id = await CreateScenario(factory.Client("lee"));
        await Member(factory.Client("lee"), id, "pat", "Editor");

        await Refused(await factory.Client("pat").PutAsJsonAsync($"/api/scenarios/{id}/name", new { name = "Renamed" }), "NOT_OWNER");
        await Refused(await Member(factory.Client("pat"), id, "eve", "Editor"), "NOT_OWNER");
        await Refused(await factory.Client("pat").PostAsync($"/api/scenarios/{id}/chronicle", null), "NOT_OWNER");
        Assert.Equal(HttpStatusCode.OK, (await factory.Client("lee").PutAsJsonAsync($"/api/scenarios/{id}/name", new { name = "Renamed" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await factory.Client().PutAsJsonAsync($"/api/scenarios/{id}/archive", new { archived = true })).StatusCode);
    }

    [Fact]
    public async Task Deploying_takes_an_Owner_or_Deployer_or_any_Range_Operator()
    {
        using var factory = Factory();
        var id = await CreateScenario(factory.Client("lee"));
        await Member(factory.Client("lee"), id, "pat", "Editor");
        await Member(factory.Client("lee"), id, "eve", "Deployer");

        await Refused(await factory.Client("pat").DeleteAsync($"/api/scenarios/{id}/enclave/instance"), "NOT_A_DEPLOYER");
        await Refused(await factory.Client("pat").PostAsJsonAsync($"/api/scenarios/{id}/enclave/instance", new { }), "NOT_A_DEPLOYER");
        // A Range Operator isn't a member, and gets past the check to the enclave (there's no GraySpace connected yet).
        foreach (var client in new[] { factory.Client("ro"), factory.Client("eve"), factory.Client("lee") })
            await Allowed(await client.DeleteAsync($"/api/scenarios/{id}/enclave/instance"));
        // And still never through the agent.
        Assert.Equal("AGENT_CANNOT_DEPLOY", await CodeOf(await factory.Client("ro", agent: true).DeleteAsync($"/api/scenarios/{id}/enclave/instance")));
    }

    [Fact]
    public async Task The_model_proxy_is_for_people_who_write_scenarios_or_control_their_executions()
    {
        using var factory = Factory();
        var id = await CreateScenario(factory.Client("lee"));
        var ask = new { model = "fake", messages = new[] { new { role = "user", content = "hi" } } };

        await Refused(await factory.Client("pat").PostAsJsonAsync("/api/model/chat/completions", ask), "CANNOT_USE_MODEL");
        await Refused(await factory.Client("eve").PostAsJsonAsync("/api/model/chat/completions", ask), "CANNOT_USE_MODEL");
        await Member(factory.Client("lee"), id, "pat", "Editor");
        await Allowed(await factory.Client("pat").PostAsJsonAsync("/api/model/chat/completions", ask));
        await Member(factory.Client("lee"), id, "eve", "Participant");
        await Refused(await factory.Client("eve").PostAsJsonAsync("/api/model/chat/completions", ask), "CANNOT_USE_MODEL");
        // Whoever controls executions has the execution's assistant: a Deployer, and a Range Operator anywhere.
        await Member(factory.Client("lee"), id, "eve", "Deployer");
        await Allowed(await factory.Client("eve").PostAsJsonAsync("/api/model/chat/completions", ask));
        await Allowed(await factory.Client("ro").PostAsJsonAsync("/api/model/chat/completions", ask));
        await Allowed(await factory.Client("lee").PostAsJsonAsync("/api/model/chat/completions", ask));
    }

    [Fact]
    public async Task The_agents_placeholder_key_doesnt_stand_in_for_the_persons_session_or_hide_it()
    {
        using var factory = Factory();
        var ask = new { model = "fake", messages = new[] { new { role = "user", content = "hi" } } };
        var placeholder = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "unused");

        // The agent's model client always sends a key; signed in, the session says who asks.
        var lee = factory.Client("lee");
        lee.DefaultRequestHeaders.Authorization = placeholder;
        await Allowed(await lee.PostAsJsonAsync("/api/model/chat/completions", ask));

        // Only for the model: anywhere else a bearer value that is no key is refused, session or not.
        Assert.Equal(HttpStatusCode.Unauthorized, (await lee.PostAsJsonAsync("/api/scenarios", new { name = "x", scenarioTypeId = "tabletop" })).StatusCode);

        // And there the session keeps its cross-site check, since it is the cookie that answers.
        var crossSite = new HttpRequestMessage(HttpMethod.Post, "/api/model/chat/completions") { Content = JsonContent.Create(ask) };
        crossSite.Headers.Add("Sec-Fetch-Site", "same-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await lee.SendAsync(crossSite)).StatusCode);

        // With no session it is just a wrong key.
        var nobody = factory.CreateClient();
        nobody.DefaultRequestHeaders.Authorization = placeholder;
        Assert.Equal(HttpStatusCode.Unauthorized, (await nobody.PostAsJsonAsync("/api/model/chat/completions", ask)).StatusCode);
    }

    [Fact]
    public async Task Members_are_managed_by_Owners_and_the_last_Owner_stays()
    {
        using var factory = Factory();
        var lee = factory.Client("lee");
        var id = await CreateScenario(lee);

        Assert.Equal(HttpStatusCode.OK, (await Member(lee, id, "pat", "Owner")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Member(lee, id, "eve", "Boss")).StatusCode);
        Assert.Equal("AGENT_CANNOT_DECIDE", await CodeOf(await Member(factory.Client("lee", agent: true), id, "eve", "Editor")));
        var members = (await lee.GetFromJsonAsync<JsonArray>($"/api/scenarios/{id}/members"))!
            .Select(m => ((string)m!["username"]!, (string)m["role"]!)).ToList();
        Assert.Equal([("lee", "Owner"), ("pat", "Owner")], members);

        Assert.Equal(HttpStatusCode.NoContent, (await lee.DeleteAsync($"/api/scenarios/{id}/members/pat")).StatusCode);
        Assert.Equal("LAST_OWNER", await CodeOf(await Member(lee, id, "lee", "Editor")));
        Assert.Equal("LAST_OWNER", await CodeOf(await lee.DeleteAsync($"/api/scenarios/{id}/members/lee")));
        Assert.Equal(HttpStatusCode.NotFound, (await lee.DeleteAsync($"/api/scenarios/{id}/members/nobody")).StatusCode);
    }

    [Fact]
    public async Task An_older_file_gets_the_members_table_and_each_scenarios_owner_as_its_first_Owner()
    {
        var database = Path.Combine(Path.GetTempPath(), $"sb-backfill-{Guid.NewGuid():N}.db");
        void On(IWebHostBuilder b) => b.UseSetting("ConnectionStrings:Builder", $"Data Source={database};Pooling=false");
        int id;
        using (var factory = new ApiFactory())
        using (var first = factory.WithWebHostBuilder(On))
            id = await CreateScenario(ApiFactory.SignedIn(first, "sam"));
        // As a file from before memberships: no table at all.
        using (var db = new SqliteConnection($"Data Source={database};Pooling=false"))
        {
            db.Open();
            using var drop = db.CreateCommand();
            drop.CommandText = "DROP TABLE memberships";
            drop.ExecuteNonQuery();
        }
        using (var factory = Factory())
        using (var second = factory.WithWebHostBuilder(On))
        {
            Assert.Empty((await ApiFactory.SignedIn(second, "lee", roles: factory.Roles).GetFromJsonAsync<JsonArray>("/api/scenarios"))!);
            using var scope = second.Services.CreateScope();
            var owner = Assert.Single(await Memberships.Of(scope.ServiceProvider.GetRequiredService<BuilderDb>(), id, CancellationToken.None));
            Assert.Equal(("sam", MembershipRole.Owner), (owner.Username, owner.Role));
        }
        File.Delete(database);
    }

    [Fact]
    public async Task In_None_mode_everyone_is_an_Administrator_and_the_header_only_names_them()
    {
        using var factory = new ApiFactory();
        var lee = factory.Client("lee");
        var me = (await lee.GetFromJsonAsync<JsonObject>("/api/me"))!;
        Assert.True((bool)me["admin"]!);
        Assert.Equal(["Administer", "CreateScenarios", "SeeAllScenarios", "DeployAny"], me["permissions"]!.AsArray().Select(p => (string)p!));
        var id = await CreateScenario(factory.Client("sam"));
        // lee isn't sam's member, but an Administrator changes it anyway; the owner is still sam.
        Assert.Equal(HttpStatusCode.OK, (await lee.PutAsJsonAsync($"/api/scenarios/{id}/name", new { name = "Lee's now" })).StatusCode);
        Assert.Equal("sam", (string)(await lee.GetFromJsonAsync<JsonArray>("/api/scenarios"))!.Single()!["owner"]!);
    }

    [Fact]
    public async Task Me_lists_what_each_role_may_do()
    {
        using var factory = Factory();
        async Task<string[]> Permissions(string user) =>
            [.. (await factory.Client(user).GetFromJsonAsync<JsonObject>("/api/me"))!["permissions"]!.AsArray().Select(p => (string)p!)];

        Assert.Equal(["Administer", "CreateScenarios", "SeeAllScenarios", "DeployAny", "ManageUsers"], await Permissions("dev"));
        Assert.Equal(["CreateScenarios"], await Permissions("lee"));
        Assert.Equal(["SeeAllScenarios", "DeployAny"], await Permissions("ro"));
        Assert.Empty(await Permissions("pat"));
    }
}
