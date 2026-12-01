// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using Chronicle.Api.Services;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Chronicle.Api.Tests;

/// <summary>With PathBase=/chronicle, everything answers under the prefix: see design-specs/dotnet/path-base.md.</summary>
public class PathBaseTests
{
    private const string AdminPassword = "first-admin-password";
    private const string Key = "path-base-key-0123456789";

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("/", "")]
    [InlineData("chronicle", "/chronicle")]
    [InlineData("/chronicle", "/chronicle")]
    [InlineData("/chronicle/", "/chronicle")]
    [InlineData(" /ranger/chronicle/ ", "/ranger/chronicle")]
    public void The_path_base_takes_one_form(string? value, string expected) =>
        Assert.Equal(expected, Login.NormalizePathBase(value));

    private static WebApplicationFactory<Program> Local(ApiFactory factory, string database, string pathBase = "/chronicle/") =>
        factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Chronicle", $"Data Source={database};Pooling=false");
            b.UseSetting("PathBase", pathBase);
            b.UseSetting("Authorization:Mode", "Local");
            b.UseSetting("Authorization:Local:AdminPassword", AdminPassword);
            b.UseSetting("Authorization:ApiKeys:0:Name", "tool");
            b.UseSetting("Authorization:ApiKeys:0:Key", Key);
            b.UseSetting("Authorization:ApiKeys:0:Roles:0", "Administrator");
        });

    private static string NewDatabase() => Path.Combine(Path.GetTempPath(), $"chronicle-pb-{Guid.NewGuid():N}.db");

    [Fact]
    public async Task Under_a_path_sign_in_calls_and_redirects_carry_the_prefix()
    {
        var database = NewDatabase();
        using var factory = new ApiFactory();
        using var app = Local(factory, database);
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/chronicle/api/version")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/chronicle/api/chronicles")).StatusCode);
        var login = await client.GetAsync("/chronicle/api/auth/login?returnUrl=%2Fevents%2Fharbor-ttx");
        Assert.Equal("/chronicle/login?returnUrl=%2Fevents%2Fharbor-ttx", login.Headers.Location!.OriginalString);

        var signIn = await client.PostAsJsonAsync("/chronicle/api/auth/login", new { username = "admin", password = AdminPassword });
        Assert.Equal(HttpStatusCode.NoContent, signIn.StatusCode);
        var cookie = Assert.Single(signIn.Headers.GetValues("Set-Cookie"), c => c.StartsWith("chronicle="));
        Assert.Contains("path=/chronicle", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("admin", (string)System.Text.Json.Nodes.JsonNode.Parse(await client.GetStringAsync("/chronicle/api/me"))!["user"]!);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/chronicle/api/chronicles")).StatusCode);

        var logout = await client.PostAsync("/chronicle/api/auth/logout", null);
        Assert.Equal("/chronicle/", logout.Headers.Location!.OriginalString);
        File.Delete(database);
    }

    [Fact]
    public async Task Under_a_path_the_live_WebSocket_and_Swagger_answer_there()
    {
        var database = NewDatabase();
        using var factory = new ApiFactory();
        using var app = Local(factory, database, "chronicle");
        var ws = app.Server.CreateWebSocketClient();
        ws.ConfigureRequest = r => r.Headers.Authorization = $"Bearer {Key}";
        using var socket = await ws.ConnectAsync(new Uri("ws://localhost/chronicle/api/chronicles/harbor-ttx/live?audience=participant"), CancellationToken.None);
        Assert.Equal(WebSocketState.Open, socket.State);

        var client = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/chronicle/openapi/v1.json")).StatusCode);
        Assert.Contains("/chronicle/openapi/v1.json", await client.GetStringAsync("/chronicle/swagger/index.js"));
        File.Delete(database);
    }

    [Fact]
    public async Task Under_a_path_Keycloak_is_asked_to_come_back_under_it()
    {
        using var factory = new ApiFactory();
        using var app = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("PathBase", "/chronicle");
            b.UseSetting("Authorization:Authority", "https://keycloak.invalid/realms/test");
            // Keycloak's discovery document, in place of fetching it.
            b.ConfigureServices(services => services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o =>
                o.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(new OpenIdConnectConfiguration
                {
                    Issuer = "https://keycloak.invalid/realms/test",
                    AuthorizationEndpoint = "https://keycloak.invalid/realms/test/protocol/openid-connect/auth"
                })));
        });
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var challenge = await client.GetAsync("/chronicle/api/auth/login?returnUrl=%2Fevents%2Fx");
        Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
        var query = System.Web.HttpUtility.ParseQueryString(challenge.Headers.Location!.Query);
        Assert.Equal("http://localhost/chronicle/api/auth/callback", query["redirect_uri"]);
        Assert.Contains(challenge.Headers.GetValues("Set-Cookie"), c => c.Contains("path=/chronicle/api/auth/callback", StringComparison.OrdinalIgnoreCase));
    }
}
