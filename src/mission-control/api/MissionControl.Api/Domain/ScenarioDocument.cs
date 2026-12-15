// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace MissionControl.Api.Domain;

/// <summary>
/// The full scenario JSON that consumers pull, assembled from the ledger on every read. Each answer sits at its
/// question's path, each draft at its own; nothing in it is stored twice.
/// </summary>
public static class ScenarioDocument
{
    public const string SchemaVersion = "0.7.0";

    /// <summary>
    /// "building" while the scenario has open questions, drafts to write or anything else stopping its gate; "ready" (to
    /// execute) once its last stage's gate passes and no check stops it. It is a label: an execution can be made of a scenario still building.
    /// </summary>
    /// <param name="enclave">The scenario's enclave, as Execute reads it (<see cref="ExecuteGate.Findings"/>): a check that stops Execute keeps the scenario building.</param>
    public static string Status(ScenarioType scenarioType, Scenario scenario, IReadOnlyList<Decision> decisions, Enclave? enclave) =>
        Status(Ledger.Progress(scenarioType, scenario, decisions, enclave));

    private static string Status(ProgressView progress) =>
        progress is { LastStage: true, Gate: { Passes: true } gate } && !gate.Findings.Any(f => f.StopsExecute()) ? "ready" : "building";

    /// <param name="executions">How many executions the scenario has had, for the document's count.</param>
    /// <param name="citations">
    /// Whether each decision carries the passages it cites: for the scenario's designers only. Off for everything else
    /// made from the document, so neither a rendered document nor the Chronicle record holds a source's words.
    /// </param>
    public static JsonObject Build(ScenarioType scenarioType, Scenario scenario, IReadOnlyList<Decision> decisions, Enclave? enclave = null, int executions = 0,
        bool citations = false)
    {
        // One reading, with the enclave, for the status and the findings: the status never says ready beside a stop.
        var progress = Ledger.Progress(scenarioType, scenario, decisions, enclave);
        var doc = new JsonObject
        {
            ["schemaVersion"] = SchemaVersion,
            ["scenarioType"] = new JsonObject { ["id"] = scenarioType.Id, ["version"] = scenario.ScenarioTypeVersion, ["kind"] = scenarioType.Kind ?? ScenarioType.DefaultKind },
            ["slug"] = scenario.Slug,
            ["name"] = scenario.Name,
            ["status"] = Status(progress),
            ["stage"] = scenario.Stage
        };
        if (scenario.Version is { } version)
            doc["version"] = version;
        doc["executions"] = executions;

        var byQuestion = decisions.ToDictionary(d => d.QuestionId);
        var record = new JsonArray();
        foreach (var q in scenarioType.AllQuestions)
        {
            if (!byQuestion.TryGetValue(q.Id, out var decision))
                continue;
            // A question that doesn't apply has no place in the document: only its decision says so, and why.
            var value = JsonNode.Parse(decision.Value);
            if (!decision.NotApplicable)
                Place(doc, q.Path, Shape(q, value));
            var entry = new JsonObject
            {
                ["question"] = q.Id,
                [decision.NotApplicable ? "notApplicable" : "value"] = decision.NotApplicable ? true : value?.DeepClone(),
                ["who"] = Name(decision.Who),
                ["by"] = decision.DecidedBy,
                ["via"] = Name(decision.Via),
                ["time"] = decision.Time
            };
            if (decision.Reason is not null)
                entry["reason"] = decision.Reason;
            if (citations && Citations.View(decision.Citations) is { } cited)
                entry["citations"] = JsonSerializer.SerializeToNode(cited, Citations.Json);
            record.Add(entry);
        }

        var drafts = Ledger.ReadDrafts(scenario);
        foreach (var draft in scenarioType.Drafts)
            if (drafts[draft.Field] is JsonValue text && !string.IsNullOrWhiteSpace(text.GetValue<string>()))
                Place(doc, draft.Path, text.DeepClone());

        doc["decisions"] = record;
        doc["findings"] = new JsonArray(progress.Gate.Findings.Select(f => (JsonNode?)Finding(f)).ToArray());
        if (enclave is not null)
            doc["deployments"] = new JsonArray(Deployment(enclave));
        return doc;
    }

    /// <summary>A finding as the document carries it: where it is and what to do about it, when it says.</summary>
    private static JsonObject Finding(Finding f)
    {
        var finding = new JsonObject { ["severity"] = f.Severity, ["code"] = f.Code, ["message"] = f.Message, ["stage"] = f.Stage };
        if (f.QuestionId is not null)
            finding["question"] = f.QuestionId;
        if (f.Item is { } item)
            finding["item"] = item;
        if (f.Hint is not null)
            finding["hint"] = f.Hint;
        return finding;
    }

    /// <summary>The deployment built for the scenario on GraySpace: its enclave's slug, and the version GraySpace stored once it's saved there.</summary>
    private static JsonObject Deployment(Enclave enclave)
    {
        var deployment = new JsonObject { ["target"] = "grayspace" };
        if (JsonNode.Parse(enclave.Spec)?["slug"] is JsonValue slug)
            deployment["enclave"] = slug.DeepClone();
        if (enclave.Version is not null)
            deployment["version"] = enclave.Version;
        return deployment;
    }

    /// <summary>
    /// A list answer with an id prefix or a visibility becomes items; an events answer becomes events, each with its id,
    /// its title (also as text, for readers of items) and the question's visibility; every other answer stays as it is.
    /// </summary>
    private static JsonNode? Shape(ScenarioTypeQuestion q, JsonNode? value)
    {
        if (q.Answer == AnswerType.Events)
            return new JsonArray(TimelineEvents.Read(value, q.IdPrefix).Select(e =>
            {
                var item = TimelineEvents.ToJson(e);
                item["text"] = e.Title;
                if (q.Visibility is not null)
                    item["visibility"] = q.Visibility;
                return (JsonNode)item;
            }).ToArray());
        if (q.Answer != AnswerType.List || value is not JsonArray list || (q.IdPrefix is null && q.Visibility is null))
            return value;
        var items = new JsonArray();
        for (var i = 0; i < list.Count; i++)
        {
            var item = new JsonObject();
            if (q.IdPrefix is not null)
                item["id"] = $"{q.IdPrefix}{i + 1}";
            item["text"] = list[i]?.DeepClone();
            if (q.Visibility is not null)
                item["visibility"] = q.Visibility;
            items.Add(item);
        }
        return items;
    }

    /// <summary>Sets <paramref name="value"/> at a path like /engagement/participants, creating objects on the way.</summary>
    private static void Place(JsonObject root, string path, JsonNode? value)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var node = root;
        foreach (var part in parts[..^1])
        {
            if (node[part] is not JsonObject child)
                node[part] = child = [];
            node = child;
        }
        node[parts[^1]] = value;
    }

    private static string Name<T>(T value) where T : Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());
}
