// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Tests;

/// <summary>With PathBase=/scenario-builder, everything answers under the prefix: see design-specs/dotnet/path-base.md.</summary>
public class PathBaseTests
{
    private const string AdminPassword = "first-admin-password";
    private const string Key = "path-base-key-0123456789";

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("/", "")]
    [InlineData("scenario-builder", "/scenario-builder")]
    [InlineData("/scenario-builder", "/scenario-builder")]
    [InlineData("/scenario-builder/", "/scenario-builder")]
    [InlineData(" /ranger/scenario-builder/ ", "/ranger/scenario-builder")]
    public void The_path_base_takes_one_form(string? value, string expected) =>
        Assert.Equal(expected, Login.NormalizePathBase(value));

    private static WebApplicationFactory<Program> Local(ApiFactory factory, string database, string pathBase = "/scenario-builder/") =>
        factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Builder", $"Data Source={database};Pooling=false");
            b.UseSetting("PathBase", pathBase);
            b.UseSetting("Authorization:Mode", "Local");
            b.UseSetting("Authorization:Local:AdminPassword", AdminPassword);
            b.UseSetting("Authorization:ApiKeys:0:Name", "tool");
            b.UseSetting("Authorization:ApiKeys:0:Key", Key);
            b.UseSetting("Authorization:ApiKeys:0:Roles:0", "Administrator");
        });

    private static string NewDatabase() => Path.Combine(Path.GetTempPath(), $"sb-pb-{Guid.NewGuid():N}.db");

    [Fact]
    public async Task Under_a_path_sign_in_calls_and_redirects_carry_the_prefix()
    {
        var database = NewDatabase();
        using var factory = new ApiFactory();
        using var app = Local(factory, database);
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/scenario-builder/api/version")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/scenario-builder/api/scenarios")).StatusCode);
        var login = await client.GetAsync("/scenario-builder/api/auth/login?returnUrl=%2Fscenarios%2F3");
        Assert.Equal("/scenario-builder/login?returnUrl=%2Fscenarios%2F3", login.Headers.Location!.OriginalString);

        var signIn = await client.PostAsJsonAsync("/scenario-builder/api/auth/login", new { username = "admin", password = AdminPassword });
        Assert.Equal(HttpStatusCode.NoContent, signIn.StatusCode);
        var cookie = Assert.Single(signIn.Headers.GetValues("Set-Cookie"), c => c.StartsWith("scenario-builder="));
        Assert.Contains("path=/scenario-builder", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("admin", (string)System.Text.Json.Nodes.JsonNode.Parse(await client.GetStringAsync("/scenario-builder/api/me"))!["user"]!);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/scenario-builder/api/scenarios")).StatusCode);

        var logout = await client.PostAsync("/scenario-builder/api/auth/logout", null);
        Assert.Equal("/scenario-builder/", logout.Headers.Location!.OriginalString);
        File.Delete(database);
    }

    [Fact]
    public async Task Under_a_path_Swagger_answers_there()
    {
        using var factory = new ApiFactory();
        using var app = factory.WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");
            b.UseSetting("PathBase", "scenario-builder");
        });
        var client = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/scenario-builder/openapi/v1.json")).StatusCode);
        Assert.Contains("/scenario-builder/openapi/v1.json", await client.GetStringAsync("/scenario-builder/swagger/index.js"));
    }

    [Fact]
    public async Task Under_a_path_Keycloak_is_asked_to_come_back_under_it()
    {
        using var factory = new ApiFactory();
        using var app = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("PathBase", "/scenario-builder");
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
        var challenge = await client.GetAsync("/scenario-builder/api/auth/login?returnUrl=%2Fscenarios%2F3");
        Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
        var query = System.Web.HttpUtility.ParseQueryString(challenge.Headers.Location!.Query);
        Assert.Equal("http://localhost/scenario-builder/api/auth/callback", query["redirect_uri"]);
        Assert.Contains(challenge.Headers.GetValues("Set-Cookie"), c => c.Contains("path=/scenario-builder/api/auth/callback", StringComparison.OrdinalIgnoreCase));
    }
}
