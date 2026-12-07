// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Chronicle.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Chronicle.Api.Tests;

/// <summary>
/// Who may do what, in Local mode: each endpoint with a caller it lets in and one it refuses. Callers are API keys with
/// roles, and keys with no role made members of the sample record.
/// </summary>
public sealed class AccessTests : IDisposable
{
    private const string Record = "harbor-ttx";
    private const string AdminPassword = "first-admin-password";
    private readonly string database = Path.Combine(Path.GetTempPath(), $"chronicle-access-{Guid.NewGuid():N}.db");
    private readonly ApiFactory factory = new();
    private readonly WebApplicationFactory<Program> app;

    private static readonly (string Name, string? Role)[] Keys =
    [
        ("admin-key", AppRoles.Administrator), ("author", AppRoles.ContentDeveloper), ("operator", AppRoles.RangeOperator),
        ("pandora", AppRoles.Integration), ("dana", null), ("lee", null), ("pat", null), ("nobody", null)
    ];

    public AccessTests()
    {
        app = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Chronicle", $"Data Source={database};Pooling=false");
            b.UseSetting("Authorization:Mode", "Local");
            b.UseSetting("Authorization:Local:AdminPassword", AdminPassword);
            for (var i = 0; i < Keys.Length; i++)
            {
                b.UseSetting($"Authorization:ApiKeys:{i}:Name", Keys[i].Name);
                b.UseSetting($"Authorization:ApiKeys:{i}:Key", Key(Keys[i].Name));
                if (Keys[i].Role is { } role)
                    b.UseSetting($"Authorization:ApiKeys:{i}:Roles:0", role);
            }
        });
        app.CreateClient().Dispose();
        var members = app.Services.GetRequiredService<MembershipStore>();
        members.Set(Record, "dana", Chronicle.Audience.Designer);
        members.Set(Record, "lee", Chronicle.Audience.Excon);
        members.Set(Record, "pat", Chronicle.Audience.Participant);
    }

    public void Dispose()
    {
        app.Dispose();
        factory.Dispose();
        File.Delete(database);
    }

    private static string Key(string name) => $"{name}-0123456789abcdef";

    private HttpClient As(string name)
    {
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Key(name));
        return client;
    }

    private static async Task<string?> Code(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())?["code"]?.GetValue<string>();

    private static StringContent Json<T>(T value) => new(ChronicleJson.Serialize(value), Encoding.UTF8, "application/json");

    private static readonly Author Sent = new() { App = "ghosts", Actor = "someone-else", Via = Via.App };

    private static Entry World(string id) =>
        Entry.Add(Record, Part.World, new Fact { Id = id, Text = "a fact" }, Sent, DateTimeOffset.UtcNow);

    private static Entry AsRun(string id) =>
        Entry.Add(Record, Part.AsRun, new Observation { Id = id, At = DateTimeOffset.UtcNow, By = "white-cell", Text = "seen" }, Sent, DateTimeOffset.UtcNow);

    [Fact]
    public void Every_api_endpoint_says_who_may_call_it()
    {
        var endpoints = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.TrimStart('/').StartsWith("api/", StringComparison.Ordinal) == true)
            .ToList();
        Assert.NotEmpty(endpoints);
        var open = endpoints
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is null && !e.Metadata.GetOrderedMetadata<RequiresAttribute>().Any())
            .Select(e => e.DisplayName)
            .ToList();
        Assert.Empty(open);
    }

    [Fact]
    public async Task The_list_shows_only_records_the_caller_has_a_rung_on_with_that_rung()
    {
        async Task<string?> RungIn(string name) =>
            JsonNode.Parse(await As(name).GetStringAsync("/api/chronicles"))!.AsArray()
                .FirstOrDefault(c => (string)c!["id"]! == Record)?["yourRung"]?.GetValue<string>();

        Assert.Equal("designer", await RungIn("admin-key"));
        Assert.Equal("excon", await RungIn("operator"));
        Assert.Equal("excon", await RungIn("lee"));
        Assert.Equal("participant", await RungIn("pat"));
        Assert.Null(await RungIn("nobody"));
        Assert.Null(await RungIn("author"));
    }

    [Fact]
    public async Task A_record_reads_at_the_callers_rung_and_no_higher()
    {
        var lee = await As("lee").GetAsync($"/api/chronicles/{Record}");
        Assert.Equal(HttpStatusCode.OK, lee.StatusCode);
        Assert.Equal("excon", lee.Headers.GetValues(RequiresFilter.RungHeader).Single());
        Assert.Contains("patient-zero", await lee.Content.ReadAsStringAsync());
        Assert.DoesNotContain("patient-zero", await As("pat").GetStringAsync($"/api/chronicles/{Record}"));
        Assert.Equal(HttpStatusCode.OK, (await As("lee").GetAsync($"/api/chronicles/{Record}?audience=participant")).StatusCode);

        var higher = await As("lee").GetAsync($"/api/chronicles/{Record}?audience=designer");
        Assert.Equal(HttpStatusCode.Forbidden, higher.StatusCode);
        Assert.Equal("AUDIENCE_NOT_ALLOWED", await Code(higher));
        // No rung: as if there were no such record.
        Assert.Equal(HttpStatusCode.NotFound, (await As("nobody").GetAsync($"/api/chronicles/{Record}")).StatusCode);
    }

    [Theory]
    [InlineData("entries")]
    [InlineData("entries/1")]
    [InlineData("entries/stream")]
    [InlineData("context")]
    [InlineData("activity")]
    [InlineData("findings")]
    public async Task Every_read_is_capped_at_the_callers_rung(string path)
    {
        var url = $"/api/chronicles/{Record}/{path}";
        using var lee = As("lee");
        if (path == "entries/stream")
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var response = await lee.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        else
            Assert.Equal(HttpStatusCode.OK, (await lee.GetAsync(url)).StatusCode);
        if (path != "findings")
        {
            var refused = await lee.GetAsync($"{url}?audience=designer");
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal("AUDIENCE_NOT_ALLOWED", await Code(refused));
            Assert.Equal(HttpStatusCode.Forbidden, (await As("pat").GetAsync($"{url}?audience=excon")).StatusCode);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await As("nobody").GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Entries_and_context_without_an_audience_are_the_callers_rung()
    {
        var designer = JsonNode.Parse(await As("dana").GetStringAsync($"/api/chronicles/{Record}/entries"))!.AsArray().Count;
        var excon = JsonNode.Parse(await As("lee").GetStringAsync($"/api/chronicles/{Record}/entries"))!.AsArray().Count;
        var participant = JsonNode.Parse(await As("pat").GetStringAsync($"/api/chronicles/{Record}/entries"))!.AsArray().Count;
        Assert.True(designer >= excon && excon > participant, $"{designer} / {excon} / {participant}");
        int Items(string name, string query = "") =>
            (int)JsonNode.Parse(As(name).GetStringAsync($"/api/chronicles/{Record}/context{query}").Result)!["items"]!;
        Assert.Equal(Items("lee", "?audience=excon"), Items("lee"));
        Assert.True(Items("lee") > Items("pat"));
    }

    [Fact]
    public async Task The_live_feed_is_capped_at_the_callers_rung()
    {
        var server = app.Server;
        WebSocketClient Socket(string name)
        {
            var client = server.CreateWebSocketClient();
            client.ConfigureRequest = r => r.Headers.Authorization = $"Bearer {Key(name)}";
            return client;
        }
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        using (var socket = await Socket("lee").ConnectAsync(new Uri(server.BaseAddress, $"api/chronicles/{Record}/live"), cts.Token))
        {
            var buffer = new byte[64 * 1024];
            var hello = await socket.ReceiveAsync(buffer, cts.Token);
            Assert.Equal("excon", (string)JsonNode.Parse(Encoding.UTF8.GetString(buffer, 0, hello.Count))!["audience"]!);
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, cts.Token);
        }
        await Assert.ThrowsAnyAsync<Exception>(() =>
            Socket("lee").ConnectAsync(new Uri(server.BaseAddress, $"api/chronicles/{Record}/live?audience=designer"), cts.Token));
        await Assert.ThrowsAnyAsync<Exception>(() =>
            Socket("nobody").ConnectAsync(new Uri(server.BaseAddress, $"api/chronicles/{Record}/live"), cts.Token));
    }

    [Fact]
    public async Task Starting_a_record_takes_Content_Developer_or_Integration_and_the_person_becomes_its_Designer()
    {
        var mine = ChronicleRecord.Start($"t-{Guid.NewGuid():N}", "Mine", EventKind.Training, DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.Created, (await As("author").PostAsync("/api/chronicles", Json(mine))).StatusCode);
        var members = app.Services.GetRequiredService<MembershipStore>();
        Assert.Equal([new Member("author", Chronicle.Audience.Designer)], members.For(mine.Id));

        var theirs = ChronicleRecord.Start($"t-{Guid.NewGuid():N}", "For someone", EventKind.Training, DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.Created, (await As("pandora").PostAsync("/api/chronicles", Json(theirs))).StatusCode);
        Assert.Empty(members.For(theirs.Id));

        var refused = ChronicleRecord.Start($"t-{Guid.NewGuid():N}", "No", EventKind.Training, DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.Forbidden, (await As("operator").PostAsync("/api/chronicles", Json(refused))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As("lee").PostAsync("/api/chronicles/validate", Json(refused))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await As("author").PostAsync("/api/chronicles/validate", Json(refused))).StatusCode);
    }

    [Fact]
    public async Task An_execution_takes_the_right_to_start_a_record_and_Designer_on_the_scenario()
    {
        Task<HttpResponseMessage> Start(string name, string id) =>
            As(name).PostAsJsonAsync($"/api/chronicles/{Record}/executions", new { id, name = "Run" });
        string NewId() => $"x-{Guid.NewGuid():N}";

        // Members without a role that grants it, and a role that reads every record but starts none.
        Assert.Equal(HttpStatusCode.Forbidden, (await Start("dana", NewId())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Start("lee", NewId())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Start("operator", NewId())).StatusCode);
        // A Content Developer with no rung on the scenario can't see it; with a rung below Designer, can't copy it.
        Assert.Equal(HttpStatusCode.NotFound, (await Start("author", NewId())).StatusCode);
        var members = app.Services.GetRequiredService<MembershipStore>();
        members.Set(Record, "author", Chronicle.Audience.Excon);
        var low = await Start("author", NewId());
        Assert.Equal(HttpStatusCode.Forbidden, low.StatusCode);
        Assert.Equal("NOT_ALLOWED", await Code(low));

        // A Designer who may start records: the scenario's members come along, and the person is a Designer of it.
        members.Set(Record, "author", Chronicle.Audience.Designer);
        var mine = NewId();
        Assert.Equal(HttpStatusCode.Created, (await Start("author", mine)).StatusCode);
        Assert.Equal(
            [new Member("author", Chronicle.Audience.Designer), new Member("dana", Chronicle.Audience.Designer),
             new Member("lee", Chronicle.Audience.Excon), new Member("pat", Chronicle.Audience.Participant)],
            members.For(mine).OrderBy(m => m.Username));

        // An app: the scenario's members, and not the app.
        var theirs = NewId();
        var created = await Start("pandora", theirs);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.DoesNotContain(members.For(theirs), m => m.Username == "pandora");
        Assert.Equal("designer", created.Headers.GetValues(RequiresFilter.RungHeader).Single());
        // The copies keep their authors, whoever started the execution.
        var execution = ChronicleJson.Deserialize<ChronicleRecord>(await created.Content.ReadAsStringAsync());
        Assert.Equal("scenario-builder", execution.History.Single(e => e.ItemId == "pe-phish").Author.App);
        Assert.Equal("participant", (string)JsonNode.Parse(await As("pat").GetStringAsync("/api/chronicles"))!.AsArray()
            .Single(c => (string)c!["id"]! == theirs)!["yourRung"]!);
    }

    [Fact]
    public async Task The_stream_of_records_sends_only_records_the_caller_has_a_rung_on()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        async Task<(List<JsonNode> Listed, StreamReader Reader)> Open(string name)
        {
            var reader = new StreamReader(await As(name).GetStreamAsync("/api/chronicles/stream", cts.Token));
            var listed = new List<JsonNode>();
            var (type, data) = await Sse.Next(reader, cts.Token);
            for (; type == "chronicle"; (type, data) = await Sse.Next(reader, cts.Token))
                listed.Add(JsonNode.Parse(data)!);
            Assert.Equal("ready", type);
            return (listed, reader);
        }

        var (nobodyListed, nobody) = await Open("nobody");
        Assert.Empty(nobodyListed);
        var (patListed, pat) = await Open("pat");
        Assert.Equal([(Record, "participant")], patListed.Select(c => ((string)c["id"]!, (string)c["yourRung"]!)));

        // A record pat holds no rung on is not sent; the execution of pat's scenario is.
        var hidden = ChronicleRecord.Start($"t-{Guid.NewGuid():N}", "Not for pat", EventKind.Training, DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.Created, (await As("pandora").PostAsync("/api/chronicles", Json(hidden))).StatusCode);
        var execution = $"x-{Guid.NewGuid():N}";
        Assert.Equal(HttpStatusCode.Created, (await As("pandora").PostAsJsonAsync($"/api/chronicles/{Record}/executions", new { id = execution })).StatusCode);
        var (heard, data) = await Sse.Next(pat, cts.Token);
        Assert.Equal(("chronicle", execution, "participant"), (heard, (string)JsonNode.Parse(data)!["id"]!, (string)JsonNode.Parse(data)!["yourRung"]!));

        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync("/api/chronicles/stream", HttpCompletionOption.ResponseHeadersRead)).StatusCode);
        nobody.Dispose();
        pat.Dispose();
    }

    [Fact]
    public async Task Designers_write_any_part_Excon_only_as_run_and_lessons_and_participants_nothing()
    {
        Assert.Equal(HttpStatusCode.Created, (await As("dana").PostAsync($"/api/chronicles/{Record}/entries", Json(World($"w-{Guid.NewGuid():N}")))).StatusCode);

        var world = await As("lee").PostAsync($"/api/chronicles/{Record}/entries", Json(World($"w-{Guid.NewGuid():N}")));
        Assert.Equal(HttpStatusCode.Forbidden, world.StatusCode);
        Assert.Equal("PART_NOT_ALLOWED", await Code(world));
        Assert.Equal(HttpStatusCode.Created, (await As("lee").PostAsync($"/api/chronicles/{Record}/entries", Json(AsRun($"o-{Guid.NewGuid():N}")))).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await As("pat").PostAsync($"/api/chronicles/{Record}/entries", Json(AsRun($"o-{Guid.NewGuid():N}")))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await As("nobody").PostAsync($"/api/chronicles/{Record}/entries", Json(AsRun($"o-{Guid.NewGuid():N}")))).StatusCode);
    }

    [Fact]
    public async Task A_persons_entry_is_authored_by_them_and_only_an_app_names_the_author()
    {
        var person = await As("lee").PostAsync($"/api/chronicles/{Record}/entries", Json(AsRun($"o-{Guid.NewGuid():N}")));
        var author = JsonNode.Parse(await person.Content.ReadAsStringAsync())!["author"]!;
        Assert.Equal("lee", (string)author["actor"]!);
        Assert.Equal("person", (string)author["via"]!);
        Assert.Equal("chronicle", (string)author["app"]!);

        var agent = As("lee");
        agent.DefaultRequestHeaders.Add("X-Via", "agent");
        var byAgent = JsonNode.Parse(await (await agent.PostAsync($"/api/chronicles/{Record}/entries", Json(AsRun($"o-{Guid.NewGuid():N}")))).Content.ReadAsStringAsync())!;
        Assert.Equal("agent", (string)byAgent["author"]!["via"]!);
        Assert.Equal("lee", (string)byAgent["author"]!["actor"]!);

        var app = JsonNode.Parse(await (await As("pandora").PostAsync($"/api/chronicles/{Record}/entries", Json(World($"w-{Guid.NewGuid():N}")))).Content.ReadAsStringAsync())!;
        Assert.Equal("someone-else", (string)app["author"]!["actor"]!);
        Assert.Equal("app", (string)app["author"]!["via"]!);
        // The app that sent it, not the one it claims.
        Assert.Equal("pandora", (string)app["author"]!["app"]!);
    }

    [Fact]
    public async Task Activity_is_reported_by_Excon_and_up()
    {
        var post = new { source = "ghosts", kind = "browse", text = "a page" };
        Assert.Equal(HttpStatusCode.Created, (await As("lee").PostAsJsonAsync($"/api/chronicles/{Record}/activity", post)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await As("operator").PostAsJsonAsync($"/api/chronicles/{Record}/activity", post)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As("pat").PostAsJsonAsync($"/api/chronicles/{Record}/activity", post)).StatusCode);
    }

    [Fact]
    public async Task Archiving_and_subscribers_are_for_Designers()
    {
        Assert.Equal(HttpStatusCode.OK, (await As("dana").PutAsJsonAsync($"/api/chronicles/{Record}/archive", new { archived = false })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As("lee").PutAsJsonAsync($"/api/chronicles/{Record}/archive", new { archived = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await As("dana").GetAsync($"/api/chronicles/{Record}/subscribers")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As("lee").GetAsync($"/api/chronicles/{Record}/subscribers")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As("operator").DeleteAsync($"/api/chronicles/{Record}/subscribers/x")).StatusCode);
    }

    [Fact]
    public async Task Designers_manage_members_and_a_record_keeps_a_Designer()
    {
        var url = $"/api/chronicles/{Record}/members";
        Assert.Equal(HttpStatusCode.Forbidden, (await As("lee").GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As("lee").PutAsJsonAsync($"{url}/lee", new { rung = "designer" })).StatusCode);

        var dana = As("dana");
        var list = JsonNode.Parse(await dana.GetStringAsync(url))!.AsArray();
        Assert.Equal(["dana", "lee", "pat"], list.Select(m => (string)m!["username"]!));
        Assert.Equal("designer", (string)list[0]!["rung"]!);

        Assert.Equal(HttpStatusCode.OK, (await dana.PutAsJsonAsync($"{url}/nobody", new { rung = "participant" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await As("nobody").GetAsync($"/api/chronicles/{Record}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await dana.DeleteAsync($"{url}/nobody")).StatusCode);

        var last = await dana.DeleteAsync($"{url}/dana");
        Assert.Equal(HttpStatusCode.Conflict, last.StatusCode);
        Assert.Equal("LAST_DESIGNER", await Code(last));
        Assert.Equal("LAST_DESIGNER", await Code(await dana.PutAsJsonAsync($"{url}/dana", new { rung = "excon" })));

        var none = await dana.PutAsJsonAsync(url, new[] { new { username = "lee", rung = "excon" } });
        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        Assert.Equal("NO_DESIGNER", await Code(none));

        // The contract apps use to name the people they publish for.
        var replaced = await As("pandora").PutAsJsonAsync(url, new[]
        {
            new { username = "Owner1", rung = "designer" }, new { username = "deployer1", rung = "excon" }, new { username = "player1", rung = "participant" }
        });
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        Assert.Equal(["Owner1", "deployer1", "player1"], JsonNode.Parse(await replaced.Content.ReadAsStringAsync())!.AsArray().Select(m => (string)m!["username"]!));
        Assert.Equal(HttpStatusCode.NotFound, (await dana.GetAsync($"/api/chronicles/{Record}")).StatusCode);
    }

    [Fact]
    public async Task Me_lists_the_permissions_of_the_callers_roles()
    {
        async Task<IEnumerable<string>> Of(string name) =>
            JsonNode.Parse(await As(name).GetStringAsync("/api/me"))!["permissions"]!.AsArray().Select(p => (string)p!);

        Assert.Equal(["CreateRecords", "ManageUsers", "ReadAllRecords"], await Of("admin-key"));
        Assert.Equal(["CreateRecords"], await Of("author"));
        Assert.Equal(["ReadAllRecords"], await Of("operator"));
        Assert.Equal(["CreateRecords", "PublishEntries", "ReadAllRecords"], await Of("pandora"));
        Assert.Empty(await Of("lee"));
    }

    [Fact]
    public async Task The_published_schema_is_open()
    {
        var anonymous = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/api/schema/entry")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/chronicles")).StatusCode);
    }

    [Fact]
    public async Task Administrators_manage_users_and_one_enabled_Administrator_always_stays()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await As("author").GetAsync("/api/users")).StatusCode);
        var admin = As("admin-key");
        Assert.Equal(["admin"], JsonNode.Parse(await admin.GetStringAsync("/api/users"))!.AsArray().Select(u => (string)u!["username"]!));

        var created = await admin.PostAsJsonAsync("/api/users", new { username = "kim", password = "kims-password", roles = new[] { "content developer" } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(["Content Developer"], JsonNode.Parse(await created.Content.ReadAsStringAsync())!["roles"]!.AsArray().Select(r => (string)r!));
        Assert.Equal("USER_EXISTS", await Code(await admin.PostAsJsonAsync("/api/users", new { username = "KIM", password = "kims-password" })));
        Assert.Equal("PASSWORD_TOO_SHORT", await Code(await admin.PostAsJsonAsync("/api/users", new { username = "jo", password = "short" })));
        Assert.Equal("BAD_USERNAME", await Code(await admin.PostAsJsonAsync("/api/users", new { username = "a b", password = "long-enough" })));
        Assert.Equal("UNKNOWN_ROLE", await Code(await admin.PostAsJsonAsync("/api/users", new { username = "jo", password = "long-enough", roles = new[] { "Boss" } })));

        Assert.Equal("LAST_ADMINISTRATOR", await Code(await admin.PutAsJsonAsync("/api/users/admin", new { disabled = true })));
        Assert.Equal("LAST_ADMINISTRATOR", await Code(await admin.PutAsJsonAsync("/api/users/admin", new { roles = Array.Empty<string>() })));
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/users/kim", new { roles = new[] { "Administrator" } })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/users/admin", new { disabled = true })).StatusCode);
        Assert.Equal("NOT_FOUND", await Code(await admin.PutAsJsonAsync("/api/users/nobody", new { disabled = true })));
    }

    [Fact]
    public async Task Resetting_a_password_ends_the_users_sessions()
    {
        var admin = As("admin-key");
        await admin.PostAsJsonAsync("/api/users", new { username = "kim", password = "kims-password" });
        var kim = app.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, (await kim.PostAsJsonAsync("/api/auth/login", new { username = "kim", password = "kims-password" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await kim.GetAsync("/api/me")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("/api/users/kim/password", new { password = "a-new-password" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await kim.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await kim.PostAsJsonAsync("/api/auth/login", new { username = "kim", password = "a-new-password" })).StatusCode);
    }

    [Fact]
    public async Task Without_Local_mode_there_are_no_users_to_manage()
    {
        using var none = new ApiFactory();
        var response = await none.CreateClient().GetAsync("/api/users");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("NOT_LOCAL", await Code(response));
    }

    [Fact]
    public async Task BackfillDesigner_gives_records_with_no_members_a_Designer()
    {
        var path = Path.Combine(Path.GetTempPath(), $"chronicle-backfill-{Guid.NewGuid():N}.db");
        using var other = new ApiFactory();
        using var backfilled = other.WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Chronicle", $"Data Source={path};Pooling=false");
            b.UseSetting("Authorization:BackfillDesigner", "morgan");
        });
        backfilled.CreateClient().Dispose();
        Assert.Equal([new Member("morgan", Chronicle.Audience.Designer)], backfilled.Services.GetRequiredService<MembershipStore>().For(Record));
        File.Delete(path);
    }

    [Fact]
    public async Task RecoverAdmin_lets_a_locked_out_or_disabled_admin_back_in()
    {
        var users = app.Services.GetRequiredService<LocalUsers>();
        users.Add("helper", "helpers-password", [AppRoles.Administrator]);
        for (var i = 0; i < 5; i++)
            users.SignIn("admin", "guess");
        Assert.NotNull(users.Find("admin")!.LockedUntil);
        Assert.Equal(UserChange.Done, users.Update("admin", null, [], true));
        app.Dispose();

        using var other = new ApiFactory();
        using var recovered = other.WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Chronicle", $"Data Source={database};Pooling=false");
            b.UseSetting("Authorization:Mode", "Local");
            b.UseSetting("Authorization:Local:AdminPassword", "recovered-password");
            b.UseSetting("Authorization:Local:RecoverAdmin", "true");
        });
        var client = recovered.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/auth/login", new { username = "admin", password = "recovered-password" })).StatusCode);
        Assert.Equal(["Administrator"], JsonNode.Parse(await client.GetStringAsync("/api/me"))!["roles"]!.AsArray().Select(r => (string)r!));
    }
}
