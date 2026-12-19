// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json;
using System.Text.Json.Nodes;
using MissionControl.Api.Domain;

namespace MissionControl.Api.Tests;

/// <summary>
/// The scenario checks, each named by its code: a scenario that passes it (<see cref="Sound"/>, which has no finding
/// at all) and the same scenario with the one thing wrong.
/// </summary>
public class ScenarioChecksTests
{
    private static ScenarioTypeQuestion Q(string id, string path, AnswerType answer = AnswerType.Text, string? prefix = null, string? visibility = null) =>
        new(id, $"{id}?", "w", null, answer, null, path, prefix, visibility);

    private static readonly Domain.ScenarioType Type = new("checked", "1", "Checked",
    [
        new ScenarioTypeStage(0, "Engagement", [Q("participants", "/engagement/participants"), Q("timeSlot", "/engagement/timeSlot")]),
        new ScenarioTypeStage(1, "Objectives", [Q("objectives", "/objectives", AnswerType.List, "O"), Q("rulesOfEngagement", "/engagement/rulesOfEngagement")]),
        new ScenarioTypeStage(2, "Scenario",
        [
            Q("description", "/scenario/description"),
            Q("groundTruth", "/groundTruth", AnswerType.List, "GT", "excon"),
            Q("attackTechniques", "/scenario/attackTechniques", AnswerType.List, visibility: "excon"),
            Q("keyEvents", "/scenario/keyEvents", AnswerType.Events, "E", "excon")
        ]),
        new ScenarioTypeStage(3, "Network",
        [
            Q("segments", "/network/segments", AnswerType.List), Q("hosts", "/network/hosts", AnswerType.List), Q("personas", "/network/personas", AnswerType.List)
        ]),
        new ScenarioTypeStage(4, "Names", [Q("organizations", "/names/organizations", AnswerType.List), Q("bannedTerms", "/vocabulary/banned", AnswerType.List)])
    ], [], Topology: true);

    private static object Event(string title, string? offset = "00:10", string? from = null, string[]? to = null, string? content = null, string? channel = null, string[]? objectiveIds = null) =>
        new { title, offset, from, to, content, channel, objectiveIds };

    /// <summary>A scenario every check passes.</summary>
    private static Dictionary<string, object> Sound() => new()
    {
        ["participants"] = "Harbor operations staff",
        ["timeSlot"] = "Four hours, then a one-hour review",
        ["objectives"] = new[] { "Restore power to the cranes", "Tell the public what happened" },
        ["rulesOfEngagement"] = "No live malware.",
        ["description"] = "The port loses power on a winter night.",
        ["groundTruth"] = new[] { "A contractor cut the feeder cable" },
        ["attackTechniques"] = new[] { "T1566 Phishing", "T1003.001 LSASS Memory" },
        ["keyEvents"] = new[]
        {
            Event("Lights out", "00:10", "City Power", ["Harbor operations staff"], "Power is out across the port.", "phone", ["O1"]),
            Event("Press call", "02:00", "Dana Whitlock", objectiveIds: ["O2"])
        },
        ["segments"] = new[] { "corp-lan: the offices" },
        ["hosts"] = new[] { "corp-lan: dc01, domain controller, Ubuntu, 1", "corp-lan: IT Server, file server, Ubuntu, 1" },
        ["personas"] = new[] { "Dana Whitlock: press officer, City Power" },
        ["organizations"] = new[] { "City Power: friendly" },
        ["bannedTerms"] = new[] { "cyber 9/11" }
    };

    private static readonly Enclave Built = new() { Spec = """{"hosts":[{"name":"dc01"},{"name":"it-server"},{"name":"www","internet":{}}]}""" };

    private static List<Finding> Run(Dictionary<string, object> answers, Domain.ScenarioType? type = null, Enclave? enclave = null, string[]? notApplicable = null)
    {
        type ??= Type;
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
        var decisions = new List<Decision>();
        foreach (var (id, value) in answers)
        {
            var (question, stage) = type.Find(id)!.Value;
            // As the API stores it: checked, and events with their ids.
            var applies = notApplicable?.Contains(id) != true;
            Assert.Null(Ledger.ValidateValue(question, JsonSerializer.SerializeToNode(value, json), out var stored));
            decisions.Add(new Decision
            {
                QuestionId = id, Stage = stage, Value = applies ? stored!.ToJsonString() : Decision.NoValue, Who = Who.Stated, DecidedBy = "dev", Via = Via.Person,
                Reason = applies ? null : "It doesn't apply here.", Time = DateTime.UtcNow
            });
        }
        return Ledger.Progress(type, new Scenario { Stage = type.LastStage }, decisions, enclave ?? Built).Gate.Findings;
    }

    private static List<Finding> With(string id, object value, Enclave? enclave = null)
    {
        var answers = Sound();
        answers[id] = value;
        return Run(answers, enclave: enclave);
    }

    private static Finding Only(List<Finding> findings, string code) => Assert.Single(findings, f => f.Code == code);

    [Fact]
    public void A_sound_scenario_has_no_findings()
    {
        var findings = Run(Sound());

        Assert.True(findings.Count == 0, string.Join("\n", findings.Select(f => $"{f.Code}: {f.Message}")));
    }

    [Fact]
    public void Every_check_has_a_test_named_by_its_code() =>
        Assert.All(ScenarioChecks.Codes, code => Assert.NotNull(typeof(ScenarioChecksTests).GetMethod(code)));

    // ---- ATT&CK ----

    [Fact]
    public void ATTACK_UNKNOWN_TECHNIQUE()
    {
        var finding = Only(With("attackTechniques", new[] { "T1566 Phishing", "T9999 Made Up" }), ScenarioChecks.AttackUnknownTechnique);

        Assert.Equal((Finding.Stop, "attackTechniques", 1, 2), (finding.Severity, finding.QuestionId, finding.Item, finding.Stage));
        Assert.Contains("T9999", finding.Message);
        Assert.Contains("lookup_technique", finding.Hint);
        Assert.True(finding.StopsExecute());
    }

    [Fact]
    public void An_unknown_id_with_a_real_name_is_told_the_id_the_lookup_finds()
    {
        var finding = Only(With("attackTechniques", new[] { "T9999 Phishing" }), ScenarioChecks.AttackUnknownTechnique);

        Assert.Contains("T1566 Phishing", finding.Hint);
    }

    [Fact]
    public void ATTACK_REVOKED_TECHNIQUE()
    {
        // T1192 Spearphishing Link: one of the revoked ids a technique search once returned.
        var finding = Only(With("attackTechniques", new[] { "T1192 Spearphishing Link" }), ScenarioChecks.AttackRevokedTechnique);

        Assert.Equal((Finding.Stop, "attackTechniques", 0), (finding.Severity, finding.QuestionId, finding.Item));
        Assert.Contains("T1566.002", finding.Hint);   // what replaced it
    }

    [Fact]
    public void ATTACK_DEPRECATED_TECHNIQUE()
    {
        var deprecated = AttackIndex.Default.Techniques.First(t => t is { Deprecated: true, Revoked: false });

        var finding = Only(With("attackTechniques", new[] { $"{deprecated.Id} {deprecated.Name}" }), ScenarioChecks.AttackDeprecatedTechnique);

        Assert.Equal(Finding.Warning, finding.Severity);
        Assert.False(finding.StopsExecute());
    }

    [Fact]
    public void ATTACK_NO_ID()
    {
        var finding = Only(With("attackTechniques", new[] { "phishing" }), ScenarioChecks.AttackNoId);

        Assert.Equal((Finding.Warning, 0), (finding.Severity, finding.Item));
        Assert.Contains("T1566", finding.Hint);
    }

    [Fact]
    public void Sub_technique_ids_are_read_in_any_case_and_after_a_list_mark()
    {
        Assert.Empty(With("attackTechniques", new[] { "T1003.001 LSASS Memory", "t1566: phishing", "- T1059.001 PowerShell" }));
        Only(With("attackTechniques", new[] { "T1003.999 Not a sub-technique" }), ScenarioChecks.AttackUnknownTechnique);
    }

    [Theory]
    [InlineData("Spearphishing (T9999)", "T9999")]
    [InlineData("MITRE T9999 Foo", "T9999")]
    [InlineData("T1566, T9999", "T9999")]
    [InlineData("Phishing [t9999.001]", "T9999.001")]
    public void An_unknown_id_anywhere_in_an_item_is_a_stop(string item, string id)
    {
        var finding = Only(With("attackTechniques", new[] { "T1566 Phishing", item }), ScenarioChecks.AttackUnknownTechnique);

        Assert.Equal((Finding.Stop, 1), (finding.Severity, finding.Item));
        Assert.Contains(id, finding.Message);
        Assert.True(ScenarioChecks.BadTechnique(item));
    }

    [Fact]
    public void A_revoked_id_anywhere_in_an_item_is_a_stop_and_each_bad_id_is_named_once()
    {
        Only(With("attackTechniques", new[] { "Spearphishing Link (T1192)" }), ScenarioChecks.AttackRevokedTechnique);
        Assert.True(ScenarioChecks.BadTechnique("Spearphishing Link (T1192)"));

        var findings = With("attackTechniques", new[] { "T9999 and T9998, then T9999 again, with T1192" });
        Assert.Equal([ScenarioChecks.AttackUnknownTechnique, ScenarioChecks.AttackUnknownTechnique, ScenarioChecks.AttackRevokedTechnique], findings.Select(f => f.Code));
    }

    [Theory]
    [InlineData("TBD: T9999", ScenarioChecks.AttackUnknownTechnique)]
    [InlineData("None (T1192)", ScenarioChecks.AttackRevokedTechnique)]
    [InlineData("TBC (T9999)", ScenarioChecks.AttackUnknownTechnique)]
    [InlineData("To be confirmed, probably T1192", ScenarioChecks.AttackRevokedTechnique)]
    public void A_bad_id_in_an_item_that_reads_as_a_placeholder_is_still_a_stop(string item, string code)
    {
        var findings = With("attackTechniques", new[] { "T1566 Phishing", item });

        var finding = Only(findings, code);
        Assert.Equal((Finding.Stop, 1), (finding.Severity, finding.Item));
        Assert.True(finding.StopsExecute());
        // And it is still reported as the placeholder it is, with no word about a missing id.
        Assert.Equal([code, ScenarioChecks.AnswerIsPlaceholder], findings.Select(f => f.Code));
        Assert.True(ScenarioChecks.BadTechnique(item));
    }

    [Fact]
    public void A_placeholder_with_a_good_id_or_none_is_only_a_placeholder()
    {
        Assert.Equal([ScenarioChecks.AnswerIsPlaceholder], With("attackTechniques", new[] { "TBD: T1566" }).Select(f => f.Code));
        Assert.Equal([ScenarioChecks.AnswerIsPlaceholder], With("attackTechniques", new[] { "TBD" }).Select(f => f.Code));
    }

    [Fact]
    public void A_good_id_anywhere_in_an_item_is_an_id()
    {
        Assert.Empty(With("attackTechniques", new[] { "Spearphishing (T1566.002)", "MITRE T1566 Phishing", "T1566, T1003.001" }));
        Assert.False(ScenarioChecks.BadTechnique("Spearphishing (T1566.002)"));
        // What only looks like one isn't: part of a longer word or number.
        Only(With("attackTechniques", new[] { "the AT1566 relay, build XT15660" }), ScenarioChecks.AttackNoId);
    }

    // ---- Objectives ----

    [Fact]
    public void REF_UNKNOWN_OBJECTIVE()
    {
        var finding = Only(With("keyEvents", new[] { Event("Lights out", objectiveIds: ["O1", "O9"]), Event("Press call", objectiveIds: ["o2"]) }), ScenarioChecks.RefUnknownObjective);

        Assert.Equal((Finding.Stop, "keyEvents", 0), (finding.Severity, finding.QuestionId, finding.Item));
        Assert.Contains("O9", finding.Message);
        Assert.Contains("O1, O2", finding.Hint);   // the objectives the scenario has
    }

    [Fact]
    public void OBJECTIVE_UNSERVED()
    {
        var finding = Only(With("keyEvents", new[] { Event("Lights out", objectiveIds: ["O1"]) }), ScenarioChecks.ObjectiveUnserved);

        Assert.Equal((Finding.Warning, "objectives", 1, 1), (finding.Severity, finding.QuestionId, finding.Item, finding.Stage));
        Assert.Contains("O2", finding.Message);
    }

    // ---- Timing ----

    [Fact]
    public void TIME_OUTSIDE_DURATION()
    {
        var events = new[] { Event("Lights out", "04:30", objectiveIds: ["O1"]), Event("Press call", "05:00", objectiveIds: ["O2"]), Event("Too late", "05:01") };

        var finding = Only(With("keyEvents", events), ScenarioChecks.TimeOutsideDuration);

        // Four hours and the one-hour review after it: 05:00 is the end, and inside.
        Assert.Equal((Finding.Stop, "keyEvents", 2), (finding.Severity, finding.QuestionId, finding.Item));
        Assert.Contains("05:01", finding.Message);
        Assert.Contains("05:00", finding.Message);
    }

    [Fact]
    public void TIME_NO_DURATION()
    {
        var answers = Sound();
        answers["timeSlot"] = "One afternoon in March";
        answers["keyEvents"] = new[] { Event("Lights out", "23:00", objectiveIds: ["O1", "O2"]) };

        var findings = Run(answers);

        // It says it can't read the length, and so stops no event for its time.
        var finding = Only(findings, ScenarioChecks.TimeNoDuration);
        Assert.Equal((Finding.Warning, "timeSlot", 0), (finding.Severity, finding.QuestionId, finding.Stage));
        Assert.DoesNotContain(findings, f => f.Code == ScenarioChecks.TimeOutsideDuration);
    }

    [Theory]
    [InlineData("Four hours, then a one-hour review", 300)]
    [InlineData("4h", 240)]
    [InlineData("90 minutes", 90)]
    [InlineData("1h30m", 90)]
    [InlineData("One and a half hours", 90)]
    [InlineData("2 hours and 15 minutes", 135)]
    [InlineData("A four-hour block on Tuesday morning", null)]   // a block: one of several, for all it says
    [InlineData("A four-hour slot on Tuesday morning", 240)]
    [InlineData("4 hours (09:00 to 13:00)", 240)]
    [InlineData("4 March 2027, 09:00 to 13:00, one 15-minute break", 240)]
    [InlineData("09:00 to 13:00 on each of two days", null)]
    [InlineData("09:00 to 13:00", 240)]
    [InlineData("0900-1300", 240)]
    [InlineData("9 am to 1:30 pm", 270)]
    [InlineData("22:00 to 02:00", 240)]
    [InlineData("Two days", 2880)]
    [InlineData("FY 2026-2027, 3 hours", 180)]
    [InlineData("FY 2026-2027, about 3 hours", null)]   // hedged
    [InlineData("One afternoon in March", null)]
    [InlineData("Three two-hour sessions", null)]
    [InlineData("2 hours on each of 3 days", null)]
    [InlineData("45 minutes to 1 hour", null)]
    [InlineData("", null)]
    public void A_time_slots_length_is_read_where_it_is_plain(string prose, int? minutes) =>
        Assert.Equal(minutes, (int?)ScenarioChecks.Duration(prose)?.TotalMinutes);

    // What the audit found read too short. A length is given only when it is plain, and is never shorter than the words allow.
    [Theory]
    [InlineData("Two days of play, then a half-day review", 60 * 60)]   // days are whole days: the review may be on the third
    [InlineData("One day, then a half-day to write up", 36 * 60)]
    [InlineData("Half a day", 12 * 60)]
    [InlineData("A day and a half", 36 * 60)]
    [InlineData("Half an hour", 30)]
    [InlineData("A one and a half day exercise", 36 * 60)]
    [InlineData("Half a day, then half a day", 24 * 60)]
    [InlineData("About an hour, no hard limit", null)]
    [InlineData("Roughly 4 hours", null)]
    [InlineData("4 hours or so", null)]
    [InlineData("At least 4 hours", null)]
    [InlineData("Up to 4 hours or more", null)]
    [InlineData("4 hours, may run over", null)]
    [InlineData("~4 hours", null)]
    [InlineData("Two days, 09:00 to 17:00", 48 * 60)]   // a day count beside a clock range: the days win
    [InlineData("Three days, 0800-1600 local", 72 * 60)]
    [InlineData("Monday to Wednesday, 09:00-17:00", 72 * 60)]
    [InlineData("Mon-Fri 9 am to 5 pm", 120 * 60)]
    [InlineData("Monday and Wednesday, 09:00-17:00", null)]   // which days, and how far apart: not read
    [InlineData("4-6 March, 09:00 to 17:00", null)]
    [InlineData("March 4 to March 6, 09:00 to 17:00", null)]
    [InlineData("2027-03-04 to 2027-03-06, 09:00 to 17:00", null)]
    [InlineData("09:00 to 12:00 and 13:00 to 16:00", 7 * 60)]   // from the first start to the last end
    [InlineData("09:00 to 17:00, 09:00 to 13:00", null)]   // two days? not said
    [InlineData("Day 1: 4 hours. Day 2: 4 hours", 48 * 60)]
    [InlineData("Day 1: 09:00 to 13:00. Day 2: 09:00 to 13:00", 48 * 60)]
    [InlineData("Morning: 4 hours. Afternoon: 4 hours", 8 * 60)]   // lengths said one after another add up
    [InlineData("4 hours, then 4 hours", 8 * 60)]
    [InlineData("Two days (48 hours)", 48 * 60)]   // the same length said twice is one length
    [InlineData("09:00 to 13:00, then a one-hour review", 5 * 60)]
    [InlineData("09:00 to 13:00, a one-hour review", null)]   // inside the four hours, or after them?
    [InlineData("3 rounds of 2 hours", null)]
    [InlineData("Two weeks", 14 * 24 * 60)]
    [InlineData("A weekend", null)]
    public void A_time_slots_length_is_never_shorter_than_the_words_allow(string prose, int? minutes) =>
        Assert.Equal(minutes, (int?)ScenarioChecks.Duration(prose)?.TotalMinutes);

    // A count before a length, or days nobody counted: more than the one length said, so none is read.
    [Theory]
    [InlineData("Three 8-hour days")]
    [InlineData("Two 4-hour days")]
    [InlineData("Two 8 hour days")]
    [InlineData("Three eight-hour days")]
    [InlineData("3 4-hour days")]
    [InlineData("Two four-hour exercises")]
    [InlineData("Three 2-hour workshops")]
    [InlineData("Four one-hour slots")]
    [InlineData("Two 90-minute halves")]
    [InlineData("Three half-day workshops")]
    [InlineData("Three half-day tabletops")]
    [InlineData("Both days, 4 hours")]
    [InlineData("4 hours on both mornings")]
    [InlineData("8-hour days")]
    [InlineData("Two half-days, then 4 hours")]
    [InlineData("Days 1-2, 4 hours")]
    [InlineData("Day 1-2: 4 hours")]
    [InlineData("Multi-day, 8 hours")]
    [InlineData("Three consecutive 8-hour days")]
    [InlineData("First day: 4 hours. Second day: 4 hours.")]
    [InlineData("Week 1: 4 hours. Week 2: 4 hours")]
    [InlineData("4 hours/day")]
    [InlineData("4 hours, Tuesdays")]
    [InlineData("4 hours, repeated the next morning")]
    [InlineData("4 hours * 3")]
    [InlineData("Three workshops of two hours")]
    [InlineData("Two exercises of four hours")]
    [InlineData("4 hours on two dates")]
    [InlineData("3*8h")]
    [InlineData("3 * 4 hours")]
    [InlineData("4 hours, and again in the afternoon")]
    [InlineData("4 hours, several days")]
    [InlineData("4 hours on a couple of mornings")]
    public void A_time_slot_that_says_a_length_more_than_once_gives_no_length(string prose) =>
        Assert.Null(ScenarioChecks.Duration(prose));

    // One day, said with words that are also used of repeats: the length is still read, so a late event is still stopped.
    [Theory]
    [InlineData("09:00 to 17:00, both teams on site", 480)]
    [InlineData("Four hours, several teams", 240)]
    [InlineData("4 hours, multiple teams", 240)]
    [InlineData("4 hours for a couple of teams", 240)]
    [InlineData("09:00 to 13:00, the teams meet again at 11:00", 240)]
    [InlineData("4 hours of exercises", 240)]
    [InlineData("4 hours of workshops and drills", 240)]
    [InlineData("4 hours*", 240)]
    [InlineData("4 1/2 hours*", 270)]   // a mixed fraction, and a footnote mark
    [InlineData("4 1/2 hours", 270)]
    [InlineData("2 3/4 hours", 165)]
    public void A_one_day_time_slot_keeps_its_length_beside_words_also_used_of_repeats(string prose, int minutes) =>
        Assert.Equal(minutes, (int?)ScenarioChecks.Duration(prose)?.TotalMinutes);

    [Fact]
    public void An_event_a_day_late_is_stopped_whatever_else_a_one_day_time_slot_says()
    {
        foreach (var slot in new[] { "09:00 to 17:00, both teams on site", "4 1/2 hours*" })
        {
            var answers = Sound();
            answers["timeSlot"] = slot;
            answers["keyEvents"] = new[] { Event("Lights out", "00:10", objectiveIds: ["O1"]), Event("A day late", "1.02:00:00", objectiveIds: ["O2"]) };

            Assert.Equal(1, Only(Run(answers), ScenarioChecks.TimeOutsideDuration).Item);
        }
    }

    [Fact]
    public void A_fraction_that_does_not_divide_evenly_is_never_read_shorter_than_it_is()
    {
        Assert.True(ScenarioChecks.Duration("4 1/3 hours") >= TimeSpan.FromMinutes(260));
        Assert.True(ScenarioChecks.Duration("4 1/3 hours") < TimeSpan.FromMinutes(261));
        Assert.Equal(TimeSpan.FromMinutes(270), ScenarioChecks.Duration("4 1/2 hours"));

        var answers = Sound();
        answers["timeSlot"] = "4 1/3 hours";
        answers["keyEvents"] = new[] { Event("Lights out", "00:10", objectiveIds: ["O1"]), Event("At the end", "04:20:00", objectiveIds: ["O2"]) };

        Assert.DoesNotContain(Run(answers), f => f.Code == ScenarioChecks.TimeOutsideDuration);
    }

    [Fact]
    public void An_event_on_a_later_day_of_several_counted_days_is_not_stopped()
    {
        var answers = Sound();
        answers["timeSlot"] = "Three 8-hour days";
        answers["keyEvents"] = new[] { Event("Lights out", "00:10", objectiveIds: ["O1"]), Event("Second morning", "1.09:00:00", objectiveIds: ["O2"]) };

        var findings = Run(answers);

        Assert.DoesNotContain(findings, f => f.Code == ScenarioChecks.TimeOutsideDuration);
        Only(findings, ScenarioChecks.TimeNoDuration);
    }

    // An event at a time each slot plainly allows is never stopped.
    [Theory]
    [InlineData("Two days of play, then a half-day review", "2.03:00:00")]   // in the review, on the third morning
    [InlineData("About an hour, no hard limit", "02:30")]
    [InlineData("Two days, 09:00 to 17:00", "1.07:00:00")]   // 16:00 on the second day
    [InlineData("Three days, 0800-1600 local", "2.07:30:00")]
    [InlineData("Monday to Wednesday, 09:00-17:00", "2.06:00:00")]
    [InlineData("09:00 to 12:00 and 13:00 to 16:00", "06:30")]   // 15:30
    [InlineData("Day 1: 4 hours. Day 2: 4 hours", "1.03:00:00")]
    public void An_event_inside_the_time_slot_is_not_stopped(string slot, string offset)
    {
        var answers = Sound();
        answers["timeSlot"] = slot;
        answers["keyEvents"] = new[] { Event("Lights out", "00:10", objectiveIds: ["O1"]), Event("Late, and inside", offset, objectiveIds: ["O2"]) };

        Assert.DoesNotContain(Run(answers), f => f.Code == ScenarioChecks.TimeOutsideDuration);
    }

    /// <summary>
    /// The latest time an event may plainly have under each time slot the shipped scenario types recommend. A scenario
    /// type that recommends a new one adds it here.
    /// </summary>
    private static readonly Dictionary<string, string> RecommendedTimeSlots = new()
    {
        ["48 hours, online"] = "1.23:59:00",
        ["About an hour, no hard limit"] = "03:00",   // no hard limit
        ["Two days of play, then a half-day review"] = "2.12:00:00",   // the review, to noon on the third day
        ["One day, then a half-day to write up"] = "1.12:00:00",
        ["Four hours, then a one-hour review"] = "05:00"
    };

    [Fact]
    public void No_shipped_scenario_types_recommended_time_slot_stops_an_event_it_allows()
    {
        var seen = 0;
        foreach (var type in ShippedTypes())
        foreach (var slot in type.AllQuestions.Where(q => q.Path == "/engagement/timeSlot" && q.Recommended is not null))
        {
            seen++;
            Assert.True(RecommendedTimeSlots.TryGetValue(slot.Recommended!, out var latest), $"{type.Id} recommends the time slot “{slot.Recommended}”: add the latest time it allows to RecommendedTimeSlots.");
            var events = type.AllQuestions.FirstOrDefault(q => q.Path == "/scenario/keyEvents");
            var end = TimeSpan.ParseExact(latest!, "c", System.Globalization.CultureInfo.InvariantCulture);
            // What the check reads is no shorter than the words…
            Assert.True(ScenarioChecks.Duration(slot.Recommended) is not { } read || read >= end, $"{type.Id}: “{slot.Recommended}” is read as {ScenarioChecks.Duration(slot.Recommended)}.");
            if (events is not { Answer: AnswerType.Events })
                continue;
            // …and an event anywhere in it is not stopped.
            foreach (var offset in new[] { TimeSpan.Zero, end / 2, end })
            {
                var answers = new Dictionary<string, object> { [slot.Id] = slot.Recommended!, [events.Id] = new[] { Event("Somewhere inside", offset.ToString("c")) } };
                Assert.DoesNotContain(Run(answers, type), f => f.Code == ScenarioChecks.TimeOutsideDuration);
            }
        }
        Assert.True(seen >= 5, "The shipped scenario types recommend time slots; none was read.");
    }

    /// <summary>Every scenario type the product ships with (scenario-types/).</summary>
    private static List<Domain.ScenarioType> ShippedTypes()
    {
        var types = ScenarioTypeCatalog.ReadDirectory(ApiFactory.ScenarioTypesDirectory);
        Assert.True(types.Count >= 7);
        return types;
    }

    [Fact]
    public void EVENT_NO_TIME()
    {
        var finding = Only(With("keyEvents", new[] { Event("Lights out", objectiveIds: ["O1", "O2"]), Event("Sometime", offset: null) }), ScenarioChecks.EventNoTime);

        Assert.Equal((Finding.Warning, "keyEvents", 1), (finding.Severity, finding.QuestionId, finding.Item));
        Assert.Contains("E2", finding.Message);
    }

    // ---- Parties, hosts ----

    [Fact]
    public void REF_UNKNOWN_PARTY()
    {
        var events = new[]
        {
            Event("Lights out", from: "The Daily Tide", to: ["harbor operations staff", "Exercise control"], objectiveIds: ["O1", "O2"]),
            Event("Call", "00:20", from: "city power", to: ["Dana Whitlock"])
        };

        var finding = Only(With("keyEvents", events), ScenarioChecks.RefUnknownParty);

        Assert.Equal((Finding.Warning, "keyEvents", 0), (finding.Severity, finding.QuestionId, finding.Item));
        Assert.Contains("The Daily Tide", finding.Message);
        Assert.Contains("City Power", finding.Hint);
    }

    // ---- Simulated users ----

    /// <summary>The same scenario type, asking for its simulated users as groups and named people.</summary>
    private static readonly Domain.ScenarioType PeopleType = Type with
    {
        Stages = Type.Stages.Select(s => s.Number != 3 ? s : s with
        {
            Questions = s.Questions.Select(q => q.Id == "personas" ? Q("personas", "/network/people", AnswerType.People) : q).ToList()
        }).ToList()
    };

    private static object Staff(int count = 4, string? organization = "City Power") => new { name = "Office staff", count, role = "office worker", organization };

    private static List<Finding> WithPeople(object people, Action<Dictionary<string, object>>? change = null)
    {
        var answers = Sound();
        answers["personas"] = people;
        change?.Invoke(answers);
        return Run(answers, PeopleType);
    }

    [Fact]
    public void A_named_person_is_read_by_participants_so_a_banned_term_there_stops_execute_and_a_groups_words_are_exercise_controls()
    {
        var named = Only(WithPeople(new { groups = new[] { Staff() }, named = new[] { new { name = "Dana Whitlock", description = "Calls it a cyber 9/11 on air" } } }),
            ScenarioChecks.VocabBannedTerm);
        Assert.Equal((Finding.Stop, "personas"), (named.Severity, named.QuestionId));
        Assert.Contains("Dana Whitlock", named.Message);

        var group = WithPeople(new { groups = new[] { new { name = "Office staff", count = 4, organization = "City Power", description = "Stage the cyber 9/11" } } });
        Assert.DoesNotContain(group, f => f.Code == ScenarioChecks.VocabBannedTerm);
    }

    [Fact]
    public void Groups_and_named_people_that_fit_have_no_findings_and_an_event_can_be_from_a_group()
    {
        var findings = WithPeople(new { groups = new[] { Staff() }, named = new[] { new { name = "Dana Whitlock", role = "press officer", organization = "City Power", group = "Office staff" } } },
            a => a["keyEvents"] = new[] { Event("Lights out", from: "Office staff", to: ["Dana Whitlock"], objectiveIds: ["O1", "O2"]) });

        Assert.True(findings.Count == 0, string.Join("\n", findings.Select(f => $"{f.Code}: {f.Message}")));
    }

    [Fact]
    public void PEOPLE_NOT_GROUPS()
    {
        var finding = Only(WithPeople(new { named = new[] { new { name = "Dana Whitlock" } }, unstructured = "Four office staff browsing during the day." }), ScenarioChecks.PeopleNotGroups);

        Assert.Equal((Finding.Warning, "personas"), (finding.Severity, finding.QuestionId));
        Assert.Contains("Four office staff", finding.Message);
        Assert.Contains("groups", finding.Hint);
    }

    [Fact]
    public void GROUP_TOO_SMALL()
    {
        var named = new[] { new { name = "Dana Whitlock", group = "Office staff" }, new { name = "Sam Ortega", group = "Office staff" } };

        var finding = Only(WithPeople(new { groups = new[] { Staff(1) }, named }), ScenarioChecks.GroupTooSmall);

        Assert.Equal((Finding.Warning, "personas"), (finding.Severity, finding.QuestionId));
        Assert.Contains("Office staff has 1 person and 2 named members", finding.Message);
        Assert.Contains("2", finding.Hint);
    }

    [Fact]
    public void REF_UNKNOWN_ORGANIZATION()
    {
        var finding = Only(WithPeople(new { groups = new[] { Staff(organization: "Harbor Light") }, named = new[] { new { name = "Dana Whitlock", organization = "city power" } } }),
            ScenarioChecks.RefUnknownOrganization);

        Assert.Equal((Finding.Warning, "personas"), (finding.Severity, finding.QuestionId));
        Assert.Contains("Office staff is at “Harbor Light”", finding.Message);
        Assert.Contains("City Power", finding.Hint);
    }

    [Fact]
    public void Parties_are_not_checked_until_the_organizations_and_people_are_answered()
    {
        var answers = Sound();
        answers.Remove("organizations");
        answers["keyEvents"] = new[] { Event("Lights out", from: "The Daily Tide", objectiveIds: ["O1", "O2"]) };

        Assert.DoesNotContain(Run(answers), f => f.Code == ScenarioChecks.RefUnknownParty);
    }

    [Fact]
    public void HOST_NOT_IN_ENCLAVE()
    {
        var hosts = new[] { "corp-lan: dc01, domain controller, Ubuntu, 1", "corp-lan: IT Server, file server, Ubuntu, 1", "corp-lan: mail01, mail, Ubuntu, 1" };
        var missing = Only(With("hosts", hosts), ScenarioChecks.HostNotInEnclave);
        Assert.Equal((Finding.Warning, "hosts", 2), (missing.Severity, missing.QuestionId, missing.Item));
        Assert.Contains("mail01", missing.Message);

        // And the reverse: a host in the enclave that the answer doesn't list. One on the internet comes from Services.
        var extra = Only(With("hosts", new[] { "corp-lan: dc01, domain controller, Ubuntu, 1" }), ScenarioChecks.HostNotInEnclave);
        Assert.Null(extra.Item);
        Assert.Contains("it-server", extra.Message);
        Assert.DoesNotContain("www", extra.Message);
    }

    [Fact]
    public void No_enclave_skips_the_host_check()
    {
        var answers = Sound();
        answers["hosts"] = new[] { "corp-lan: mail01, mail, Ubuntu, 1" };

        Assert.Empty(Ledger.Progress(Type, new Scenario { Stage = 4 }, Decisions(answers)).Gate.Findings);
        Assert.Empty(Run(answers, enclave: new Enclave { Spec = "{}" }));   // nothing drafted yet
    }

    private static List<Decision> Decisions(Dictionary<string, object> answers) => answers.Select(a =>
    {
        var (question, stage) = Type.Find(a.Key)!.Value;
        Ledger.ValidateValue(question, JsonSerializer.SerializeToNode(a.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web)), out var stored);
        return new Decision { QuestionId = a.Key, Stage = stage, Value = stored!.ToJsonString(), Who = Who.Stated, DecidedBy = "dev", Via = Via.Person, Time = DateTime.UtcNow };
    }).ToList();

    // ---- What participants read ----

    [Fact]
    public void VOCAB_BANNED_TERM()
    {
        // In an inject: the timeline is exercise control's, but what an event sends is read by whoever it is sent to.
        var events = new[] { Event("Lights out", content: "Is this the Cyber 9/11 everyone feared?", channel: "email", objectiveIds: ["O1", "O2"]) };
        var inject = Only(With("keyEvents", events), ScenarioChecks.VocabBannedTerm);
        Assert.Equal((Finding.Stop, "keyEvents", 0), (inject.Severity, inject.QuestionId, inject.Item));
        Assert.True(inject.StopsExecute());

        // In an answer participants read.
        var answer = Only(With("description", "Some call it a cyber  9/11."), ScenarioChecks.VocabBannedTerm);
        Assert.Equal(("description", null), (answer.QuestionId, answer.Item));
    }

    [Fact]
    public void A_banned_term_is_a_whole_word_and_exercise_control_may_write_it()
    {
        var answers = Sound();
        answers["bannedTerms"] = new[] { "war", "hack" };
        answers["description"] = "A warning reaches the wharf.";
        answers["groundTruth"] = new[] { "It was a hack of the feeder controls" };   // exercise control's
        answers["keyEvents"] = new[] { Event("The hack is found", objectiveIds: ["O1", "O2"]) };   // a title on exercise control's timeline

        Assert.Empty(Run(answers));
    }

    [Fact]
    public void A_choice_participants_read_is_checked_like_any_other_answer()
    {
        ScenarioTypeQuestion Choice(string id, string? visibility) =>
            Q(id, $"/scenario/{id}", AnswerType.Choice, visibility: visibility) with { Options = ["A cyber 9/11", "A contractor cut the feeder cable"], Label = id == "cause" ? "Cause" : "Told to exercise control" };
        var type = Type with { Stages = [.. Type.Stages, new ScenarioTypeStage(5, "Framing", [Choice("cause", null), Choice("told", "excon")])] };
        var answers = Sound();
        answers["told"] = "A cyber 9/11";   // exercise control's: not checked

        answers["cause"] = "A cyber 9/11";
        var banned = Assert.Single(Run(answers, type));
        Assert.Equal((ScenarioChecks.VocabBannedTerm, Finding.Stop, "cause", null), (banned.Code, banned.Severity, banned.QuestionId, banned.Item));
        Assert.True(banned.StopsExecute());
        Assert.Contains("another option", banned.Hint);

        answers["cause"] = "A contractor cut the feeder cable";
        var leak = Assert.Single(Run(answers, type));
        Assert.Equal((ScenarioChecks.GroundTruthLeak, "cause"), (leak.Code, leak.QuestionId));
    }

    [Fact]
    public void GROUND_TRUTH_LEAK()
    {
        var finding = Only(With("description", "The port loses power. A contractor cut the\nfeeder cable, as it turns out."), ScenarioChecks.GroundTruthLeak);

        Assert.Equal((Finding.Warning, "description"), (finding.Severity, finding.QuestionId));
        Assert.Contains("GT1", finding.Message);
    }

    // ---- Placeholders ----

    [Fact]
    public void ANSWER_IS_PLACEHOLDER()
    {
        var finding = Only(With("rulesOfEngagement", "Not specified"), ScenarioChecks.AnswerIsPlaceholder);

        Assert.Equal((Finding.Warning, "rulesOfEngagement", null, 1), (finding.Severity, finding.QuestionId, finding.Item, finding.Stage));
        Assert.False(finding.StopsExecute());
        Assert.Contains("doesn't apply", finding.Hint);
    }

    // ---- Citations ----

    [Fact]
    public void CITATION_SOURCE_REMOVED()
    {
        var type = Type;
        var decisions = new List<Decision>
        {
            new()
            {
                QuestionId = "description", Stage = 2, Value = "\"The port loses power on a winter night.\"", Who = Who.Proposed, DecidedBy = "dev", Via = Via.Agent,
                Citations = Citations.Write([new Citation(4, "Incident report", 1, 3, 0), new Citation(5, "Old notes", 2, 2, 1200, Quote: "a winter night", Removed: true)])
            },
            new()
            {
                QuestionId = "participants", Stage = 0, Value = "\"Harbor operations staff\"", Who = Who.Proposed, DecidedBy = "dev", Via = Via.Agent,
                Citations = Citations.Write([new Citation(4, "Incident report", 1, 3, 0)])
            }
        };

        var finding = Only(ScenarioChecks.Run(type, new Scenario(), decisions), ScenarioChecks.CitationSourceRemoved);

        Assert.Equal((Finding.Warning, "description", 2), (finding.Severity, finding.QuestionId, finding.Stage));
        Assert.False(finding.StopsExecute());
        Assert.Contains("Old notes", finding.Message);
        Assert.DoesNotContain("Incident report", finding.Message);
        Assert.Contains("Recording the answer again", finding.Hint);
    }

    [Fact]
    public void A_question_that_does_not_apply_cites_nothing_to_check()
    {
        var decisions = new List<Decision>
        {
            new()
            {
                QuestionId = "description", Stage = 2, Value = Decision.NoValue, Who = Who.Proposed, DecidedBy = "dev", Via = Via.Agent, Reason = "The source says there is none.",
                Citations = Citations.Write([new Citation(5, "Old notes", 2, 2, 1200, Removed: true)])
            }
        };

        Assert.Empty(ScenarioChecks.Run(Type, new Scenario(), decisions));
    }

    [Fact]
    public void Network_placeholder_hint_names_the_small_office()
    {
        var answers = Sound();
        answers["segments"] = new[] { "None (no network segments)" };
        answers["hosts"] = new[] { "TBD" };

        var findings = Run(answers);

        Assert.Equal(["segments", "hosts"], findings.Select(f => f.QuestionId));
        Assert.All(findings, f => Assert.Equal((ScenarioChecks.AnswerIsPlaceholder, 0), (f.Code, f.Item)));
        Assert.All(findings, f => Assert.Contains("small office", f.Hint));
    }

    /// <summary>Lines that say nothing. The drafter's own test reads the same list (ValidTopologyTests), so the check and the drafter can't drift apart.</summary>
    public static TheoryData<string> Placeholders =>
    [
        "None", "None: no network segments", "None - network segments", "None network segments", "none (this is a tabletop)", "None (no network segments)",
        "N/A", "n/a (tabletop)", "No network segments", "No network segments needed", "No network segments are needed for this scenario", "Not applicable.",
        "Not required", "Not specified", "- None", "TBD", "TBD by the range team", "To be determined", "Nothing yet", "None needed for this exercise"
    ];

    /// <summary>Real answers that only open with such a word.</summary>
    public static TheoryData<string> NotPlaceholders =>
    [
        "None of the hosts are patched", "No hosts are patched", "Nothing leaves the range without sign-off", "No-fly zone ops: the air cell",
        "No live malware", "Not specified by the sponsor, so the team chooses", "Nominal network: corp-lan", "NATO: friendly", "Nagios: monitoring",
        // A placeholder word, and then what there is: the rest is the answer.
        "None, except DC01", "None but DC01", "None except the domain controller", "N/A for the lab, see the range guide", "None: DC01 only",
        "None - apart from the jump host", "Nothing; the range is quiet", "None (tabletop), except the mail server", "No hosts, except DC01"
    ];

    [Theory]
    [MemberData(nameof(Placeholders))]
    public void Check_and_drafter_agree(string line)
    {
        Assert.True(EnclaveDrafter.SaysNone(line));
        Only(With("rulesOfEngagement", line), ScenarioChecks.AnswerIsPlaceholder);
        Assert.Equal(0, Only(With("segments", new[] { line }), ScenarioChecks.AnswerIsPlaceholder).Item);
    }

    [Theory]
    [MemberData(nameof(NotPlaceholders))]
    public void A_sentence_that_only_opens_with_a_placeholder_word_is_an_answer(string line)
    {
        Assert.False(EnclaveDrafter.SaysNone(line));
        Assert.DoesNotContain(With("rulesOfEngagement", line), f => f.Code == ScenarioChecks.AnswerIsPlaceholder);
    }

    [Fact]
    public void A_questions_own_recommended_answer_is_an_answer()
    {
        var framework = Q("framework", "/engagement/framework") with { Recommended = "None" };
        var type = Type with { Stages = [.. Type.Stages, new ScenarioTypeStage(5, "Extras", [framework, Q("other", "/engagement/other")])] };
        var answers = Sound();

        // As recommended, however it is typed; the same word for a question that doesn't recommend it is a placeholder.
        answers["framework"] = " none. ";
        answers["other"] = "None";
        Assert.Equal("other", Only(Run(answers, type), ScenarioChecks.AnswerIsPlaceholder).QuestionId);
        Assert.Null(ScenarioChecks.PlaceholderIn(framework, JsonValue.Create("None")));
        Assert.Equal("N/A", ScenarioChecks.PlaceholderIn(framework, JsonValue.Create("N/A")));
    }

    [Fact]
    public void No_shipped_scenario_types_recommended_answer_is_a_placeholder()
    {
        var shaped = new List<string>();
        foreach (var type in ShippedTypes())
        foreach (var question in type.AllQuestions.Where(q => q.Recommended is not null && q.Answer != AnswerType.Events))
        {
            object given = question.Answer == AnswerType.List ? new[] { question.Recommended! } : question.Recommended!;
            if (EnclaveDrafter.SaysNone(question.Recommended!.Trim()))
                shaped.Add($"{type.Id}/{question.Id}");
            var value = JsonSerializer.SerializeToNode(given);

            // The agent is told to offer it, so it is not refused when it records it, and nobody is warned of it.
            Assert.True(ScenarioChecks.PlaceholderIn(question, value) is null, $"{type.Id}/{question.Id}: “{question.Recommended}” is refused as a placeholder.");
            Assert.DoesNotContain(Run(new Dictionary<string, object> { [question.Id] = given }, type), f => f.Code == ScenarioChecks.AnswerIsPlaceholder);
        }
        // The walk means something: a shipped scenario type does recommend an answer of a placeholder's shape.
        Assert.Contains("crucible-tabletop/framework", shaped);
    }

    [Fact]
    public void The_drafter_keeps_a_host_whose_line_only_opens_with_a_placeholder_word()
    {
        var doc = JsonNode.Parse("""{"name":"Continent","network":{"segments":["corp-lan: offices"],"hosts":["corp-lan: none-such, None of the hosts are patched, Ubuntu, 1", "No hosts are patched"]}}""")!.AsObject();

        var spec = EnclaveDrafter.Draft(doc, new JsonObject { ["slug"] = "continent", ["prefix"] = "continen" }, [], [], new EnclaveDraftOptions());

        Assert.Equal(2, spec["hosts"]!.AsArray().Count);   // both lines are hosts: neither is read as "no hosts"
    }

    // ---- Doesn't apply ----

    [Fact]
    public void A_question_that_does_not_apply_has_nothing_to_check()
    {
        var answers = Sound();
        answers["rulesOfEngagement"] = "n/a";
        answers["attackTechniques"] = new[] { "T9999 Made Up" };
        answers["hosts"] = new[] { "TBD" };

        Assert.Empty(Run(answers, notApplicable: ["rulesOfEngagement", "attackTechniques", "hosts"]));
    }

    // ---- Where the checks look, and how a scenario type takes them ----

    [Fact]
    public void Checks_find_answers_by_path()
    {
        // The same answers under other question ids.
        var renamed = Type with
        {
            Stages = Type.Stages.Select(s => s with { Questions = s.Questions.Select(q => q with { Id = $"q{q.Id}" }).ToList() }).ToList()
        };
        var answers = Sound().ToDictionary(a => $"q{a.Key}", a => a.Value);
        answers["qattackTechniques"] = new[] { "T9999 Made Up" };

        Assert.Equal("qattackTechniques", Only(Run(answers, renamed), ScenarioChecks.AttackUnknownTechnique).QuestionId);
    }

    [Fact]
    public void Missing_path_skips_the_check()
    {
        // No objectives, time slot, vocabulary, ground truth or network in this scenario type: only the checks its answers allow.
        var small = new Domain.ScenarioType("small", "1", "Small",
        [
            new ScenarioTypeStage(0, "Only", [Q("techniques", "/scenario/somewhereElse", AnswerType.List), Q("keyEvents", "/scenario/keyEvents", AnswerType.Events, "E")])
        ], []);
        var answers = new Dictionary<string, object>
        {
            ["techniques"] = new[] { "T9999 Made Up" },
            ["keyEvents"] = new[] { Event("Lights out", "23:00", "Nobody", objectiveIds: ["O9"]) }
        };

        Assert.Empty(Run(answers, small));
    }

    [Fact]
    public void Scenario_type_can_lower_a_stop_or_turn_a_check_off()
    {
        var lenient = Type with { Checks = new() { [ScenarioChecks.VocabBannedTerm] = "warning", [ScenarioChecks.RefUnknownParty] = "off", [ScenarioChecks.EventNoTime] = "stop" } };
        var answers = Sound();
        answers["description"] = "The cyber 9/11 comes to the port.";
        answers["keyEvents"] = new[] { Event("Lights out", offset: null, objectiveIds: ["O1", "O2"]) };

        var findings = Run(answers, lenient);

        Assert.Equal([(ScenarioChecks.EventNoTime, Finding.Stop), (ScenarioChecks.VocabBannedTerm, Finding.Warning)], findings.Select(f => (f.Code, f.Severity)).Order());
        Assert.Equal([ScenarioChecks.EventNoTime], findings.Where(f => f.StopsExecute()).Select(f => f.Code));
    }

    [Fact]
    public void A_made_up_or_revoked_technique_stops_Execute_whatever_the_scenario_type_says()
    {
        // Even a scenario type built in code with the check turned off can't let one through.
        var lenient = Type with { Checks = new() { [ScenarioChecks.AttackUnknownTechnique] = "off", [ScenarioChecks.AttackRevokedTechnique] = "warning" } };
        var answers = Sound();
        answers["attackTechniques"] = new[] { "T9999 Made Up" };

        Assert.Equal([ScenarioChecks.AttackUnknownTechnique], Run(answers, lenient).Where(f => f.StopsExecute()).Select(f => f.Code));

        // And a scenario type file that tries is refused when it is read.
        string File(string checks) => $$"""
            {"id":"t","version":"1","name":"T","checks":{{checks}},"stages":[{"number":0,"title":"S","questions":[{"id":"a","text":"A?","why":"","answer":"text","path":"/a"}]}],"drafts":[]}
            """;
        foreach (var checks in new[] { """{"ATTACK_UNKNOWN_TECHNIQUE":"off"}""", """{"ATTACK_REVOKED_TECHNIQUE":"warning"}""" })
            Assert.Contains("always stops an execution", Assert.Throws<InvalidOperationException>(() => ScenarioTypeCatalog.Read(File(checks), "t.json")).Message);
        Assert.Equal("stop", ScenarioTypeCatalog.Read(File("""{"ATTACK_UNKNOWN_TECHNIQUE":"stop"}"""), "t.json").Checks![ScenarioChecks.AttackUnknownTechnique]);
    }

    [Fact]
    public void Unknown_check_code_fails_at_load()
    {
        string File(string checks) => $$"""
            {"id":"t","version":"1","name":"T","checks":{{checks}},"stages":[{"number":0,"title":"S","questions":[{"id":"a","text":"A?","why":"","answer":"text","path":"/a"}]}],"drafts":[]}
            """;

        Assert.Equal("warning", ScenarioTypeCatalog.Read(File("""{"VOCAB_BANNED_TERM":"warning"}"""), "t.json").Checks![ScenarioChecks.VocabBannedTerm]);
        Assert.Contains("There is no check 'VOCAB_BANNED'", Assert.Throws<InvalidOperationException>(() => ScenarioTypeCatalog.Read(File("""{"VOCAB_BANNED":"warning"}"""), "t.json")).Message);
        Assert.Contains("'error'", Assert.Throws<InvalidOperationException>(() => ScenarioTypeCatalog.Read(File("""{"VOCAB_BANNED_TERM":"error"}"""), "t.json")).Message);
        // The gate's own findings aren't checks: a scenario type can't turn an open question off.
        Assert.Contains("QUESTION_OPEN", Assert.Throws<InvalidOperationException>(() => ScenarioTypeCatalog.Read(File("""{"QUESTION_OPEN":"off"}"""), "t.json")).Message);
        // A scenario type without the block is written without it.
        Assert.DoesNotContain("checks", JsonSerializer.Serialize(Type, ScenarioTypeCatalog.Json));
    }

    // ---- The gate ----

    [Fact]
    public void A_stop_from_a_check_stops_Execute_and_never_holds_a_stage_closed()
    {
        var answers = Sound();
        answers["attackTechniques"] = new[] { "T9999 Made Up" };
        answers.Remove("bannedTerms");

        var gate = Ledger.Progress(Type, new Scenario { Stage = 4 }, Decisions(answers), Built).Gate;

        // The open question holds the stage; the check's stop is there to be seen, and is all that stops Execute.
        Assert.False(gate.Passes);
        Assert.Equal([(Finding.QuestionOpen, true, false), (ScenarioChecks.AttackUnknownTechnique, false, true)], gate.Findings.Select(f => (f.Code, f.HoldsStage(), f.StopsExecute())));
        answers["bannedTerms"] = new[] { "cyber 9/11" };
        Assert.True(Ledger.Progress(Type, new Scenario { Stage = 4 }, Decisions(answers), Built).Gate.Passes);
    }

    [Fact]
    public void Status_and_the_stops_counted_are_what_Execute_reads_the_enclave_too()
    {
        // The scenario type makes a host missing from the Hosts answer a stop; every question is answered.
        var strict = Type with { Checks = new() { [ScenarioChecks.HostNotInEnclave] = "stop" } };
        var answers = Sound();
        answers["hosts"] = new[] { "corp-lan: dc01, domain controller, Ubuntu, 1" };
        var scenario = new Scenario { Stage = strict.LastStage, Name = "Harbor Blackout", Slug = "harbor-blackout" };
        var decisions = Decisions(answers);
        Assert.Equal([ScenarioChecks.HostNotInEnclave], ExecuteGate.Stops(ExecuteGate.Findings(strict, scenario, decisions, Built)).Select(f => f.Code));

        var document = ScenarioDocument.Build(strict, scenario, decisions, Built);

        Assert.Equal("building", (string)document["status"]!);
        Assert.Equal("building", ScenarioDocument.Status(strict, scenario, decisions, Built));
        Assert.StartsWith("> Draft: 1 finding open.", ScenarioMarkdown.Build(strict, scenario, decisions, Built));
        Assert.Equal(1, Endpoints.Rendering.Input(new Endpoints.ScenarioState(scenario, strict, decisions) { Enclave = Built }, Audience.Participants, "Starter", 1).OpenFindings);
        // Without the stop, or with no enclave to compare, it is ready.
        Assert.Equal("ready", ScenarioDocument.Status(Type, scenario, decisions, Built));
        Assert.Equal("ready", ScenarioDocument.Status(strict, scenario, decisions, null));
    }

    [Fact]
    public void Checks_read_every_answer_so_far_not_only_the_open_stage()
    {
        var answers = Sound().Where(a => Type.Find(a.Key)!.Value.Stage <= 2).ToDictionary(a => a.Key, a => a.Value);
        answers["rulesOfEngagement"] = "TBD";

        var finding = Assert.Single(Ledger.Progress(Type, new Scenario { Stage = 2 }, Decisions(answers)).Gate.Findings);

        Assert.Equal((ScenarioChecks.AnswerIsPlaceholder, 1), (finding.Code, finding.Stage));
    }
}
