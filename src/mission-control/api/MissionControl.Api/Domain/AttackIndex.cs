// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MissionControl.Api.Domain;

/// <summary>One MITRE ATT&amp;CK technique or sub-technique: its id (T1566, T1003.001), its name, the matrices it is in, and whether MITRE has withdrawn it.</summary>
public sealed record AttackTechnique(string Id, string Name, IReadOnlyList<string> Domains, bool Revoked = false, bool Deprecated = false);

/// <summary>
/// MITRE ATT&amp;CK's technique ids (enterprise, ICS and mobile), read once from the index built into the API
/// (<c>Data/attack-index.json</c>, made by <c>tools/build-attack-index.mjs</c>). The scenario checks and the technique
/// lookup read it; no request reaches MITRE. A revoked or deprecated technique stays in it with its flag, so a caller
/// learns why an id is wrong.
/// </summary>
public sealed partial class AttackIndex
{
    private static readonly Lazy<AttackIndex> Built = new(() =>
    {
        using var stream = typeof(AttackIndex).Assembly.GetManifestResourceStream("attack-index.json")
            ?? throw new InvalidOperationException("The ATT&CK index (Data/attack-index.json) isn't built into the API.");
        return Read(JsonNode.Parse(stream)!.AsObject());
    });

    /// <summary>The index the API was built with.</summary>
    public static AttackIndex Default => Built.Value;

    private readonly Dictionary<string, AttackTechnique> _byId;

    public AttackIndex(IEnumerable<AttackTechnique> techniques, string? sourceCommit = null, string? sourceDate = null, string? builtAt = null)
    {
        Techniques = techniques.OrderBy(t => t.Id, StringComparer.Ordinal).ToList();
        _byId = Techniques.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
        SourceCommit = sourceCommit;
        SourceDate = sourceDate;
        BuiltAt = builtAt;
    }

    public IReadOnlyList<AttackTechnique> Techniques { get; }

    /// <summary>The commit of <c>mitre-attack/attack-stix-data</c> the index was built from, and that commit's date.</summary>
    public string? SourceCommit { get; }

    public string? SourceDate { get; }

    /// <summary>The day the index was built.</summary>
    public string? BuiltAt { get; }

    public static AttackIndex Read(JsonObject index)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var techniques = (index["techniques"] as JsonArray ?? []).Select(t => t.Deserialize<AttackTechnique>(options)!);
        var built = index["builtFrom"] as JsonObject;
        return new AttackIndex(techniques, (string?)built?["commit"]?["sha"], (string?)built?["commit"]?["date"], (string?)built?["builtAt"]);
    }

    /// <summary>The technique with this id, in any case; null when ATT&amp;CK has none.</summary>
    public AttackTechnique? Find(string id) => _byId.GetValueOrDefault(id.Trim());

    /// <summary>The technique id a line opens with ("T1566 Phishing", "t1003.001: LSASS Memory"), as ATT&amp;CK writes it; null when it opens with none.</summary>
    public static string? LeadingId(string text) =>
        LeadingTechnique().Match(text) is { Success: true } m ? m.Groups[1].Value.ToUpperInvariant() : null;

    /// <summary>
    /// The techniques a query finds, best first: the one whose id it is, then ids that start with it, then names that
    /// contain it, then names that have every word of it. Within each, techniques still in use come before withdrawn ones.
    /// </summary>
    public List<AttackTechnique> Search(string? query, int limit)
    {
        var q = Spaces().Replace(query ?? "", " ").Trim();
        if (q.Length == 0 || limit <= 0)
            return [];
        var words = q.Split(' ');
        int? Rank(AttackTechnique t) =>
            t.Id.Equals(q, StringComparison.OrdinalIgnoreCase) ? 0
            : t.Id.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 1
            : t.Name.Equals(q, StringComparison.OrdinalIgnoreCase) ? 2
            : t.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ? 3
            : words.Length > 1 && words.All(w => t.Name.Contains(w, StringComparison.OrdinalIgnoreCase)) ? 4
            : null;
        return Techniques.Select(t => (t, rank: Rank(t))).Where(x => x.rank is not null)
            .OrderBy(x => x.rank).ThenBy(x => x.t.Revoked || x.t.Deprecated).ThenBy(x => x.t.Id, StringComparer.Ordinal)
            .Take(limit).Select(x => x.t).ToList();
    }

    [GeneratedRegex(@"^\W*(T\d{4}(?:\.\d{3})?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingTechnique();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
