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
    public const string PeopleNotGroups = "PEOPLE_NOT_GROUPS";
    public const string GroupTooSmall = "GROUP_TOO_SMALL";
    public const string RefUnknownOrganization = "REF_UNKNOWN_ORGANIZATION";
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
        [PeopleNotGroups] = Finding.Warning,
        [GroupTooSmall] = Finding.Warning,
        [RefUnknownOrganization] = Finding.Warning,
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

    /// <summary>The checks a scenario type can't lower or turn off: a technique ATT&amp;CK doesn't have, or has revoked, always stops Execute.</summary>
    public static readonly string[] AlwaysStop = [AttackUnknownTechnique, AttackRevokedTechnique];

    // Where the checks find their answers.
    private const string Techniques = "/scenario/attackTechniques";
    private const string KeyEvents = "/scenario/keyEvents";
    private const string Objectives = "/objectives";
    private const string TimeSlot = "/engagement/timeSlot";
    private const string Organizations = "/names/organizations";
    private const string Personas = "/network/personas";
    private const string PeoplePath = "/network/people";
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
        /// <summary>The answer's text, or its list items; nothing for events or people.</summary>
        public List<string> Texts => Question.Answer is AnswerType.Events or AnswerType.People ? [] : Value switch
        {
            JsonArray a => a.Select(Text).OfType<string>().ToList(),
            _ when Text(Value) is { } one => [one],
            _ => []
        };

        public bool IsList => Value is JsonArray;

        public List<TimelineEvent> Events => TimelineEvents.Read(Value, Question.IdPrefix);

        /// <summary>The words of the answer a placeholder could be: an event's title, a group's or person's name, or the texts.</summary>
        public List<string> Words => Question.Answer switch
        {
            AnswerType.Events => Events.Select(e => e.Title).ToList(),
            AnswerType.People => People.Read(Value) is var people ? people.Groups.Select(g => g.Name).Concat(people.Named.Select(n => n.Name)).ToList() : [],
            _ => Texts
        };

        private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s) ? s : null;
    }

    /// <summary>Text a participant reads, and where it is.</summary>
    private sealed record Passage(string? QuestionId, int Stage, int? Item, string Text, string Where, bool Choice = false);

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
    /// with it; without one, or for a scenario type with no network, that check is skipped.
    /// </summary>
    public static List<Finding> Run(ScenarioType scenarioType, Scenario scenario, IReadOnlyList<Decision> decisions, Enclave? enclave = null)
    {
        var reading = new Reading(scenarioType, decisions);
        AttackTechniques(reading, AttackIndex.Default);
        ObjectivesAndEvents(reading);
        Timing(reading);
        Parties(reading);
        SimulatedUsers(reading);
        HostsAndEnclave(reading, scenarioType.Topology ? enclave : null);
        var passages = ParticipantText(reading, scenario);
        BannedTerms(reading, passages);
        GroundTruthLeaks(reading, passages);
        Placeholders(reading);
        RemovedSources(reading, decisions);

        var findings = new List<Finding>();
        foreach (var finding in reading.Findings)
        {
            var setting = AlwaysStop.Contains(finding.Code) ? Finding.Stop : scenarioType.Checks?.GetValueOrDefault(finding.Code) ?? finding.Severity;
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
    /// Whether an attackTechniques item must not be published as a fact: somewhere in it is a technique id that
    /// ATT&amp;CK doesn't have, or has revoked. An item with no id, or a deprecated one, is still what its author wrote.
    /// </summary>
    public static bool BadTechnique(string item) =>
        AttackIndex.Ids(item).Any(id => AttackIndex.Default.Find(id) is not { Revoked: false });

    // ---- 15: citations ----

    /// <summary>
    /// An answer that cites a source since removed: the answer stays, and nobody can open what it came from. A question
    /// recorded as not applying has no answer to check. The names are as <see cref="Citations.Read"/> gives them,
    /// cleaned, and the message puts each in quotes.
    /// </summary>
    private static void RemovedSources(Reading reading, IReadOnlyList<Decision> decisions)
    {
        foreach (var stage in reading.ScenarioType.Stages)
        foreach (var question in stage.Questions)
        {
            var removed = decisions.Where(d => d.QuestionId == question.Id && !d.NotApplicable).SelectMany(d => Citations.Read(d.Citations))
                .Where(c => c.Removed).Select(c => c.Name).Distinct().ToList();
            if (removed.Count > 0)
                reading.Findings.Add(new Finding(Defaults[CitationSourceRemoved], CitationSourceRemoved,
                    $"The answer cites {string.Join(" and ", removed.Select(n => $"“{Short(n)}”"))}, which {(removed.Count == 1 ? "was" : "were")} removed from the scenario's sources.",
                    stage.Number, question.Id, null,
                    "Check that the answer still stands without it. Recording the answer again clears this: it then cites only sources that are still there."));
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
            int? at = answer.IsList ? i : null;
            // Every id in the item, wherever it is: "Spearphishing (T9999)" and "T1566, T9999" each have a bad one, and
            // so does a placeholder that names one ("TBD: T9999").
            var ids = AttackIndex.Ids(item);
            if (ids.Count == 0)
            {
                if (EnclaveDrafter.SaysNone(item))
                    continue;   // the placeholder check says so
                reading.Add(AttackNoId, answer, at, $"“{Short(item)}” has no ATT&CK technique id.",
                    Suggest(index, item) is { } found
                        ? $"Start it with the technique's id. The technique lookup finds {found}."
                        : "Start it with the technique's id, such as “T1566 Phishing”. Find the id with the technique lookup (the agent's lookup_technique).");
                continue;
            }
            var named = AttackIndex.WithoutIds(item);
            foreach (var id in ids)
            {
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
                    "Say how long the exercise lasts from start to end, plainly, such as “4 hours”, “90 minutes”, “09:00 to 13:00” or “Two days”. A length that is hedged (“about an hour”) or can be read more than one way holds no event to it.");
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
    /// The length a time slot's prose gives, when it is plain; null when it isn't. An event after it is refused
    /// Execute, so the length read is never shorter than the words allow, and anything in doubt gives none:
    /// <list type="bullet">
    /// <item>A day is 24 hours, and half a day 12: offsets count from the start of the execution, so "two days" ends 48 hours in.</item>
    /// <item>Days beside hours of the clock ("Two days, 09:00 to 17:00", "Monday to Wednesday, 0900-1700", "Day 1: … Day 2: …") are whole days.</item>
    /// <item>Hours of the clock run from the first start to the last end ("09:00 to 12:00 and 13:00 to 16:00" is seven hours).</item>
    /// <item>Lengths said one after another add up ("Four hours, then a one-hour review"; "Morning: 4 hours. Afternoon: 4 hours").</item>
    /// <item>Hedged words ("about an hour", "at least", "no hard limit"), repeats ("three two-hour sessions", "three 8-hour
    /// days", "4 hours on both days"), a span of dates, several days of the week, or lengths with nothing to say how they
    /// join, give no length.</item>
    /// </list>
    /// </summary>
    public static TimeSpan? Duration(string? prose)
    {
        if (string.IsNullOrWhiteSpace(prose))
            return null;
        // "1h30m" as "1h 30m", so each part is read on its own.
        var text = Compound().Replace(prose.ToLowerInvariant(), "$1 $2");
        // "4 1/2 hours" as "4.5 hours": one number, not two. Rounded up, so "4 1/3 hours" is never read shorter than it is.
        text = MixedFraction().Replace(text, m => double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) is > 0 and var parts
            ? (Math.Ceiling((double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)
                + double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) / parts) * 1000) / 1000).ToString("0.###", CultureInfo.InvariantCulture)
            : m.Value);
        if (Hedged().IsMatch(text) || Repeated().IsMatch(text) || Counted().IsMatch(text) || SeveralDates(text))
            return null;
        // Days nobody counted ("8-hour days", "both days", "days 1 and 2"): more than one, and not said how many.
        var counted = Length().Matches(text);
        if (Days().Matches(text).Any(d => !counted.Any(m => m.Index < d.Index && d.Index < m.Index + m.Length)))
            return null;

        // What the prose says of time, in the order it says it.
        var parts = new List<Part>();
        foreach (Match m in ClockRange().Matches(text).Concat(MeridiemRange().Matches(text)))
        {
            if (Hour(m.Groups["h1"].Value, m.Groups["m1"].Value, m.Groups["p1"].Value) is not { } from
                || Hour(m.Groups["h2"].Value, m.Groups["m2"].Value, m.Groups["p2"].Value) is not { } to)
                return null;
            if (!parts.Any(p => Overlaps(p, m)))
                parts.Add(new Part(m.Index, m.Index + m.Length, to > from ? to - from : to - from + TimeSpan.FromDays(1), Clock: (from, to)));
        }
        foreach (Match m in Half().Matches(text).Concat(Length().Matches(text)))
        {
            if (parts.Any(p => Overlaps(p, m)))
                continue;   // inside a clock range, or the "a day" of "half a day"
            var number = m.Groups["n"].Success
                ? Number(m.Groups["n"].Value) + (m.Groups["half"].Success || m.Groups["after"].Success ? 0.5 : 0)
                : 0.5;
            var unit = m.Groups["u"].Value[0];
            var length = unit switch
            {
                'w' => TimeSpan.FromDays(7 * number),
                'd' => TimeSpan.FromDays(number),
                'h' => TimeSpan.FromHours(number),
                _ => TimeSpan.FromMinutes(number)
            };
            if (length <= TimeSpan.Zero)
                return null;
            parts.Add(new Part(m.Index, m.Index + m.Length, length, Days: unit is 'd' or 'w'));
        }
        parts.Sort((a, b) => a.Start.CompareTo(b.Start));
        // "1h 30m", "1 hour 30 minutes", "1 hour and 30 minutes": one length.
        for (var i = 1; i < parts.Count; i++)
            if (parts[i - 1].Clock is null && parts[i].Clock is null && !parts[i - 1].Days && !parts[i].Days && parts[i - 1].Length > parts[i].Length
                && Joined().IsMatch(text[parts[i - 1].End..parts[i].Start]))
            {
                parts[i - 1] = parts[i - 1] with { End = parts[i].End, Length = parts[i - 1].Length + parts[i].Length };
                parts.RemoveAt(i--);
            }

        // Days of the week: a run of them ("Monday to Wednesday") is that many days; several apart can't be read.
        var weekdays = Weekday().Matches(text);
        double days = 0;
        if (WeekdayRange().Match(text) is { Success: true } run)
        {
            if (weekdays.Count != 2)
                return null;
            days = (DayOfWeek(run.Groups["b"].Value) - DayOfWeek(run.Groups["a"].Value) + 7) % 7 + 1;
        }
        else if (weekdays.Select(m => DayOfWeek(m.Value)).Distinct().Count() > 1)
            return null;
        // "Day 1: … Day 2: …" is as many days as the last one named.
        var labels = DayLabel().Matches(text).Select(m => Number(m.Groups["n"].Value)).ToList();
        days = Math.Max(days, labels.Count == 0 ? 0 : labels.Max());

        var ranges = parts.Where(p => p.Clock is not null).ToList();
        var lengths = parts.Where(p => p.Clock is null).ToList();
        if (parts.Count == 0)
            return days > 0 ? TimeSpan.FromDays(days) : null;

        // Whether the words before a part say it comes after what was said before it.
        bool Follows(Part part) => parts.IndexOf(part) is > 0 and var i && Sequence().IsMatch(text[parts[i - 1].End..part.Start]);

        // Days beside hours of the clock, or named one by one: each is a whole day, since the last event may be on the
        // last of them. The hours said beside them are within those days; what is said to follow them is added.
        if (days > 0 || (ranges.Count > 0 && lengths.Any(l => l.Days)))
        {
            var said = lengths.Where(l => l.Days).Aggregate(TimeSpan.Zero, (sum, l) => sum + l.Length);
            var total = said > TimeSpan.FromDays(days) ? said : TimeSpan.FromDays(days);
            foreach (var length in lengths.Where(l => !l.Days))
            {
                if (Follows(length))
                    total += length.Length;
                else if (length.Length > TimeSpan.FromDays(1))
                    return null;
            }
            return total;
        }

        if (ranges.Count > 0)
        {
            // One day's hours, each after the one before: from the first start to the last end.
            for (var i = 1; i < ranges.Count; i++)
                if (ranges[i].Clock!.Value.From < ranges[i - 1].Clock!.Value.To || ranges[i - 1].Clock!.Value.To <= ranges[i - 1].Clock!.Value.From)
                    return null;
            var first = ranges[0].Clock!.Value.From;
            var last = ranges[^1].Clock!.Value.To;
            var span = ranges.Count == 1 ? ranges[0].Length : last - first;
            if (span <= TimeSpan.Zero)
                return null;
            // The same length said in words ("4 hours (09:00 to 13:00)") is the one length.
            if (lengths.Count > 0 && lengths.Aggregate(TimeSpan.Zero, (sum, l) => sum + l.Length) == span)
                return span;
            foreach (var length in lengths)
            {
                // A break is inside the hours of the clock, wherever it is said.
                if (Break().IsMatch(text[length.End..]))
                    continue;
                if (!Follows(length))
                    return null;   // inside the hours, or after them? Not said.
                span += length.Length;
            }
            return span;
        }

        // Lengths only: one, or several that are said to follow each other.
        var sum = lengths[0].Length;
        for (var i = 1; i < lengths.Count; i++)
        {
            var between = text[lengths[i - 1].End..lengths[i].Start];
            if (lengths[i].Length == sum && Restated().IsMatch(between))
                continue;   // "Two days (48 hours)"
            if (!Sequence().IsMatch(between) && !NextSentence().IsMatch(between))
                return null;
            sum += lengths[i].Length;
        }
        return sum;

        static bool Overlaps(Part p, Match m) => m.Index < p.End && m.Index + m.Length > p.Start;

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

    /// <summary>Something a time slot says of time: a length ("two days", "a half-day"), or hours of the clock ("09:00 to 13:00").</summary>
    private sealed record Part(int Start, int End, TimeSpan Length, bool Days = false, (TimeSpan From, TimeSpan To)? Clock = null);

    private static readonly string[] Weekdays = ["su", "mo", "tu", "we", "th", "fr", "sa"];

    private static int DayOfWeek(string name) => Array.IndexOf(Weekdays, name[..2]);

    /// <summary>Whether the prose names more than one date, or a span of them ("4-6 March"): how long that is isn't read.</summary>
    private static bool SeveralDates(string text) =>
        Month().Matches(text).Count > 1 || NumericDate().Matches(text).Count > 1 || (Month().IsMatch(text) && DayRange().IsMatch(text));

    private static readonly string[] NumberWords = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve"];

    private static double Number(string text) =>
        text is "a" or "an" ? 1 : Array.IndexOf(NumberWords, text) is >= 0 and var n ? n : double.Parse(text, CultureInfo.InvariantCulture);

    // ---- 9: parties to events ----

    private static void Parties(Reading reading)
    {
        // Until the scenario's organizations and personas are answered, an event's sender may be one still to come.
        if (reading.At(KeyEvents) is not { } events || !reading.Settled(Organizations) || !reading.Settled(Personas) || !reading.Settled(PeoplePath))
            return;
        var names = new List<string>();
        var organizations = (reading.At(Organizations)?.Texts ?? []).Where(t => !EnclaveDrafter.SaysNone(t.Trim())).Select(t => Head(t)).ToList();
        names.AddRange(organizations);
        names.AddRange(WorldParser.Personas((reading.At(Personas)?.Texts ?? []).Where(t => !EnclaveDrafter.SaysNone(t.Trim())), organizations).Select(p => p.Name));
        // An event can be from a group, or to one, as it can a person.
        if (reading.At(PeoplePath) is { } simulated && People.Read(simulated.Value) is var people)
            names.AddRange(people.Named.Select(p => p.Name).Concat(people.Groups.Select(g => g.Name)));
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

    // ---- 9b: simulated users ----

    /// <summary>
    /// The people answer: groups still written as a sentence (nobody is made from one), a group with fewer people than
    /// it has named members, and a group or person at an organization the scenario doesn't name.
    /// </summary>
    private static void SimulatedUsers(Reading reading)
    {
        if (reading.At(PeoplePath) is not { } answer)
            return;
        var people = People.Read(answer.Value);
        if (people.Unstructured is not null)
            reading.Add(PeopleNotGroups, answer, null,
                $"The simulated users are still described in a sentence (“{Short(people.Unstructured)}”), so no NPC is made for them.",
                "Turn the sentence into groups, each with how many people, then clear it. The named people are kept as they are.");
        foreach (var group in people.Groups)
            if (people.Named.Count(n => n.Group == group.Id) is var members && members > group.Count)
                reading.Add(GroupTooSmall, answer, null, $"{group.Name} has {group.Count} {(group.Count == 1 ? "person" : "people")} and {members} named members.",
                    $"Raise its count to {members}, or move a named person out of it.");
        if (!reading.Settled(Organizations) || reading.At(Organizations) is not { } declared)
            return;
        var organizations = declared.Texts.Where(t => !EnclaveDrafter.SaysNone(t.Trim())).Select(t => Head(t)).ToList();
        foreach (var (who, organization) in people.Groups.Select(g => (g.Name, g.Organization)).Concat(people.Named.Select(n => (n.Name, n.Organization))))
            if (organization is not null && !organizations.Contains(organization, StringComparer.OrdinalIgnoreCase))
                reading.Add(RefUnknownOrganization, answer, null, $"{who} is at “{Short(organization)}”, which isn't one of the scenario's organizations.",
                    organizations.Count == 0 ? "Add it to the organizations." : $"The scenario's organizations are {string.Join(", ", organizations.Take(12))}. Use one of those, or add this one.");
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
            var label = $"“{answer.Question.Label}”";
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
            else if (answer.Question.Answer == AnswerType.People)
            {
                // Of the people, participants read those the story names.
                var named = visible ? People.Read(answer.Value).Named : [];
                for (var i = 0; i < named.Count; i++)
                    passages.Add(new Passage(answer.Question.Id, answer.Stage, null, string.Join("\n", new[] { named[i].Name, named[i].Role, named[i].Organization, named[i].Description }.OfType<string>()),
                        $"{named[i].Name} in {label}"));
            }
            else if (visible)
            {
                // A choice too: the option chosen is in the documents participants are given.
                var texts = answer.Texts;
                for (var i = 0; i < texts.Count; i++)
                    passages.Add(new Passage(answer.Question.Id, answer.Stage, answer.IsList ? i : null, texts[i], answer.IsList ? $"item {i + 1} of {label}" : label,
                        answer.Question.Answer == AnswerType.Choice));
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
                $"{(passage.Choice ? "Choose another option" : $"Reword it without “{Short(term)}”")}, or take the term off the banned list (“{banned.Question.Label}”).");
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
                    passage.Choice
                        ? "Choose another option, unless participants are meant to learn it there."
                        : "Reword what participants read so it doesn't give the ground truth away, unless they are meant to learn it there.");
        }
    }

    /// <summary>The shortest ground-truth item that is looked for in what participants read.</summary>
    private const int ShortestTruth = 8;

    // ---- 13: placeholders ----

    private static void Placeholders(Reading reading)
    {
        foreach (var answer in reading.All().Where(a => a.Question.Answer != AnswerType.Choice))
        {
            var texts = answer.Words;
            var network = answer.Question.Path.StartsWith(Network, StringComparison.Ordinal);
            for (var i = 0; i < texts.Count; i++)
                if (IsPlaceholder(answer.Question, texts[i]))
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
        var texts = answer.Words;
        return texts.FirstOrDefault(t => IsPlaceholder(question, t));
    }

    /// <summary>
    /// Whether <paramref name="text"/>, given for <paramref name="question"/>, is a placeholder. The answer the question
    /// itself recommends never is, whatever its shape ("None" for a framework to map to): the scenario type's author
    /// chose it as an answer, and the agent is told to offer it.
    /// </summary>
    private static bool IsPlaceholder(ScenarioTypeQuestion question, string text) =>
        EnclaveDrafter.SaysNone(text.Trim()) && !(question.Recommended is { } recommended && Bare(recommended) == Bare(text));

    /// <summary>An answer as it is compared with the recommended one: any case, single spaces, no full stop.</summary>
    private static string Bare(string text) => Normal(text).TrimEnd('.', '!').TrimEnd();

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

    // A whole number and a fraction of one: "4 1/2", "2 3/4".
    [GeneratedRegex(@"(?<![\w.:/])(\d{1,3})\s+([1-9])/([2-9])(?![\w/])")]
    private static partial Regex MixedFraction();

    // "4 hours", "a four-hour", "one and a half hours", "a day and a half", "two weeks".
    [GeneratedRegex(@"(?<![\w.:])(?<n>\d+(?:\.\d+)?|an?|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)(?<half>\s+and\s+a\s+half)?[\s-]*(?<u>weeks?|wks?|days?|hours?|hrs?|h|minutes?|mins?|m)(?![\w])(?<after>\s+and\s+a\s+half\b)?")]
    private static partial Regex Length();

    // "a half-day", "half a day", "half an hour", "a half hour"; not the half of "one and a half hours".
    [GeneratedRegex(@"(?<![\w.:])(?<!\band\s+(?:an?\s+)?)(?:(?:an?|one)\s+)?half[\s-]*(?:(?:of\s+)?an?\s+)?(?<u>day|hour)(?![\w])")]
    private static partial Regex Half();

    [GeneratedRegex(@"^\s*(?:and\s*|,\s*)?$")]
    private static partial Regex Joined();

    [GeneratedRegex(@"\b(?:then|followed\s+by|plus|after\s+that|before\s+an?|and\s+(?:then\s+)?an?|with\s+an?)\b|\+")]
    private static partial Regex Sequence();

    // The end of a sentence or a line between two lengths: "Morning: 4 hours. Afternoon: 4 hours".
    [GeneratedRegex(@"[.;\n]")]
    private static partial Regex NextSentence();

    // "Two days (48 hours)", "4 hours, or 240 minutes", "2 days = 48 hours".
    [GeneratedRegex(@"^\s*(?:[(\[=]|,?\s*(?:or|i\.e\.,?|that\s+is,?)\s)\s*$")]
    private static partial Regex Restated();

    [GeneratedRegex(@"^[\s-]*(?:(?:coffee|lunch|comfort|meal|rest|tea)\s+)?(?:breaks?|lunch|pause|recess|intermission)\b")]
    private static partial Regex Break();

    // More than one of something, so the lengths said don't add up to the whole.
    [GeneratedRegex(@"\b(?:sessions?|blocks?|periods?|rounds?|phases?|parts?|shifts?|iterations?|runs|waves?|rotations?|modules?|lessons?|classes|sittings?|meetings?|each|every|per|daily|nightly|weekly|times|twice|thrice|mornings|afternoons|evenings|nights|weekends?|overnight|fortnight\w*|months?|years?
            |repeat\w*|recurring|(?:and|then)\s+again
            |multi[\s-]?(?:day|week|session|part|stage|phase)\w*|(?:mon|tues?|wed(?:nes)?|thu(?:rs)?|fri|sat(?:ur)?|sun)days
            |(?:first|second|third|fourth|fifth|next|following|last|final|1st|2nd|3rd|\d+th)\s+(?:day|week|night|morning|afternoon|evening)
            |weeks?\s*\#?\d|days?\s*\#?\d+\s*(?:-|–|—|to|and|&)\s*\d)\b
        |×|\*\s*\d|\bx\s*\d|\d\s*x\b|/\s*(?:day|week|wk|session)\b", RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Repeated();

    // A count before a length ("three 8-hour days", "two four-hour exercises", "three half-day workshops"), or before
    // what there are several of ("three workshops of two hours"). Uncounted, "4 hours of exercises" is four hours.
    [GeneratedRegex(@"(?<![\w.:])(?:\d+|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)\s+(?:half\b|(?:workshops|exercises|slots|windows|halves|sprints|drills|stints|dates|occasions)\b|(?:\d+(?:\.\d+)?|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)(?:\s+and\s+a\s+half)?[\s-]*(?:weeks?|wks?|days?|hours?|hrs?|h|minutes?|mins?|m)(?![\w]))")]
    private static partial Regex Counted();

    [GeneratedRegex(@"\b(?:days|weeks|wks)\b")]
    private static partial Regex Days();

    // Words that say the length isn't firm, so no event can be held to it.
    [GeneratedRegex(@"\b(?:about|around|roughly|approx\w*|circa|some|nearly|almost|or\s+so|or\s+more|or\s+longer|or\s+less|or\s+thereabouts|give\s+or\s+take|more\s+or\s+less|plus\s+or\s+minus|at\s+least|at\s+minimum|minimum|more\s+than|over|upwards?\s+of|no\s+(?:hard\s+|fixed\s+|firm\s+|set\s+|time\s+|strict\s+)*(?:limit|deadline|end)|open[\s-]ended|unlimited|flexible|self[\s-]paced|as\s+(?:long\s+as|needed|required)|if\s+(?:needed|required|necessary)|typically|usually|normally|nominal\w*|estimated?|expected|probably|maybe|perhaps|likely|possibly|may|might|can|could|should|extend\w*|overrun\w*|unless|until\s+(?:done|finished|complete\w*)|depend\w*|varies|variable|tbd|tbc|to\s+be\s+(?:determined|decided|confirmed|defined))\b|\d\s*ish\b|[~≈±?]|\d\s*\+(?!\s*\d)")]
    private static partial Regex Hedged();

    [GeneratedRegex(@"\b(?:mon|tue|wed|thu|fri|sat|sun)(?:\.|s?day|nesday|rsday|urday|sday|s|rs|r)?\b")]
    private static partial Regex Weekday();

    [GeneratedRegex(@"\b(?<a>mon|tue|wed|thu|fri|sat|sun)[a-z]*\.?\s*(?:to|through|thru|until|till|-|–|—)\s*(?<b>mon|tue|wed|thu|fri|sat|sun)[a-z]*\b")]
    private static partial Regex WeekdayRange();

    [GeneratedRegex(@"\bday\s*#?(?<n>\d{1,2}|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)\b(?!\s*(?:-|–|—|to)\s*\d)")]
    private static partial Regex DayLabel();

    [GeneratedRegex(@"\b(?:jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|may|june?|july?|aug(?:ust)?|sep(?:t(?:ember)?)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?)\b")]
    private static partial Regex Month();

    // "2027-03-04", "3/4", "04/03/2027".
    [GeneratedRegex(@"(?<![\w/-])(?:\d{4}-\d{2}-\d{2}|\d{1,2}/\d{1,2}(?:/\d{2,4})?)(?![\w/])")]
    private static partial Regex NumericDate();

    // "4-6", "4th to 6th", "4 and 5": days of a month, when a month is named.
    [GeneratedRegex(@"(?<![\w:.])\d{1,2}(?:st|nd|rd|th)?\s*(?:-|–|—|to|through|thru|until|and|&)\s*\d{1,2}(?:st|nd|rd|th)?(?![\w:])(?!\s*(?:[ap]\.?m|hours?|hrs?|minutes?|mins?|days?|weeks?))")]
    private static partial Regex DayRange();
}
