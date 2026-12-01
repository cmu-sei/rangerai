// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Tests;

/// <summary>Authorization:Mode, its defaults and startup failures, and Local mode's own users.</summary>
public class AuthModeTests
{
    private const string AdminPassword = "first-admin-password";

    [Theory]
    [InlineData(null, null, null, AuthMode.None)]
    [InlineData(null, null, "https://keycloak.example/realms/crucible", AuthMode.Keycloak)]
    [InlineData(null, "false", "https://keycloak.example/realms/crucible", AuthMode.None)]
    [InlineData(null, "true", null, AuthMode.Keycloak)]
    [InlineData("local", null, null, AuthMode.Local)]
    [InlineData(" Keycloak ", null, null, AuthMode.Keycloak)]
    [InlineData("NONE", "true", "https://keycloak.example/realms/crucible", AuthMode.None)]
    [InlineData("Local", "true", "https://keycloak.example/realms/crucible", AuthMode.Local)]
    public void The_mode_is_Mode_else_the_Enabled_alias_else_whether_there_is_an_Authority(
        string? mode, string? enabled, string? authority, AuthMode expected) =>
        Assert.Equal(expected, new LoginOptions { Mode = mode, Enabled = enabled is null ? null : bool.Parse(enabled), Authority = authority }.CurrentMode);

    [Theory]
    [InlineData("Open")]
    [InlineData("1")]
    [InlineData("Keycloak,Local")]
    public void An_unknown_mode_stops_at_startup(string mode)
    {
        using var factory = new ApiFactory();
        using var app = factory.WithWebHostBuilder(b => b.UseSetting("Authorization:Mode", mode));
        var error = Assert.Throws<InvalidOperationException>(() => app.CreateClient());
        Assert.Contains("Authorization:Mode", error.Message);
    }

    [Fact]
    public void Keycloak_mode_without_an_authority_stops_at_startup()
    {
        using var factory = new ApiFactory();
        using var app = factory.WithWebHostBuilder(b => b.UseSetting("Authorization:Mode", "Keycloak"));
        var error = Assert.Throws<InvalidOperationException>(() => app.CreateClient());
        Assert.Contains("Authorization:Authority", error.Message);
    }

    [Fact]
    public void Local_mode_with_no_users_and_no_admin_password_stops_at_startup()
    {
        using var factory = new ApiFactory();
        using var app = factory.WithWebHostBuilder(b => b.UseSetting("Authorization:Mode", "Local"));
        var error = Assert.Throws<InvalidOperationException>(() => app.CreateClient());
        Assert.Contains("Authorization:Local:AdminPassword", error.Message);
    }

    [Theory]
    [InlineData("", "a-key-long-enough-1234", "Integration", "Name")]
    [InlineData("pandora", "short", "Integration", "Key")]
    [InlineData("pandora", "a-key-long-enough-1234", "Superuser", "Roles")]
    public void A_misconfigured_API_key_stops_at_startup(string name, string key, string role, string expected)
    {
        using var factory = new ApiFactory();
        using var app = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Authorization:Mode", "Local");
            b.UseSetting("Authorization:Local:AdminPassword", AdminPassword);
            b.UseSetting("Authorization:ApiKeys:0:Name", name);
            b.UseSetting("Authorization:ApiKeys:0:Key", key);
            b.UseSetting("Authorization:ApiKeys:0:Roles:0", role);
        });
        var error = Assert.Throws<InvalidOperationException>(() => app.CreateClient());
        Assert.Contains($"Authorization:ApiKeys:0:{expected}", error.Message);
    }

    /// <summary>The API in Local mode, on <paramref name="database"/> (a fresh file unless given).</summary>
    private static WebApplicationFactory<Program> Local(ApiFactory factory, string database, string? adminPassword = AdminPassword) =>
        factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Builder", $"Data Source={database};Pooling=false");
            b.UseSetting("Authorization:Mode", "Local");
            if (adminPassword is not null)
                b.UseSetting("Authorization:Local:AdminPassword", adminPassword);
            b.UseSetting("Authorization:ApiKeys:0:Name", "mcp");
            b.UseSetting("Authorization:ApiKeys:0:Key", "mcp-key-0123456789abcdef");
            b.UseSetting("Authorization:ApiKeys:0:Roles:0", "Content Developer");
            b.UseSetting("Admins:0", "admin");
        });

    private static string NewDatabase() => Path.Combine(Path.GetTempPath(), $"sb-local-{Guid.NewGuid():N}.db");

    private static HttpClient Client(WebApplicationFactory<Program> app) =>
        app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static Task<HttpResponseMessage> SignIn(HttpClient client, string username, string password) =>
        client.PostAsJsonAsync("/api/auth/login", new { username, password });

    [Fact]
    public async Task Local_mode_signs_the_first_admin_in_with_a_session_cookie()
    {
        var database = NewDatabase();
        using var factory = new ApiFactory();
        using var app = Local(factory, database);
        var client = Client(app);

        var refused = await client.GetAsync("/api/scenarios");
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal("Local", refused.Headers.GetValues(Login.ModeHeader).Single());
        var login = await client.GetAsync("/api/auth/login?returnUrl=%2Fscenarios%2F3");
        Assert.Equal("/login?returnUrl=%2Fscenarios%2F3", login.Headers.Location!.OriginalString);

        Assert.Equal(HttpStatusCode.NoContent, (await SignIn(client, "ADMIN", AdminPassword)).StatusCode);
        var me = JsonNode.Parse(await client.GetStringAsync("/api/me"))!;
        Assert.Equal("admin", (string)me["user"]!);
        Assert.Equal("Local", (string)me["mode"]!);
        Assert.True((bool)me["signedIn"]!);
        Assert.Equal(["Administrator"], me["roles"]!.AsArray().Select(r => (string)r!));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/scenarios")).StatusCode);

        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync("/api/auth/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
        File.Delete(database);
    }

    [Fact]
    public async Task A_Local_users_username_is_the_caller_and_the_Admins_list_matches_it()
    {
        var database = NewDatabase();
        using var factory = new ApiFactory();
        using var app = Local(factory, database);
        app.Services.GetRequiredService<LocalUsers>().Add("pat", "pats-password", []);

        var admin = Client(app);
        admin.DefaultRequestHeaders.Add("X-Forwarded-User", "pat");
        await SignIn(admin, "admin", AdminPassword);
        var me = JsonNode.Parse(await admin.GetStringAsync("/api/me"))!;
        Assert.Equal("admin", (string)me["user"]!);
        Assert.True((bool)me["admin"]!);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/admin/libraries")).StatusCode);

        var pat = Client(app);
        pat.DefaultRequestHeaders.Add("X-Forwarded-User", "admin");
        await SignIn(pat, "Pat", "pats-password");
        me = JsonNode.Parse(await pat.GetStringAsync("/api/me"))!;
        Assert.Equal("pat", (string)me["user"]!);
        Assert.False((bool)me["admin"]!);
        Assert.Equal(HttpStatusCode.Forbidden, (await pat.GetAsync("/api/admin/libraries")).StatusCode);
        File.Delete(database);
    }

    [Fact]
    public async Task A_wrong_password_and_an_unknown_user_are_refused_alike()
    {
        var database = NewDatabase();
        using var factory = new ApiFactory();
        using var app = Local(factory, database);
        var client = Client(app);

        var wrong = await SignIn(client, "admin", "not-the-password");
        var nobody = await SignIn(client, "nobody", "not-the-password");
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, nobody.StatusCode);
        Assert.Equal(await wrong.Content.ReadAsStringAsync(), await nobody.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
        File.Delete(database);
    }

    [Fact]
    public async Task Five_failures_lock_the_user_out_even_with_the_right_password_next()
    {
        var database = NewDatabase();
        using var factory = new ApiFactory();
        using var app = Local(factory, database);
        var client = Client(app);

        for (var i = 0; i < 4; i++)
            await SignIn(client, "admin", "guess");
        // Four failures, then the right password: in, and the count starts again.
        Assert.Equal(HttpStatusCode.NoContent, (await SignIn(client, "admin", AdminPassword)).StatusCode);
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await SignIn(client, "admin", "guess")).StatusCode);
        var locked = await SignIn(client, "admin", AdminPassword);
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
        Assert.Equal("SIGN_IN_FAILED", (string)JsonNode.Parse(await locked.Content.ReadAsStringAsync())!["code"]!);
        Assert.NotNull(app.Services.GetRequiredService<LocalUsers>().Find("admin")!.LockedUntil);
        File.Delete(database);
    }

    [Fact]
    public async Task A_disabled_user_cant_sign_in_and_their_session_ends()
    {
        var database = NewDatabase();
        using var factory = new ApiFactory();
        using var app = Local(factory, database);
        var users = app.Services.GetRequiredService<LocalUsers>();
        users.Add("pat", "pats-password", ["content developer"]);
        var client = Client(app);

        Assert.Equal(HttpStatusCode.NoContent, (await SignIn(client, "pat", "pats-password")).StatusCode);
        Assert.Equal(["Content Developer"], JsonNode.Parse(await client.GetStringAsync("/api/me"))!["roles"]!.AsArray().Select(r => (string)r!));

        users.SetDisabled("pat", true);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignIn(client, "pat", "pats-password")).StatusCode);

        // A removed user's session ends too.
        users.Add("sam", "sams-password", []);
        var sam = Client(app);
        await SignIn(sam, "sam", "sams-password");
        Assert.Equal(HttpStatusCode.OK, (await sam.GetAsync("/api/me")).StatusCode);
        Assert.Equal(UserChange.Done, users.Remove("sam"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await sam.GetAsync("/api/me")).StatusCode);
        File.Delete(database);
    }

    [Fact]
    public async Task A_user_changes_their_own_password()
    {
        var database = NewDatabase();
        using var factory = new ApiFactory();
        using var app = Local(factory, database);
        var client = Client(app);
        await SignIn(client, "admin", AdminPassword);
        var other = Client(app);
        await SignIn(other, "admin", AdminPassword);

        var wrong = await client.PostAsJsonAsync("/api/auth/password", new { currentPassword = "nope", newPassword = "a-new-password" });
        Assert.Equal("WRONG_PASSWORD", (string)JsonNode.Parse(await wrong.Content.ReadAsStringAsync())!["code"]!);
        var tooShort = await client.PostAsJsonAsync("/api/auth/password", new { currentPassword = AdminPassword, newPassword = "short" });
        Assert.Equal("PASSWORD_TOO_SHORT", (string)JsonNode.Parse(await tooShort.Content.ReadAsStringAsync())!["code"]!);
        Assert.Equal(HttpStatusCode.NoContent,
            (await client.PostAsJsonAsync("/api/auth/password", new { currentPassword = AdminPassword, newPassword = "a-new-password" })).StatusCode);

        // This session goes on; the other one has ended.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync("/api/me")).StatusCode);

        var fresh = Client(app);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignIn(fresh, "admin", AdminPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SignIn(fresh, "admin", "a-new-password")).StatusCode);
        File.Delete(database);
    }

    [Fact]
    public async Task The_admin_is_seeded_only_into_an_empty_table()
    {
        var database = NewDatabase();
        using (var factory = new ApiFactory())
        using (var first = Local(factory, database))
            Assert.Equal(HttpStatusCode.NoContent, (await SignIn(Client(first), "admin", AdminPassword)).StatusCode);

        // A new password in config afterwards resets nobody, and no password at all is fine once there are users.
        using (var factory = new ApiFactory())
        using (var second = Local(factory, database, "a-different-password"))
        {
            var client = Client(second);
            Assert.Equal(HttpStatusCode.Unauthorized, (await SignIn(client, "admin", "a-different-password")).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await SignIn(client, "admin", AdminPassword)).StatusCode);
            Assert.Equal(1, second.Services.GetRequiredService<LocalUsers>().Count());
        }
        using (var factory = new ApiFactory())
        using (var third = Local(factory, database, adminPassword: null))
            Assert.Equal(HttpStatusCode.NoContent, (await SignIn(Client(third), "admin", AdminPassword)).StatusCode);
        File.Delete(database);
    }

    [Fact]
    public async Task In_Local_mode_an_app_calls_with_its_API_key_and_nothing_else_gets_in()
    {
        var database = NewDatabase();
        using var factory = new ApiFactory();
        using var app = Local(factory, database);
        var client = Client(app);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "mcp-key-0123456789abcdef");
        var me = JsonNode.Parse(await client.GetStringAsync("/api/me"))!;
        Assert.Equal("mcp", (string)me["user"]!);
        Assert.Equal(["Content Developer"], me["roles"]!.AsArray().Select(r => (string)r!));
        // An API key has no password to change.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.PostAsJsonAsync("/api/auth/password", new { currentPassword = "x", newPassword = "a-new-password" })).StatusCode);

        // A wrong key, and a JWT (which Local mode has no Keycloak to check), get nowhere.
        foreach (var wrong in new[] { "mcp-key-0123456789abcdeX", "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiJhZG1pbiJ9.c2ln" })
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", wrong);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/scenarios")).StatusCode);
        }
        File.Delete(database);
    }

    [Fact]
    public async Task Another_sites_page_cant_write_with_a_real_session_cookie()
    {
        var database = NewDatabase();
        using var factory = new ApiFactory();
        using var app = Local(factory, database);
        var client = Client(app);
        await SignIn(client, "admin", AdminPassword);

        HttpRequestMessage Write(string site)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/scenarios") { Content = JsonContent.Create(new { name = "Harbor", scenarioTypeId = "ttx" }) };
            request.Headers.Add("Sec-Fetch-Site", site);
            return request;
        }
        var refused = await client.SendAsync(Write("cross-site"));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("CROSS_SITE", (string)JsonNode.Parse(await refused.Content.ReadAsStringAsync())!["code"]!);
        Assert.NotEqual(HttpStatusCode.Forbidden, (await client.SendAsync(Write("same-origin"))).StatusCode);
        File.Delete(database);
    }

    [Fact]
    public async Task Another_sites_page_cant_sign_the_browser_in()
    {
        var database = NewDatabase();
        using var factory = new ApiFactory();
        using var app = Local(factory, database);
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { username = "admin", password = AdminPassword })
        };
        request.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(app).SendAsync(request)).StatusCode);
        File.Delete(database);
    }

    [Fact]
    public async Task Without_a_sign_in_me_says_the_mode_is_None_and_password_sign_in_isnt_there()
    {
        using var factory = new ApiFactory();
        var client = factory.CreateClient();
        var me = JsonNode.Parse(await client.GetStringAsync("/api/me"))!;
        Assert.Equal("None", (string)me["mode"]!);
        // In None mode everyone is an Administrator: the header only names them.
        Assert.Equal(["Administrator"], me["roles"]!.AsArray().Select(r => (string)r!));
        Assert.True((bool)me["admin"]!);
        Assert.Equal(HttpStatusCode.NotFound, (await SignIn(client, "admin", AdminPassword)).StatusCode);
    }
}
