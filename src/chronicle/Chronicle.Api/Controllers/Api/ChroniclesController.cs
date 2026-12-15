// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Chronicle.Api.Models;
using Chronicle.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Chronicle.Api.Controllers.Api;

/// <summary>
/// Chronicles: one record per event. Every read is an audience's view, capped at the caller's rung on the record; a record
/// the caller has no rung on answers 404, as if it weren't there.
/// </summary>
[Route("api/chronicles")]
public sealed class ChroniclesController(ChronicleStore store, MembershipStore members, Access access) : ApiControllerBase
{
    /// <summary>
    /// The Chronicles the caller holds a rung on, newest first, each with that rung; archived ones too, each marked, so a
    /// list can show or hide them.
    /// </summary>
    [HttpGet]
    [Requires(Need.SignedIn)]
    [ProducesResponseType<IEnumerable<ChronicleSummary>>(StatusCodes.Status200OK)]
    public IEnumerable<ChronicleSummary> List()
    {
        var caller = Caller;
        return store.All()
            .Select(c => (c.Record, c.Archived, Rung: access.RungOf(caller, c.Record.Id)))
            .Where(c => c.Rung is not null)
            .Select(c => ChronicleSummary.From(c.Record, c.Archived, c.Rung))
            .ToList();
    }

    /// <summary>Archives a Chronicle, hiding it from the list, or brings it back. Reads and publishes are unaffected.</summary>
    [HttpPut("{id}/archive")]
    [Requires(Need.Designer)]
    [ProducesResponseType<ChronicleSummary>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ChronicleSummary>> Archive(string id, [FromBody] PutArchive body, CancellationToken ct) =>
        await store.Archive(id, body.Archived, ct) && store.Get(id) is { } record
            ? ChronicleSummary.From(record, body.Archived, Rung)
            : ChronicleNotFound(id);

    /// <summary>
    /// Sets what a record says about itself beside its items: its name, kind, scenario type and description, so the app
    /// a scenario is designed in keeps them current after it is renamed or moved to another version of its scenario
    /// type. Its items, history, id and role stay as they are, and an execution started earlier keeps what it copied.
    /// No stream announces it: an app that shows these reads the record or the list again.
    /// </summary>
    [HttpPut("{id}/header")]
    [Requires(Need.Designer)]
    [ProducesResponseType<ChronicleSummary>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ChronicleSummary>> SetHeader(string id, [FromBody] PutHeader body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body.Name))
            return Problem(StatusCodes.Status400BadRequest, "BAD_NAME", "A record needs a name.");
        return await store.SetHeader(id, body.Name.Trim(), body.Kind, body.ScenarioType, body.Description, ct) is { } record
            ? ChronicleSummary.From(record, store.All().First(c => c.Record.Id == id).Archived, Rung)
            : ChronicleNotFound(id);
    }

    /// <summary>One Chronicle, as an audience may see it. The X-Chronicle-Rung header says the caller's rung.</summary>
    [HttpGet("{id}")]
    [Requires(Need.Participant)]
    [ProducesResponseType<ChronicleRecord>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public ActionResult<ChronicleRecord> Get(string id, [FromQuery] ViewQuery view) =>
        store.Get(id) is { } record
            ? AudienceView.For(record, view.AudienceOrDefault, view.Viewers)
            : ChronicleNotFound(id);

    /// <summary>
    /// Starts a Chronicle, or imports one with the history that made it. A person who starts one is its Designer; an app
    /// names the people it starts one for through the members API.
    /// </summary>
    [HttpPost]
    [Requires(Need.CreateRecords)]
    [ProducesResponseType<ChronicleRecord>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<InvalidChronicle>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ChronicleRecord>> Create([FromBody] ChronicleRecord record, CancellationToken ct) =>
        await Store(record, [], ct);

    /// <summary>
    /// Starts the record of one execution of a scenario: role execution, seeded from the scenario, holding the scenario
    /// record's World and Intent items and its As Built assignments as they stand now, each with its id and its original
    /// author. Later changes to either record don't reach the other. It takes the right to start a record, and Designer on
    /// the scenario, since the copy holds everything the scenario's Designers see. The scenario's members are the
    /// execution's too, and a person who starts it is its Designer.
    /// </summary>
    [HttpPost("{scenarioId}/executions")]
    [Requires(Need.CreateRecords)]
    [ProducesResponseType<ChronicleRecord>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<InvalidChronicle>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ChronicleRecord>> CreateExecution(string scenarioId, [FromBody] PostExecution body, CancellationToken ct)
    {
        if (store.Get(scenarioId) is not { } scenario || access.RungOf(Caller, scenarioId) is not { } rung)
            return ChronicleNotFound(scenarioId);
        if (rung != Audience.Designer)
            return Problem(StatusCodes.Status403Forbidden, "NOT_ALLOWED",
                $"Starting an execution of '{scenarioId}' takes Designer on it, and you read it as {RequiresFilter.Name(rung)}.");
        if (scenario.Role != ChronicleRole.Scenario)
            return Problem(StatusCodes.Status422UnprocessableEntity, "NOT_A_SCENARIO", $"'{scenarioId}' is an execution; executions are started from a scenario.");
        if (string.IsNullOrWhiteSpace(body.Id))
            return Problem(StatusCodes.Status400BadRequest, "BAD_ID", "An execution needs an id for its record.");
        var name = string.IsNullOrWhiteSpace(body.Name) ? scenario.Name : body.Name.Trim();
        var execution = ChronicleRecord.StartExecution(scenario, body.Id.Trim(), name, DateTimeOffset.UtcNow);
        return await Store(execution, members.For(scenarioId), ct);
    }

    /// <summary>Stores a new record with <paramref name="initial"/> as its members, and the person who started it as its Designer.</summary>
    private async Task<ActionResult<ChronicleRecord>> Store(ChronicleRecord record, IReadOnlyList<Member> initial, CancellationToken ct)
    {
        var caller = Caller;
        var findings = await store.Create(record, ct, () =>
        {
            if (initial.Count > 0)
                members.Replace(record.Id, initial);
            if (!caller.Has(AppRoles.Integration) && caller.User.Length > 0)
                members.Set(record.Id, caller.User, Audience.Designer);
        });
        if (findings.FirstOrDefault(f => f.Code == "CHRONICLE_EXISTS") is { } exists)
            return Problem(StatusCodes.Status409Conflict, exists.Code, exists.Message);
        if (findings.Count > 0)
            return UnprocessableEntity(new InvalidChronicle("INVALID_CHRONICLE", findings));
        if (access.RungOf(caller, record.Id) is { } rung)
            Response.Headers[RequiresFilter.RungHeader] = RequiresFilter.Name(rung);
        return CreatedAtAction(nameof(Get), new { id = record.Id }, store.Get(record.Id));
    }

    /// <summary>
    /// The Chronicles, as server-sent events: a <c>chronicle</c> event (the list's shape, one line of JSON) for each
    /// Chronicle the caller holds a rung on, archived ones included and marked, then a <c>ready</c> event (its data the
    /// number listed), then a <c>chronicle</c> event for each new Chronicle the caller may see, as it is stored. A quiet
    /// stream sends a <c>heartbeat</c> event every 15 seconds.
    /// </summary>
    [HttpGet("stream")]
    [Requires(Need.SignedIn)]
    [Produces("text/event-stream")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IResult Stream(CancellationToken ct) => TypedResults.ServerSentEvents(Records(Caller, ct));

    /// <summary>Hearing starts when the stream is first read, so a request that ends before then leaves nothing subscribed.</summary>
    private async IAsyncEnumerable<SseItem<string>> Records(Caller caller, [EnumeratorCancellation] CancellationToken ct)
    {
        var (records, reader, stop) = store.SubscribeToRecords();
        using (stop)
        {
            var sent = new HashSet<string>();
            foreach (var (record, archived) in records)
                if (access.RungOf(caller, record.Id) is { } rung && sent.Add(record.Id))
                    yield return Event(ChronicleSummary.From(record, archived, rung));
            yield return new SseItem<string>(sent.Count.ToString(), "ready");

            while (true)
            {
                bool more;
                using (var wait = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    wait.CancelAfter(Heartbeat);
                    try
                    {
                        more = await reader.WaitToReadAsync(wait.Token);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        more = true;
                    }
                }
                if (!more)
                    yield break;
                var any = false;
                while (reader.TryRead(out var record))
                {
                    any = true;
                    // A record stored as hearing began may be listed already.
                    if (access.RungOf(caller, record.Id) is { } rung && sent.Add(record.Id))
                        yield return Event(ChronicleSummary.From(record, archived: false, rung));
                }
                if (!any)
                    yield return new SseItem<string>("", "heartbeat");
            }
        }
    }

    /// <summary>How long a quiet stream goes before it sends a heartbeat.</summary>
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(15);

    private static SseItem<string> Event(ChronicleSummary summary) =>
        new(System.Text.Json.JsonSerializer.Serialize(summary, ChronicleJson.Compact), "chronicle");

    /// <summary>
    /// What the spec's validation finds in a stored Chronicle. A Designer gets every finding; anyone else only those about
    /// items their rung may see.
    /// </summary>
    [HttpGet("{id}/findings")]
    [Requires(Need.Participant)]
    [ProducesResponseType<IReadOnlyList<Finding>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public ActionResult<IReadOnlyList<Finding>> Findings(string id)
    {
        if (store.Get(id) is not { } record)
            return ChronicleNotFound(id);
        var findings = Validation.Check(record);
        if (Rung == Audience.Designer)
            return Ok(findings);
        var visible = AudienceView.For(record, Rung);
        var ids = visible.World.Concat(visible.Intent).Concat(visible.AsBuilt).Concat(visible.AsRun).Concat(visible.Lessons)
            .Select(i => i.Id).ToHashSet();
        return Ok(findings.Where(f => f.ItemId is not null && ids.Contains(f.ItemId)).ToList());
    }

    /// <summary>Checks a record against the spec and stores nothing.</summary>
    [HttpPost("validate")]
    [Requires(Need.CreateRecords)]
    [ProducesResponseType<IReadOnlyList<Finding>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public IReadOnlyList<Finding> Validate([FromBody] ChronicleRecord record) => Validation.Check(record);

    /// <summary>The record's members and their rungs. For Designers.</summary>
    [HttpGet("{id}/members")]
    [Requires(Need.Designer)]
    [ProducesResponseType<IReadOnlyList<MemberView>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public ActionResult<IReadOnlyList<MemberView>> Members(string id) =>
        store.Get(id) is null ? ChronicleNotFound(id) : Ok(members.For(id).Select(m => new MemberView(m.Username, m.Rung)).ToList());

    /// <summary>
    /// The record's members become exactly these. There must be a Designer among them, so someone can manage the record.
    /// Apps that publish for people use this to name them.
    /// </summary>
    [HttpPut("{id}/members")]
    [Requires(Need.Designer)]
    [ProducesResponseType<IReadOnlyList<MemberView>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public ActionResult<IReadOnlyList<MemberView>> ReplaceMembers(string id, [FromBody] List<MemberView> body)
    {
        if (store.Get(id) is null)
            return ChronicleNotFound(id);
        if (body.Any(m => string.IsNullOrWhiteSpace(m.Username)))
            return Problem(StatusCodes.Status400BadRequest, "BAD_USERNAME", "Every member needs a username.");
        if (!body.Any(m => m.Rung == Audience.Designer))
            return Problem(StatusCodes.Status400BadRequest, "NO_DESIGNER", "A Chronicle needs at least one Designer to manage it.");
        members.Replace(id, body.Select(m => new Member(m.Username, m.Rung)));
        return Members(id);
    }

    /// <summary>Adds a member, or moves one to another rung. The last Designer can't be moved down.</summary>
    [HttpPut("{id}/members/{username}")]
    [Requires(Need.Designer)]
    [ProducesResponseType<MemberView>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public ActionResult<MemberView> PutMember(string id, string username, [FromBody] PutMember body)
    {
        if (store.Get(id) is null)
            return ChronicleNotFound(id);
        if (string.IsNullOrWhiteSpace(username))
            return Problem(StatusCodes.Status400BadRequest, "BAD_USERNAME", "A member needs a username.");
        if (body.Rung != Audience.Designer && IsLastDesigner(id, username))
            return LastDesigner();
        members.Set(id, username, body.Rung);
        return new MemberView(members.For(id).First(m => string.Equals(m.Username, username.Trim(), StringComparison.OrdinalIgnoreCase)).Username, body.Rung);
    }

    /// <summary>Removes a member. The last Designer stays.</summary>
    [HttpDelete("{id}/members/{username}")]
    [Requires(Need.Designer)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public IActionResult RemoveMember(string id, string username)
    {
        if (store.Get(id) is null)
            return ChronicleNotFound(id);
        if (IsLastDesigner(id, username))
            return LastDesigner();
        return members.Remove(id, username)
            ? NoContent()
            : Problem(StatusCodes.Status404NotFound, "NOT_FOUND", $"'{username}' isn't a member of Chronicle '{id}'.");
    }

    private bool IsLastDesigner(string id, string username)
    {
        var designers = members.For(id).Where(m => m.Rung == Audience.Designer).ToList();
        return designers.Count == 1 && string.Equals(designers[0].Username, username.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private ObjectResult LastDesigner() =>
        Problem(StatusCodes.Status409Conflict, "LAST_DESIGNER", "That's the record's last Designer. Make someone else a Designer first.");
}
