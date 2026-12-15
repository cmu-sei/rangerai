// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MissionControl.Api.Domain;

namespace MissionControl.Api.Tests;

/// <summary>
/// One source says who reads an answer: its question's visibility in the scenario type. What Mission Control gives a
/// Participant (<see cref="AudienceFilter"/>) and what the scenario's Chronicle record marks for participants
/// (<see cref="ChronicleRecordBuilder"/>) are both made from it, so they agree for every scenario type that ships.
/// </summary>
public class RecordVisibilityTests
{
    public static TheoryData<string> Shipped => new(ScenarioTypeCatalog.ReadDirectory(ApiFactory.ScenarioTypesDirectory).Select(t => t.Id));

    private static Domain.ScenarioType Type(string id) => ScenarioTypeCatalog.ReadDirectory(ApiFactory.ScenarioTypesDirectory).Single(t => t.Id == id);

    /// <summary>The text every answer to <paramref name="q"/> below holds, and no other question's does.</summary>
    private static string Marker(ScenarioTypeQuestion q) => $"said of {q.Id}.";

    /// <summary>
    /// Every question answered with its marker; a choice, which takes only its options, is left out. No organization is
    /// given a stance: the record keeps an adversary organization from participants by what the answer says, not by its
    /// question, while the documents for participants list every organization. That difference is open, and not held here.
    /// </summary>
    private static List<Decision> Answered(Domain.ScenarioType type) =>
        type.Stages.SelectMany(s => s.Questions.Where(q => q.Answer != AnswerType.Choice).Select(q =>
        {
            JsonNode value = q.Answer == AnswerType.Text ? JsonValue.Create($"Something {Marker(q)}") : new JsonArray($"Something {Marker(q)}");
            Assert.Null(Ledger.ValidateValue(q, value, out var stored));
            return new Decision { QuestionId = q.Id, Stage = s.Number, Value = stored!.ToJsonString(), Who = Who.Stated, DecidedBy = "dev", Via = Via.Person, Time = DateTime.UtcNow };
        })).ToList();

    private static bool Holds(string text, ScenarioTypeQuestion q) => Regex.IsMatch(text, Regex.Escape(Marker(q)));

    [Theory]
    [MemberData(nameof(Shipped))]
    public void What_a_participant_reads_in_Mission_Control_is_what_the_record_marks_for_participants(string id)
    {
        var type = Type(id);
        var scenario = new Scenario { Name = "Harbor Blackout", Slug = "harbor-blackout", Stage = type.LastStage, ScenarioTypeId = type.Id, ScenarioTypeVersion = type.Version };
        var doc = ScenarioDocument.Build(type, scenario, Answered(type));

        var given = AudienceFilter.Pulled(doc, type, Audience.Participants).ToJsonString();
        var record = ChronicleRecordBuilder.Build(doc, scenario.Slug, "dev", DateTime.UtcNow, DateTime.UtcNow, type);
        var items = ChronicleRecordBuilder.ItemsOf(record).Select(x => x.Item).ToList();
        // What every reader of the record gets: its participant items, and what it says of itself.
        var open = string.Join("\n", items.Where(i => (string?)i["visibility"] is null or "participant").Select(i => i.ToJsonString())) + (string?)record["description"];
        var kept = string.Join("\n", items.Where(i => (string?)i["visibility"] is not (null or "participant")).Select(i => i.ToJsonString()));

        foreach (var q in type.AllQuestions.Where(q => q.Answer != AnswerType.Choice))
        {
            var participants = AudienceFilter.Sees(Audience.Participants, q.Visibility);
            Assert.True(Holds(given, q) == participants, $"{id}: Mission Control {(participants ? "withholds" : "gives a Participant")} '{q.Id}'.");
            // The record holds only some answers. One it holds is for participants there exactly when it is here.
            if (participants)
                Assert.False(Holds(kept, q), $"{id}: '{q.Id}' is for participants, and the record keeps it from them.");
            else
                Assert.False(Holds(open, q), $"{id}: '{q.Id}' is not for participants, and the record gives it to them.");
        }
    }

    [Theory]
    [MemberData(nameof(Shipped))]
    public void Nothing_the_record_calls_ground_truth_is_for_participants(string id)
    {
        // Chronicle's schema: ground truth is a fact at excon. An app following the record may keep that topic to
        // exercise control, so an adversary answer that participants read goes under a topic of its own.
        var type = Type(id);
        var scenario = new Scenario { Name = "Harbor Blackout", Slug = "harbor-blackout", Stage = type.LastStage, ScenarioTypeId = type.Id, ScenarioTypeVersion = type.Version };
        var doc = ScenarioDocument.Build(type, scenario, Answered(type));
        var items = ChronicleRecordBuilder.ItemsOf(ChronicleRecordBuilder.Build(doc, scenario.Slug, "dev", DateTime.UtcNow, DateTime.UtcNow, type)).Select(x => x.Item).ToList();

        Assert.Empty(items.Where(i => (string?)i["topic"] == "groundTruth" && (string?)i["visibility"] is null or "participant").Select(i => (string?)i["id"]));

        if (type.AllQuestions.FirstOrDefault(q => q.Path == "/scenario/adversary") is not { } adversary)
            return;
        var participants = AudienceFilter.Sees(Audience.Participants, adversary.Visibility);
        var fact = Assert.Single(items, i => Holds(i.ToJsonString(), adversary));
        Assert.Equal(participants ? "adversary" : "groundTruth", (string?)fact["topic"]);
        Assert.Equal(participants ? "adversary" : "ground-truth", (string?)fact["id"]);
        // The item it was under before is no longer built, so the next publish retracts it.
        Assert.Equal(!participants, items.Any(i => (string?)i["id"] == "ground-truth"));
    }

    [Theory]
    [MemberData(nameof(Shipped))]
    public void A_question_that_says_it_is_not_for_participants_is_not_given_to_them(string id)
    {
        // "(exercise control only)", "(controllers only)": what the question tells its author is what its visibility says.
        var marked = Type(id).AllQuestions.Where(q => Regex.IsMatch(q.Text, @"\((?:exercise control|controllers?|excon|designers?)[^)]*only\)", RegexOptions.IgnoreCase));

        Assert.Empty(marked.Where(q => AudienceFilter.Sees(Audience.Participants, q.Visibility)).Select(q => q.Id));
    }

    [Fact]
    public void The_record_says_of_itself_only_what_participants_read()
    {
        // No description yet, and an intent that is exercise control's: the record has no description to give everyone.
        var type = Type(TestApi.TabletopType);
        var intent = type.Find("intent")!.Value;
        Assert.Equal("excon", intent.Question.Visibility);
        var scenario = new Scenario { Name = "Harbor Blackout", Slug = "harbor-blackout", ScenarioTypeId = type.Id, ScenarioTypeVersion = type.Version };
        var decisions = new List<Decision>
        {
            new() { QuestionId = "intent", Stage = intent.Stage, Value = "\"Catch the insider\"", Who = Who.Stated, DecidedBy = "dev", Via = Via.Person, Time = DateTime.UtcNow }
        };
        var doc = ScenarioDocument.Build(type, scenario, decisions);

        Assert.Null(ChronicleRecordBuilder.Build(doc, scenario.Slug, "dev", DateTime.UtcNow, DateTime.UtcNow, type)["description"]);
        // Without the scenario type there is nothing to say who reads it: as it always was.
        Assert.Equal("Catch the insider", (string?)ChronicleRecordBuilder.Build(doc, scenario.Slug, "dev", DateTime.UtcNow, DateTime.UtcNow)["description"]);
    }
}
