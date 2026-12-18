// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Tests;

/// <summary>Calls the tests share. Writes go through the HTTP API; only setup shortcuts touch the database.</summary>
public static class TestApi
{
    public const string TabletopType = "crucible-tabletop";
    public const string SmallUnitType = "small-unit-team-exercise";

    public static async Task<int> CreateScenario(HttpClient client, string name = "Harbor Blackout", string scenarioTypeId = TabletopType)
    {
        var response = await client.PostAsJsonAsync("/api/scenarios", new { name, scenarioTypeId });
        response.EnsureSuccessStatusCode();
        return (int)(await Body(response))["id"]!;
    }

    public static Task<HttpResponseMessage> Put(HttpClient client, int scenarioId, string questionId, object body) =>
        client.PutAsJsonAsync($"/api/scenarios/{scenarioId}/decisions/{questionId}", body);

    public static async Task<JsonObject> Progress(HttpClient client, int scenarioId) =>
        (await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{scenarioId}/progress"))!;

    public static async Task<JsonObject> Body(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonObject>())!;

    public static async Task<string> Code(HttpResponseMessage response) => (string)(await Body(response))["code"]!;

    private static readonly ScenarioTypeCatalog ScenarioTypes = new(ApiFactory.ScenarioTypesDirectory);
    private static readonly ScenarioType Tabletop = ScenarioTypes.Find(TabletopType)!;

    public static ScenarioType ScenarioTypeOf(string id) => ScenarioTypes.Find(id)!;

    /// <summary>A value every question of its type accepts, and that the scenario checks have nothing to stop: a time slot with a length, a real ATT&CK technique.</summary>
    public static object ValidValue(ScenarioTypeQuestion q) => q.Answer switch
    {
        _ when q.Path == "/engagement/timeSlot" => "Four hours",
        _ when q.Path == "/scenario/attackTechniques" => new[] { "T1566 Phishing" },
        AnswerType.Choice => q.Options![0],
        AnswerType.List or AnswerType.Events => new[] { $"Item for {q.Id}" },
        AnswerType.People => new { groups = new[] { new { name = "Office staff", count = 3 } } },
        _ => $"Answer for {q.Id}"
    };

    /// <summary>Answers every question of <paramref name="stage"/> as a person; the tabletop scenario type unless another is given.</summary>
    public static async Task AnswerStage(HttpClient client, int scenarioId, int stage, ScenarioType? scenarioType = null)
    {
        foreach (var q in (scenarioType ?? Tabletop).Stages[stage].Questions)
            (await Put(client, scenarioId, q.Id, new { value = ValidValue(q) })).EnsureSuccessStatusCode();
    }

    public static Task<HttpResponseMessage> Advance(HttpClient client, int scenarioId) =>
        client.PostAsync($"/api/scenarios/{scenarioId}/advance", null);

    public static Task<HttpResponseMessage> Draft(HttpClient client, int scenarioId, string text, string field = "executiveSummary") =>
        client.PutAsJsonAsync($"/api/scenarios/{scenarioId}/drafts/{field}", new { text });

    /// <summary>Answers, drafts and advances as the owner until <paramref name="target"/> is the open stage.</summary>
    public static async Task ReachStage(HttpClient owner, int scenarioId, int target, ScenarioType? scenarioType = null)
    {
        scenarioType ??= Tabletop;
        for (var stage = 0; stage < target; stage++)
        {
            await AnswerStage(owner, scenarioId, stage, scenarioType);
            if (scenarioType.Drafts.Any(d => d.DueAfterStage == stage))
                (await Draft(owner, scenarioId, "A summary.")).EnsureSuccessStatusCode();
            (await Advance(owner, scenarioId)).EnsureSuccessStatusCode();
        }
    }

    /// <summary>What the preview says an execution would be made from, as a caller sends it back.</summary>
    public static async Task<string> BasedOn(HttpClient client, int scenarioId) =>
        (string)(await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{scenarioId}/executions/preview"))!["basedOn"]!;

    /// <summary>
    /// Makes an execution as the dialog does: with the preview's basedOn, read just before, unless <paramref name="body"/>
    /// carries one of its own. A caller who can't read the preview sends one that names nothing.
    /// </summary>
    public static async Task<HttpResponseMessage> PostExecution(HttpClient client, int scenarioId, object? body = null)
    {
        var sent = System.Text.Json.JsonSerializer.SerializeToNode(body ?? new { }) as JsonObject ?? [];
        if (!sent.ContainsKey("basedOn"))
        {
            var preview = await client.GetAsync($"/api/scenarios/{scenarioId}/executions/preview");
            sent["basedOn"] = preview.IsSuccessStatusCode ? (string)(await Body(preview))["basedOn"]! : "unread";
        }
        return await client.PostAsJsonAsync($"/api/scenarios/{scenarioId}/executions", sent);
    }

    public static async Task<string[]> FindingCodes(HttpClient client, int scenarioId) =>
        (await Progress(client, scenarioId))["gate"]!["findings"]!.AsArray().Select(f => (string)f!["code"]!).ToArray();

    /// <summary>Every scenario queued for Chronicle has been tried once: nothing is on its way.</summary>
    public static Task Flushed(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> app) => app.Services.GetRequiredService<ChronicleSync>().Flush();

    /// <summary>
    /// The scenario's record holds it as it stands: the queue flushed, then written here in its turn, which is what the
    /// background sync does (and all there is with sync off). Returns what the write did.
    /// </summary>
    public static async Task<PublishResult> Synced(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> app, int scenarioId)
    {
        await Flushed(app);
        using var turn = await app.Services.GetRequiredService<KeyedLocks>().Hold(KeyedLocks.Scenario(scenarioId), CancellationToken.None);
        using var scope = app.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<ScenarioRecord>().Write(scenarioId, CancellationToken.None))!;
    }

    /// <summary>
    /// Setup shortcut: open a later stage without answering the earlier ones. <paramref name="app"/> is the host the
    /// test calls: asking the <see cref="ApiFactory"/> an app was made from starts a second host on the same database,
    /// and with <see cref="ApiFactory.ChronicleSync"/> on that host's own sync, which has no Chronicle to reach, keeps
    /// marking the scenario's record as behind after the test's host wrote it.
    /// </summary>
    public static void SetStage(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> app, int scenarioId, int stage)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BuilderDb>();
        db.Scenarios.Single(s => s.Id == scenarioId).Stage = stage;
        db.SaveChanges();
    }
}
