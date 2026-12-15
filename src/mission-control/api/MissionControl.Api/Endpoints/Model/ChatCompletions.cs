// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Amazon.Runtime;
using Microsoft.Extensions.Options;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Model;

/// <summary>
/// POST /model/chat/completions — the only path from the agent to the model. The agent speaks the OpenAI shape either
/// way. For a local model the request is relayed as it is, with the server's key added, and the answer streams
/// through. For Bedrock it is turned into a Converse call and the answer is turned back, chunk by chunk.
/// Errors keep the OpenAI shape, so the agent reports them as the model's.
/// <para>
/// Every call is recorded (<see cref="ModelCall"/>): its tokens as the provider counted them, and how it ended. A
/// provider that is busy or unreachable is called again, up to <c>Model:Retries</c> times, but only before anything
/// has reached the caller. A reply that doesn't begin within the first-chunk time is ended with an error, and so is
/// one under way that sends nothing for the idle time.
/// </para>
/// </summary>
public class ChatCompletionsEndpoint : IEndpoint
{
    public const string Client = "models";

    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/model/chat/completions", async (HttpContext http, IOptions<ModelOptions> options, IHttpClientFactory clients, IBedrockModel bedrock,
            BedrockCaching caching, ModelCallLog log) =>
        {
            var ct = http.RequestAborted;
            if (await JsonNode.ParseAsync(http.Request.Body, cancellationToken: ct) is not JsonObject body)
                return Error(StatusCodes.Status400BadRequest, "The request body must be a JSON object.");
            var name = body["model"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
            var model = options.Value;
            if (name != model.Name)
                return Error(StatusCodes.Status404NotFound, $"No model named '{name}'. Configured: {model.Name}.");

            var call = await log.Begin(ct);
            return model.IsBedrock ? await OnBedrock(body, model, bedrock, caching, call, ct) : await OnLocal(body, model, clients, call, ct);
        }).Requires(Need.UseModel).WithTags(tag);

    private static bool Flag(JsonNode? node) => node is JsonValue v && v.TryGetValue<bool>(out var on) && on;

    private static async Task<IResult> OnLocal(JsonObject body, ModelOptions model, IHttpClientFactory clients, ModelCallLog.Pending call, CancellationToken ct)
    {
        var local = model.Local;
        // The record needs the stream's usage, so the model server is always asked for it. A caller that didn't ask
        // gets the stream it would have had: the usage chunk is read here and not passed on.
        var hideUsage = Flag(body["stream"]) && !Flag(body["stream_options"]?["include_usage"]);
        if (hideUsage)
        {
            if (body["stream_options"] is not JsonObject)
                body["stream_options"] = new JsonObject();
            body["stream_options"]!["include_usage"] = true;
        }
        var json = body.ToJsonString();

        try
        {
            // A server that is down or starting is asked again; nothing of its answer has been passed on yet.
            var upstream = await ModelRetry.Send(clients.CreateClient(Client), () =>
            {
                var request = new HttpRequestMessage(HttpMethod.Post, local.ChatCompletionsUrl)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
                if (!string.IsNullOrEmpty(local.ApiKey))
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", local.ApiKey);
                return request;
            }, HttpCompletionOption.ResponseHeadersRead, model, call, ct);
            return new Relay(upstream, model, call, hideUsage);
        }
        catch (HttpRequestException e)
        {
            await call.End(ModelCall.Error);
            return Error(StatusCodes.Status502BadGateway, $"Can't reach the model server at {local.Url}: {e.Message}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await call.End(ModelCall.Timeout);
            return Error(StatusCodes.Status504GatewayTimeout,
                $"The model server at {local.Url} didn't answer within {model.TimeoutMinutes} minutes.");
        }
        catch (OperationCanceledException)
        {
            await call.End(ModelCall.Cancelled);
            throw;
        }
    }

    private static async Task<IResult> OnBedrock(JsonObject body, ModelOptions model, IBedrockModel bedrock, BedrockCaching caching, ModelCallLog.Pending call, CancellationToken ct)
    {
        var id = $"chatcmpl-{Guid.NewGuid():N}";
        var streamed = Flag(body["stream"]);
        var withUsage = Flag(body["stream_options"]?["include_usage"]);
        var (modelId, maxTokens) = (model.Bedrock.Model, model.Bedrock.MaxTokens);
        var cache = caching.Use;
        var uncached = false;
        Events? events = null;
        try
        {
            for (var retry = 0; ;)
            {
                try
                {
                    if (!streamed)
                    {
                        var whole = await bedrock.Converse(BedrockChat.ToConverse(body, modelId, maxTokens, cache), ct);
                        Cached(caching, cache, uncached);
                        await call.End(BedrockChat.Finish(whole.StopReason), BedrockChat.UsageOf(whole.Usage));
                        return Results.Json(BedrockChat.Completion(whole, id, model.Name));
                    }

                    // The first event is read before anything is sent, so a refused call is still an error with a status,
                    // and a busy Bedrock can be asked again.
                    var request = BedrockChat.ToConverseStream(body, modelId, maxTokens, cache);
                    events = new Events(stop => bedrock.ConverseStream(request, stop), model.FirstChunk, model.Idle, ct);
                    var any = await events.Next();
                    Cached(caching, cache, uncached);
                    return new Stream(events, any, new BedrockChat.Chunks(id, model.Name, withUsage), model, call);
                }
                catch (Exception e) when (cache && BedrockCaching.MayBeRefusal(e))
                {
                    // Perhaps this model takes no cache points: ask once more without them. The error doesn't say.
                    if (events is not null) await events.DisposeAsync();
                    (cache, uncached) = (false, true);
                    call.Retried();
                }
                catch (Exception e) when (ModelRetry.Worth(e) && retry < model.Retries)
                {
                    if (events is not null) await events.DisposeAsync();
                    call.Retried();
                    await Task.Delay(model.RetryDelay(retry++), ct);
                }
            }
        }
        catch (Idle quiet)
        {
            if (events is not null) await events.DisposeAsync();
            await call.End(ModelCall.Timeout);
            return Error(StatusCodes.Status504GatewayTimeout, $"AWS Bedrock ({model.Bedrock.Region}) {quiet.Said}, so the call was ended.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            if (events is not null) await events.DisposeAsync();
            await call.End(ModelCall.Timeout);
            return Error(StatusCodes.Status504GatewayTimeout, $"AWS Bedrock ({model.Bedrock.Region}) didn't answer within {model.TimeoutMinutes} minutes.");
        }
        catch (OperationCanceledException)
        {
            if (events is not null) await events.DisposeAsync();
            await call.End(ModelCall.Cancelled);
            throw;
        }
        catch (Exception e) when (e is AmazonServiceException or AmazonClientException or HttpRequestException)
        {
            if (events is not null) await events.DisposeAsync();
            await call.End(ModelCall.Error);
            // Bedrock's own 4xx (a bad request, no access to the model, throttling) keeps its status; anything else is a bad gateway.
            var status = e is AmazonServiceException { StatusCode: var code } && (int)code is >= 400 and < 500 ? (int)code : StatusCodes.Status502BadGateway;
            return Error(status, $"AWS Bedrock ({model.Bedrock.Region}) failed: {e.Message}");
        }
    }

    /// <summary>What a call that worked says about cache points: taken, or refused and the call made without them.</summary>
    private static void Cached(BedrockCaching caching, bool cache, bool uncached)
    {
        if (uncached)
            caching.Refused();
        else if (cache)
            caching.Taken();
    }

    private static IResult Error(int status, string message) => Results.Json(new { error = new { message } }, statusCode: status);

    private static string ErrorEvent(string message) => new JsonObject { ["error"] = new JsonObject { ["message"] = message } }.ToJsonString();

    /// <summary>What a reply that was ended for its silence did: it never began, or it began and then sent nothing.</summary>
    private static string Quiet(bool begun, TimeSpan limit) =>
        begun ? $"sent nothing for {limit.TotalSeconds:0} seconds" : $"didn't begin its reply within {limit.TotalSeconds:0} seconds";

    /// <summary>The reply didn't begin within the first-chunk time, or, once begun, nothing came for the idle time.</summary>
    private sealed class Idle(bool begun, TimeSpan limit) : Exception
    {
        public string Said => Quiet(begun, limit);
    }

    /// <summary>
    /// A Converse stream's events. Until the reply has <see cref="Begun"/>, the events are waited for no longer than
    /// the first-chunk time in all, counted from the call; after that, each no longer than the idle time. The client's
    /// own timeout covers only the wait for the response's headers, so without this a stream that stops sending would
    /// hold the call for good.
    /// </summary>
    private sealed class Events(Func<CancellationToken, IAsyncEnumerable<object>> open, TimeSpan first, TimeSpan idle, CancellationToken ct) : IAsyncDisposable
    {
        private readonly System.Diagnostics.Stopwatch _waited = System.Diagnostics.Stopwatch.StartNew();
        private bool _begun;
        private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        private IAsyncEnumerator<object>? _events;
        private Task<bool>? _reading;
        private bool _disposed;

        public object Current => _events!.Current;

        /// <summary>The reply has begun: an event with something of it has come, so from here the idle time applies.</summary>
        public void Begun() => _begun = true;

        /// <summary>Whether there is another event. Throws <see cref="Idle"/> when none came in time, whatever the stream is doing.</summary>
        public async Task<bool> Next()
        {
            _events ??= open(_stop.Token).GetAsyncEnumerator(_stop.Token);
            _reading = _events.MoveNextAsync().AsTask();
            var left = _begun ? idle : first - _waited.Elapsed;
            bool more;
            try
            {
                more = await _reading.WaitAsync(left > TimeSpan.Zero ? left : TimeSpan.Zero, ct);
            }
            catch (TimeoutException)
            {
                throw new Idle(_begun, _begun ? idle : first);
            }
            _reading = null;
            return more;
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
                return;
            _disposed = true;
            _stop.Cancel();
            try
            {
                // A read still under way has just been told to stop; an enumerator can't be disposed until it has.
                if (_reading is { } reading)
                    await reading.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (Exception)
            {
                // However the read ended, or didn't: the stream is being left.
            }
            try
            {
                if (_events is not null && _reading is not { IsCompleted: false })
                    await _events.DisposeAsync();
            }
            catch (Exception)
            {
                // Nothing more to do with a stream that fails as it closes.
            }
            _stop.Dispose();
        }
    }

    /// <summary>
    /// Copies the upstream status, content type and body to the caller as they arrive, reading the usage, the stop
    /// reason and the model's id on the way for the call's record. An event stream is passed on a line at a time, so
    /// an error can be added after a whole event when the model server stops sending.
    /// </summary>
    private sealed class Relay(HttpResponseMessage upstream, ModelOptions model, ModelCallLog.Pending call, bool hideUsage) : IResult
    {
        /// <summary>The most of a reply that isn't a stream that is kept to read its usage from.</summary>
        private const int MostKept = 4 * 1024 * 1024;

        private string? _finish;
        private string? _model;
        private ModelUsage? _usage;
        private bool _failed;

        /// <summary>Whether any of the reply has come: until it has, the wait is the first-chunk time, not the idle time.</summary>
        private bool _begun;

        public async Task ExecuteAsync(HttpContext http)
        {
            var ct = http.RequestAborted;
            string? ended = null;
            var waited = System.Diagnostics.Stopwatch.StartNew();
            using (upstream)
            {
                try
                {
                    http.Response.StatusCode = (int)upstream.StatusCode;
                    if (upstream.Content.Headers.ContentType is { } type)
                        http.Response.ContentType = type.ToString();
                    var events = upstream.Content.Headers.ContentType?.MediaType == "text/event-stream";
                    await using var stream = await upstream.Content.ReadAsStreamAsync(ct);
                    var buffer = new byte[16 * 1024];
                    var pending = new MemoryStream();   // an event stream's unfinished line, or the whole of a reply that isn't one
                    var skipBlank = false;
                    while (true)
                    {
                        int read;
                        // The wait for the reply to begin is one limit, from the response's headers, however many
                        // keepalives come meanwhile; once it has begun, each wait for more of it is the idle time.
                        var left = _begun ? model.Idle : model.FirstChunk - waited.Elapsed;
                        if (left <= TimeSpan.Zero)
                        {
                            ended = ModelCall.Timeout;
                            break;
                        }
                        using (var idle = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            idle.CancelAfter(left);
                            try
                            {
                                read = await stream.ReadAsync(buffer, idle.Token);
                            }
                            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                            {
                                ended = ModelCall.Timeout;
                                break;
                            }
                        }
                        if (read == 0)
                            break;

                        if (!events)
                        {
                            _begun = true;
                            if (pending.Length + read <= MostKept)
                                pending.Write(buffer, 0, read);
                            await http.Response.Body.WriteAsync(buffer.AsMemory(0, read), ct);
                        }
                        else
                        {
                            pending.Write(buffer, 0, read);
                            var bytes = pending.GetBuffer().AsMemory(0, (int)pending.Length);
                            var start = 0;
                            for (int end; (end = bytes.Span[start..].IndexOf((byte)'\n')) >= 0; start += end + 1)
                            {
                                var line = bytes.Slice(start, end + 1);
                                var keep = Read(line.Span);
                                // An event left out takes the blank line that ends it along.
                                if (keep && !(skipBlank && line.Span.TrimEnd("\r\n"u8).IsEmpty))
                                    await http.Response.Body.WriteAsync(line, ct);
                                skipBlank = !keep;
                            }
                            var rest = bytes[start..].ToArray();
                            pending.SetLength(0);
                            pending.Write(rest);
                        }
                        await http.Response.Body.FlushAsync(ct);
                    }

                    if (ended == ModelCall.Timeout)
                    {
                        if (events)
                        {
                            var message = $"The model server at {model.Local.Url} {Quiet(_begun, _begun ? model.Idle : model.FirstChunk)}, so the reply was ended.";
                            await http.Response.WriteAsync($"data: {ErrorEvent(message)}\n\ndata: [DONE]\n\n", ct);
                        }
                        else
                            // Half a reply that isn't a stream can't be ended with an error: the caller sees it break off.
                            http.Abort();
                    }
                    else if (events)
                        await http.Response.Body.WriteAsync(pending.GetBuffer().AsMemory(0, (int)pending.Length), ct);
                    else if (upstream.IsSuccessStatusCode && pending.Length <= MostKept)
                        Read(pending.GetBuffer().AsSpan(0, (int)pending.Length), whole: true);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    ended = ModelCall.Cancelled;
                }
                catch (Exception e) when (e is IOException or HttpRequestException)
                {
                    // The model server broke off, or the caller did.
                    ended = ct.IsCancellationRequested ? ModelCall.Cancelled : ModelCall.Error;
                    if (ended == ModelCall.Error)
                        http.Abort();
                }
                finally
                {
                    await call.End(ended ?? (!upstream.IsSuccessStatusCode || _failed ? ModelCall.Error : _finish), _usage, _model);
                }
            }
        }

        /// <summary>
        /// Reads one line of an event stream, or a <paramref name="whole"/> reply, for the record. False for an event
        /// to leave out: the usage chunk the caller didn't ask for. A line with something of the reply in it begins
        /// the reply; a comment or keepalive line doesn't, nor a chunk with only the role or nothing in it.
        /// </summary>
        private bool Read(ReadOnlySpan<byte> line, bool whole = false)
        {
            if (!whole)
            {
                if (!line.StartsWith("data:"u8))
                    return true;
                line = line["data:".Length..];
            }
            JsonObject? data;
            try
            {
                data = JsonNode.Parse(line) as JsonObject;
            }
            catch (JsonException)
            {
                // [DONE], or nothing this can read; what it can't read may well be the reply.
                if (!whole && line.Trim(" \r\n"u8) is { IsEmpty: false } unread && !unread.SequenceEqual("[DONE]"u8))
                    _begun = true;
                return true;
            }
            if (data is null)
            {
                _begun = true;
                return true;
            }
            if (!whole && Begins(data))
                _begun = true;
            if (data["error"] is not null)
                _failed = true;
            if (Text(data["model"]) is { Length: > 0 } id)
                _model = id;
            var choices = data["choices"] as JsonArray;
            if (Text(choices?.FirstOrDefault()?["finish_reason"]) is { Length: > 0 } finish)
                _finish = finish;
            if (data["usage"] is not JsonObject usage)
                return true;
            // The input is all of it; what was read from or written to a cache is part of it, where the server says.
            _usage = new ModelUsage(Number(usage["prompt_tokens"]), Number(usage["completion_tokens"]),
                Number(usage["prompt_tokens_details"]?["cached_tokens"]) ?? Number(usage["prompt_cache_hit_tokens"]) ?? Number(usage["cached_tokens"]),
                Number(usage["prompt_tokens_details"]?["cache_write_tokens"]) ?? Number(usage["cache_creation_input_tokens"]));
            return !(hideUsage && choices is null or { Count: 0 });
        }

        /// <summary>
        /// Whether a stream's event has something of the reply: an error, a finish reason, or a delta with anything
        /// but the role in it (content, reasoning, a tool call). An event in a shape this doesn't know counts, so a
        /// server that speaks another dialect is not cut off. The usage chunk, with no choices, doesn't.
        /// </summary>
        private static bool Begins(JsonObject data)
        {
            if (data["error"] is not null || data["choices"] is not JsonArray choices)
                return true;
            foreach (var choice in choices)
            {
                if (choice is not JsonObject one || one["delta"] is not JsonObject delta)
                    return true;
                if (Said(one["finish_reason"]) || delta.Any(part => part.Key != "role" && Said(part.Value)))
                    return true;
            }
            return false;
        }

        private static bool Said(JsonNode? node) => node switch
        {
            null => false,
            JsonArray list => list.Count > 0,
            JsonObject parts => parts.Count > 0,
            JsonValue value when value.TryGetValue<string>(out var text) => text.Length > 0,
            _ => true
        };

        private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

        private static int? Number(JsonNode? node) => node is JsonValue v && v.TryGetValue<int>(out var n) ? n : null;
    }

    /// <summary>
    /// Sends a Converse stream as OpenAI server-sent events, each as it arrives. A failure midway is sent as an error
    /// event, and so is a stream that goes quiet for the idle time, or whose reply doesn't begin in the first-chunk
    /// time: the message-start event, which only names the role, is not the reply beginning.
    /// </summary>
    private sealed class Stream(Events events, bool any, BedrockChat.Chunks chunks, ModelOptions model, ModelCallLog.Pending call) : IResult
    {
        public async Task ExecuteAsync(HttpContext http)
        {
            var ct = http.RequestAborted;
            http.Response.ContentType = "text/event-stream";
            http.Response.Headers.CacheControl = "no-cache";
            async Task Send(string data)
            {
                await http.Response.WriteAsync($"data: {data}\n\n", ct);
                await http.Response.Body.FlushAsync(ct);
            }

            string? ended = null;
            try
            {
                await using (events)
                {
                    try
                    {
                        await Send(chunks.First().ToJsonString());
                        while (any)
                        {
                            if (chunks.For(events.Current) is { } chunk)
                                await Send(chunk.ToJsonString());
                            if (events.Current is not Amazon.BedrockRuntime.Model.MessageStartEvent)
                                events.Begun();
                            any = await events.Next();
                        }
                    }
                    catch (Idle quiet)
                    {
                        ended = ModelCall.Timeout;
                        await Send(ErrorEvent($"AWS Bedrock ({model.Bedrock.Region}) {quiet.Said}, so the reply was ended."));
                    }
                    catch (Exception e) when (e is AmazonServiceException or AmazonClientException or HttpRequestException or IOException
                        || (e is OperationCanceledException && !ct.IsCancellationRequested))
                    {
                        ended = ModelCall.Error;
                        await Send(ErrorEvent($"AWS Bedrock stopped answering: {e.Message}"));
                    }
                    await Send("[DONE]");
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // The caller left; if the model had already finished, that is how the call ended.
                ended ??= chunks.Stopped is null ? ModelCall.Cancelled : null;
            }
            finally
            {
                await call.End(ended ?? chunks.Stopped, chunks.Counted);
            }
        }
    }
}
