// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.AspNetCore.DataProtection;
using Chronicle;
using Chronicle.Api.Services;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

// Bodies read and write exactly as the spec's own JSON does.
// Every action says who may call it (RequiresAttribute), and RequiresFilter enforces it.
builder.Services.AddControllers(options => options.Filters.Add<RequiresFilter>())
    .AddJsonOptions(options => ChronicleJson.Apply(options.JsonSerializerOptions));

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ChronicleExceptionHandler>();
builder.Services.AddHealthChecks();

builder.Services.AddSingleton(sp => new ChronicleStore(
    sp.GetRequiredService<IConfiguration>().GetConnectionString("Chronicle") ?? "Data Source=chronicle.db",
    sp.GetRequiredService<ILogger<ChronicleStore>>()));

// The live side: activity, subscribers (in the same SQLite), their agents and the WebSocket that carries it all.
builder.Services.AddSingleton(sp => new MembershipStore(
    sp.GetRequiredService<IConfiguration>().GetConnectionString("Chronicle") ?? "Data Source=chronicle.db"));
builder.Services.AddSingleton<Access>();
builder.Services.AddScoped<RequiresFilter>();
builder.Services.AddSingleton<LiveHub>();
builder.Services.AddSingleton(sp => new SubscriberStore(
    sp.GetRequiredService<IConfiguration>().GetConnectionString("Chronicle") ?? "Data Source=chronicle.db")
{
    AgentModel = sp.GetRequiredService<IOptions<ModelOptions>>().Value.Name
});
builder.Services.AddSingleton<ActivityService>();
builder.Services.AddSingleton<AgentRunner>();
// The one model every agent writes with, and how it is reached: Model:Method is local or bedrock.
builder.Services.AddOptions<ModelOptions>().Bind(builder.Configuration.GetSection(ModelOptions.Section))
    .Validate(o => o.IsLocal || o.IsBedrock, $"Model:Method must be '{ModelOptions.MethodLocal}' or '{ModelOptions.MethodBedrock}'.")
    .ValidateOnStart();
builder.Services.AddSingleton<IBedrockModel, AwsBedrockModel>();
builder.Services.AddHttpClient(AgentRunner.Client, c => c.Timeout = TimeSpan.FromMinutes(5));

// Sign-in, as Authorization:Mode: None, Local (Chronicle's own users, in the same SQLite) or Keycloak.
builder.Services.AddSingleton(sp => new LocalUsers(
    sp.GetRequiredService<IConfiguration>().GetConnectionString("Chronicle") ?? "Data Source=chronicle.db",
    sp.GetRequiredService<IOptions<LoginOptions>>(), sp.GetRequiredService<ILogger<LocalUsers>>()));
// DataProtection:KeysPath keeps the keys that sign session cookies on disk (the container image sets it to its
// volume), so sign-ins survive a restart and are shared by every replica that mounts it.
if (builder.Configuration["DataProtection:KeysPath"] is { Length: > 0 } keysPath)
    builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(keysPath));

var mode = builder.AddLogin();
var login = mode != AuthMode.None;
var loginOptions = builder.Configuration.GetSection(LoginOptions.Section).Get<LoginOptions>() ?? new LoginOptions();

// OpenAPI document at /openapi/v1.json, browsable at /swagger (Development only).
builder.Services.AddOpenApi(options =>
{
    if (mode == AuthMode.Keycloak)
        options.AddKeycloakSecurity(loginOptions);
    if (login)
        options.AddApiKeySecurity();
});

var app = builder.Build();

var store = app.Services.GetRequiredService<ChronicleStore>();
store.Load();
app.Services.GetRequiredService<SubscriberStore>().Load();
var memberships = app.Services.GetRequiredService<MembershipStore>();
memberships.Load();
if (mode == AuthMode.Local)
    app.Services.GetRequiredService<LocalUsers>().Prepare();
if (app.Configuration.GetValue<bool>("Samples:Seed"))
    await SampleSeeder.Seed(store,
        Path.GetFullPath(app.Configuration["Samples:Directory"] ?? "../samples", app.Environment.ContentRootPath), app.Logger);
// Records from before memberships belong to nobody, so only Administrators and apps see them, unless this names a Designer.
if (app.Configuration["Authorization:BackfillDesigner"] is { Length: > 0 } backfill
    && memberships.Backfill(backfill.Trim(), store.All().Select(c => c.Record.Id)) is > 0 and var backfilled)
    app.Logger.LogInformation("Made {User} the Designer of {Count} Chronicles with no members (Authorization:BackfillDesigner).", backfill, backfilled);

// PathBase (e.g. /chronicle) first, then everything else under it.
app.UseAppPathBase();
app.UseExceptionHandler();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });
app.UseStatusCodePages();

if (login)
    app.UseLogin();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint($"{Login.PathBaseOf(app.Configuration)}/openapi/v1.json", "Chronicle API v1");
        options.DocumentTitle = "Chronicle API";
        if (mode == AuthMode.Keycloak)
            options.UseKeycloakLogin(loginOptions);
    });
}

app.MapHealthChecks("/health");
// With a sign-in, every controller needs a signed-in user, an app's token or an API key unless it says AllowAnonymous.
var controllers = app.MapControllers();
if (login)
    controllers.RequireAuthorization();
app.Run();

public partial class Program;
