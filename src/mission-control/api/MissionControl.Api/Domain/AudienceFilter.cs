// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;

namespace MissionControl.Api.Domain;

/// <summary>Who a document is for.</summary>
public enum Audience { Participants, Facilitators, Designers }

/// <summary>
/// What an audience may see of a scenario, decided before any template gets it: the decision ledger is for
/// designers; each question and draft carries its visibility in the scenario type file; list items carry their own.
/// A participant document can't leak exercise-control material, whatever its template asks for.
/// </summary>
public static class AudienceFilter
{
    /// <summary>Whether <paramref name="audience"/> may read an answer or draft of this visibility.</summary>
    public static bool Sees(Audience audience, string? visibility) => Rank(visibility) <= (int)audience;

    /// <summary>
    /// Whether <paramref name="audience"/> reads all of a people answer. Participants read its named people only
    /// (<see cref="People.ForParticipants(JsonNode?)"/>), so what carries the answer whole is not for them.
    /// </summary>
    public static bool SeesGroups(Audience audience) => audience != Audience.Participants;

    /// <summary>
    /// Whether <paramref name="audience"/> may read a log entry about <paramref name="target"/>, which carries the answer
    /// or draft whole. A proposal is about a question. An edit doesn't say whether it changed a question's answer or a
    /// draft, so where one name is both it is read only when both may be; an entry about neither (a question the
    /// scenario type no longer has) is not read, and the log's own entries (<see cref="ScenarioType.LogNames"/>) are.
    /// </summary>
    public static bool SeesEntry(ScenarioType scenarioType, Audience audience, string target, bool proposal = false)
    {
        if (audience == Audience.Designers)
            return true;
        if (!SeesGroups(audience) && scenarioType.AllQuestions.Any(q => q.Id == target && q.Answer == AnswerType.People))
            return false;
        var named = scenarioType.AllQuestions.Where(q => q.Id == target).Select(q => q.Visibility)
            .Concat(proposal ? [] : scenarioType.Drafts.Where(d => d.Field == target).Select(d => d.Visibility)).ToList();
        return named.Count == 0 ? !proposal && ScenarioType.LogNames.Contains(target) : named.All(v => Sees(audience, v));
    }

    /// <summary>
    /// The pull document as someone who reads as <paramref name="audience"/> is given it: filtered, and still a
    /// document, with its decisions and findings empty.
    /// </summary>
    public static JsonObject Pulled(JsonObject document, ScenarioType scenarioType, Audience audience)
    {
        if (audience == Audience.Designers)
            return document;
        var doc = For(document, scenarioType, audience);
        doc["decisions"] = new JsonArray();
        doc["findings"] = new JsonArray();
        return doc;
    }

    public static JsonObject For(JsonObject document, ScenarioType scenarioType, Audience audience)
    {
        var doc = (JsonObject)document.DeepClone();
        var allowed = (int)audience;
        if (audience != Audience.Designers)
        {
            doc.Remove("decisions");
            doc.Remove("findings");
        }
        foreach (var q in scenarioType.AllQuestions.Where(q => Rank(q.Visibility) > allowed))
            Remove(doc, q.Path);
        foreach (var d in scenarioType.Drafts.Where(d => Rank(d.Visibility) > allowed))
            Remove(doc, d.Path);
        if (!SeesGroups(audience))
            foreach (var q in scenarioType.AllQuestions.Where(q => q.Answer == AnswerType.People && Rank(q.Visibility) <= allowed))
                if (Parent(doc, q.Path) is ({ } parent, var name) && parent[name] is { } people)
                    parent[name] = People.ForParticipants(people);
        Prune(doc, allowed, top: true);
        return doc;
    }

    /// <summary>participant 0, excon 1, designer 2; an audience sees what ranks no higher than its own number.</summary>
    private static int Rank(string? visibility) => visibility switch
    {
        "excon" => 1,
        "designer" => 2,
        _ => 0
    };

    private static void Remove(JsonObject doc, string path)
    {
        if (Parent(doc, path) is ({ } parent, var name))
            parent.Remove(name);
    }

    /// <summary>The object that holds what is at <paramref name="path"/>, and its name there.</summary>
    private static (JsonObject? Parent, string Name) Parent(JsonObject doc, string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        JsonObject? node = doc;
        foreach (var part in parts[..^1])
            node = node?[part] as JsonObject;
        return (node, parts[^1]);
    }

    /// <summary>Drops list items labelled above the audience, then anything the filter left empty.</summary>
    private static void Prune(JsonNode node, int allowed, bool top = false)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, child) in obj.ToList())
                {
                    if (child is null)
                        continue;
                    Prune(child, allowed);
                    if (IsEmpty(child))
                        obj.Remove(key);
                }
                break;
            case JsonArray array:
                for (var i = array.Count - 1; i >= 0; i--)
                {
                    if (array[i] is JsonObject item && Rank((item["visibility"] as JsonValue)?.GetValue<string>()) > allowed)
                    {
                        array.RemoveAt(i);
                        continue;
                    }
                    if (array[i] is { } child)
                        Prune(child, allowed);
                }
                break;
        }
    }

    private static bool IsEmpty(JsonNode node) => node is JsonObject { Count: 0 } or JsonArray { Count: 0 };
}
