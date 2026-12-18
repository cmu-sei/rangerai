// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MissionControl.Api.Domain;

/// <summary>The rules of the question ledger, as pure functions over a scenario type and a scenario's rows.</summary>
public static class Ledger
{
    /// <summary>How answers are stored: readable text, not \u escapes.</summary>
    public static readonly JsonSerializerOptions Storage = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Null when <paramref name="value"/> fits the question; otherwise what it takes, worded for the agent. For an events
    /// question, <paramref name="previous"/> is the answer it replaces, whose ids events without one keep.
    /// </summary>
    public static string? ValidateValue(ScenarioTypeQuestion q, JsonNode? value, out JsonNode? canonical, JsonNode? previous = null)
    {
        canonical = null;
        switch (q.Answer)
        {
            case AnswerType.Text:
                if (AsString(value) is not { } text || string.IsNullOrWhiteSpace(text))
                    return $"'{q.Id}' takes non-empty text.";
                canonical = JsonValue.Create(text);
                return null;

            case AnswerType.Choice:
                var picked = AsString(value)?.Trim();
                var option = q.Options!.FirstOrDefault(o => string.Equals(o, picked, StringComparison.OrdinalIgnoreCase));
                if (option is null)
                    return $"'{q.Id}' takes one of: {string.Join(", ", q.Options!)}.";
                canonical = JsonValue.Create(option);
                return null;

            case AnswerType.List:
                var items = value is JsonArray array ? array.Select(AsString).ToList() : null;
                if (items is not { Count: > 0 } || items.Any(string.IsNullOrWhiteSpace))
                    return $"'{q.Id}' takes a list of strings, like [\"{ListExample(q)}\"].";
                canonical = new JsonArray(items.Select(i => (JsonNode?)JsonValue.Create(i)).ToArray());
                return null;

            case AnswerType.Events:
                var problem = TimelineEvents.Validate(q.Id, value, previous, q.IdPrefix, out var events);
                canonical = events;
                return problem;

            case AnswerType.People:
                var wrong = People.Validate(q.Id, value, previous, out var people);
                canonical = people;
                return wrong;

            default:
                throw new ArgumentOutOfRangeException(nameof(q), q.Answer, null);
        }
    }

    /// <summary>
    /// The open stage and its gate. The gate passes, and the stage can close, when every question is answered (or
    /// recorded as not applying) and every draft due after the stage is written. Its findings also hold what the
    /// scenario checks (<see cref="ScenarioChecks"/>) find in every answer so far: those never keep a stage open, and a
    /// stop among them keeps the scenario from being executed.
    /// </summary>
    public static ProgressView Progress(ScenarioType scenarioType, Scenario scenario, IReadOnlyList<Decision> decisions) =>
        Progress(scenarioType, scenario, decisions, null);

    /// <param name="enclave">The scenario's enclave, for the check that compares the Hosts answer with it.</param>
    public static ProgressView Progress(ScenarioType scenarioType, Scenario scenario, IReadOnlyList<Decision> decisions, Enclave? enclave)
    {
        var stage = scenarioType.Stages[scenario.Stage];
        var answered = decisions.ToDictionary(d => d.QuestionId);
        // Every stage up to the open one: a question the scenario type gained after its stage closed is asked like any other.
        var open = scenarioType.Stages.Take(scenario.Stage + 1)
            .SelectMany(s => s.Questions.Where(q => !answered.ContainsKey(q.Id)).Select(q => QuestionView.From(q, s.Number))).ToList();
        var findings = open.Select(q => new Finding(Finding.Stop, Finding.QuestionOpen, $"'{q.Id}' is not answered.", q.Stage, q.Id)).ToList();

        var drafts = ReadDrafts(scenario);
        List<string> draftsDue = open.All(q => q.Stage != stage.Number)
            ? scenarioType.Drafts.Where(d => d.DueAfterStage == stage.Number && IsBlank(drafts[d.Field])).Select(d => d.Field).ToList()
            : [];
        findings.AddRange(draftsDue.Select(f => new Finding(Finding.Stop, Finding.DraftMissing, $"The {f} draft isn't written yet.", stage.Number)));
        var passes = findings.Count == 0;
        findings.AddRange(ScenarioChecks.Run(scenarioType, scenario, decisions, enclave));

        return new ProgressView(
            scenarioType.Id,
            scenario.Stage,
            stage.Title,
            scenario.Stage == scenarioType.LastStage,
            new GateView(passes, findings),
            open,
            scenarioType.AllQuestions.Where(q => answered.ContainsKey(q.Id)).Select(q => AnsweredView.From(answered[q.Id])).ToList(),
            draftsDue,
            scenario.Delegated) { ScenarioTypeVersion = scenarioType.Version };
    }

    /// <summary>
    /// What the scenario still lacks in every stage, the ones not open yet too: each question nobody has answered and
    /// each draft nobody has written, as the findings <see cref="Progress"/> makes of the open stage's. It is for
    /// someone about to execute the scenario to read; what holds a stage closed is <see cref="Progress"/>'s alone.
    /// </summary>
    public static List<Finding> Lacks(ScenarioType scenarioType, Scenario scenario, IReadOnlyList<Decision> decisions)
    {
        var answered = decisions.Select(d => d.QuestionId).ToHashSet();
        var drafts = ReadDrafts(scenario);
        return scenarioType.Stages.SelectMany(s => s.Questions.Where(q => !answered.Contains(q.Id))
                .Select(q => new Finding(Finding.Stop, Finding.QuestionOpen, $"'{q.Id}' is not answered.", s.Number, q.Id))
                .Concat(scenarioType.Drafts.Where(d => d.DueAfterStage == s.Number && IsBlank(drafts[d.Field]))
                    .Select(d => new Finding(Finding.Stop, Finding.DraftMissing, $"The {d.Field} draft isn't written yet.", s.Number))))
            .ToList();
    }

    public static JsonObject ReadDrafts(Scenario scenario) => JsonNode.Parse(scenario.Drafts) as JsonObject ?? [];

    public static bool StageAnswered(ScenarioType scenarioType, int stage, IReadOnlyList<Decision> decisions) =>
        scenarioType.Stages[stage].Questions.All(q => decisions.Any(d => d.QuestionId == q.Id));

    private static bool IsBlank(JsonNode? node) => string.IsNullOrWhiteSpace(AsString(node));

    private static string? AsString(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static string ListExample(ScenarioTypeQuestion q) =>
        q.Recommended?.Split(';')[0].Trim() is { Length: > 0 } first ? first : "first item";
}
