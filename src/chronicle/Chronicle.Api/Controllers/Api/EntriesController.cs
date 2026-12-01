// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Chronicle.Api.Models;
using Chronicle.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Chronicle.Api.Controllers.Api;

/// <summary>
/// A Chronicle's entries: what apps publish, and what subscribers hear. Entries are never changed or removed, so this
/// resource takes no PUT or DELETE.
/// </summary>
[Route("api/chronicles/{chronicleId}/entries")]
public sealed class EntriesController(ChronicleStore store) : ApiControllerBase
{
    /// <summary>The history, filtered by audience, parts, kinds and position, as a subscription would be.</summary>
    [HttpGet]
    [Requires(Need.Participant)]
    [ProducesResponseType<IEnumerable<Entry>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public ActionResult<IEnumerable<Entry>> List(string chronicleId, [FromQuery] EntryQuery query) =>
        store.Get(chronicleId) is { } record
            ? Ok(Visible(record, query.ToSubscription(chronicleId)).Select(s => s.Entry).ToList())
            : ChronicleNotFound(chronicleId);

    /// <summary>One entry, by its sequence number, if the audience may see it.</summary>
    [HttpGet("{sequence:long}")]
    [Requires(Need.Participant)]
    [ProducesResponseType<Entry>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public ActionResult<Entry> Get(string chronicleId, long sequence, [FromQuery] ViewQuery view)
    {
        if (store.Get(chronicleId) is not { } record)
            return ChronicleNotFound(chronicleId);
        var found = Projection.Subjects(record).FirstOrDefault(s => s.Entry.Sequence == sequence);
        return found.Entry is not null && AudienceView.Sees(found.Subject, view.AudienceOrDefault, view.Viewers)
            ? found.Entry
            : Problem(StatusCodes.Status404NotFound, "NOT_FOUND", $"Chronicle '{chronicleId}' has no entry {sequence} this audience may see.");
    }

    /// <summary>
    /// Publishes an entry. 201 when it is stored; 200 with the stored copy when the same entry was stored before, so a
    /// publisher can retry safely; 409 STALE or ID_TAKEN when it conflicts with what others wrote; 422 for any other rule.
    /// A Designer writes any part; Excon writes as-run and lessons. The author is the caller (see AuthorFor).
    /// </summary>
    [HttpPost]
    [Requires(Need.Excon)]
    [ProducesResponseType<Entry>(StatusCodes.Status201Created)]
    [ProducesResponseType<Entry>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<Entry>> Publish(string chronicleId, [FromBody] Entry entry, CancellationToken ct)
    {
        if (store.Get(chronicleId) is null)
            return ChronicleNotFound(chronicleId);
        if (entry.ChronicleId != chronicleId)
            return Problem(StatusCodes.Status400BadRequest, "WRONG_CHRONICLE", $"The entry is for Chronicle '{entry.ChronicleId}', not '{chronicleId}'.");

        if (PartRefused(entry) is { } refused)
            return refused;
        entry = entry with { Author = AuthorFor(entry.Author) };

        // A broken rule throws ChronicleException; ChronicleExceptionHandler answers it.
        var (stored, created) = await store.Append(chronicleId, entry, ct);
        return created
            ? CreatedAtAction(nameof(Get), new { chronicleId, sequence = stored.Sequence }, stored)
            : Ok(stored);
    }

    /// <summary>
    /// Subscribes, as server-sent events: the history after <c>after</c>, then each new entry as it is stored. Each
    /// <c>entry</c> event is an entry, with its sequence as the event id; a reconnecting client's Last-Event-ID resumes
    /// from there. A <c>ready</c> event (its data the sequence caught up to) follows the history, and a quiet stream
    /// sends a <c>heartbeat</c> event every 15 seconds.
    /// </summary>
    [HttpGet("stream")]
    [Requires(Need.Participant)]
    [Produces("text/event-stream")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public IResult Stream(string chronicleId, [FromQuery] EntryQuery query,
        [FromHeader(Name = "Last-Event-ID")] long? lastEventId, CancellationToken ct)
    {
        if (store.Subscribe(chronicleId) is not { } hearing)
            return Results.Problem($"There is no Chronicle '{chronicleId}'.", statusCode: StatusCodes.Status404NotFound,
                extensions: new Dictionary<string, object?> { ["code"] = "NOT_FOUND" });
        var subscription = query.ToSubscription(chronicleId, lastEventId);
        return TypedResults.ServerSentEvents(Events(hearing.Record, hearing.Reader, hearing.Stop, subscription, ct));
    }

    private static async IAsyncEnumerable<SseItem<string>> Events(ChronicleRecord record, ChannelReader<Stored> reader,
        IDisposable stop, Subscription subscription, [EnumeratorCancellation] CancellationToken ct)
    {
        using (stop)
        {
            foreach (var stored in Visible(record, subscription))
                yield return Event(stored.Entry);

            // Caught up: from here on, entries arrive as they are stored. Sending it also sends the response's headers,
            // so a subscriber with no history to hear isn't left waiting for them.
            var sent = Math.Max(subscription.AfterSequence, record.History.Count);
            yield return new SseItem<string>(sent.ToString(), "ready");

            // The record was taken as hearing began, so anything newer arrives on the channel; skip what it already held.
            // A quiet stream sends a heartbeat now and then, so a subscriber can tell a quiet Chronicle from a dead connection.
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
                while (reader.TryRead(out var stored))
                {
                    any = true;
                    if (stored.Entry.Sequence > sent && Wants(subscription, stored))
                        yield return Event(stored.Entry);
                }
                if (!any)
                    yield return new SseItem<string>("", "heartbeat");
            }
        }
    }

    /// <summary>How long a quiet stream goes before it sends a heartbeat.</summary>
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(15);

    private static IEnumerable<Stored> Visible(ChronicleRecord record, Subscription subscription) =>
        Projection.Subjects(record).Select(s => new Stored(s.Entry, s.Subject)).Where(s => Wants(subscription, s));

    private static bool Wants(Subscription subscription, Stored stored) =>
        subscription.Wants(stored.Entry) && AudienceView.Sees(stored.Subject, subscription.Audience, [.. subscription.Viewers]);

    private static SseItem<string> Event(Entry entry) =>
        new(ChronicleJson.Serialize(entry, indented: false), "entry") { EventId = entry.Sequence!.Value.ToString() };
}
