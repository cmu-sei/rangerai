// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MissionControl.Api.Domain;

/// <summary>
/// The whole scenario as one readable Markdown file: what the JSON export carries, stage by stage in the scenario type's
/// order, each answer with who gave it and why, each draft after the stage it's due, then the open findings.
/// </summary>
public static partial class ScenarioMarkdown
{
    /// <param name="enclave">The scenario's enclave, so the findings are the ones Execute reads.</param>
    /// <param name="listFindings">Whether the reader is given the findings one by one; without it, only how many stops are open.</param>
    /// <param name="audience">Who reads it: anyone but the designers gets only the answers and drafts they may read, and not who gave them or why.</param>
    public static string Build(ScenarioType scenarioType, Scenario scenario, IReadOnlyList<Decision> decisions, Enclave? enclave, bool listFindings = true,
        Audience audience = Audience.Designers)
    {
        var findings = Ledger.Progress(scenarioType, scenario, decisions, enclave).Gate.Findings;
        // A warning stops nothing, so it doesn't make the scenario a draft; it is still listed.
        var stops = findings.Count(f => f.Severity == Finding.Stop);
        var byQuestion = decisions.ToDictionary(d => d.QuestionId);
        var drafts = Ledger.ReadDrafts(scenario);
        var md = new StringBuilder();

        if (stops > 0)
            md.Append($"> Draft: {stops} {(stops == 1 ? "finding" : "findings")} open.\n\n");
        md.Append($"# {scenario.Name}\n\n{scenarioType.Name}, scenario type version {scenario.ScenarioTypeVersion}. Open stage: {scenario.Stage}.\n");

        foreach (var stage in scenarioType.Stages)
        {
            // A stage with nothing its reader may read isn't listed.
            if (!stage.Questions.Any(q => AudienceFilter.Sees(audience, q.Visibility))
                && !scenarioType.Drafts.Any(d => d.DueAfterStage == stage.Number && AudienceFilter.Sees(audience, d.Visibility)))
                continue;
            md.Append($"\n## Stage {stage.Number}: {stage.Title}\n\n");
            foreach (var q in stage.Questions.Where(q => AudienceFilter.Sees(audience, q.Visibility)))
            {
                var label = q.Label ?? q.Id;
                if (!byQuestion.TryGetValue(q.Id, out var decision))
                {
                    md.Append($"- **{label}:** _Not answered yet._\n");
                    continue;
                }
                if (decision.NotApplicable)
                    md.Append($"- **{label}:** _Doesn't apply._\n");
                else if (q.Answer == AnswerType.Events)
                {
                    md.Append($"- **{label}:**\n");
                    foreach (var e in TimelineEvents.Read(JsonNode.Parse(decision.Value), q.IdPrefix))
                        md.Append($"  - {Indent(EventLine(e), "    ")}\n");
                }
                else if (q.Answer == AnswerType.People)
                {
                    md.Append($"- **{label}:**\n");
                    var people = People.Read(JsonNode.Parse(decision.Value));
                    foreach (var line in People.Lines(AudienceFilter.SeesGroups(audience) ? people : People.ForParticipants(people)))
                        md.Append($"  - {Indent(line, "    ")}\n");
                }
                else if (JsonNode.Parse(decision.Value) is JsonArray list)
                {
                    md.Append($"- **{label}:**\n");
                    foreach (var item in list)
                        md.Append($"  - {Indent(item?.GetValue<string>() ?? "", "    ")}\n");
                }
                else
                    md.Append($"- **{label}:** {Indent(JsonNode.Parse(decision.Value)?.GetValue<string>() ?? "", "  ")}\n");
                if (audience == Audience.Designers)
                    md.Append($"  _{Provenance(decision)}_\n");
            }

            foreach (var draft in scenarioType.Drafts.Where(d => d.DueAfterStage == stage.Number && AudienceFilter.Sees(audience, d.Visibility)))
                if (drafts[draft.Field] is JsonValue text && !string.IsNullOrWhiteSpace(text.GetValue<string>()))
                    md.Append($"\n### {Spaced(draft.Field)}\n\n{text.GetValue<string>().Trim()}\n");
        }

        if (listFindings && findings.Count > 0)
        {
            md.Append("\n## Open Findings\n\n");
            foreach (var f in findings)
                md.Append($"- Stage {f.Stage}{(f.Severity == Finding.Warning ? ", warning" : "")}: {f.Message}{(f.Hint is null ? "" : $" {f.Hint}")}\n");
        }
        return md.ToString();
    }

    /// <summary>"**E1** Phishing email (Initial access, at 00:10:00; email from IT support to the help desk): content. Expected: …"</summary>
    private static string EventLine(TimelineEvent e)
    {
        var when = new[] { e.Phase, e.Offset is null ? null : $"at {e.Offset}" }.OfType<string>().ToList();
        var how = new[] { e.Channel, e.From is null ? null : $"from {e.From}", e.To.Count == 0 ? null : $"to {string.Join(", ", e.To)}" }.OfType<string>().ToList();
        var about = string.Join("; ", new[] { string.Join(", ", when), string.Join(" ", how) }.Where(x => x.Length > 0));
        var line = $"**{e.Id}** {e.Title}{(about.Length > 0 ? $" ({about})" : "")}";
        if (e.Content is not null)
            line += $": {e.Content}";
        if (e.ExpectedResponse is not null)
            line += $" Expected: {e.ExpectedResponse}";
        if (e.ObjectiveIds.Count > 0)
            line += $" Objectives: {string.Join(", ", e.ObjectiveIds)}.";
        return line;
    }

    private static string Provenance(Decision d)
    {
        var who = d.Who == Who.Proposed
            ? $"Proposed by {(d.Via == Via.Agent ? "the agent" : d.DecidedBy)}."
            : $"Stated by {d.DecidedBy}.";
        return d.Reason is null ? who : $"{who} {d.Reason}";
    }

    /// <summary>Keeps a multi-line answer inside its list item.</summary>
    private static string Indent(string text, string by) => text.Trim().Replace("\r\n", "\n").Replace("\n", "\n" + by);

    private static readonly HashSet<string> Minor = ["a", "an", "and", "as", "at", "but", "by", "for", "in", "nor", "of", "on", "or", "the", "to", "vs"];

    /// <summary>executiveSummary → Executive Summary: title case, the joining words inside it kept lower case.</summary>
    private static string Spaced(string id)
    {
        var words = Capital().Replace(id, " $0").ToLowerInvariant().Split(' ');
        return string.Join(' ', words.Select((w, i) => i > 0 && i < words.Length - 1 && Minor.Contains(w) ? w : char.ToUpperInvariant(w[0]) + w[1..]));
    }

    [GeneratedRegex("[A-Z]")]
    private static partial Regex Capital();
}
