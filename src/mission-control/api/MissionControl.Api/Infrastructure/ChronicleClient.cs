// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace MissionControl.Api.Infrastructure;

/// <summary>Where the Chronicle API is (<c>Chronicle:Url</c>), and its UI, for links (<c>Chronicle:UiUrl</c>).</summary>
public sealed class ChronicleOptions
{
    public const string Section = "Chronicle";
    public string Url { get; set; } = "http://localhost:5285";
    public string UiUrl { get; set; } = "http://localhost:4320";
    /// <summary>
    /// Whether Mission Control keeps each scenario's Chronicle record up to date by itself, from the moment the scenario
    /// is made. Off, the record is written only when an execution is made.
    /// </summary>
    public bool Sync { get; set; } = true;

    /// <summary>How long after a change the record is written, so a burst of edits is one write.</summary>
    public int SyncDebounceMilliseconds { get; set; } = 1500;

    /// <summary>The wait before the first retry of a write Chronicle didn't take; it doubles each time, up to <see cref="SyncRetryMaxSeconds"/>.</summary>
    public double SyncRetrySeconds { get; set; } = 5;

    public double SyncRetryMaxSeconds { get; set; } = 300;

    /// <summary>The wait before a write Chronicle refused (a 4xx) is tried again: long, since the same record is refused again.</summary>
    public double SyncRefusedRetrySeconds { get; set; } = 300;

    public string UiLink(string chronicleId) => $"{UiUrl.TrimEnd('/')}/events/{Uri.EscapeDataString(chronicleId)}";
}

/// <summary>A Chronicle call that didn't succeed: its status, and the API's own answer.</summary>
public sealed class ChronicleException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>
/// The Chronicle API, as Mission Control publishes to it: records whole, entries one at a time. A thin layer over the
/// Chronicle.Client library, which does the calling and retrying; this keeps Mission Control's JSON-shaped use of it
/// and its errors in Mission Control's terms.
/// </summary>
public sealed class ChronicleClient(global::Chronicle.Client.ChronicleClient api, IOptions<ChronicleOptions> options)
{
    /// <summary>The HttpClient's name, as the Chronicle.Client library registers it.</summary>
    public const string Client = global::Chronicle.Client.ChronicleClient.HttpClientName;

    /// <summary>The app Mission Control publishes as, by default.</summary>
    public const string App = "mission-control";

    public string UiLink(string chronicleId) => options.Value.UiLink(chronicleId);

    /// <summary>The whole record as the designer sees it, history included; null when there's no such Chronicle.</summary>
    public Task<JsonObject?> Get(string chronicleId, CancellationToken ct) =>
        Call(() => api.GetJsonAsync(chronicleId, global::Chronicle.Client.ChronicleView.Designer, ct));

    public Task Create(JsonObject record, CancellationToken ct) => Call(() => api.CreateJsonAsync(record, ct));

    /// <summary>
    /// Starts an execution's record, seeded from the scenario's: Chronicle copies its World, Intent and assignments.
    /// 409 when <paramref name="id"/> is taken; 404 when the scenario has no record.
    /// </summary>
    public Task CreateExecution(string scenarioId, string id, string name, CancellationToken ct) =>
        Call(async () =>
        {
            try
            {
                await api.CreateExecutionAsync(scenarioId, id, name, ct);
            }
            catch (System.Text.Json.JsonException)
            {
                // Made; only its answer is something this version of the library can't read, and nothing here needs it.
            }
            return true;
        });

    /// <summary>
    /// What would stop Chronicle from starting an execution from the scenario's record as it stands, found the way
    /// Chronicle finds it: the copy it would make (<c>ChronicleRecord.StartExecution</c>), checked by its own rules
    /// (<c>Validation.Check</c>), both from the Chronicle library this is built with. Nothing is stored. Empty when
    /// nothing would, when there is no such record, and when this version of the library can't read the record: then
    /// Chronicle's answer to starting the execution is the one that counts.
    /// </summary>
    public async Task<IReadOnlyList<string>> SeedFindings(string scenarioId, CancellationToken ct)
    {
        try
        {
            if (await Call(() => api.GetAsync(scenarioId, global::Chronicle.Client.ChronicleView.Designer, ct)) is not { Role: global::Chronicle.ChronicleRole.Scenario } scenario)
                return [];
            var seed = global::Chronicle.ChronicleRecord.StartExecution(scenario, $"{scenarioId}-x", scenario.Name, DateTimeOffset.UtcNow);
            return [.. global::Chronicle.Validation.Check(seed).Where(f => f.Severity == global::Chronicle.Severity.Error).Select(f => f.Message)];
        }
        catch (global::Chronicle.ChronicleException e)
        {
            // The copy can't even be made: an entry in the record breaks a rule. That is what Chronicle would say too.
            return [$"{e.Code}: {e.Message}"];
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }

    /// <summary>Appends one entry; returns it as stored, with its sequence.</summary>
    public Task<JsonObject?> Append(string chronicleId, JsonObject entry, CancellationToken ct) =>
        Call(() => api.PublishJsonAsync(chronicleId, entry, ct));

    /// <summary>Registers (or updates) one downstream agent; false when this Chronicle API has no subscribers yet (an older one answers 404).</summary>
    public async Task<bool> PutSubscriber(string chronicleId, string subscriberId, JsonObject body, CancellationToken ct)
    {
        try
        {
            await Call(() => api.RegisterSubscriberJsonAsync(chronicleId, subscriberId, body, ct));
            return true;
        }
        catch (ChronicleException e) when (e.Status is StatusCodes.Status404NotFound or StatusCodes.Status405MethodNotAllowed)
        {
            return false;
        }
    }

    /// <summary>
    /// Sets what the record says about itself beside its items: name, kind, scenario type and description. False when
    /// this Chronicle API is from before it could (it answers 404 or 405): the record keeps what it was made with.
    /// </summary>
    public async Task<bool> SetHeader(string chronicleId, JsonObject header, CancellationToken ct)
    {
        try
        {
            await Call(async () =>
            {
                await api.SetHeaderJsonAsync(chronicleId, header, ct);
                return true;
            });
            return true;
        }
        catch (ChronicleException e) when (e.Status is StatusCodes.Status404NotFound or StatusCodes.Status405MethodNotAllowed)
        {
            return false;
        }
    }

    /// <summary>Names who reads the record, and how far; it replaces the record's members.</summary>
    public Task SetMembers(string chronicleId, IReadOnlyList<global::Chronicle.Client.ChronicleMember> members, CancellationToken ct) =>
        Call(async () =>
        {
            await api.SetMembersAsync(chronicleId, members, ct);
            return true;
        });

    /// <summary>Makes the call, turning the library's errors into Mission Control's: 502 when the Chronicle API is down or failed.</summary>
    private async Task<T> Call<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (global::Chronicle.Client.ChronicleApiException e)
        {
            throw e.IsUnavailable
                ? new ChronicleException(StatusCodes.Status502BadGateway,
                    e.Status is null ? $"{e.Message} Check Chronicle:Url in the API's settings." : e.Message)
                : new ChronicleException((int)e.Status!.Value, e.Message);
        }
    }
}
