// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using ScenarioBuilder.Api.Endpoints;

namespace ScenarioBuilder.Api.Infrastructure;

/// <summary>How callers sign in, as <c>Authorization:Mode</c>. See crucible-development's design-specs/dotnet/authentication.md.</summary>
public enum AuthMode
{
    /// <summary>No sign-in: the user is the auth proxy's <c>X-Forwarded-User</c>, or <c>dev</c>.</summary>
    None,

    /// <summary>The API's own users table and sign-in form.</summary>
    Local,

    /// <summary>Keycloak's sign-in page (OIDC code flow with PKCE), and Keycloak bearer tokens.</summary>
    Keycloak
}

/// <summary>Crucible's app-wide roles. Role names from Keycloak, local users and API keys match these case-insensitively.</summary>
public static class AppRoles
{
    public const string Administrator = "Administrator";
    public const string ContentDeveloper = "Content Developer";
    public const string RangeOperator = "Range Operator";
    public const string Integration = "Integration";

    public static readonly IReadOnlyList<string> All = [Administrator, ContentDeveloper, RangeOperator, Integration];

    /// <summary>The role's own spelling, or null when it isn't one of Crucible's roles.</summary>
    public static string? Canonical(string? name) =>
        All.FirstOrDefault(r => string.Equals(r, name?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The Crucible roles among <paramref name="names"/>, each once; anything else (Keycloak's default roles, say) is dropped.</summary>
    public static IReadOnlyList<string> Of(IEnumerable<string> names) =>
        [.. names.Select(Canonical).OfType<string>().Distinct()];
}

/// <summary>An app or tool calling with <c>Authorization: Bearer &lt;Key&gt;</c>, as <c>Name</c> with these roles and no others.</summary>
public class ApiKeyOptions
{
    public string Name { get; set; } = "";

    public string Key { get; set; } = "";

    public List<string> Roles { get; set; } = [];
}

/// <summary><c>Authorization:Local</c>: Local mode's first administrator and sign-in limits.</summary>
public class LocalLoginOptions
{
    /// <summary>The administrator created when the users table is empty.</summary>
    public string AdminUsername { get; set; } = "admin";

    /// <summary>That administrator's password. Only read while the users table is empty; changing it later resets nobody.</summary>
    public string? AdminPassword { get; set; }

    /// <summary>Failed sign-ins in a row before the user is locked out.</summary>
    public int MaxFailedSignIns { get; set; } = 5;

    public int LockoutMinutes { get; set; } = 15;

    public int MinPasswordLength { get; set; } = 8;

    /// <summary>
    /// The way back in: true, and at startup the AdminUsername user gets AdminPassword again and is enabled, unlocked and an
    /// Administrator. Start once with it, then remove it.
    /// </summary>
    public bool RecoverAdmin { get; set; }
}

/// <summary>
/// Sign-in, as <c>Authorization</c> in appsettings.json. <c>Mode</c> is None, Local or Keycloak; unset, it's Keycloak when
/// <c>Authority</c> is set and None otherwise, and <c>Enabled</c> is an alias (false: None, true: Keycloak).
/// </summary>
public class LoginOptions
{
    public const string Section = "Authorization";

    /// <summary>None, Local or Keycloak (any case). Anything else stops the API at startup.</summary>
    public string? Mode { get; set; }

    /// <summary>The realm, e.g. https://localhost:8443/realms/crucible. Set, every /api call needs a signed-in user.</summary>
    public string? Authority { get; set; }

    /// <summary>A public client with PKCE whose redirect URIs cover the UI's origin; the API signs in through the UI's /api proxy.</summary>
    public string ClientId { get; set; } = "scenario-builder.ui";

    /// <summary>The audience a bearer token must carry: Swagger UI's, or another app's calling the API.</summary>
    public string Audience { get; set; } = "scenario-builder";

    /// <summary>The client Swagger UI signs in as; its redirect URIs cover the API's own origin.</summary>
    public string SwaggerClientId { get; set; } = "scenario-builder.api";

    /// <summary>Keycloak's authorization endpoint, for Swagger UI; under Authority unless set.</summary>
    public string? AuthorizationUrl { get; set; }

    /// <summary>Keycloak's token endpoint, for Swagger UI; under Authority unless set.</summary>
    public string? TokenUrl { get; set; }

    public string AuthorizationUrlOrDefault => AuthorizationUrl ?? $"{Authority!.TrimEnd('/')}/protocol/openid-connect/auth";

    public string TokenUrlOrDefault => TokenUrl ?? $"{Authority!.TrimEnd('/')}/protocol/openid-connect/token";

    public bool RequireHttpsMetadata { get; set; } = true;

    /// <summary>The claim that names the user: what scenarios record as Owner and memberships name.</summary>
    public string UserClaim { get; set; } = "preferred_username";

    /// <summary>Where a Keycloak token keeps the user's realm roles: a dotted path into its claims.</summary>
    public string RolesClaimPath { get; set; } = "realm_access.roles";

    public int SessionHours { get; set; } = 8;

    /// <summary>The older switch, kept as an alias for <see cref="Mode"/>: false is None, true is Keycloak.</summary>
    public bool? Enabled { get; set; }

    /// <summary>Apps' and tools' keys, in Local and Keycloak modes.</summary>
    public List<ApiKeyOptions> ApiKeys { get; set; } = [];

    public LocalLoginOptions Local { get; set; } = new();

    /// <summary>The mode in force: <see cref="Mode"/>, else <see cref="Enabled"/>, else Keycloak exactly when there's an Authority.</summary>
    public AuthMode CurrentMode
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Mode))
            {
                var mode = Mode.Trim();
                if (mode.All(char.IsLetter) && Enum.TryParse<AuthMode>(mode, ignoreCase: true, out var parsed))
                    return parsed;
                throw new InvalidOperationException($"Authorization:Mode is '{Mode}'. Set it to None, Local or Keycloak.");
            }
            return Enabled ?? !string.IsNullOrWhiteSpace(Authority) ? AuthMode.Keycloak : AuthMode.None;
        }
    }

    /// <summary>There's a sign-in: Local or Keycloak.</summary>
    public bool Active => CurrentMode != AuthMode.None;

    public string? UserOf(ClaimsPrincipal principal) =>
        principal.Identity?.IsAuthenticated == true
            ? principal.FindFirst(UserClaim)?.Value ?? principal.FindFirst("sub")?.Value
            : null;

    /// <summary>The caller's Crucible roles.</summary>
    public static IReadOnlyList<string> RolesOf(ClaimsPrincipal principal) =>
        principal.Identity?.IsAuthenticated == true ? AppRoles.Of(principal.FindAll(Login.RoleClaim).Select(c => c.Value)) : [];
}

/// <summary>
/// Ways in. The browser signs in once, with Keycloak or with Local mode's own form, and then carries a session cookie, so
/// plain links (document previews, downloads) and the agent's own fetches are signed in too, with no token in the page.
/// Swagger UI and other apps, which call the API straight rather than through the UI's proxy, send a bearer token: a
/// Keycloak token for the <c>scenario-builder</c> audience, or an API key from <c>Authorization:ApiKeys</c>. Calls with
/// neither get 401; the UI sends the person to sign in.
/// </summary>
public static class Login
{
    public const string CallbackPath = "/api/auth/callback";
    public const string SignedOutPath = "/api/auth/signed-out";

    /// <summary>The claim type of the caller's Crucible roles.</summary>
    public const string RoleClaim = ClaimTypes.Role;

    /// <summary>The mode a session was signed in under; a session from another mode isn't honoured.</summary>
    public const string ModeClaim = "auth_mode";

    /// <summary>A Local user's security stamp: a session whose stamp no longer matches (the password changed) has ended.</summary>
    public const string StampClaim = "auth_stamp";

    /// <summary>On a 401 for want of a session: Local or Keycloak, so the UI knows which sign-in to show.</summary>
    public const string ModeHeader = "X-Auth-Mode";

    private const string Either = "CookieOrBearer";

    /// <summary>
    /// <c>PathBase</c> as written (<c>ghosts</c>, <c>/ghosts</c> or <c>/ghosts/</c>) made one form: <c>/ghosts</c>, or empty for
    /// the root. See crucible-development's design-specs/dotnet/path-base.md.
    /// </summary>
    public static string NormalizePathBase(string? value) => value?.Trim().Trim('/') is { Length: > 0 } path ? $"/{path}" : "";

    /// <summary>The app's path base, from <c>PathBase</c>.</summary>
    public static string PathBaseOf(IConfiguration configuration) => NormalizePathBase(configuration["PathBase"]);

    /// <summary>A path inside the app (<c>/scenarios/3</c>, from <see cref="LocalPath"/>) as an address on this site: the path base in front.</summary>
    public static string InApp(HttpRequest request, string localPath) => $"{request.PathBase}{localPath}";

    /// <summary>
    /// First in the pipeline: the app answers under its <c>PathBase</c> (and still at the root, as ASP.NET does). Routing
    /// follows straight after, so routes match the rest of the path.
    /// </summary>
    public static WebApplication UseAppPathBase(this WebApplication app)
    {
        if (PathBaseOf(app.Configuration) is { Length: > 0 } pathBase)
            app.UsePathBase(pathBase);
        app.UseRouting();
        return app;
    }

    /// <summary>Registers the sign-in for the configured mode and says which it is. A misconfiguration stops startup.</summary>
    public static AuthMode AddLogin(this WebApplicationBuilder builder)
    {
        var section = builder.Configuration.GetSection(LoginOptions.Section);
        builder.Services.Configure<LoginOptions>(section);
        var options = section.Get<LoginOptions>() ?? new LoginOptions();
        var mode = options.CurrentMode;
        if (mode == AuthMode.None)
            return mode;
        if (mode == AuthMode.Keycloak && string.IsNullOrWhiteSpace(options.Authority))
            throw new InvalidOperationException(
                "Authorization:Mode is Keycloak (or Authorization:Enabled is true) but Authorization:Authority isn't set. Set it to the " +
                "Keycloak realm, e.g. https://localhost:8443/realms/crucible, or set Authorization:Mode to None or Local.");
        CheckApiKeys(options);

        var auth = builder.Services.AddAuthentication(o =>
            {
                o.DefaultScheme = Either;
                o.DefaultChallengeScheme = Either;
            })
            // A JWT bearer is a Keycloak token, any other bearer an API key; anything else is a browser with (or without) its session.
            .AddPolicyScheme(Either, Either, o => o.ForwardDefaultSelector = context => SchemeFor(context, mode))
            .AddScheme<AuthenticationSchemeOptions, ApiKeyHandler>(ApiKeyHandler.SchemeName, null)
            .AddCookie(o =>
            {
                o.Cookie.Name = "scenario-builder";
                o.Cookie.HttpOnly = true;
                // Under a path, only this app's requests carry the cookie; another app on the host doesn't get it.
                o.Cookie.Path = PathBaseOf(builder.Configuration) is { Length: > 0 } cookiePath ? cookiePath : "/";
                o.Cookie.SameSite = SameSiteMode.Lax;
                o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                o.ExpireTimeSpan = TimeSpan.FromHours(options.SessionHours);
                o.SlidingExpiration = true;
                // An API answers, it doesn't redirect: the UI sends the person to sign in, the way the mode says.
                o.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    context.Response.Headers[ModeHeader] = mode.ToString();
                    return Task.CompletedTask;
                };
                o.Events.OnRedirectToAccessDenied = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };
                o.Events.OnValidatePrincipal = context => ValidateSession(context, mode);
            });

        if (mode == AuthMode.Keycloak)
            auth.AddJwtBearer(o =>
                {
                    o.Authority = options.Authority;
                    o.Audience = options.Audience;
                    o.RequireHttpsMetadata = options.RequireHttpsMetadata;
                    o.MapInboundClaims = false;
                    o.TokenValidationParameters.NameClaimType = options.UserClaim;
                    o.TokenValidationParameters.RoleClaimType = RoleClaim;
                    o.Events = new JwtBearerEvents
                    {
                        OnTokenValidated = context =>
                        {
                            AddRealmRoles(context.Principal!, context.Principal!.Claims, options.RolesClaimPath);
                            return Task.CompletedTask;
                        }
                    };
                })
                .AddOpenIdConnect(o =>
                {
                    o.Authority = options.Authority;
                    o.ClientId = options.ClientId;
                    o.RequireHttpsMetadata = options.RequireHttpsMetadata;
                    o.ResponseType = "code";
                    o.UsePkce = true;
                    // Query, not form_post: Keycloak's cross-site POST back wouldn't carry the Lax correlation cookie over http.
                    o.ResponseMode = "query";
                    o.CallbackPath = CallbackPath;
                    o.SignedOutCallbackPath = SignedOutPath;
                    o.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                    o.Scope.Clear();
                    o.Scope.Add("openid");
                    o.Scope.Add("profile");
                    o.Scope.Add("email");
                    // Keeps only the ID token, for Keycloak's end-session, so signing out doesn't stop at a confirmation page.
                    // Not the access and refresh tokens too: browsers send every localhost app's cookies to every port, and
                    // a few apps' sessions holding all three tokens pass the dev server's 16 KB header limit (HTTP 431).
                    o.SaveTokens = false;
                    o.Events.OnTokenValidated = context =>
                    {
                        if ((context.TokenEndpointResponse?.IdToken ?? context.ProtocolMessage.IdToken) is { Length: > 0 } idToken)
                            context.Properties!.StoreTokens([new AuthenticationToken { Name = "id_token", Value = idToken }]);
                        // Keycloak puts realm roles in the access token (and in the ID token only if asked to). The access
                        // token came straight from the token endpoint, so it's read, not validated again, and not kept.
                        var claims = context.Principal!.Claims.ToList();
                        if (context.TokenEndpointResponse?.AccessToken is { Length: > 0 } accessToken)
                            try
                            {
                                claims.AddRange(new JsonWebToken(accessToken).Claims);
                            }
                            catch (ArgumentException)
                            {
                                // Not a JWT: its roles stay unknown.
                            }
                        AddRealmRoles(context.Principal!, claims, options.RolesClaimPath);
                        ((ClaimsIdentity)context.Principal!.Identity!).AddClaim(new Claim(ModeClaim, nameof(AuthMode.Keycloak)));
                        return Task.CompletedTask;
                    };
                    o.MapInboundClaims = false;
                    o.TokenValidationParameters.NameClaimType = options.UserClaim;
                    o.TokenValidationParameters.RoleClaimType = RoleClaim;
                    o.CorrelationCookie.SameSite = SameSiteMode.Lax;
                    o.CorrelationCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                    o.NonceCookie.SameSite = SameSiteMode.Lax;
                    o.NonceCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                });
        builder.Services.AddAuthorization();
        return mode;
    }

    public static WebApplication UseLogin(this WebApplication app)
    {
        app.UseAuthentication();
        app.Use(RefuseCrossSiteWrites);
        app.UseAuthorization();
        return app;
    }

    /// <summary>
    /// Whether Keycloak's discovery document can be had, so that signing in can start. Without it, the challenge would
    /// fail with a 500; the sign-in endpoint answers 503 instead.
    /// </summary>
    public static async Task<bool> KeycloakReachable(HttpContext context)
    {
        var oidc = context.RequestServices.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(OpenIdConnectDefaults.AuthenticationScheme);
        try
        {
            if (oidc.Configuration is null && oidc.ConfigurationManager is not null)
                await oidc.ConfigurationManager.GetConfigurationAsync(context.RequestAborted);
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(Login))
                .LogWarning(e, "Keycloak at {Authority} can't be reached to sign in.", oidc.Authority);
            return false;
        }
    }

    /// <summary>A Local mode user's session, carrying their roles.</summary>
    public static ClaimsPrincipal LocalPrincipal(LocalUser user, LoginOptions options) =>
        new(new ClaimsIdentity(
            [
                new Claim(options.UserClaim, user.Username),
                new Claim("sub", $"local:{user.Username}"),
                new Claim("name", user.DisplayName ?? user.Username),
                new Claim(ModeClaim, nameof(AuthMode.Local)),
                new Claim(StampClaim, user.SecurityStamp),
                .. AppRoles.Of(user.Roles).Select(r => new Claim(RoleClaim, r))
            ],
            nameof(AuthMode.Local), options.UserClaim, RoleClaim));

    /// <summary>Whether the caller is a Local mode user signed in with the form (not an app's API key).</summary>
    public static bool IsLocalSession(ClaimsPrincipal principal) =>
        principal.Identity?.IsAuthenticated == true && principal.FindFirst(ModeClaim)?.Value == nameof(AuthMode.Local);

    /// <summary>
    /// The values at <paramref name="path"/> (e.g. <c>realm_access.roles</c>): the first segment names a claim, the rest walk
    /// into its JSON.
    /// </summary>
    public static IReadOnlyList<string> ValuesAt(IEnumerable<Claim> claims, string path)
    {
        var segments = path.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var found = new List<string>();
        if (segments.Length == 0)
            return found;
        foreach (var claim in claims.Where(c => c.Type == segments[0]))
        {
            JsonNode? node;
            try
            {
                node = JsonNode.Parse(claim.Value);
            }
            catch (JsonException)
            {
                // A plain string: one value of a top-level claim.
                if (segments.Length == 1)
                    found.Add(claim.Value);
                continue;
            }
            foreach (var segment in segments.Skip(1))
                node = node is JsonObject o ? o[segment] : null;
            if (node is JsonArray array)
                found.AddRange(array.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : null).OfType<string>());
            else if (node is JsonValue value && value.TryGetValue<string>(out var single))
                found.Add(single);
            else if (node is not null && segments.Length == 1)
                found.Add(claim.Value);
        }
        return found;
    }

    private static void AddRealmRoles(ClaimsPrincipal principal, IEnumerable<Claim> claims, string path)
    {
        var identity = (ClaimsIdentity)principal.Identity!;
        foreach (var role in AppRoles.Of(ValuesAt(claims.ToList(), path)))
            if (!identity.HasClaim(RoleClaim, role))
                identity.AddClaim(new Claim(RoleClaim, role));
    }

    private static string SchemeFor(HttpContext context, AuthMode mode)
    {
        var header = context.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return CookieAuthenticationDefaults.AuthenticationScheme;
        return mode == AuthMode.Keycloak && LooksLikeJwt(header["Bearer ".Length..].Trim())
            ? JwtBearerDefaults.AuthenticationScheme
            : ApiKeyHandler.SchemeName;
    }

    /// <summary>A compact JWS (three parts) or JWE (five), in base64url.</summary>
    public static bool LooksLikeJwt(string value)
    {
        var parts = value.Split('.');
        return parts.Length is 3 or 5
            && parts.Take(2).All(p => p.Length > 0)
            && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
    }

    /// <summary>
    /// A session from another mode is signed out, and so is a Local user's once they're disabled or removed, or their password
    /// or roles change (the stamp differs). A Local session takes the user's current roles.
    /// </summary>
    private static async Task ValidateSession(CookieValidatePrincipalContext context, AuthMode mode)
    {
        var principal = context.Principal!;
        var ok = principal.FindFirst(ModeClaim)?.Value == mode.ToString();
        if (ok && mode == AuthMode.Local)
        {
            var options = context.HttpContext.RequestServices.GetRequiredService<IOptions<LoginOptions>>().Value;
            var user = options.UserOf(principal) is { } name ? context.HttpContext.RequestServices.GetRequiredService<LocalUsers>().Find(name) : null;
            ok = user is { Disabled: false } && principal.FindFirst(StampClaim)?.Value == user.SecurityStamp;
            if (ok && !AppRoles.Of(user!.Roles).ToHashSet().SetEquals(LoginOptions.RolesOf(principal)))
            {
                context.ReplacePrincipal(LocalPrincipal(user, options));
                context.ShouldRenew = true;
            }
        }
        if (!ok)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }
    }

    private static void CheckApiKeys(LoginOptions options)
    {
        foreach (var (key, i) in options.ApiKeys.Select((k, i) => (k, i)))
        {
            var where = $"Authorization:ApiKeys:{i}";
            if (string.IsNullOrWhiteSpace(key.Name))
                throw new InvalidOperationException($"{where}:Name isn't set. Every API key names the app or tool that uses it.");
            if (key.Key is not { Length: >= 16 } || LooksLikeJwt(key.Key))
                throw new InvalidOperationException($"{where}:Key must be at least 16 characters, and not a JWT.");
            if (key.Roles.FirstOrDefault(r => AppRoles.Canonical(r) is null) is { } unknown)
                throw new InvalidOperationException($"{where}:Roles has '{unknown}'. Roles are {string.Join(", ", AppRoles.All)}.");
        }
        if (options.ApiKeys.GroupBy(k => k.Key).Any(g => g.Count() > 1))
            throw new InvalidOperationException("Two Authorization:ApiKeys share a key. Give each app or tool its own.");
    }

    /// <summary>
    /// The session is a cookie, so another site's page could send it along with a write, or sign the browser in as
    /// someone else. Browsers say where a request came from in Sec-Fetch-Site; the UI's own calls are same-origin. A
    /// bearer token isn't sent on its own, so it's left alone, except on the model's path, where a bearer value that is
    /// no key lets the session answer (see <see cref="ApiKeyHandler"/>).
    /// </summary>
    private static async Task RefuseCrossSiteWrites(HttpContext context, RequestDelegate next)
    {
        var method = context.Request.Method;
        if (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !HttpMethods.IsOptions(method)
            && (context.Request.Path.StartsWithSegments(ApiKeyHandler.SessionFallbackPath)
                || !context.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            && context.Request.Headers["Sec-Fetch-Site"].ToString() is { Length: > 0 } site
            && site is not ("same-origin" or "none"))
        {
            await Results.Json(new ApiError("CROSS_SITE", "Changes come from Mission Control's own pages."), statusCode: StatusCodes.Status403Forbidden)
                .ExecuteAsync(context);
            return;
        }
        await next(context);
    }

    /// <summary>A path on this site to go back to, or the scenario list: never somewhere else.</summary>
    public static string LocalPath(string? returnUrl) =>
        returnUrl is { Length: > 0 } url && url[0] == '/' && !url.StartsWith("//") && !url.StartsWith("/\\") && !url.Any(char.IsControl)
            ? url
            : "/";
}

/// <summary>
/// An app or tool's <c>Authorization: Bearer &lt;key&gt;</c>, checked against <c>Authorization:ApiKeys</c> in constant time.
/// The caller is the key's Name, with its Roles.
/// </summary>
public sealed class ApiKeyHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, IOptions<LoginOptions> login)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "ApiKey";

    /// <summary>The model proxy, the one place a bearer value that is no key falls back to the person's session.</summary>
    public const string SessionFallbackPath = "/api/model";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return AuthenticateResult.NoResult();
        var settings = login.Value;
        var key = Match(settings.ApiKeys, header["Bearer ".Length..].Trim());
        if (key is null)
        {
            // The agent in the browser reaches the model through an OpenAI client, which always sends a key (a
            // placeholder: the API holds the real one). There, and only there, the person's session still says who is
            // asking; everywhere else a bearer value stays outside the cookie's cross-site check, so it must be a key.
            var session = Request.Path.StartsWithSegments(SessionFallbackPath)
                ? await Context.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme)
                : null;
            return session is { Succeeded: true } ? session : AuthenticateResult.Fail("The bearer token isn't a valid token or API key.");
        }
        var identity = new ClaimsIdentity(
            [
                new Claim(settings.UserClaim, key.Name),
                new Claim("sub", $"apikey:{key.Name}"),
                .. AppRoles.Of(key.Roles).Select(r => new Claim(Login.RoleClaim, r))
            ],
            SchemeName, settings.UserClaim, Login.RoleClaim);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    /// <summary>The key <paramref name="presented"/> is, comparing hashes in constant time and every key every time.</summary>
    public static ApiKeyOptions? Match(IEnumerable<ApiKeyOptions> keys, string presented)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(presented));
        ApiKeyOptions? match = null;
        foreach (var key in keys)
        {
            var equal = key.Key.Length > 0 && CryptographicOperations.FixedTimeEquals(hash, SHA256.HashData(Encoding.UTF8.GetBytes(key.Key)));
            if (equal && match is null)
                match = key;
        }
        return match;
    }
}
