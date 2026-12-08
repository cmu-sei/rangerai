// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Tests;

/// <summary>With Authorization:Authority set: a session or nothing, and headers can't name the user.</summary>
public class LoginTests
{
    private const string Issuer = "https://keycloak.invalid/realms/test";
    private static readonly SymmetricSecurityKey Key = new(Encoding.UTF8.GetBytes("a-test-signing-key-that-is-long-enough-for-hs256"));

    /// <summary>
    /// The API with a login configured. Bearer tokens are checked for real, against a test key in place of Keycloak's;
    /// the browser session is faked by X-Test-User in place of the cookie.
    /// </summary>
    private static WebApplicationFactory<Program> WithLogin(ApiFactory factory) =>
        factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Authorization:Authority", Issuer);
            b.ConfigureServices(services =>
            {
                services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, TestSession>(TestSession.Scheme, null);
                services.PostConfigure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme,
                    o => o.ForwardAuthenticate = TestSession.Scheme);
                services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o =>
                {
                    o.Configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
                    o.TokenValidationParameters.ValidIssuer = Issuer;
                    o.TokenValidationParameters.IssuerSigningKey = Key;
                });
            });
        });

    private static string Token(string audience, string user) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Issuer = Issuer,
        Audience = audience,
        Subject = new ClaimsIdentity([new Claim("preferred_username", user)]),
        Expires = DateTime.UtcNow.AddMinutes(5),
        SigningCredentials = new SigningCredentials(Key, SecurityAlgorithms.HmacSha256)
    });

    private static HttpClient Client(WebApplicationFactory<Program> app, string? user)
    {
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        if (user is not null)
            client.DefaultRequestHeaders.Add("X-Test-User", user);
        return client;
    }

    [Fact]
    public async Task Without_a_session_calls_are_refused_but_the_footer_and_switcher_still_load()
    {
        using var factory = new ApiFactory();
        using var app = WithLogin(factory);
        var client = Client(app, null);
        client.DefaultRequestHeaders.Add("X-Forwarded-User", "dev");

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/scenarios")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/version")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/apps")).StatusCode);
    }

    [Fact]
    public async Task The_user_is_the_sessions_whatever_X_Forwarded_User_says()
    {
        using var factory = new ApiFactory();
        using var app = WithLogin(factory);
        var client = Client(app, "lee");
        client.DefaultRequestHeaders.Add("X-Forwarded-User", "dev");

        var me = JsonNode.Parse(await client.GetStringAsync("/api/me"))!;
        Assert.Equal("lee", (string)me["user"]!);
        Assert.False((bool)me["admin"]!);
        Assert.True((bool)me["signedIn"]!);
    }

    [Fact]
    public async Task Another_sites_page_cant_make_changes_with_the_session()
    {
        using var factory = new ApiFactory();
        using var app = WithLogin(factory);
        var client = Client(app, "lee");
        client.DefaultRequestHeaders.Add("X-Test-Roles", "Content Developer");
        var body = new { name = "Harbor", scenarioTypeId = "ttx" };

        var cross = new HttpRequestMessage(HttpMethod.Post, "/api/scenarios") { Content = JsonContent.Create(body) };
        cross.Headers.Add("Sec-Fetch-Site", "cross-site");
        var refused = await client.SendAsync(cross);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("CROSS_SITE", (string)JsonNode.Parse(await refused.Content.ReadAsStringAsync())!["code"]!);

        var own = new HttpRequestMessage(HttpMethod.Post, "/api/scenarios") { Content = JsonContent.Create(body) };
        own.Headers.Add("Sec-Fetch-Site", "same-origin");
        Assert.NotEqual(HttpStatusCode.Forbidden, (await client.SendAsync(own)).StatusCode);
    }

    [Fact]
    public async Task Swagger_calls_with_a_bearer_token_for_the_scenario_builder_audience()
    {
        using var factory = new ApiFactory();
        using var app = WithLogin(factory);
        var client = Client(app, null);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("scenario-builder", "lee", """{"roles":["Content Developer"]}"""));
        Assert.Equal("lee", (string)JsonNode.Parse(await client.GetStringAsync("/api/me"))!["user"]!);

        // A cross-site header doesn't matter to a bearer token: a browser never sends one on its own.
        var write = new HttpRequestMessage(HttpMethod.Post, "/api/scenarios") { Content = JsonContent.Create(new { name = "x", scenarioTypeId = "nope" }) };
        write.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.NotEqual(HttpStatusCode.Forbidden, (await client.SendAsync(write)).StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("chronicle", "lee"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task Swagger_signs_in_with_Keycloak_as_the_apis_own_client()
    {
        using var factory = new ApiFactory();
        using var app = factory.WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");
            b.UseSetting("Authorization:Authority", Issuer);
        });
        var client = Client(app, null);
        var document = JsonNode.Parse(await client.GetStringAsync("/openapi/v1.json"))!;
        var flow = document["components"]!["securitySchemes"]!["keycloak"]!["flows"]!["authorizationCode"]!;
        Assert.Equal($"{Issuer}/protocol/openid-connect/auth", (string)flow["authorizationUrl"]!);
        Assert.Equal($"{Issuer}/protocol/openid-connect/token", (string)flow["tokenUrl"]!);
        Assert.Contains("scenario-builder.api", await client.GetStringAsync("/swagger/index.js"));
    }

    [Fact]
    public async Task Calls_to_Chronicle_carry_Scenario_Builders_own_token_got_once()
    {
        var keycloak = new Recorder(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"access_token\":\"sb-token\",\"expires_in\":300}", Encoding.UTF8, "application/json")
        });
        var chronicle = new Recorder(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var token = new ChronicleToken(new Factory(keycloak),
            Options.Create(new ChronicleTokenOptions { ClientId = "scenario-builder.service", ClientSecret = "s3cret" }),
            Options.Create(new LoginOptions { Authority = Issuer }));
        using var http = new HttpClient(new ChronicleTokenHandler(token) { InnerHandler = chronicle });

        await http.GetAsync("http://chronicle.invalid/api/chronicles");
        await http.GetAsync("http://chronicle.invalid/api/chronicles");

        Assert.All(chronicle.Requests, r => Assert.Equal("Bearer sb-token", r.Headers.Authorization!.ToString()));
        var asked = Assert.Single(keycloak.Requests);
        Assert.Equal($"{Issuer}/protocol/openid-connect/token", asked.RequestUri!.ToString());
        Assert.Contains("grant_type=client_credentials", keycloak.Bodies[0]);
        Assert.Contains("client_id=scenario-builder.service", keycloak.Bodies[0]);
    }

    [Fact]
    public async Task With_a_Chronicle_API_key_calls_to_Chronicle_carry_it_and_never_ask_Keycloak()
    {
        var keycloak = new Recorder(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var chronicle = new Recorder(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var settings = new ChronicleTokenOptions { ApiKey = "sb-chronicle-key-0123456789", ClientId = "scenario-builder.service" };
        Assert.True(settings.Enabled);
        Assert.True(new ChronicleTokenOptions { ApiKey = "sb-chronicle-key-0123456789" }.Enabled);
        var token = new ChronicleToken(new Factory(keycloak), Options.Create(settings), Options.Create(new LoginOptions()));
        using var http = new HttpClient(new ChronicleTokenHandler(token) { InnerHandler = chronicle });

        await http.GetAsync("http://chronicle.invalid/api/chronicles");
        await http.GetAsync("http://chronicle.invalid/api/chronicles");

        Assert.Equal(2, chronicle.Requests.Count);
        Assert.All(chronicle.Requests, r => Assert.Equal("Bearer sb-chronicle-key-0123456789", r.Headers.Authorization!.ToString()));
        Assert.Empty(keycloak.Requests);
    }

    private static string Token(string audience, string user, string realmAccessJson, SymmetricSecurityKey? key = null) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = audience,
            Subject = new ClaimsIdentity(
            [
                new Claim("preferred_username", user),
                new Claim("realm_access", realmAccessJson, JsonClaimValueTypes.Json)
            ]),
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(key ?? Key, SecurityAlgorithms.HmacSha256)
        });

    [Fact]
    public async Task Keycloak_realm_roles_are_the_callers_roles_matched_whatever_their_case()
    {
        using var factory = new ApiFactory();
        using var app = WithLogin(factory);
        var client = Client(app, null);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            Token("scenario-builder", "lee", """{"roles":["content developer","default-roles-crucible","ADMINISTRATOR"]}"""));

        var me = JsonNode.Parse(await client.GetStringAsync("/api/me"))!;
        Assert.Equal("lee", (string)me["user"]!);
        Assert.Equal("Keycloak", (string)me["mode"]!);
        Assert.Equal(["Content Developer", "Administrator"], me["roles"]!.AsArray().Select(r => (string)r!));
        Assert.Equal(["Administer", "CreateScenarios", "SeeAllScenarios", "DeployAny"], me["permissions"]!.AsArray().Select(p => (string)p!));
        Assert.True((bool)me["admin"]!);
    }

    [Fact]
    public async Task A_bearer_that_isnt_a_valid_token_or_key_is_refused_never_taken_for_the_dev_admin()
    {
        using var factory = new ApiFactory();
        using var app = WithLogin(factory).WithWebHostBuilder(b =>
        {
            b.UseSetting("Authorization:ApiKeys:0:Name", "mcp");
            b.UseSetting("Authorization:ApiKeys:0:Key", "mcp-key-0123456789abcdef");
            b.UseSetting("Authorization:ApiKeys:0:Roles:0", "Content Developer");
        });
        var client = Client(app, null);
        client.DefaultRequestHeaders.Add("X-Forwarded-User", "dev");
        var wrongKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes("another-signing-key-that-is-long-enough-for-hs256"));

        foreach (var wrong in new[] { "garbage", "mcp-key-0123456789abcdeX", "a.b.c", Token("scenario-builder", "dev", """{"roles":["Administrator"]}""", wrongKey) })
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", wrong);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/admin/libraries")).StatusCode);
        }

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "mcp-key-0123456789abcdef");
        var me = JsonNode.Parse(await client.GetStringAsync("/api/me"))!;
        Assert.Equal("mcp", (string)me["user"]!);
        Assert.False((bool)me["admin"]!);
        Assert.Equal(["Content Developer"], me["roles"]!.AsArray().Select(r => (string)r!));
    }

    [Fact]
    public async Task With_Keycloak_unreachable_signing_in_answers_503_not_500()
    {
        using var factory = new ApiFactory();
        using var app = factory.WithWebHostBuilder(b => b.UseSetting("Authorization:Authority", Issuer));
        var response = await Client(app, null).GetAsync("/api/auth/login?returnUrl=%2F");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("KEYCLOAK_UNAVAILABLE", (string)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["code"]!);
    }

    [Fact]
    public async Task With_Keycloak_unreachable_a_token_is_refused_not_let_through()
    {
        using var factory = new ApiFactory();
        using var app = factory.WithWebHostBuilder(b => b.UseSetting("Authorization:Authority", Issuer));
        var client = Client(app, null);
        client.DefaultRequestHeaders.Add("X-Forwarded-User", "dev");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("scenario-builder", "dev"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
    }

    private sealed class Recorder(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
            return answer(request);
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    [Fact]
    public async Task Without_a_login_sign_in_goes_straight_back_and_me_isnt_signed_in()
    {
        using var factory = new ApiFactory();
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var response = await client.GetAsync("/api/auth/login?returnUrl=%2Fscenarios%2F3");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/scenarios/3", response.Headers.Location!.OriginalString);
        Assert.False((bool)JsonNode.Parse(await client.GetStringAsync("/api/me"))!["signedIn"]!);
    }

    [Fact]
    public async Task Enabled_false_turns_the_login_off_with_an_authority_set()
    {
        using var factory = new ApiFactory();
        using var app = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Authorization:Authority", Issuer);
            b.UseSetting("Authorization:Enabled", "false");
        });
        var client = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/scenarios")).StatusCode);
        Assert.False((bool)JsonNode.Parse(await client.GetStringAsync("/api/me"))!["signedIn"]!);
    }

    [Fact]
    public void Enabled_true_without_an_authority_stops_at_startup()
    {
        using var factory = new ApiFactory();
        using var app = factory.WithWebHostBuilder(b => b.UseSetting("Authorization:Enabled", "true"));
        var error = Assert.Throws<InvalidOperationException>(() => app.CreateClient());
        Assert.Contains("Authorization:Authority", error.Message);
    }

    [Theory]
    [InlineData("/scenarios/3?stage=2", "/scenarios/3?stage=2")]
    [InlineData(null, "/")]
    [InlineData("", "/")]
    [InlineData("https://evil.example/", "/")]
    [InlineData("//evil.example/", "/")]
    [InlineData("/\\evil.example/", "/")]
    [InlineData("scenarios", "/")]
    public void Sign_in_only_returns_to_this_site(string? returnUrl, string expected) =>
        Assert.Equal(expected, Login.LocalPath(returnUrl));

    private sealed class TestSession(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string Scheme = "TestSession";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var user = Request.Headers["X-Test-User"].ToString();
            if (user.Length == 0)
                return Task.FromResult(AuthenticateResult.NoResult());
            var roles = Request.Headers["X-Test-Roles"].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var identity = new ClaimsIdentity(
                [new Claim("preferred_username", user), new Claim("sub", Guid.NewGuid().ToString()), .. roles.Select(r => new Claim(Login.RoleClaim, r))],
                CookieAuthenticationDefaults.AuthenticationScheme);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme)));
        }
    }
}
