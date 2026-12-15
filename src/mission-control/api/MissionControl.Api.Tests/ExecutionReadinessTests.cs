// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;
using static MissionControl.Api.Tests.TestApi;

namespace MissionControl.Api.Tests;

/// <summary>
/// Readiness: what an execution's record says of each event before the clock starts, gathered as findings, and Start
/// held while one of them stops. One execution that fails and one that passes for each code.
/// </summary>
public partial class ExecutionTests
{
    private const string X1 = "harbor-blackout-x1";

    /// <summary>Publishes an assignment as an app would. No reference when <paramref name="reference"/> is null.</summary>
    private static void Assign(FakeChronicle chronicle, string record, string of, string state, string? how = "Send email workflow", string? reference = "send-email",
        string by = "ghosts", string visibility = "excon")
    {
        var item = new JsonObject { ["kind"] = "assignment", ["id"] = $"as-{by}-{of}", ["of"] = of, ["by"] = by, ["state"] = state, ["visibility"] = visibility };
        if (how is not null)
            item["how"] = how;
        if (reference is not null)
            item["reference"] = reference;
        chronicle.Publish(record, "asBuilt", item, by, chronicle.Has(record, $"as-{by}-{of}") ? "earlier" : null);
    }

    private static async Task<List<JsonObject>> Readiness(HttpClient client, int scenario, int execution) =>
        (await TimelineOf(client, scenario, execution))["readiness"]!.AsArray().OfType<JsonObject>().ToList();

    /// <summary>The readiness findings about one event, as (code, severity).</summary>
    private static async Task<List<(string Code, string Severity)>> ReadinessOf(HttpClient client, int scenario, int execution, string plannedEventId) =>
        (await Readiness(client, scenario, execution)).Where(f => (string?)f["plannedEventId"] == plannedEventId)
            .Select(f => ((string)f["code"]!, (string)f["severity"]!)).ToList();

    /// <summary>An execution of the three-event scenario, not started.</summary>
    private static async Task<(HttpClient Client, int Scenario, int Execution)> Made(ApiFactory factory, Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> app)
    {
        var (client, id) = await WithEvents(factory, app);
        return (client, id, (int)(await Execute(client, id, HttpStatusCode.Created))["id"]!);
    }

    private static Task<HttpResponseMessage> Start(HttpClient client, int scenario, int execution, string? anyway = null) =>
        client.PostAsJsonAsync($"/api/scenarios/{scenario}/executions/{execution}/start", anyway is null ? new JsonObject() : new JsonObject { ["anyway"] = anyway });

    [Fact]
    public async Task ASSIGNMENT_PROPOSED()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id, execution) = await Made(factory, app);

        // Fails: an app proposed, and nobody confirmed.
        Assign(chronicle, X1, "pe-e1", "proposed");
        var finding = (await Readiness(client, id, execution)).Single(f => (string?)f["plannedEventId"] == "pe-e1");
        Assert.Equal(("ASSIGNMENT_PROPOSED", "stop", "Phishing email"), ((string)finding["code"]!, (string)finding["severity"]!, (string)finding["eventTitle"]!));
        Assert.Contains("Send email workflow", (string)finding["message"]!);
        Assert.Contains("Confirm", (string)finding["hint"]!);

        // Passes: a person confirms it.
        (await client.PostAsync($"/api/scenarios/{id}/executions/{execution}/assignments/as-ghosts-pe-e1/confirm", null)).EnsureSuccessStatusCode();
        Assert.Empty(await ReadinessOf(client, id, execution, "pe-e1"));
    }

    [Fact]
    public async Task A_confirmed_assignment_beside_a_proposed_one_makes_the_event_ready()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id, execution) = await Made(factory, app);

        Assign(chronicle, X1, "pe-e1", "proposed");
        Assign(chronicle, X1, "pe-e1", "confirmed", "Post to the mail server", "post-mail", by: "steamfitter");

        Assert.Empty(await ReadinessOf(client, id, execution, "pe-e1"));

        // With nothing confirmed, the event is reported once, by the open state nearest to ready.
        Assign(chronicle, X1, "pe-e3", "proposed");
        Assign(chronicle, X1, "pe-e3", "needsApproval", "Draft workflow", "draft-1", by: "steamfitter");
        Assert.Equal([("ASSIGNMENT_PROPOSED", "stop")], await ReadinessOf(client, id, execution, "pe-e3"));
    }

    [Fact]
    public async Task ASSIGNMENT_NEEDS_APPROVAL()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id, execution) = await Made(factory, app);

        // Fails: the app drafted something (it has a reference) that a person approves in that app.
        Assign(chronicle, X1, "pe-e3", "needsApproval", "Draft workflow \"Drop a ransom note\"", "draft-1");
        var finding = (await Readiness(client, id, execution)).Single(f => (string?)f["plannedEventId"] == "pe-e3");
        Assert.Equal(("ASSIGNMENT_NEEDS_APPROVAL", "stop"), ((string)finding["code"]!, (string)finding["severity"]!));
        Assert.Contains("GHOSTS", (string)finding["hint"]!);   // the hint names the app, as Apps in the settings calls it

        // Passes: approved there, the app confirms it.
        Assign(chronicle, X1, "pe-e3", "confirmed", "Drop a ransom note", "drop-note");
        Assert.Empty(await ReadinessOf(client, id, execution, "pe-e3"));
    }

    [Fact]
    public async Task ASSIGNMENT_NOT_SCHEDULED()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id, execution) = await Made(factory, app);
        const string how = "Refused: this event's time is before the start of the execution or can't be read, so the app will not carry it out. Give it a time at or after the start.";

        // Fails: needs approval with no reference is the app saying it will not carry the event out as things stand.
        Assign(chronicle, X1, "pe-e2", "needsApproval", how, reference: null, by: "steamfitter");
        var finding = (await Readiness(client, id, execution)).Single(f => (string?)f["plannedEventId"] == "pe-e2");
        Assert.Equal(("ASSIGNMENT_NOT_SCHEDULED", "stop"), ((string)finding["code"]!, (string)finding["severity"]!));
        Assert.Contains(how, (string)finding["message"]!);   // the app's own sentence, whichever app it is
        Assert.Contains("steamfitter", (string)finding["message"]!);
        // It can't be confirmed here either, and the refusal says why in the app's words, not that something was drafted.
        var confirm = await Body(await client.PostAsync($"/api/scenarios/{id}/executions/{execution}/assignments/as-steamfitter-pe-e2/confirm", null));
        Assert.Equal("NEEDS_APPROVAL", (string)confirm["code"]!);
        Assert.Contains(how, (string)confirm["message"]!);
        Assert.DoesNotContain("drafted", (string)confirm["message"]!);

        // Passes: given to exercise control, a person carries it out.
        (await client.PostAsJsonAsync($"/api/scenarios/{id}/executions/{execution}/events/pe-e2/excon", new { })).EnsureSuccessStatusCode();
        Assert.Empty(await ReadinessOf(client, id, execution, "pe-e2"));
    }

    [Fact]
    public async Task EVENT_UNCARRIED()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id, execution) = await Made(factory, app);

        // Fails, as a warning: nobody has taken the event. A tabletop, where people do everything by hand, starts all the same.
        Assert.Equal([("EVENT_UNCARRIED", "warning")], await ReadinessOf(client, id, execution, "pe-e1"));

        // Passes: an app carries it out.
        Assign(chronicle, X1, "pe-e1", "confirmed");
        Assert.Empty(await ReadinessOf(client, id, execution, "pe-e1"));
    }

    [Fact]
    public async Task Event_given_to_exercise_control_is_ready()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id, execution) = await Made(factory, app);
        Assign(chronicle, X1, "pe-e1", "proposed");

        foreach (var e in new[] { "pe-e1", "pe-e2", "pe-e3" })
            (await client.PostAsJsonAsync($"/api/scenarios/{id}/executions/{execution}/events/{e}/excon", new { })).EnsureSuccessStatusCode();

        Assert.Empty(await Readiness(client, id, execution));   // the one an app only proposed for, too
    }

    [Fact]
    public async Task EVENT_NO_TIME()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id, execution) = await Made(factory, app);
        var events = $"/api/scenarios/{id}/executions/{execution}/events";

        // Fails, as a warning: no time, and nobody has said how it comes about.
        (await client.PostAsJsonAsync(events, new { title = "The CISO calls" })).EnsureSuccessStatusCode();
        Assert.Equal([("EVENT_UNCARRIED", "warning"), ("EVENT_NO_TIME", "warning")], await ReadinessOf(client, id, execution, "pe-the-ciso-calls"));
        // An assignment that says nothing of how doesn't explain it either.
        Assign(chronicle, X1, "pe-the-ciso-calls", "proposed", how: null, reference: null);
        Assert.Contains(("EVENT_NO_TIME", "warning"), await ReadinessOf(client, id, execution, "pe-the-ciso-calls"));

        // Passes: exercise control has it and decides when; and an event with a time never fails it.
        (await client.PostAsJsonAsync($"{events}/pe-the-ciso-calls/excon", new { how = "When the help desk escalates." })).EnsureSuccessStatusCode();
        Assert.Empty(await ReadinessOf(client, id, execution, "pe-the-ciso-calls"));
        Assert.DoesNotContain(await Readiness(client, id, execution), f => (string)f["code"]! == "EVENT_NO_TIME");
    }

    [Fact]
    public async Task An_event_added_or_retimed_after_an_app_last_published_is_not_reported_as_waiting_on_that_app()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app);
        // An app follows the scenario's record: it took the first event before the execution was made.
        Assign(chronicle, "harbor-blackout", "pe-e1", "confirmed");
        var execution = (int)(await Execute(client, id, HttpStatusCode.Created))["id"]!;

        // An event that is no app's to carry out: the app rightly publishes nothing more, and nothing says it "may not have decided".
        (await client.PostAsJsonAsync($"/api/scenarios/{id}/executions/{execution}/events", new { title = "A phone call", offset = "00:35" })).EnsureSuccessStatusCode();

        Assert.Equal([("EVENT_UNCARRIED", "warning")], await ReadinessOf(client, id, execution, "pe-a-phone-call"));
        Assert.Empty(await ReadinessOf(client, id, execution, "pe-e1"));
        Assert.DoesNotContain("DECISIONS_PENDING", (await TimelineOf(client, id, execution)).ToJsonString());
    }

    [Fact]
    public async Task Readiness_lists_stops_first_and_goes_away_once_the_clock_has_started()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id, execution) = await Made(factory, app);
        Assign(chronicle, X1, "pe-e2", "proposed");   // the last event on the timeline

        Assert.Equal([("ASSIGNMENT_PROPOSED", "pe-e2"), ("EVENT_UNCARRIED", "pe-e1"), ("EVENT_UNCARRIED", "pe-e3")],
            (await Readiness(client, id, execution)).Select(f => ((string)f["code"]!, (string)f["plannedEventId"]!)));

        (await Start(client, id, execution, "A dry run.")).EnsureSuccessStatusCode();
        Assert.Empty(await Readiness(client, id, execution));   // it is about starting
    }

    [Fact]
    public async Task Start_is_refused_with_NOT_READY_while_a_stop_is_open()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id, execution) = await Made(factory, app);
        Assign(chronicle, X1, "pe-e1", "proposed");

        var refused = await Start(client, id, execution);

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var body = await Body(refused);
        Assert.Equal("NOT_READY", (string)body["code"]!);
        Assert.Contains("Phishing email", (string)body["message"]!);
        // The findings are the stops; the warnings about the other two events aren't why it was refused.
        Assert.Equal([("ASSIGNMENT_PROPOSED", "pe-e1")], body["findings"]!.AsArray().Select(f => ((string)f!["code"]!, (string)f["plannedEventId"]!)));
        Assert.Equal("notStarted", (string)(await TimelineOf(client, id, execution))["clock"]!["state"]!);
        Assert.False(chronicle.Has(X1, "ms-start"));
    }

    [Fact]
    public async Task A_warning_does_not_refuse_start()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id, execution) = await Made(factory, app);
        (await client.PostAsJsonAsync($"/api/scenarios/{id}/executions/{execution}/events", new { title = "The CISO calls" })).EnsureSuccessStatusCode();
        Assert.All(await Readiness(client, id, execution), f => Assert.Equal("warning", (string)f["severity"]!));
        Assert.NotEmpty(await Readiness(client, id, execution));

        var started = await Start(client, id, execution);

        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        Assert.Null(chronicle.Item(X1, "ms-start")["note"]);
    }

    [Fact]
    public async Task Start_anyway_keeps_the_reason_for_exercise_control_and_tells_participants_only_that_it_started()
    {
        using var factory = new ApiFactory { Local = true };
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (owner, id, execution) = await Made(factory, app);
        foreach (var (user, role) in new[] { ("pat", "Participant"), ("dee", "Deployer") })
            (await owner.PutAsJsonAsync($"/api/scenarios/{id}/members/{user}", new { role })).EnsureSuccessStatusCode();
        var (pat, dee) = (ApiFactory.SignedIn(app, "pat"), ApiFactory.SignedIn(app, "dee"));
        Assign(chronicle, X1, "pe-e1", "proposed");
        Assign(chronicle, X1, "pe-e3", "needsApproval", "Not scheduled: this event can't be read.", reference: null);
        // And one only the designers see, which the count includes.
        chronicle.Publish(X1, "intent", JsonNode.Parse("""
            {"kind":"plannedEvent","id":"pe-twist","title":"The twist","offset":"00:50:00","visibility":"designer"}
            """)!.AsObject(), "mission-control");
        Assign(chronicle, X1, "pe-twist", "proposed", "Secret workflow", visibility: "designer");

        var started = await Start(dee, id, execution, "  The NPC email is optional today.  ");

        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        Assert.Equal("running", (string)(await Body(started))["clock"]!["state"]!);
        // The milestone everyone reads says only that the execution started.
        var milestone = chronicle.Item(X1, "ms-start");
        Assert.Equal(("participant", null), ((string)milestone["visibility"]!, (string?)milestone["note"]));
        // The reason and the count are an observation about it, for exercise control.
        var kept = chronicle.Item(X1, "ob-start-anyway");
        Assert.Equal(("observation", "excon", "dee", "ms-start"), ((string)kept["kind"]!, (string)kept["visibility"]!, (string)kept["by"]!, (string)kept["about"]![0]!));
        Assert.Equal("Started anyway: 3 events were not ready. Reason: The NPC email is optional today.", (string)kept["text"]!);

        // A Participant's feed: the start, and nothing of the reason or the count.
        var theirs = await TimelineOf(pat, id, execution);
        Assert.Equal(["Started"], theirs["feed"]!.AsArray().Select(f => (string)f!["text"]!));
        Assert.DoesNotContain("optional", theirs.ToJsonString());
        Assert.DoesNotContain("not ready", theirs.ToJsonString());
        // Exercise control's feed has both.
        var excon = (await TimelineOf(dee, id, execution))["feed"]!.AsArray().Select(f => (string)f!["text"]!).ToList();
        Assert.Contains("Started", excon);
        Assert.Contains((string)kept["text"]!, excon);

        // Chronicle's own rule for its participant view, on the items as they were published.
        static global::Chronicle.Item Read(JsonObject item) => global::Chronicle.ChronicleJson.Deserialize<global::Chronicle.Item>(item.ToJsonString());
        Assert.True(global::Chronicle.AudienceView.Sees(Read(milestone), global::Chronicle.Audience.Participant));
        Assert.False(global::Chronicle.AudienceView.Sees(Read(kept), global::Chronicle.Audience.Participant));
        Assert.True(global::Chronicle.AudienceView.Sees(Read(kept), global::Chronicle.Audience.Excon));

        // Pause, resume and end never ask: readiness is about starting.
        foreach (var move in new[] { "pause", "resume", "end" })
            (await Clock(owner, id, execution, move)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task A_start_whose_reason_Chronicle_didnt_take_is_asked_again_and_keeps_it_once()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id, execution) = await Made(factory, app);
        Assign(chronicle, X1, "pe-e1", "proposed");
        // Chronicle takes the milestone and refuses what comes after it.
        chronicle.Before = r => r.Method == HttpMethod.Post && chronicle.Has(X1, "ms-start") ? FakeChronicle.Json("""{"title":"no"}""", HttpStatusCode.ServiceUnavailable) : null;

        var failed = await Start(client, id, execution, "A dry run.");
        chronicle.Before = null;
        Assert.Equal("CHRONICLE_FAILED", await Code(failed));
        Assert.Equal("notStarted", (string)(await TimelineOf(client, id, execution))["clock"]!["state"]!);

        (await Start(client, id, execution, "A dry run.")).EnsureSuccessStatusCode();
        Assert.Equal("CLOCK_STARTED", await Code(await Start(client, id, execution, "A dry run.")));   // and writes nothing

        Assert.Single(chronicle.Entries(X1), e => (string?)e["itemId"] == "ob-start-anyway");
        Assert.Single(chronicle.Entries(X1), e => (string?)e["itemId"] == "ms-start");
    }

    [Fact]
    public async Task Readiness_is_for_those_who_may_start_the_clock()
    {
        using var factory = new ApiFactory { Local = true, Roles = new() { ["ro"] = [AppRoles.RangeOperator] } };
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (owner, id, execution) = await Made(factory, app);
        foreach (var (user, role) in new[] { ("pat", "Participant"), ("dee", "Deployer"), ("ed", "Editor") })
            (await owner.PutAsJsonAsync($"/api/scenarios/{id}/members/{user}", new { role })).EnsureSuccessStatusCode();
        Assign(chronicle, X1, "pe-e1", "proposed");
        chronicle.Publish(X1, "intent", JsonNode.Parse("""
            {"kind":"plannedEvent","id":"pe-twist","title":"The twist","offset":"00:50:00","visibility":"designer"}
            """)!.AsObject(), "mission-control");

        // A Participant, and an Editor (who writes the scenario and doesn't run it), can't start it and are told nothing.
        foreach (var user in new[] { "pat", "ed" })
        {
            var timeline = await TimelineOf(ApiFactory.SignedIn(app, user), id, execution);
            Assert.Empty(timeline["readiness"]!.AsArray());
            Assert.DoesNotContain("can't see", timeline.ToJsonString());
        }
        // The Owner, a Deployer and a Range Operator can, and are.
        foreach (var user in new[] { "dev", "dee", "ro" })
            Assert.NotEmpty(await Readiness(ApiFactory.SignedIn(app, user, roles: factory.Roles), id, execution));
    }

    [Fact]
    public void An_assignment_with_no_visibility_has_its_events_so_an_event_the_reader_sees_is_not_counted_as_hidden()
    {
        static JsonObject Record(string? assignmentVisibility) => JsonNode.Parse($$"""
            {
              "intent": [{"kind":"plannedEvent","id":"pe-1","title":"Phishing email","offset":"00:10:00","visibility":"participant"}],
              "asBuilt": [{"kind":"assignment","id":"as-1","of":"pe-1","by":"ghosts","state":"proposed"{{(assignmentVisibility is null ? "" : $",\"visibility\":\"{assignmentVisibility}\"")}}}]
            }
            """)!.AsObject();

        // Read as a participant would be, were one ever given readiness: the event is theirs to see, and so is named.
        var named = Assert.Single(ExecutionReadiness.Check(Record(null), 0));
        Assert.Equal(("ASSIGNMENT_PROPOSED", "pe-1"), (named.Code, named.PlannedEventId));
        // One an app marked for exercise control is still counted and not named.
        var counted = Assert.Single(ExecutionReadiness.Check(Record("excon"), 0));
        Assert.Equal(("EVENTS_NOT_SHOWN", null), (counted.Code, counted.PlannedEventId));
        Assert.Equal("ASSIGNMENT_PROPOSED", Assert.Single(ExecutionReadiness.Check(Record("excon"), 1)).Code);
    }

    [Fact]
    public async Task A_readiness_message_calls_an_app_by_its_configured_name_and_an_unlisted_one_as_it_published()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id, execution) = await Made(factory, app);
        Assign(chronicle, X1, "pe-e1", "proposed");                                      // ghosts: Apps names it GHOSTS
        Assign(chronicle, X1, "pe-e2", "proposed", by: "steamfitter");                   // not in Apps
        Assign(chronicle, X1, "pe-e3", "needsApproval", "No such workflow.", reference: null);

        var messages = (await Readiness(client, id, execution)).ToDictionary(f => (string)f["plannedEventId"]!, f => $"{(string)f["message"]!} {(string)f["hint"]!}");

        Assert.Contains("GHOSTS matched it", messages["pe-e1"]);
        Assert.Contains("steamfitter matched it", messages["pe-e2"]);
        Assert.StartsWith("GHOSTS will not carry out", messages["pe-e3"]);
        Assert.Contains("Do what GHOSTS asks", messages["pe-e3"]);
        Assert.DoesNotContain("ghosts", string.Join(" ", messages.Values));
        // And where Start is refused.
        Assert.Contains("GHOSTS", (string)(await Body(await Start(client, id, execution)))["message"]!);
    }

    [Fact]
    public async Task Start_anyway_needs_a_reason_and_the_reason_is_left_out_when_nothing_stops()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id, execution) = await Made(factory, app);
        Assign(chronicle, X1, "pe-e1", "proposed");

        var blank = await Start(client, id, execution, "   ");
        Assert.Equal((HttpStatusCode.BadRequest, "REASON_REQUIRED"), (blank.StatusCode, await Code(blank)));
        Assert.False(chronicle.Has(X1, "ms-start"));

        // The assistant never starts an execution, with a reason or without.
        var agent = ApiFactory.SignedIn(app, "dev", agent: true);
        Assert.Equal("AGENT_CANNOT_EXECUTE", await Code(await Start(agent, id, execution, "Because.")));

        // Settled while the dialog was open: it starts, and the record doesn't say "anyway".
        (await client.PostAsync($"/api/scenarios/{id}/executions/{execution}/assignments/as-ghosts-pe-e1/confirm", null)).EnsureSuccessStatusCode();
        (await Start(client, id, execution, "It was proposed a moment ago.")).EnsureSuccessStatusCode();
        Assert.Null(chronicle.Item(X1, "ms-start")["note"]);
    }

    [Fact]
    public async Task What_a_person_cant_see_still_holds_start_and_is_counted_not_named()
    {
        using var factory = new ApiFactory { Local = true };
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (owner, id) = await WithEvents(factory, app);
        var execution = (int)(await Execute(owner, id, HttpStatusCode.Created))["id"]!;
        (await owner.PutAsJsonAsync($"/api/scenarios/{id}/members/ro", new { role = "Deployer" })).EnsureSuccessStatusCode();
        var ro = ApiFactory.SignedIn(app, "ro");
        chronicle.Publish(X1, "intent", JsonNode.Parse("""
            {"kind":"plannedEvent","id":"pe-twist","title":"The twist","offset":"00:50:00","visibility":"designer"}
            """)!.AsObject(), "mission-control");
        Assign(chronicle, X1, "pe-twist", "proposed", "Secret workflow", visibility: "designer");

        // The owner, a designer, is told which event.
        Assert.Equal([("ASSIGNMENT_PROPOSED", "stop")], await ReadinessOf(owner, id, execution, "pe-twist"));

        // A Deployer reads as exercise control: told that something isn't ready, not what.
        var hidden = (await Readiness(ro, id, execution)).First();
        Assert.Equal(("EVENTS_NOT_SHOWN", "stop"), ((string)hidden["code"]!, (string)hidden["severity"]!));
        Assert.Null(hidden["plannedEventId"]);
        var refused = await Body(await Start(ro, id, execution));
        Assert.Equal("NOT_READY", (string)refused["code"]!);
        Assert.DoesNotContain("twist", refused.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Secret", refused.ToJsonString());

        // Anyone who may start the clock may start anyway.
        (await Start(ro, id, execution, "The designers know.")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task A_scenario_whose_events_are_all_confirmed_or_given_to_exercise_control_starts_with_no_stops()
    {
        using var factory = new ApiFactory();
        var chronicle = new FakeChronicle();
        using var app = With(factory, new FakeServer(), chronicle: chronicle);
        var (client, id) = await WithEvents(factory, app);
        // The apps read the scenario's record and say which events they take: one matched outright, one from its wording.
        Assign(chronicle, "harbor-blackout", "pe-e1", "confirmed");
        Assign(chronicle, "harbor-blackout", "pe-e3", "proposed", "Drop a file workflow", "drop-file");
        var execution = (int)(await Execute(client, id, HttpStatusCode.Created))["id"]!;
        var at = $"/api/scenarios/{id}/executions/{execution}";

        // One assignment left proposed: Start is refused, naming the event.
        var refused = await Body(await Start(client, id, execution));
        Assert.Equal("NOT_READY", (string)refused["code"]!);
        Assert.Equal(["Ransom note"], refused["findings"]!.AsArray().Select(f => (string)f!["eventTitle"]!));

        // Confirm it, and give the event nobody took to exercise control.
        (await client.PostAsync($"{at}/assignments/as-ghosts-pe-e3/confirm", null)).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync($"{at}/events/pe-e2/excon", new { })).EnsureSuccessStatusCode();
        Assert.Empty(await Readiness(client, id, execution));

        var started = await Start(client, id, execution);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        Assert.Equal("running", (string)(await Body(started))["status"]!);
        Assert.Null(chronicle.Item(X1, "ms-start")["note"]);
        // Each event still says who carries it out, at the time its timeline gives.
        Assert.Equal([("pe-e1", "00:10:00", "ghosts"), ("pe-e3", "00:20:00", "ghosts"), ("pe-e2", "00:40:00", "excon")],
            EventsOf(await TimelineOf(client, id, execution)).Select(e => ((string)e["plannedEventId"]!, (string)e["offset"]!, (string)e["assignments"]![0]!["by"]!)));
    }
}
