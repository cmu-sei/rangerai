// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Tests;

/// <summary>Local mode's users page: an Administrator adds, changes, disables and resets users, and one Administrator always stays.</summary>
public class UsersTests
{
    private static async Task<string?> Code(HttpResponseMessage response) =>
        (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync())?["code"];

    private static Task<HttpResponseMessage> SignIn(HttpClient client, string username, string password) =>
        client.PostAsJsonAsync("/api/auth/login", new { username, password });

    private static HttpClient Anonymous(WebApplicationFactory<Program> app) => app.CreateClient();

    [Fact]
    public async Task An_administrator_adds_a_user_who_then_signs_in_with_their_roles()
    {
        using var factory = new ApiFactory { Local = true };
        var admin = factory.Client();

        var created = await admin.PostAsJsonAsync("/api/users",
            new { username = "pat", password = "pats-password", displayName = "Pat", roles = new[] { "range operator" } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var view = JsonNode.Parse(await created.Content.ReadAsStringAsync())!;
        Assert.Equal(["Range Operator"], view["roles"]!.AsArray().Select(r => (string)r!));
        Assert.Null(view["passwordHash"]);

        Assert.Equal("USER_EXISTS", await Code(await admin.PostAsJsonAsync("/api/users", new { username = "PAT", password = "pats-password" })));
        Assert.Equal("PASSWORD_TOO_SHORT", await Code(await admin.PostAsJsonAsync("/api/users", new { username = "sam", password = "short" })));
        Assert.Equal("BAD_USERNAME", await Code(await admin.PostAsJsonAsync("/api/users", new { username = "s m", password = "sams-password" })));
        Assert.Equal("ROLE_UNKNOWN", await Code(await admin.PostAsJsonAsync("/api/users", new { username = "sam", password = "sams-password", roles = new[] { "Boss" } })));

        var pat = Anonymous(factory);
        Assert.Equal(HttpStatusCode.NoContent, (await SignIn(pat, "pat", "pats-password")).StatusCode);
        var me = (await pat.GetFromJsonAsync<JsonObject>("/api/me"))!;
        Assert.Equal(["SeeAllScenarios", "DeployAny"], me["permissions"]!.AsArray().Select(p => (string)p!));
        Assert.Contains(admin.GetFromJsonAsync<JsonArray>("/api/users").Result!, u => (string)u!["username"]! == "pat");
        Assert.Equal("NOT_ADMIN", await Code(await pat.GetAsync("/api/users")));
    }

    [Fact]
    public async Task Disabling_or_taking_a_role_away_ends_the_users_sessions_and_a_reset_unlocks_them()
    {
        using var factory = new ApiFactory { Local = true, Roles = new() { ["pat"] = [AppRoles.ContentDeveloper] } };
        var admin = factory.Client();
        var pat = factory.Client("pat");
        Assert.Equal(HttpStatusCode.OK, (await pat.GetAsync("/api/me")).StatusCode);

        // Lose a role: the session ends, and signing in again shows the new roles.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/users/pat", new { roles = Array.Empty<string>() })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await pat.GetAsync("/api/me")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/users/pat", new { disabled = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignIn(Anonymous(factory), "pat", ApiFactory.Password)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/users/pat", new { disabled = false })).StatusCode);

        var locked = Anonymous(factory);
        for (var i = 0; i < 5; i++)
            await SignIn(locked, "pat", "wrong-password");
        Assert.True((bool)(await admin.GetFromJsonAsync<JsonArray>("/api/users"))!.Single(u => (string)u!["username"]! == "pat")!["lockedOut"]!);
        Assert.Equal("PASSWORD_TOO_SHORT", await Code(await admin.PostAsJsonAsync("/api/users/pat/password", new { password = "short" })));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("/api/users/pat/password", new { password = "a-new-password" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SignIn(locked, "pat", "a-new-password")).StatusCode);
        Assert.Equal("NOT_FOUND", await Code(await admin.PostAsJsonAsync("/api/users/nobody/password", new { password = "a-new-password" })));
    }

    [Fact]
    public async Task The_last_enabled_administrator_cant_be_disabled_or_lose_the_role()
    {
        using var factory = new ApiFactory { Local = true };
        var admin = factory.Client();

        Assert.Equal("LAST_ADMINISTRATOR", await Code(await admin.PutAsJsonAsync("/api/users/dev", new { disabled = true })));
        Assert.Equal("LAST_ADMINISTRATOR", await Code(await admin.PutAsJsonAsync("/api/users/dev", new { roles = new[] { "Content Developer" } })));

        // With a second Administrator, the first may step down.
        await admin.PostAsJsonAsync("/api/users", new { username = "ada", password = "adas-password", roles = new[] { "Administrator" } });
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/users/dev", new { roles = new[] { "Content Developer" } })).StatusCode);
    }

    [Fact]
    public async Task Users_are_only_kept_in_Local_mode()
    {
        using var factory = new ApiFactory();
        Assert.Equal("NOT_LOCAL", await Code(await factory.Client().GetAsync("/api/users")));
    }

    [Fact]
    public async Task RecoverAdmin_lets_the_admin_back_in_with_the_configured_password()
    {
        var database = Path.Combine(Path.GetTempPath(), $"sb-recover-{Guid.NewGuid():N}.db");
        void Local(IWebHostBuilder b, string password, bool recover)
        {
            b.UseSetting("ConnectionStrings:Builder", $"Data Source={database};Pooling=false");
            b.UseSetting("Authorization:Mode", "Local");
            b.UseSetting("Authorization:Local:AdminPassword", password);
            b.UseSetting("Authorization:Local:RecoverAdmin", recover ? "true" : "false");
        }

        using (var factory = new ApiFactory())
        using (var first = factory.WithWebHostBuilder(b => Local(b, "the-first-password", false)))
        {
            var users = (LocalUsers)first.Services.GetService(typeof(LocalUsers))!;
            users.SetDisabled("admin", true);
        }
        using (var factory = new ApiFactory())
        using (var without = factory.WithWebHostBuilder(b => Local(b, "a-recovery-password", false)))
            Assert.Equal(HttpStatusCode.Unauthorized, (await SignIn(without.CreateClient(), "admin", "a-recovery-password")).StatusCode);
        using (var factory = new ApiFactory())
        using (var recovering = factory.WithWebHostBuilder(b => Local(b, "a-recovery-password", true)))
        {
            var client = recovering.CreateClient();
            Assert.Equal(HttpStatusCode.NoContent, (await SignIn(client, "admin", "a-recovery-password")).StatusCode);
            Assert.True((bool)(await client.GetFromJsonAsync<JsonObject>("/api/me"))!["admin"]!);
        }
        File.Delete(database);
    }
}
