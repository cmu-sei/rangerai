// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MissionControl.Api.Domain;

/// <summary>
/// The checks that read a scenario's answers against each other and against MITRE ATT&amp;CK. Each is plain code over
/// the ledger and the enclave, with no model and no network, so the same scenario gets the same findings anywhere.
/// A check finds its answers by their question's place in the document (<c>/scenario/attackTechniques</c>), not by
/// question id, so it works for every scenario type; a scenario type without the place skips the check. A question
/// recorded as not applying has nothing to check. A check that can't read what it needs says so, as a warning.
/// A stop keeps the scenario from being executed; a warning stops nothing. Neither keeps a stage from closing.
/// </summary>
public static partial class ScenarioChecks
{
    public const string AttackUnknownTechnique = "ATTACK_UNKNOWN_TECHNIQUE";
    public const string AttackRevokedTechnique = "ATTACK_REVOKED_TECHNIQUE";
    public const string AttackDeprecatedTechnique = "ATTACK_DEPRECATED_TECHNIQUE";
    public const string AttackNoId = "ATTACK_NO_ID";
    public const string RefUnknownObjective = "REF_UNKNOWN_OBJECTIVE";
    public const string ObjectiveUnserved = "OBJECTIVE_UNSERVED";
    public const string TimeOutsideDuration = "TIME_OUTSIDE_DURATION";
    public const string TimeNoDuration = "TIME_NO_DURATION";
    public const string EventNoTime = "EVENT_NO_TIME";
    public const string RefUnknownParty = "REF_UNKNOWN_PARTY";
    public const string HostNotInEnclave = "HOST_NOT_IN_ENCLAVE";
    public const string VocabBannedTerm = "VOCAB_BANNED_TERM";
    public const string GroundTruthLeak = "GROUND_TRUTH_LEAK";
    public const string AnswerIsPlaceholder = "ANSWER_IS_PLACEHOLDER";
    public const string CitationSourceRemoved = "CITATION_SOURCE_REMOVED";

    /// <summary>Every check's code and the severity it has unless the scenario type says otherwise.</summary>
    public static readonly IReadOnlyDictionary<string, string> Defaults = new Dictionary<string, string>
    {
        [AttackUnknownTechnique] = Finding.Stop,
        [AttackRevokedTechnique] = Finding.Stop,
        [AttackDeprecatedTechnique] = Finding.Warning,
        [AttackNoId] = Finding.Warning,
        [RefUnknownObjective] = Finding.Stop,
        [ObjectiveUnserved] = Finding.Warning,
        [TimeOutsideDuration] = Finding.Stop,
        [TimeNoDuration] = Finding.Warning,
        [EventNoTime] = Finding.Warning,
        [RefUnknownParty] = Finding.Warning,
        [HostNotInEnclave] = Finding.Warning,
        [VocabBannedTerm] = Finding.Stop,
        [GroundTruthLeak] = Finding.Warning,
        [AnswerIsPlaceholder] = Finding.Warning,
        [CitationSourceRemoved] = Finding.Warning
    };

    public static IReadOnlyCollection<string> Codes => (IReadOnlyCollection<string>)Defaults.Keys;

    /// <summary>What a scenario type's <c>checks</c> block may set a check to.</summary>
    public const string Off = "off";

    public static readonly string[] Settings = [Finding.Stop, Finding.Warning, Off];

    // Where the checks find their answers.
    private const string Techniques = "/scenario/attackTechniques";
    private const string KeyEvents = "/scenario/keyEvents";
    private const string Objectives = "/objectives";
    private const string TimeSlot = "/engagement/timeSlot";
    private const string Organizations = "/names/organizations";
    private const string Personas = "/network/personas";
    private const string Hosts = "/network/hosts";
    private const string Segments = "/network/segments";
    private const string Banned = "/vocabulary/banned";
    private const string GroundTruth = "/groundTruth";
    private const string Network = "/network/";
    private const string Vocabulary = "/vocabulary/";

    /// <summary>The answers that say who takes part, whose words name a party to an event.</summary>
    private static readonly string[] Teams =
    [
        "/engagement/participants", "/engagement/unit", "/engagement/blueTeams", "/engagement/redTeam", "/engagement/players",
        "/engagement/defenders", "/engagement/learner", "/engagement/agents", "/engagement/controlCell"
    ];

    /// <summary>Parties every exercise has, whatever the scenario declares.</summary>
    private static readonly string[] AlwaysParties =
    [
        "exercise control", "excon", "white cell", "control cell", "facilitator", "facilitators", "participants", "all participants",
        "players", "all", "everyone", "all teams"
    ];

    /// <summary>One answer that applies: its question, the stage it is in, and the value.</summary>
    private sealed record Answer(ScenarioTypeQuestion Question, int Stage, JsonNode? Value)
    {
        /// <summary>The answer's text, or its list items; nothing for events.</summary>
        public List<string> Texts => Question.Answer == AnswerType.Events ? [] : Value switch
        {
            JsonArray a => a.Select(Text).OfType<string>().ToList(),
            _ when Text(Value) is { } one => [one],
            _ => []
        };

        public bool IsList => Value is JsonArray;

        public List<TimelineEvent> Events => TimelineEvents.Read(Value, Question.IdPrefix);

        private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s) ? s : null;
    }

    /// <summary>Text a participant reads, and where it is.</summary>
    private sealed record Passage(string? QuestionId, int Stage, int? Item, string Text, string Where);

    /// <summary>The answers by their place in the document, and what the checks have found so far.</summary>
    private sealed class Reading(ScenarioType scenarioType, IReadOnlyList<Decision> decisions)
    {
        private readonly Dictionary<string, Decision> _decisions = decisions.GroupBy(d => d.QuestionId).ToDictionary(g => g.Key, g => g.First());

        public List<Finding> Findings { get; } = [];

        public ScenarioType ScenarioType => scenarioType;

        /// <summary>The question whose answer goes at <paramref name="path"/>; null when the scenario type has none.</summary>
        public (ScenarioTypeQuestion Question, int Stage)? Asked(string path)
        {
            foreach (var stage in scenarioType.Stages)
            foreach (var question in stage.Questions)
                if (question.Path == path)
                    return (question, stage.Number);
            return null;
        }

        /// <summary>The answer at <paramref name="path"/>; null when it isn't asked, isn't answered yet, or doesn't apply.</summary>
        public Answer? At(string path) => Asked(path) is var (question, stage) ? Of(question, stage) : null;

        /// <summary>Whether the question at <paramref name="path"/> has been dealt with: answered, recorded as not applying, or never asked.</summary>
        public bool Settled(string path) => Asked(path) is not var (question, _) || _decisions.ContainsKey(question.Id);

        public IEnumerable<Answer> All() =>
            scenarioType.Stages.SelectMany(s => s.Questions.Select(q => Of(q, s.Number))).OfType<Answer>();

        private Answer? Of(ScenarioTypeQuestion question, int stage) =>
            _decisions.TryGetValue(question.Id, out var decision) && !decision.NotApplicable ? new Answer(question, stage, JsonNode.Parse(decision.Value)) : null;

        public void Add(string code, Answer answer, int? item, string message, string? hint = null) =>
            Findings.Add(new Finding(Defaults[code], code, message, answer.Stage, answer.Question.Id, item, hint));

        public void Add(string code, Passage passage, string message, string? hint = null) =>
            Findings.Add(new Finding(Defaults[code], code, message, passage.Stage, passage.QuestionId, passage.Item, hint));
    }

    /// <summary>
    /// What the checks find in every answer given so far, in any stage, each with the severity the scenario type gives
    /// its check. <paramref name="enclave"/> is the scenario's enclave, for the check that compares the Hosts answer
    /// with it; without one that check is skipped.
    /// </summary>
    public static List<Finding> Run(ScenarioType scenarioType, Scenario scenario, IReadOnlyList<Decision> decisions, Enclave? enclave = null)
    {
        var reading = new Reading(scenarioType, decisions);
        AttackTechniques(reading, AttackIndex.Default);
        ObjectivesAndEvents(reading);
        Timing(reading);
        Parties(reading);
        HostsAndEnclave(reading, enclave);
        var passages = ParticipantText(reading, scenario);
        BannedTerms(reading, passages);
        GroundTruthLeaks(reading, passages);
        Placeholders(reading);
        RemovedSources(reading, decisions);

        var findings = new List<Finding>();
        foreach (var finding in reading.Findings)
        {
            var setting = scenarioType.Checks?.GetValueOrDefault(finding.Code) ?? finding.Severity;
            if (setting != Off)
                findings.Add(finding with { Severity = setting });
        }
        return findings;
    }

    /// <summary>The findings about the network answers (<c>/network/…</c>), which a deploy shows beside what it repaired.</summary>
    public static List<Finding> OfNetwork(ScenarioType scenarioType, Scenario scenario, IReadOnlyList<Decision> decisions, Enclave? enclave)
    {
        var network = scenarioType.AllQuestions.Where(q => q.Path.StartsWith(Network, StringComparison.Ordinal)).Select(q => q.Id).ToHashSet();
        return Run(scenarioType, scenario, decisions, enclave).Where(f => f.QuestionId is not null && network.Contains(f.QuestionId)).ToList();
    }

    /// <summary>
    /// Whether an attackTechniques item must not be published as a fact: it opens with a technique id that ATT&amp;CK
    /// doesn't have, or has revoked. An item with no id, or a deprecated one, is still what its author wrote.
    /// </summary>
    public static bool BadTechnique(string item) =>
        AttackIndex.LeadingId(item) is { } id && AttackIndex.Default.Find(id) is not { Revoked: false };

    // ---- 15: citations ----

    /// <summary>An answer that cites a source since removed: the answer stays, and nobody can open what it came from.</summary>
    private static void RemovedSources(Reading reading, IReadOnlyList<Decision> decisions)
    {
        foreach (var stage in reading.ScenarioType.Stages)
        foreach (var question in stage.Questions)
        {
            var removed = decisions.Where(d => d.QuestionId == question.Id).SelectMany(d => Citations.Read(d.Citations))
                .Where(c => c.Removed).Select(c => c.Name).Distinct().ToList();
            if (removed.Count > 0)
                reading.Findings.Add(new Finding(Defaults[CitationSourceRemoved], CitationSourceRemoved,
                    $"The answer cites {string.Join(" and ", removed.Select(n => $"“{Short(n)}”"))}, which {(removed.Count == 1 ? "was" : "were")} removed from the scenario's sources.",
                    stage.Number, question.Id, null,
                    "Check that the answer still stands without it. Recording the answer again clears this."));
        }
    }

    // ---- 1 to 4: ATT&CK ----

    private static void AttackTechniques(Reading reading, AttackIndex index)
    {
        if (reading.At(Techniques) is not { } answer)
            return;
        var items = answer.Texts;
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i].Trim();
            if (EnclaveDrafter.SaysNone(item))
                continue;   // the placeholder check says so
            int? at = answer.IsList ? i : null;
            if (AttackIndex.LeadingId(item) is not { } id)
            {
                reading.Add(AttackNoId, answer, at, $"“{Short(item)}” doesn't start with an ATT&CK technique id.",
                    Suggest(index, item) is { } found
                        ? $"Start it with the technique's id. The technique lookup finds {found}."
                        : "Start it with the technique's id, such as “T1566 Phishing”. Find the id with the technique lookup (the agent's lookup_technique).");
                continue;
            }
            var named = item[(item.IndexOf(id, StringComparison.OrdinalIgnoreCase) + id.Length)..].Trim(' ', ':', '-', '–', '—', ',', '.');
            var technique = index.Find(id);
            if (technique is null)
                reading.Add(AttackUnknownTechnique, answer, at, $"{id} isn't an ATT&CK technique.",
                    Suggest(index, named) is { } found
                        ? $"Take the id from the technique lookup (the agent's lookup_technique), never from memory. It finds {found}."
                        : "Take the id from the technique lookup (the agent's lookup_technique), never from memory: look the technique up by its name.");
            else if (technique.Revoked)
                reading.Add(AttackRevokedTechnique, answer, at, $"MITRE has revoked {id} ({technique.Name}).",
                    Suggest(index, technique.Name) is { } found
                        ? $"Use the technique that replaced it. The technique lookup (lookup_technique) finds {found}."
                        : "Use the technique that replaced it: look it up by name with the technique lookup (the agent's lookup_technique).");
            else if (technique.Deprecated)
                reading.Add(AttackDeprecatedTechnique, answer, at, $"MITRE has deprecated {id} ({technique.Name}).",
                    "ATT&CK no longer uses it. Look for the technique that covers it now with the technique lookup (the agent's lookup_technique).");
        }
    }

    /// <summary>The techniques still in use that the lookup finds for a name, as "T1566 Phishing or T1566.002 Spearphishing Link"; null when it finds none.</summary>
    private static string? Suggest(AttackIndex index, string name)
    {
        var found = index.Search(name, 10).Where(t => t is { Revoked: false, Deprecated: false }).Take(2).Select(t => $"{t.Id} {t.Name}").ToList();
        return found.Count == 0 ? null : string.Join(" or ", found);
    }

    // ---- 5 and 6: objectives ----

    private static void ObjectivesAndEvents(Reading reading)
    {
        if (reading.Asked(Objectives) is null || !reading.Settled(Objectives) || reading.At(KeyEvents) is not { } events)
            return;
        var objectives = reading.At(Objectives);
        var texts = objectives?.Texts ?? [];
        // As the document and the record name them: the question's prefix and the item's place, or the place alone.
        var ids = texts.Select((_, i) => $"{objectives!.Question.IdPrefix}{i + 1}").ToList();
        var served = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = events.Events;
        for (var i = 0; i < list.Count; i++)
        {
            foreach (var id in list[i].ObjectiveIds)
            {
                if (ids.Contains(id, StringComparer.OrdinalIgnoreCase))
                    served.Add(id);
                else
                    reading.Add(RefUnknownObjective, events, i, $"Event {list[i].Id} (“{Short(list[i].Title)}”) serves objective {id}, which the scenario doesn't have.",
                        ids.Count == 0 ? "The scenario has no objectives. Take the objective off the event."
                            : $"The scenario's objectives are {string.Join(", ", ids)}. Name one of those, or take {id} off the event.");
            }
        }
        for (var i = 0; i < ids.Count; i++)
            if (!served.Contains(ids[i]))
                reading.Add(ObjectiveUnserved, objectives!, i, $"No event serves objective {ids[i]} (“{Short(texts[i])}”).",
                    $"Add {ids[i]} to the objectives of an event that exercises it, or add such an event.");
    }

    // ---- 7 and 8, and events with no time ----

    private static void Timing(Reading reading)
    {
        if (reading.Asked(KeyEvents) is not var (question, _))
            return;
        var events = reading.At(KeyEvents);
        TimeSpan? length = null;
        if (reading.At(TimeSlot) is { } slot && slot.Texts.FirstOrDefault() is { } prose && !EnclaveDrafter.SaysNone(prose.Trim()))
        {
            length = Duration(prose);
            if (length is null)
                reading.Add(TimeNoDuration, slot, null, "The time slot gives no length that the check can read, so no event is checked against the end of the exercise.",
                    "Say how long the exercise lasts, such as “4 hours”, “90 minutes” or “09:00 to 13:00”.");
        }
        // Only an events answer has times; a list of titles has none to give.
        if (events is null || question.Answer != AnswerType.Events)
            return;
        var list = events.Events;
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i].OffsetSpan is not { } offset)
                reading.Add(EventNoTime, events, i, $"Event {list[i].Id} (“{Short(list[i].Title)}”) has no time.",
                    "Give it an offset from the start, such as 00:40, so an execution knows when it happens.");
            else if (length is { } end && offset > end)
                reading.Add(TimeOutsideDuration, events, i, $"Event {list[i].Id} (“{Short(list[i].Title)}”) is at {Clock(offset)}, after the exercise ends at {Clock(end)}.",
                    $"The time slot gives the exercise {Clock(end)}. Move the event inside it, or correct the time slot.");
        }
    }

    private static string Clock(TimeSpan t) => t.Days > 0 ? $"{t.Days}d {t:hh\\:mm}" : t.ToString(@"hh\:mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// The length a time slot's prose gives, where it is plain: "Four hours", "4h", "90 minutes", "1h30m", "two days",
    /// "09:00 to 13:00", "9 am to 1 pm". One span of the clock is the length, whatever else is said ("09:00 to 13:00,
    /// one 15-minute break"). Lengths given one after another ("Four hours, then a one-hour review") are added, so an
    /// event in the review is inside. Null when there is none, or more than one way to read it ("three two-hour
    /// sessions", "2 hours on each of 3 days").
    /// </summary>
    public static TimeSpan? Duration(string? prose)
    {
        if (string.IsNullOrWhiteSpace(prose))
            return null;
        // "1h30m" as "1h 30m", so each part is read on its own.
        var text = Compound().Replace(prose.ToLowerInvariant(), "$1 $2");
        var lengths = new List<(int Start, int End, TimeSpan Length)>();
        foreach (Match m in ClockRange().Matches(text).Concat(MeridiemRange().Matches(text)))
        {
            if (Hour(m.Groups["h1"].Value, m.Groups["m1"].Value, m.Groups["p1"].Value) is not { } from
                || Hour(m.Groups["h2"].Value, m.Groups["m2"].Value, m.Groups["p2"].Value) is not { } to)
                return null;
            lengths.Add((m.Index, m.Index + m.Length, to > from ? to - from : to - from + TimeSpan.FromDays(1)));
        }
        // From one time to another is the whole slot, whatever it holds: "09:00 to 13:00, one 15-minute break".
        if (lengths.Count == 1)
            return Repeated().IsMatch(text) ? null : lengths[0].Length;
        foreach (Match m in Length().Matches(text))
        {
            if (lengths.Any(l => m.Index < l.End && m.Index + m.Length > l.Start))
                continue;   // inside a clock range
            var number = Number(m.Groups["n"].Value) + (m.Groups["half"].Success ? 0.5 : 0);
            var length = m.Groups["u"].Value[0] switch
            {
                'd' => TimeSpan.FromDays(number),
                'h' => TimeSpan.FromHours(number),
                _ => TimeSpan.FromMinutes(number)
            };
            // "1h30m", "1 hour 30 minutes", "1 hour and 30 minutes": one length.
            if (lengths.Count > 0 && lengths[^1].End <= m.Index && Joined().IsMatch(text[lengths[^1].End..m.Index]) && lengths[^1].Length > length
                && Length().IsMatch(text[lengths[^1].Start..lengths[^1].End]))
                lengths[^1] = (lengths[^1].Start, m.Index + m.Length, lengths[^1].Length + length);
            else
                lengths.Add((m.Index, m.Index + m.Length, length));
        }
        lengths.Sort((a, b) => a.Start.CompareTo(b.Start));
        if (lengths.Count == 0 || lengths.Any(l => l.Length <= TimeSpan.Zero))
            return null;
        if (lengths.All(l => l.Length == lengths[0].Length))
            return Repeated().IsMatch(text) ? null : lengths[0].Length;
        if (Repeated().IsMatch(text))
            return null;
        // Different lengths: one after another, or there's no saying which is the exercise's.
        for (var i = 1; i < lengths.Count; i++)
            if (!Sequence().IsMatch(text[lengths[i - 1].End..lengths[i].Start]))
                return null;
        return lengths.Aggregate(TimeSpan.Zero, (sum, l) => sum + l.Length);

        static TimeSpan? Hour(string hours, string minutes, string half)
        {
            var h = int.Parse(hours, CultureInfo.InvariantCulture);
            var m = minutes.Length == 0 ? 0 : int.Parse(minutes, CultureInfo.InvariantCulture);
            if (half.Length > 0)
            {
                if (h is < 1 or > 12)
                    return null;
                h = h % 12 + (half[0] == 'p' ? 12 : 0);
            }
            return h > 24 || m > 59 ? null : new TimeSpan(h, m, 0);
        }
    }

    private static readonly string[] NumberWords = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve"];

    private static double Number(string text) =>
        text is "a" or "an" ? 1 : Array.IndexOf(NumberWords, text) is >= 0 and var n ? n : double.Parse(text, CultureInfo.InvariantCulture);

    // ---- 9: parties to events ----

    private static void Parties(Reading reading)
    {
        // Until the scenario's organizations and personas are answered, an event's sender may be one still to come.
        if (reading.At(KeyEvents) is not { } events || !reading.Settled(Organizations) || !reading.Settled(Personas))
            return;
        var names = new List<string>();
        var organizations = (reading.At(Organizations)?.Texts ?? []).Where(t => !EnclaveDrafter.SaysNone(t.Trim())).Select(t => Head(t)).ToList();
        names.AddRange(organizations);
        names.AddRange(WorldParser.Personas((reading.At(Personas)?.Texts ?? []).Where(t => !EnclaveDrafter.SaysNone(t.Trim())), organizations).Select(p => p.Name));
        var prose = Teams.Select(reading.At).OfType<Answer>().SelectMany(a => a.Texts).ToList();
        if (names.Count == 0 && prose.Count == 0)
            return;   // the scenario declares nobody, so there is nothing to hold an event to
        bool Known(string party) =>
            AlwaysParties.Contains(Normal(party))
            || names.Any(n => Words(n, party) || Words(party, n))
            || prose.Any(p => Words(p, party));

        var list = events.Events;
        for (var i = 0; i < list.Count; i++)
        {
            var parties = (list[i].From is { } from ? new[] { ("from", from) } : []).Concat(list[i].To.Select(to => ("to", to)));
            foreach (var (field, party) in parties.Where(p => !Known(p.Item2)))
                reading.Add(RefUnknownParty, events, i, $"Event {list[i].Id} (“{Short(list[i].Title)}”) is {field} “{Short(party)}”, which the scenario doesn't name.",
                    names.Count == 0 ? "Name the party as the scenario's answers do, or add it to them."
                        : $"The scenario names {string.Join(", ", names.Take(12))}. Use one of those names, or add this one to the organizations or the named people.");
        }
    }

    // ---- 10: hosts and the enclave ----

    private static void HostsAndEnclave(Reading reading, Enclave? enclave)
    {
        if (enclave is null || reading.At(Hosts) is not { } answer)
            return;
        var built = ((JsonNode.Parse(enclave.Spec) as JsonObject)?["hosts"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(h => (string?)h["name"] is { Length: > 0 }).ToList();
        if (built.Count == 0)
            return;   // nothing is drafted yet
        var segments = (reading.At(Segments)?.Texts ?? []).SelectMany(t => EnclaveDrafter.Lines(JsonValue.Create(t)))
            .Where(l => !EnclaveDrafter.SaysNone(l)).Select(Head).Where(n => n.Length > 0).ToList();
        // The answer's hosts as the drafter reads them, each with the item that names it.
        var lines = answer.Texts.SelectMany((t, i) => EnclaveDrafter.Lines(JsonValue.Create(t)).Where(l => !EnclaveDrafter.SaysNone(l)).Select(l => (Item: i, Line: l))).ToList();
        if (lines.Count == 0)
            return;   // the answer says nothing: the placeholder check says so
        var items = lines.SelectMany(l => Enumerable.Repeat(l.Item, WorldParser.Hosts([l.Line], segments).Count)).ToList();
        var listed = WorldParser.Hosts(lines.Select(l => l.Line), segments);
        var builtNames = built.Select(h => WorldParser.SlugOf((string)h["name"]!, 60)).ToHashSet();
        var listedNames = new HashSet<string>();
        for (var i = 0; i < listed.Count; i++)
        {
            if (!listed[i].Name.Any(char.IsLetterOrDigit))
                continue;
            // By the hostname the drafter gives it, or by its own name: "IT Server" is it-server on GraySpace.
            var name = WorldParser.SlugOf(listed[i].Hostname, 60);
            var written = WorldParser.SlugOf(listed[i].Name, 60);
            listedNames.UnionWith([name, written]);
            if (!builtNames.Contains(name) && !builtNames.Contains(written))
                reading.Add(HostNotInEnclave, answer, answer.IsList && i < items.Count ? items[i] : null,
                    $"The host “{listed[i].Name}” is in the Hosts answer but not in the enclave.",
                    "Add it on the Topology page, or draft the enclave from the scenario again. If the scenario no longer has it, take it out of the answer.");
        }
        // A host on the internet comes from the Services answer, not from Hosts.
        var extra = built.Where(h => h["internet"] is null).Select(h => (string)h["name"]!).Where(n => !listedNames.Contains(WorldParser.SlugOf(n, 60))).ToList();
        if (extra.Count > 0)
            reading.Add(HostNotInEnclave, answer, null,
                $"The enclave has {(extra.Count == 1 ? "a host" : "hosts")} that the Hosts answer doesn't list: {string.Join(", ", extra)}.",
                "Add them to the Hosts answer, so the scenario says what its network has, or take them out of the enclave.");
    }

    // ---- 11 and 12: what participants read ----

    /// <summary>
    /// Everything a participant reads: each answer and draft whose visibility is participant, and the content of every
    /// event that is sent to someone, whoever may see the timeline. The vocabulary answers are about words, not in them.
    /// </summary>
    private static List<Passage> ParticipantText(Reading reading, Scenario scenario)
    {
        var passages = new List<Passage>();
        foreach (var answer in reading.All().Where(a => !a.Question.Path.StartsWith(Vocabulary, StringComparison.Ordinal)))
        {
            var visible = answer.Question.Visibility is null or "participant";
            var label = $"'{answer.Question.Id}'";
            if (answer.Question.Answer == AnswerType.Events)
            {
                var events = answer.Events;
                for (var i = 0; i < events.Count; i++)
                {
                    var e = events[i];
                    var sent = e.Content is not null && (e.Channel is not null || e.To.Count > 0);
                    var words = visible ? new[] { e.Title, e.Content, e.ExpectedResponse } : sent ? [e.Content] : [];
                    if (string.Join("\n", words.OfType<string>()) is { Length: > 0 } text)
                        passages.Add(new Passage(answer.Question.Id, answer.Stage, i, text, $"event {e.Id} (“{Short(e.Title)}”)"));
                }
            }
            else if (visible && answer.Question.Answer != AnswerType.Choice)
            {
                var texts = answer.Texts;
                for (var i = 0; i < texts.Count; i++)
                    passages.Add(new Passage(answer.Question.Id, answer.Stage, answer.IsList ? i : null, texts[i], answer.IsList ? $"item {i + 1} of {label}" : label));
            }
        }
        var drafts = Ledger.ReadDrafts(scenario);
        foreach (var draft in reading.ScenarioType.Drafts.Where(d => d.Visibility is null or "participant"))
            if (drafts[draft.Field] is JsonValue v && v.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text))
                passages.Add(new Passage(null, draft.DueAfterStage, null, text, $"the {draft.Field} draft"));
        return passages;
    }

    private static void BannedTerms(Reading reading, List<Passage> passages)
    {
        if (reading.At(Banned) is not { } banned)
            return;
        foreach (var term in banned.Texts.Select(t => t.Trim()).Where(t => t.Length > 0 && !EnclaveDrafter.SaysNone(t)).Distinct(StringComparer.OrdinalIgnoreCase))
        foreach (var passage in passages.Where(p => Words(p.Text, term)))
            reading.Add(VocabBannedTerm, passage, $"The banned term “{Short(term)}” is in {passage.Where}, which participants read.",
                $"Reword it without “{Short(term)}”, or take the term off the banned list ('{banned.Question.Id}').");
    }

    private static void GroundTruthLeaks(Reading reading, List<Passage> passages)
    {
        if (reading.At(GroundTruth) is not { } truth || truth.Question.Visibility is null or "participant")
            return;
        var items = truth.Texts;
        for (var i = 0; i < items.Count; i++)
        {
            var text = Normal(items[i]);
            // A few letters ("Yes") would be found everywhere.
            if (text.Length < ShortestTruth || EnclaveDrafter.SaysNone(items[i].Trim()))
                continue;
            var id = truth.Question.IdPrefix is null ? $"item {i + 1}" : $"{truth.Question.IdPrefix}{i + 1}";
            foreach (var passage in passages.Where(p => Normal(p.Text).Contains(text, StringComparison.Ordinal)))
                reading.Add(GroundTruthLeak, passage, $"Ground truth {id} (“{Short(items[i])}”) is word for word in {passage.Where}, which participants read.",
                    "Reword what participants read so it doesn't give the ground truth away, unless they are meant to learn it there.");
        }
    }

    /// <summary>The shortest ground-truth item that is looked for in what participants read.</summary>
    private const int ShortestTruth = 8;

    // ---- 13: placeholders ----

    private static void Placeholders(Reading reading)
    {
        foreach (var answer in reading.All().Where(a => a.Question.Answer != AnswerType.Choice))
        {
            var texts = answer.Question.Answer == AnswerType.Events ? answer.Events.Select(e => e.Title).ToList() : answer.Texts;
            var network = answer.Question.Path.StartsWith(Network, StringComparison.Ordinal);
            for (var i = 0; i < texts.Count; i++)
                if (EnclaveDrafter.SaysNone(texts[i].Trim()))
                    reading.Add(AnswerIsPlaceholder, answer, answer.IsList ? i : null,
                        $"“{Short(texts[i])}” for {answer.Question.Label} is a placeholder, not an answer.",
                        network
                            ? "A network answer that says nothing is read as no answer: with no segments and no hosts, the deploy builds a small office. Give the real answer, or record that the question doesn't apply, with the reason."
                            : "Give the real answer, or record that the question doesn't apply to this scenario, with the reason.");
        }
    }

    /// <summary>
    /// The placeholder in a value given for <paramref name="question"/> (its text, a list item or an event's title);
    /// null when it has none. The agent may not record one: it records that the question doesn't apply, with a reason.
    /// </summary>
    public static string? PlaceholderIn(ScenarioTypeQuestion question, JsonNode? value)
    {
        if (question.Answer == AnswerType.Choice)
            return null;
        var answer = new Answer(question, 0, value);
        var texts = question.Answer == AnswerType.Events ? answer.Events.Select(e => e.Title).ToList() : answer.Texts;
        return texts.FirstOrDefault(t => EnclaveDrafter.SaysNone(t.Trim()));
    }

    // ---- Words ----

    /// <summary>The name before a colon: "Kessick Bay Water Authority: friendly" is Kessick Bay Water Authority.</summary>
    private static string Head(string text) => (text.IndexOf(':') is >= 0 and var colon ? text[..colon] : text).Trim();

    /// <summary>Lower case, with every run of white space one space.</summary>
    private static string Normal(string text) => Spaces().Replace(text, " ").Trim().ToLowerInvariant();

    /// <summary>Whether <paramref name="text"/> has <paramref name="phrase"/> in it as whole words, in any case.</summary>
    private static bool Words(string text, string phrase)
    {
        var wanted = Normal(phrase);
        if (wanted.Length == 0)
            return false;
        var pattern = (char.IsLetterOrDigit(wanted[0]) ? @"(?<![\p{L}\p{N}])" : "") + Regex.Escape(wanted) + (char.IsLetterOrDigit(wanted[^1]) ? @"(?![\p{L}\p{N}])" : "");
        return Regex.IsMatch(Normal(text), pattern, RegexOptions.CultureInvariant);
    }

    private static string Short(string text) => EnclaveDrafter.OneLine(text, 80);

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    // "09:00 to 13:00", and "0900-1300" on the quarter hour, which a year ("2026-2027") never is.
    [GeneratedRegex(@"(?<![\w:.])(?:(?<h1>\d{1,2}):(?<m1>\d{2})|(?<h1>[012]\d)(?<m1>00|15|30|45))\s*(?:to|until|till|through|-|–|—)\s*(?:(?<h2>\d{1,2}):(?<m2>\d{2})|(?<h2>[012]\d)(?<m2>00|15|30|45))(?![\w:])")]
    private static partial Regex ClockRange();

    // "9 am to 1 pm", "9:30am–12pm".
    [GeneratedRegex(@"(?<![\w:.])(?<h1>\d{1,2})(?::(?<m1>\d{2}))?\s*(?<p1>[ap])\.?m\.?\s*(?:to|until|till|through|-|–|—)\s*(?<h2>\d{1,2})(?::(?<m2>\d{2}))?\s*(?<p2>[ap])\.?m\b")]
    private static partial Regex MeridiemRange();

    [GeneratedRegex(@"(\d\s*(?:hours?|hrs?|h))(\d)")]
    private static partial Regex Compound();

    [GeneratedRegex(@"(?<![\w.:])(?<n>\d+(?:\.\d+)?|an?|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)(?<half>\s+and\s+a\s+half)?[\s-]*(?<u>days?|hours?|hrs?|h|minutes?|mins?|m)(?![\w])")]
    private static partial Regex Length();

    [GeneratedRegex(@"^\s*(?:and\s*|,\s*)?$")]
    private static partial Regex Joined();

    [GeneratedRegex(@"\b(?:then|followed\s+by|plus|after\s+that|before\s+an?|and\s+(?:then\s+)?an?|with\s+an?)\b|\+")]
    private static partial Regex Sequence();

    [GeneratedRegex(@"\b(?:sessions?|blocks?|periods?|each|every|per|daily|weekly|times|twice)\b|×|\bx\s*\d|\d\s*x\b")]
    private static partial Regex Repeated();
}
