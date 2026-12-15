// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using System.Net.Http.Json;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Tests;

/// <summary>The API on a fresh SQLite file and the repository's own scenario types.</summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    /// <summary>experimental/mission-control/scenario-types, from the test assembly's bin folder.</summary>
    public static string ScenarioTypesDirectory =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../scenario-types"));

    /// <summary>experimental/mission-control/libraries, the starter libraries.</summary>
    public static string LibrariesDirectory =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../libraries"));

    /// <summary>A fresh file, or <paramref name="database"/> to start a second host on another's file.</summary>
    public ApiFactory(string? database = null) =>
        Database = database ?? Path.Combine(Path.GetTempPath(), $"sb-test-{Guid.NewGuid():N}.db");

    public string Database { get; }

    /// <summary>
    /// Whether scenarios' Chronicle records are kept up to date in the background; off, so tests never reach a Chronicle
    /// they didn't fake. On, nothing is written until a test flushes the queue (<see cref="TestApi.Flushed"/>), unless
    /// <see cref="ChronicleSyncDebounce"/> says sooner.
    /// </summary>
    public bool ChronicleSync { get; init; }

    /// <summary>The wait between a change and its write, in milliseconds: an hour, so only a flush writes.</summary>
    public int ChronicleSyncDebounce { get; init; } = 3_600_000;

    /// <summary>
    /// Local mode, so callers are signed-in users with roles rather than whoever X-Forwarded-User names (in None mode,
    /// everyone is an Administrator). <see cref="Client"/> signs each user in, making them first with their
    /// <see cref="Roles"/>: <c>dev</c> is an Administrator and Content Developer, anyone else a Content Developer.
    /// </summary>
    public bool Local { get; init; }

    /// <summary>In <see cref="Local"/> mode, the roles of users the tests sign in as, over the defaults.</summary>
    public Dictionary<string, string[]> Roles { get; init; } = [];

    /// <summary>
    /// <c>GraySpace:SharedDeployment</c>: on, so the tests' fake GraySpace answers under the one deployment they connect
    /// (<c>/deployments/abc</c>). Off is how it ships: the server is connected, and each scenario gets a deployment.
    /// </summary>
    public bool SharedDeployment { get; init; } = true;

    public const string Password = "test-password-1";

    /// <summary>The web the API fetches URL sources from; set it before the first client.</summary>
    public Func<HttpRequestMessage, HttpResponseMessage>? Web { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Builder", $"Data Source={Database}");
        builder.UseSetting("ScenarioTypes:Directory", ScenarioTypesDirectory);
        builder.UseSetting("Libraries:Directory", LibrariesDirectory);
        builder.UseSetting("Chronicle:Sync", ChronicleSync ? "true" : "false");
        builder.UseSetting("Chronicle:SyncDebounceMilliseconds", ChronicleSyncDebounce.ToString());
        builder.UseSetting("Chronicle:SyncRetrySeconds", "0.05");
        // The wait doubles after each failure: capped low, so a slow machine never leaves a test waiting out a long one.
        builder.UseSetting("Chronicle:SyncRetryMaxSeconds", "0.5");
        builder.UseSetting("GraySpace:SharedDeployment", SharedDeployment ? "true" : "false");
        builder.UseSetting("GraySpace:RetryDelayMilliseconds", "1");   // retries are made, without the wait between
        builder.UseSetting("Runs:PollSeconds", "0");   // the tests step runs themselves (RunSteps)
        // A local model named "fake"; a test that wants Bedrock sets Model:Method and fakes IBedrockModel.
        builder.UseSetting("Model:Method", "local");
        builder.UseSetting("Model:Local:Url", "http://localhost:5299");
        builder.UseSetting("Model:Local:Model", "fake");
        builder.UseSetting("Model:Local:ApiKey", "");
        builder.UseSetting("Model:RetryDelayMilliseconds", "1");   // a busy model is asked again, without the wait between
        if (Local)
        {
            builder.UseSetting("Authorization:Mode", "Local");
            builder.UseSetting("Authorization:Local:AdminUsername", "dev");
            builder.UseSetting("Authorization:Local:AdminPassword", Password);
        }
        if (Web is { } web)
            builder.ConfigureServices(services =>
                services.AddHttpClient(SourceText.WebClient).ConfigurePrimaryHttpMessageHandler(() => new FakeWeb(web)));
    }

    private sealed class FakeWeb(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(answer(request));
    }

    /// <summary>A client calling as <paramref name="user"/>, through the agent when <paramref name="agent"/>.</summary>
    public HttpClient Client(string user = "dev", bool agent = false) => SignedIn(this, user, agent, Roles);

    /// <summary>
    /// A client of <paramref name="app"/> (this factory, or one made from it) as <paramref name="user"/>: named by
    /// X-Forwarded-User, or in Local mode (whatever the app's mode) made (with its roles) and signed in.
    /// </summary>
    public static HttpClient SignedIn(WebApplicationFactory<Program> app, string user = "dev", bool agent = false, Dictionary<string, string[]>? roles = null)
    {
        var client = app.CreateClient();
        if (app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<LoginOptions>>().Value.CurrentMode == AuthMode.Local)
        {
            var users = app.Services.GetRequiredService<LocalUsers>();
            if (users.Find(user) is null)
                users.Add(user, Password, roles?.GetValueOrDefault(user) ?? [AppRoles.ContentDeveloper]);
            else if (roles?.GetValueOrDefault(user) is { } wanted)
                users.Update(user, null, wanted, null);
            if (user == "dev" && roles?.ContainsKey(user) != true)
                users.Update(user, null, [AppRoles.Administrator, AppRoles.ContentDeveloper], null);
            var response = client.PostAsJsonAsync("/api/auth/login", new { username = user, password = Password }).GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"{user} didn't sign in: {(int)response.StatusCode}");
        }
        else
            client.DefaultRequestHeaders.Add("X-Forwarded-User", user);
        if (agent)
            client.DefaultRequestHeaders.Add("X-Via", "agent");
        return client;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        // Idle pooled connections hold the file and its write-ahead log open: let them go, then take all three files.
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var file in new[] { Database, Database + "-wal", Database + "-shm" })
            try { File.Delete(file); }
            catch (IOException) { }
    }
}
