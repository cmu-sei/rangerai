// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.AspNetCore.DataProtection;
using System.Text.Json;
using System.Text.Json.Serialization;
using MissionControl.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MissionControl.Api.Endpoints;
using MissionControl.Api.Endpoints.Model;
using MissionControl.Api.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
    options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});

// Filled from the database at startup; publishing adds to it.
builder.Services.AddSingleton<ScenarioTypeCatalog>();
builder.Services.AddTransient<ScenarioTypeDrafter>();

builder.Services.AddDbContext<BuilderDb>((sp, options) =>
    options.UseSqlite(sp.GetRequiredService<IConfiguration>().GetConnectionString("Builder") ?? "Data Source=mission-control.db"));

// The one model, and how it is reached: Model:Method is local or bedrock.
builder.Services.AddOptions<ModelOptions>().Bind(builder.Configuration.GetSection(ModelOptions.Section))
    .Validate(o => o.IsLocal || o.IsBedrock, $"Model:Method must be '{ModelOptions.MethodLocal}' or '{ModelOptions.MethodBedrock}'.")
    .ValidateOnStart();
builder.Services.AddSingleton<IBedrockModel, AwsBedrockModel>();
builder.Services.AddSingleton<BedrockCaching>();
builder.Services.AddScoped<ModelCallLog>();
builder.Services.AddHttpClient(ChatCompletionsEndpoint.Client)
    .ConfigureHttpClient((sp, client) =>
        client.Timeout = TimeSpan.FromMinutes(sp.GetRequiredService<IOptions<ModelOptions>>().Value.TimeoutMinutes));

builder.Services.AddHttpClient(SourceText.WebClient, client =>
{
    client.Timeout = TimeSpan.FromSeconds(20);
    // Sites that turn away unnamed clients (Wikipedia, for one) answer 403 without this.
    client.DefaultRequestHeaders.UserAgent.ParseAdd(SourceText.UserAgent);
});

builder.Services.AddHttpClient(GraySpaceClient.Client, client => client.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<GraySpaceCallLog>();
builder.Services.AddScoped<GraySpaceClient>();
// Each execution of a scenario with a network is its own GraySpace deployment; the reconciler steps them through deploy and teardown.
builder.Services.Configure<RunOptions>(builder.Configuration.GetSection(RunOptions.Section));
builder.Services.AddScoped<RunSteps>();
builder.Services.AddSingleton<RunReconciler>();
builder.Services.AddSingleton<KeyedLocks>();
builder.Services.AddMemoryCache();
builder.Services.AddHostedService(sp => sp.GetRequiredService<RunReconciler>());

builder.Services.Configure<ChronicleOptions>(builder.Configuration.GetSection(ChronicleOptions.Section));
// The Chronicle.Client library calls the API (named HttpClient "chronicle"); ChronicleClient is Mission Control's layer over it.
var chronicleHttp = Chronicle.Client.ServiceCollectionExtensions.AddChronicleClient(builder.Services, o =>
{
    builder.Configuration.GetSection(ChronicleOptions.Section).Bind(o);
    o.App ??= ChronicleClient.App;
});
// A Chronicle with a sign-in takes Mission Control's own token (Chronicle:Token): a service account's, or an API key.
builder.Services.Configure<ChronicleTokenOptions>(builder.Configuration.GetSection(ChronicleTokenOptions.Section));
if (builder.Configuration.GetSection(ChronicleTokenOptions.Section).Get<ChronicleTokenOptions>() is { Enabled: true })
{
    builder.Services.AddHttpClient(ChronicleToken.Client, client => client.Timeout = TimeSpan.FromSeconds(20));
    builder.Services.AddSingleton<ChronicleToken>();
    builder.Services.AddTransient<ChronicleTokenHandler>();
    chronicleHttp.AddHttpMessageHandler<ChronicleTokenHandler>();
}
builder.Services.AddScoped<ChronicleClient>();
builder.Services.AddScoped<ChroniclePublisher>();
// Each scenario's record is kept up to date in the background, from the moment the scenario is made.
builder.Services.AddScoped<ScenarioRecord>();
builder.Services.AddSingleton<ChronicleSync>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ChronicleSync>());
builder.Services.AddSingleton<ExecuteChecks>();
builder.Services.AddSingleton<AppNames>();
builder.Services.AddScoped<AsBuiltRelay>();
builder.Services.AddScoped<TimelineActions>();
builder.Services.Configure<EnclaveDraftOptions>(builder.Configuration.GetSection(EnclaveDraftOptions.Section));

// Sign-in, as Authorization:Mode: None, Local (Mission Control's own users, in the same SQLite) or Keycloak.
builder.Services.AddSingleton(sp => new LocalUsers(
    sp.GetRequiredService<IConfiguration>().GetConnectionString("Builder") ?? "Data Source=mission-control.db",
    sp.GetRequiredService<IOptions<LoginOptions>>(), sp.GetRequiredService<ILogger<LocalUsers>>()));
// DataProtection:KeysPath keeps the keys that sign session cookies on disk (the container image sets it to its
// volume), so sign-ins survive a restart and are shared by every replica that mounts it.
if (builder.Configuration["DataProtection:KeysPath"] is { Length: > 0 } keysPath)
    builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(keysPath));

var mode = builder.AddLogin();
var login = mode != AuthMode.None;
var loginOptions = builder.Configuration.GetSection(LoginOptions.Section).Get<LoginOptions>() ?? new LoginOptions();

builder.AddApiEndpoints();

// OpenAPI document at /openapi/v1.json, browsable at /swagger (Development only).
builder.Services.AddOpenApi(options =>
{
    if (mode == AuthMode.Keycloak)
        options.AddKeycloakSecurity(loginOptions);
    if (login)
        options.AddApiKeySecurity();
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<BuilderDb>();
    db.Database.EnsureCreated();
    // EnsureCreated leaves an existing file alone, so tables added since are made here, idempotently.
    Memberships.Prepare(db);
    ScenarioTable.Prepare(db);
    CitationColumns.Prepare(db);
    RunTable.Prepare(db);
    ModelCallTable.Prepare(db);
    if (mode == AuthMode.Local)
        app.Services.GetRequiredService<LocalUsers>().Prepare();
    var scenarioTypes = scope.ServiceProvider.GetRequiredService<ScenarioTypeCatalog>();
    await ScenarioTypeStore.Seed(db, Path.GetFullPath(app.Configuration["ScenarioTypes:Directory"] ?? "../../scenario-types", app.Environment.ContentRootPath), CancellationToken.None);
    await ScenarioTypeStore.Load(db, scenarioTypes, CancellationToken.None);
    var libraries = Path.GetFullPath(app.Configuration["Libraries:Directory"] ?? "../../libraries", app.Environment.ContentRootPath);
    await LibrarySeeder.Seed(db, scenarioTypes, libraries, CancellationToken.None);
}

// PathBase (e.g. /mission-control) first, then everything else under it.
app.UseAppPathBase();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint($"{Login.PathBaseOf(app.Configuration)}/openapi/v1.json", "Mission Control API v1");
        options.DocumentTitle = "Mission Control API";
        if (mode == AuthMode.Keycloak)
            options.UseKeycloakLogin(loginOptions);
    });
}

if (login)
    app.UseLogin();

app.MapApiEndpoints(requireUser: login);
app.Run();

public partial class Program;
