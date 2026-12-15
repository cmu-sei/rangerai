// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;
using static MissionControl.Api.Tests.TestApi;

namespace MissionControl.Api.Tests;

/// <summary>
/// Every model call leaves a record: its tokens as the provider counted them and how it ended, never its text. A
/// provider that is busy is asked again before anything reaches the caller, and a reply that goes quiet is ended.
/// </summary>
public class ModelRecordTests
{
    /// <summary>In a script: the reply goes quiet here, for good.</summary>
    private static readonly object Stall = new();

    /// <summary>In a Bedrock script: a wait that ignores being told to stop.</summary>
    private sealed record Deaf(TimeSpan For);

    private static string Sse(params string[] events) => string.Concat(events.Select(e => $"data: {e}\n\n"));

    private static string Chunk(string? content = null, string? finish = null, string model = "fake-q4") => new JsonObject
    {
        ["id"] = "c", ["object"] = "chat.completion.chunk", ["model"] = model,
        ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = content is null ? new JsonObject() : new JsonObject { ["content"] = content }, ["finish_reason"] = finish })
    }.ToJsonString();

    private const string UsageChunk = """{"id":"c","object":"chat.completion.chunk","model":"fake-q4","choices":[],"usage":{"prompt_tokens":10,"completion_tokens":5,"total_tokens":15}}""";

    /// <summary>A reply's body as a script: text to send, a TimeSpan to wait, <see cref="Stall"/>, or an exception to break with.</summary>
    private sealed class Script(params object[] steps) : HttpContent
    {
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new Steps(steps));
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => throw new NotSupportedException();
        protected override bool TryComputeLength(out long length) { length = 0; return false; }

        private sealed class Steps(object[] steps) : Stream
        {
            private int _next;

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
            {
                while (_next < steps.Length)
                {
                    switch (steps[_next++])
                    {
                        case string text:
                            return Encoding.UTF8.GetBytes(text, buffer.Span);
                        case TimeSpan wait:
                            await Task.Delay(wait, ct);
                            break;
                        case Exception e:
                            throw e;
                        default:
                            await Task.Delay(Timeout.Infinite, ct);
                            break;
                    }
                }
                return 0;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }

    /// <summary>Stands in for the model server: keeps each body it was sent and answers call 1, 2, … as told.</summary>
    private sealed class Upstream(Func<int, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<JsonObject> Sent { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Sent.Add(JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject());
            return answer(Sent.Count);
        }
    }

    private static HttpResponseMessage Streaming(params object[] steps)
    {
        var content = new Script(steps);
        content.Headers.TryAddWithoutValidation("Content-Type", "text/event-stream");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static WebApplicationFactory<Program> Local(ApiFactory factory, Upstream upstream, params (string Key, string Value)[] settings) =>
        factory.WithWebHostBuilder(b =>
        {
            foreach (var (key, value) in settings)
                b.UseSetting(key, value);
            b.ConfigureTestServices(s => s.AddHttpClient("models").ConfigurePrimaryHttpMessageHandler(() => upstream));
        });

    private static Task<HttpResponseMessage> Chat(HttpClient client, bool usage = true, bool stream = true, string model = "fake", string says = "hi") =>
        client.PostAsJsonAsync("/api/model/chat/completions", new JsonObject
        {
            ["model"] = model, ["stream"] = stream, ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = says }),
            ["stream_options"] = usage && stream ? new JsonObject { ["include_usage"] = true } : null
        });

    /// <summary>The calls recorded so far, in order.</summary>
    private static List<ModelCall> Calls(ApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        return [.. scope.ServiceProvider.GetRequiredService<BuilderDb>().ModelCalls.AsNoTracking().OrderBy(c => c.Id)];
    }

    private static ModelCall TheCall(ApiFactory factory) => Assert.Single(Calls(factory));

    [Fact]
    public async Task Streamed_call_records_its_usage()
    {
        using var factory = new ApiFactory();
        var events = Sse(Chunk("Hello"), Chunk(finish: "stop"), UsageChunk, "[DONE]");
        using var app = Local(factory, new Upstream(_ => Streaming(events)));
        var before = DateTime.UtcNow.AddSeconds(-1);

        var response = await Chat(ApiFactory.SignedIn(app));

        // A caller that asked for usage gets the stream as the model server sent it.
        Assert.Equal(events, await response.Content.ReadAsStringAsync());
        var call = TheCall(factory);
        Assert.Equal((10, 5), (call.InputTokens, call.OutputTokens));
        Assert.Null(call.CacheReadTokens);
        Assert.Null(call.CacheWriteTokens);
        Assert.Equal("stop", call.StopReason);
        // The configured name, and the id the server said it used.
        Assert.Equal(("fake", "fake-q4"), (call.ModelName, call.Model));
        Assert.Equal(("dev", Via.Person), (call.User, call.Via));
        Assert.Null(call.ScenarioId);
        Assert.Equal(1, call.Attempts);
        Assert.InRange(call.Started, before, DateTime.UtcNow.AddSeconds(1));
        Assert.InRange(call.DurationMs, 0, 60_000);
    }

    [Fact]
    public async Task Missing_usage_is_null()
    {
        using var factory = new ApiFactory();
        using var app = Local(factory, new Upstream(_ => Streaming(Sse(Chunk("Hello"), Chunk(finish: "stop"), "[DONE]"))));

        await Chat(ApiFactory.SignedIn(app));

        var call = TheCall(factory);
        Assert.Null(call.InputTokens);
        Assert.Null(call.OutputTokens);
        Assert.Equal("stop", call.StopReason);
    }

    [Theory]
    [InlineData("length")]
    [InlineData("tool_calls")]
    public async Task Stop_reason_is_recorded(string finish)
    {
        using var factory = new ApiFactory();
        using var app = Local(factory, new Upstream(_ => Streaming(Sse(Chunk("Cut sho"), Chunk(finish: finish), UsageChunk, "[DONE]"))));

        await Chat(ApiFactory.SignedIn(app));

        Assert.Equal(finish, TheCall(factory).StopReason);
    }

    [Fact]
    public async Task A_cached_prompt_records_its_cache_tokens()
    {
        using var factory = new ApiFactory();
        const string usage = """{"choices":[],"usage":{"prompt_tokens":120,"completion_tokens":5,"prompt_tokens_details":{"cached_tokens":100}}}""";
        using var app = Local(factory, new Upstream(_ => Streaming(Sse(Chunk(finish: "stop"), usage, "[DONE]"))));

        await Chat(ApiFactory.SignedIn(app));

        var call = TheCall(factory);
        Assert.Equal((120, 100), (call.InputTokens, call.CacheReadTokens));
        Assert.Null(call.CacheWriteTokens);
    }

    [Fact]
    public async Task The_server_is_asked_for_usage_and_a_caller_who_did_not_ask_is_not_sent_it()
    {
        using var factory = new ApiFactory();
        var upstream = new Upstream(_ => Streaming(Sse(Chunk("Hello"), Chunk(finish: "stop"), UsageChunk, "[DONE]")));
        using var app = Local(factory, upstream);

        var response = await Chat(ApiFactory.SignedIn(app), usage: false);

        Assert.True((bool)upstream.Sent[0]["stream_options"]!["include_usage"]!);
        Assert.Equal(Sse(Chunk("Hello"), Chunk(finish: "stop"), "[DONE]"), await response.Content.ReadAsStringAsync());
        Assert.Equal((10, 5), (TheCall(factory).InputTokens, TheCall(factory).OutputTokens));
    }

    [Fact]
    public async Task A_reply_split_anywhere_is_passed_on_whole()
    {
        using var factory = new ApiFactory();
        var events = Sse(Chunk("Hello"), Chunk(finish: "stop"), UsageChunk, "[DONE]");
        // The model server's writes don't line up with its events.
        var pieces = events.Chunk(7).Select(p => (object)new string(p)).ToArray();
        using var app = Local(factory, new Upstream(_ => Streaming(pieces)));

        var response = await Chat(ApiFactory.SignedIn(app));

        Assert.Equal(events, await response.Content.ReadAsStringAsync());
        Assert.Equal((10, 5, "stop"), (TheCall(factory).InputTokens, TheCall(factory).OutputTokens, TheCall(factory).StopReason));
    }

    [Fact]
    public async Task A_whole_reply_records_its_usage_and_is_not_asked_for_a_stream_of_it()
    {
        using var factory = new ApiFactory();
        const string body = """{"model":"fake-q4","choices":[{"message":{"role":"assistant","content":"Hello"},"finish_reason":"stop"}],"usage":{"prompt_tokens":7,"completion_tokens":2}}""";
        var upstream = new Upstream(_ => Json(body));
        using var app = Local(factory, upstream);

        var response = await Chat(ApiFactory.SignedIn(app), stream: false);

        Assert.Equal(body, await response.Content.ReadAsStringAsync());
        Assert.Null(upstream.Sent[0]["stream_options"]);
        var call = TheCall(factory);
        Assert.Equal((7, 2, "stop", "fake-q4"), (call.InputTokens, call.OutputTokens, call.StopReason, call.Model));
    }

    [Fact]
    public async Task Stalled_stream_ends_with_timeout()
    {
        using var factory = new ApiFactory();
        // Headers and half an event, then nothing.
        using var app = Local(factory, new Upstream(_ => Streaming(Sse(Chunk("Hel")), "data: {\"id\":", Stall)), ("Model:IdleSeconds", "1"));
        var watch = Stopwatch.StartNew();

        var sse = await (await Chat(ApiFactory.SignedIn(app))).Content.ReadAsStringAsync();

        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(20));
        // The whole event that came, then an error the panel shows; the half event is left out, so the error can be read.
        var events = sse.Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, events.Length);
        Assert.Equal($"data: {Chunk("Hel")}", events[0]);
        var message = (string)JsonNode.Parse(events[1]["data: ".Length..])!["error"]!["message"]!;
        Assert.Equal("The model server at http://localhost:5299 sent nothing for 1 seconds, so the reply was ended.", message);
        Assert.Equal("data: [DONE]", events[2]);
        Assert.Equal("timeout", TheCall(factory).StopReason);
    }

    [Fact]
    public async Task A_models_own_idle_time_wins_over_the_global_one()
    {
        using var factory = new ApiFactory();
        using var app = Local(factory, new Upstream(_ => Streaming(Sse(Chunk("Hel")), Stall)), ("Model:IdleSeconds", "600"), ("Model:Local:IdleSeconds", "1"));

        var sse = await (await Chat(ApiFactory.SignedIn(app))).Content.ReadAsStringAsync();

        Assert.Contains("sent nothing for 1 seconds", sse);
        Assert.Equal("timeout", TheCall(factory).StopReason);
        Assert.Equal(TimeSpan.FromSeconds(120), new ModelOptions().Idle);
    }

    [Fact]
    public async Task Tokens_reset_the_idle_timer()
    {
        using var factory = new ApiFactory();
        var slow = TimeSpan.FromMilliseconds(600);
        // Slower than the idle time in all, but never quiet for that long.
        using var app = Local(factory, new Upstream(_ => Streaming(Sse(Chunk("One")), slow, Sse(Chunk(" two")), slow, Sse(Chunk(" three")), slow, Sse(Chunk(finish: "stop"), "[DONE]"))),
            ("Model:IdleSeconds", "1"));

        var sse = await (await Chat(ApiFactory.SignedIn(app))).Content.ReadAsStringAsync();

        Assert.Equal(Sse(Chunk("One"), Chunk(" two"), Chunk(" three"), Chunk(finish: "stop"), "[DONE]"), sse);
        Assert.Equal("stop", TheCall(factory).StopReason);
    }

    private static readonly string RoleChunk = new JsonObject
    {
        ["id"] = "c", ["object"] = "chat.completion.chunk", ["model"] = "fake-q4",
        ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = new JsonObject { ["role"] = "assistant", ["content"] = "" }, ["finish_reason"] = null })
    }.ToJsonString();

    [Fact]
    public async Task A_reply_slow_to_begin_is_waited_for_longer_than_the_idle_time()
    {
        using var factory = new ApiFactory();
        // Headers, then a model that reads its prompt for longer than it may later go quiet.
        var events = Sse(Chunk("Hello"), Chunk(finish: "stop"), "[DONE]");
        using var app = Local(factory, new Upstream(_ => Streaming(TimeSpan.FromSeconds(1.6), events)), ("Model:IdleSeconds", "1"));

        var sse = await (await Chat(ApiFactory.SignedIn(app))).Content.ReadAsStringAsync();

        Assert.Equal(events, sse);
        Assert.Equal("stop", TheCall(factory).StopReason);
    }

    [Fact]
    public async Task A_reply_that_never_begins_ends_with_timeout_after_the_first_chunk_time()
    {
        using var factory = new ApiFactory();
        using var app = Local(factory, new Upstream(_ => Streaming(Stall)), ("Model:FirstChunkSeconds", "600"), ("Model:Local:FirstChunkSeconds", "1"), ("Model:IdleSeconds", "600"));
        var watch = Stopwatch.StartNew();

        var sse = await (await Chat(ApiFactory.SignedIn(app))).Content.ReadAsStringAsync();

        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(20));
        var events = sse.Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, events.Length);
        var message = (string)JsonNode.Parse(events[0]["data: ".Length..])!["error"]!["message"]!;
        Assert.Equal("The model server at http://localhost:5299 didn't begin its reply within 1 seconds, so the reply was ended.", message);
        Assert.Equal("data: [DONE]", events[1]);
        Assert.Equal("timeout", TheCall(factory).StopReason);
    }

    [Fact]
    public async Task Keepalives_and_a_chunk_with_only_the_role_do_not_begin_a_reply()
    {
        using var factory = new ApiFactory();
        var quiet = TimeSpan.FromMilliseconds(400);
        // Something arrives every 400 ms, but none of it is the reply.
        using var app = Local(factory, new Upstream(_ => Streaming(": keepalive\n\n", quiet, Sse(RoleChunk), quiet, ": keepalive\n\n", quiet, ": keepalive\n\n", quiet, ": keepalive\n\n", quiet, Stall)),
            ("Model:FirstChunkSeconds", "1"), ("Model:IdleSeconds", "600"));
        var watch = Stopwatch.StartNew();

        var sse = await (await Chat(ApiFactory.SignedIn(app))).Content.ReadAsStringAsync();

        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(20));
        // What came is passed on, then the error.
        var events = sse.Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal($"data: {RoleChunk}", events[1]);
        Assert.Contains("didn't begin its reply within 1 seconds", (string)JsonNode.Parse(events[^2]["data: ".Length..])!["error"]!["message"]!);
        Assert.Equal("data: [DONE]", events[^1]);
        Assert.Equal("timeout", TheCall(factory).StopReason);
    }

    [Fact]
    public async Task Once_a_reply_has_begun_the_idle_time_applies_whatever_the_first_chunk_time()
    {
        using var factory = new ApiFactory();
        using var app = Local(factory, new Upstream(_ => Streaming(Sse(RoleChunk), Sse(Chunk("Hel")), Stall)), ("Model:FirstChunkSeconds", "600"), ("Model:IdleSeconds", "1"));

        var sse = await (await Chat(ApiFactory.SignedIn(app))).Content.ReadAsStringAsync();

        Assert.Contains("sent nothing for 1 seconds", sse);
        Assert.Equal("timeout", TheCall(factory).StopReason);
    }

    [Fact]
    public void The_first_chunk_time_is_ten_minutes_a_models_own_wins_and_it_is_never_longer_than_the_timeout()
    {
        Assert.Equal(TimeSpan.FromSeconds(600), new ModelOptions().FirstChunk);
        Assert.Equal(TimeSpan.FromSeconds(900), new ModelOptions { Local = { FirstChunkSeconds = 900 }, Bedrock = { FirstChunkSeconds = 5 } }.FirstChunk);
        Assert.Equal(TimeSpan.FromSeconds(5), new ModelOptions { Method = "bedrock", Local = { FirstChunkSeconds = 900 }, Bedrock = { FirstChunkSeconds = 5 } }.FirstChunk);
        Assert.Equal(TimeSpan.FromMinutes(30), new ModelOptions { FirstChunkSeconds = 7200 }.FirstChunk);
        Assert.Equal(TimeSpan.FromMinutes(2), new ModelOptions { TimeoutMinutes = 2 }.FirstChunk);
    }

    [Fact]
    public async Task Records_hold_no_text()
    {
        using var factory = new ApiFactory();
        using var app = Local(factory, new Upstream(_ => Streaming(Sse(Chunk("The password is hunter2"), Chunk(finish: "stop"), UsageChunk, "[DONE]"))));

        await Chat(ApiFactory.SignedIn(app), says: "My secret is swordfish");

        // Nothing of the prompt or the reply is in the row, nor anywhere else in the file.
        var row = JsonSerializer.Serialize(TheCall(factory));
        Assert.DoesNotContain("swordfish", row);
        Assert.DoesNotContain("hunter2", row);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var path in new[] { factory.Database, factory.Database + "-wal" }.Where(File.Exists))
        {
            var file = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(path));
            Assert.DoesNotContain("swordfish", file);
            Assert.DoesNotContain("hunter2", file);
        }
    }

    [Fact]
    public async Task A_failed_call_is_recorded_as_an_error()
    {
        using var factory = new ApiFactory();
        using var app = Local(factory, new Upstream(_ => Json("""{"error":{"message":"context too long"}}""", HttpStatusCode.BadRequest)));

        var response = await Chat(ApiFactory.SignedIn(app));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var call = TheCall(factory);
        Assert.Equal(("error", 1), (call.StopReason, call.Attempts));
        Assert.Null(call.InputTokens);
    }

    [Fact]
    public async Task A_call_for_an_unknown_model_never_reached_one_so_leaves_no_record()
    {
        using var factory = new ApiFactory();

        await Chat(factory.Client(), model: "gpt-9");

        Assert.Empty(Calls(factory));
    }

    [Fact]
    public async Task The_scenario_and_the_agent_are_recorded()
    {
        using var factory = new ApiFactory();
        using var app = Local(factory, new Upstream(_ => Streaming(Sse(Chunk(finish: "stop"), "[DONE]"))));
        var id = await CreateScenario(factory.Client());
        var agent = ApiFactory.SignedIn(app, agent: true);
        agent.DefaultRequestHeaders.Add("X-Scenario", id.ToString());

        await Chat(agent);

        var call = TheCall(factory);
        Assert.Equal((id, "dev", Via.Agent), (call.ScenarioId, call.User, call.Via));
    }

    [Fact]
    public async Task A_scenario_the_caller_cannot_read_is_not_charged()
    {
        using var factory = new ApiFactory { Local = true };
        using var app = Local(factory, new Upstream(_ => Streaming(Sse(Chunk(finish: "stop"), "[DONE]"))));
        var id = await CreateScenario(factory.Client());
        var lee = ApiFactory.SignedIn(app, "lee");
        lee.DefaultRequestHeaders.Add("X-Scenario", id.ToString());
        var nowhere = ApiFactory.SignedIn(app, "lee");
        nowhere.DefaultRequestHeaders.Add("X-Scenario", "9999");

        (await Chat(lee)).EnsureSuccessStatusCode();
        (await Chat(nowhere)).EnsureSuccessStatusCode();

        Assert.All(Calls(factory), c => Assert.Equal(("lee", null), (c.User, c.ScenarioId)));
        Assert.Equal(2, Calls(factory).Count);
    }

    [Fact]
    public async Task A_busy_server_is_asked_again_before_anything_is_sent()
    {
        using var factory = new ApiFactory();
        var upstream = new Upstream(n => n < 3 ? Json("""{"error":{"message":"loading"}}""", HttpStatusCode.ServiceUnavailable) : Streaming(Sse(Chunk("Hello"), Chunk(finish: "stop"), UsageChunk, "[DONE]")));
        using var app = Local(factory, upstream);

        var response = await Chat(ApiFactory.SignedIn(app));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Sse(Chunk("Hello"), Chunk(finish: "stop"), UsageChunk, "[DONE]"), await response.Content.ReadAsStringAsync());
        Assert.Equal(3, upstream.Sent.Count);
        // One call, made three times: the retries are counted on its row.
        var call = TheCall(factory);
        Assert.Equal((3, "stop", 10), (call.Attempts, call.StopReason, call.InputTokens));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task A_server_that_stays_busy_is_asked_three_times_then_its_answer_passes_through(HttpStatusCode status)
    {
        using var factory = new ApiFactory();
        var upstream = new Upstream(_ => Json("""{"error":{"message":"no capacity"}}""", status));
        using var app = Local(factory, upstream);

        var response = await Chat(ApiFactory.SignedIn(app));

        Assert.Equal(status, response.StatusCode);
        Assert.Contains("no capacity", await response.Content.ReadAsStringAsync());
        Assert.Equal(3, upstream.Sent.Count);
        Assert.Equal((3, "error"), (TheCall(factory).Attempts, TheCall(factory).StopReason));
    }

    [Fact]
    public async Task A_gateway_timeout_is_not_asked_again()
    {
        using var factory = new ApiFactory();
        // The proxy in front of the model has already waited its whole timeout: asking again would wait it twice more.
        var upstream = new Upstream(_ => Json("""{"error":{"message":"upstream timed out"}}""", HttpStatusCode.GatewayTimeout));
        using var app = Local(factory, upstream);

        var response = await Chat(ApiFactory.SignedIn(app));

        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        Assert.Contains("upstream timed out", await response.Content.ReadAsStringAsync());
        Assert.Single(upstream.Sent);
        Assert.Equal((1, "error"), (TheCall(factory).Attempts, TheCall(factory).StopReason));
    }

    [Fact]
    public async Task A_server_that_times_out_is_not_asked_again()
    {
        using var factory = new ApiFactory();
        var upstream = new Upstream(_ => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout.", new TimeoutException()));
        using var app = Local(factory, upstream);

        var response = await Chat(ApiFactory.SignedIn(app));

        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        Assert.Single(upstream.Sent);
        Assert.Equal((1, "timeout"), (TheCall(factory).Attempts, TheCall(factory).StopReason));
    }

    [Fact]
    public async Task The_number_of_retries_is_a_setting()
    {
        using var factory = new ApiFactory();
        var upstream = new Upstream(_ => Json("{}", HttpStatusCode.ServiceUnavailable));
        using var app = Local(factory, upstream, ("Model:Retries", "0"));

        await Chat(ApiFactory.SignedIn(app));

        Assert.Single(upstream.Sent);
        Assert.Equal(2, new ModelOptions().Retries);
    }

    [Fact]
    public async Task A_server_that_refuses_the_connection_is_asked_again()
    {
        using var factory = new ApiFactory();
        var upstream = new Upstream(n => n == 1 ? throw new HttpRequestException("Connection refused") : Streaming(Sse(Chunk(finish: "stop"), "[DONE]")));
        using var app = Local(factory, upstream);

        var response = await Chat(ApiFactory.SignedIn(app));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((2, "stop"), (TheCall(factory).Attempts, TheCall(factory).StopReason));
    }

    [Fact]
    public async Task A_refused_request_is_not_asked_again()
    {
        using var factory = new ApiFactory();
        var upstream = new Upstream(_ => Json("""{"error":{"message":"context too long"}}""", HttpStatusCode.BadRequest));
        using var app = Local(factory, upstream);

        await Chat(ApiFactory.SignedIn(app));

        Assert.Single(upstream.Sent);
    }

    [Fact]
    public async Task A_reply_that_breaks_off_is_never_asked_for_again()
    {
        using var factory = new ApiFactory();
        var upstream = new Upstream(_ => Streaming(Sse(Chunk("Hel")), new IOException("The connection was reset.")));
        using var app = Local(factory, upstream);

        // What came has gone to the caller; asking again would send it twice.
        await Assert.ThrowsAnyAsync<Exception>(async () => await (await Chat(ApiFactory.SignedIn(app))).Content.ReadAsStringAsync());

        Assert.Single(upstream.Sent);
        Assert.Equal((1, "error"), (TheCall(factory).Attempts, TheCall(factory).StopReason));
    }

    // ---- Bedrock ----

    private const string ModelId = "us.anthropic.claude-sonnet-5-5";

    /// <summary>
    /// Stands in for Bedrock: keeps each request, and answers call 1, 2, … with a script of events, TimeSpans to wait,
    /// <see cref="Stall"/>, <see cref="Deaf"/> waits, and exceptions to fail with.
    /// </summary>
    private sealed class Bedrock(Func<int, object[]> script) : IBedrockModel
    {
        public List<ConverseStreamRequest> Streamed { get; } = [];
        public List<ConverseRequest> Asked { get; } = [];
        public Func<int, ConverseResponse>? Reply { get; init; }

        public Task<ConverseResponse> Converse(ConverseRequest request, CancellationToken ct)
        {
            Asked.Add(request);
            try
            {
                return Task.FromResult(Reply!(Asked.Count));
            }
            catch (Exception e)
            {
                return Task.FromException<ConverseResponse>(e);
            }
        }

        public async IAsyncEnumerable<object> ConverseStream(ConverseStreamRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            Streamed.Add(request);
            await Task.Yield();
            foreach (var step in script(Streamed.Count))
            {
                switch (step)
                {
                    case TimeSpan wait:
                        await Task.Delay(wait, ct);
                        break;
                    case Deaf deaf:
                        await Task.Delay(deaf.For, CancellationToken.None);
                        break;
                    case Exception e:
                        throw e;
                    case var quiet when ReferenceEquals(quiet, Stall):
                        await Task.Delay(Timeout.Infinite, ct);
                        break;
                    default:
                        yield return step;
                        break;
                }
            }
        }
    }

    private static HttpClient On(ApiFactory factory, Bedrock bedrock, params (string Key, string Value)[] settings) => On(factory, bedrock, null, settings);

    private static HttpClient On(ApiFactory factory, Bedrock bedrock, TimeProvider? clock, params (string Key, string Value)[] settings) =>
        ApiFactory.SignedIn(factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Model:Method", "bedrock");
            b.UseSetting("Model:Bedrock:Model", ModelId);
            foreach (var (key, value) in settings)
                b.UseSetting(key, value);
            b.ConfigureTestServices(s =>
            {
                s.Replace(ServiceDescriptor.Singleton<IBedrockModel>(bedrock));
                if (clock is not null)
                    s.Replace(ServiceDescriptor.Singleton(sp => new BedrockCaching(sp.GetRequiredService<IOptions<ModelOptions>>(), clock)));
            });
        }));

    /// <summary>A clock the test moves.</summary>
    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Pass(TimeSpan time) => _now += time;
    }

    private static readonly object Text = new ContentBlockDeltaEvent { ContentBlockIndex = 0, Delta = new ContentBlockDelta { Text = "Hello" } };
    private static readonly object Stop = new MessageStopEvent { StopReason = StopReason.End_turn };
    private static object Metadata(int input = 30, int output = 12, int cacheRead = 0, int cacheWrite = 0) => new ConverseStreamMetadataEvent
    {
        Usage = new TokenUsage { InputTokens = input, OutputTokens = output, TotalTokens = input + output, CacheReadInputTokens = cacheRead, CacheWriteInputTokens = cacheWrite }
    };

    private static JsonObject Ask(bool stream = true, bool usage = false, bool tools = true) => JsonNode.Parse($$"""
        {
          "model": "{{ModelId}}", "stream": {{(stream ? "true" : "false")}}{{(usage ? ", \"stream_options\": { \"include_usage\": true }" : "")}},
          "messages": [ { "role": "system", "content": "Be brief." }, { "role": "user", "content": "Hello?" } ]
          {{(tools ? ", \"tools\": [ { \"type\": \"function\", \"function\": { \"name\": \"weather\", \"parameters\": { \"type\": \"object\" } } } ]" : "")}}
        }
        """)!.AsObject();

    private static Task<HttpResponseMessage> Post(HttpClient client, JsonObject body) => client.PostAsJsonAsync("/api/model/chat/completions", body);

    private static List<JsonObject> Chunks(string sse) =>
        [.. sse.Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Select(e => e["data: ".Length..]).Where(d => d != "[DONE]").Select(d => JsonNode.Parse(d)!.AsObject())];

    private static AmazonBedrockRuntimeException Failure(string message, HttpStatusCode status) => new(message) { StatusCode = status };

    [Fact]
    public async Task Bedrock_call_records_its_usage()
    {
        using var factory = new ApiFactory();
        var bedrock = new Bedrock(_ => [Text, new MessageStopEvent { StopReason = StopReason.Max_tokens }, Metadata()]);

        // The caller asked for no usage and is sent none; the record has it all the same.
        var sse = await (await Post(On(factory, bedrock), Ask())).Content.ReadAsStringAsync();

        Assert.All(Chunks(sse), c => Assert.Null(c["usage"]));
        var call = TheCall(factory);
        Assert.Equal((30, 12, 0, 0), (call.InputTokens, call.OutputTokens, call.CacheReadTokens, call.CacheWriteTokens));
        Assert.Equal("length", call.StopReason);
        Assert.Equal((ModelId, ModelId), (call.ModelName, call.Model));
    }

    [Fact]
    public async Task Bedrock_missing_usage_is_null()
    {
        using var factory = new ApiFactory();
        var bedrock = new Bedrock(_ => [Text, Stop]);

        await (await Post(On(factory, bedrock), Ask())).Content.ReadAsStringAsync();

        var call = TheCall(factory);
        Assert.Null(call.InputTokens);
        Assert.Null(call.OutputTokens);
        Assert.Null(call.CacheReadTokens);
        Assert.Equal("stop", call.StopReason);
    }

    [Fact]
    public async Task Bedrock_cache_tokens_are_recorded()
    {
        using var factory = new ApiFactory();
        var bedrock = new Bedrock(_ => [Text, Stop, Metadata(input: 30, output: 12, cacheRead: 100, cacheWrite: 20)]);

        var sse = await (await Post(On(factory, bedrock), Ask(usage: true))).Content.ReadAsStringAsync();

        // Converse counts cached input apart; the record's input, like the OpenAI shape's, is all of it.
        var call = TheCall(factory);
        Assert.Equal((150, 12, 100, 20), (call.InputTokens, call.OutputTokens, call.CacheReadTokens, call.CacheWriteTokens));
        var usage = Chunks(sse)[^1]["usage"]!;
        Assert.Equal(150, (int)usage["prompt_tokens"]!);
        Assert.Equal(100, (int)usage["prompt_tokens_details"]!["cached_tokens"]!);
        Assert.Equal(20, (int)usage["prompt_tokens_details"]!["cache_write_tokens"]!);
    }

    [Fact]
    public async Task Bedrock_whole_reply_records_its_usage()
    {
        using var factory = new ApiFactory();
        var bedrock = new Bedrock(_ => [])
        {
            Reply = _ => new ConverseResponse
            {
                StopReason = StopReason.End_turn,
                Output = new ConverseOutput { Message = new Message { Role = ConversationRole.Assistant, Content = [new ContentBlock { Text = "Hello" }] } },
                Usage = new TokenUsage { InputTokens = 5, OutputTokens = 3, TotalTokens = 8, CacheReadInputTokens = 40 }
            }
        };

        (await Post(On(factory, bedrock), Ask(stream: false))).EnsureSuccessStatusCode();

        var call = TheCall(factory);
        Assert.Equal((45, 3, 40, 0, "stop"), (call.InputTokens, call.OutputTokens, call.CacheReadTokens, call.CacheWriteTokens, call.StopReason));
    }

    [Fact]
    public async Task Bedrock_stalled_stream_ends_with_timeout()
    {
        using var factory = new ApiFactory();
        var bedrock = new Bedrock(_ => [Text, Stall]);

        var sse = await (await Post(On(factory, bedrock, ("Model:IdleSeconds", "1")), Ask())).Content.ReadAsStringAsync();

        var chunks = Chunks(sse);
        Assert.Equal("Hello", (string)chunks[1]["choices"]![0]!["delta"]!["content"]!);
        Assert.Equal("AWS Bedrock (us-east-1) sent nothing for 1 seconds, so the reply was ended.", (string)chunks[^1]["error"]!["message"]!);
        Assert.EndsWith("data: [DONE]\n\n", sse);
        Assert.Equal("timeout", TheCall(factory).StopReason);
    }

    [Fact]
    public async Task Bedrock_stream_that_never_starts_ends_with_timeout()
    {
        using var factory = new ApiFactory();
        var bedrock = new Bedrock(_ => [Stall]);

        // The wait for a reply to begin has its own limit, and the model its own setting for it, over the global one.
        var response = await Post(On(factory, bedrock, ("Model:IdleSeconds", "600"), ("Model:FirstChunkSeconds", "600"), ("Model:Bedrock:FirstChunkSeconds", "1")), Ask());

        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        Assert.Equal("AWS Bedrock (us-east-1) didn't begin its reply within 1 seconds, so the call was ended.", (string)(await Body(response))["error"]!["message"]!);
        Assert.Single(bedrock.Streamed);   // quiet isn't busy: it is not asked again
        Assert.Equal("timeout", TheCall(factory).StopReason);
    }

    [Fact]
    public async Task Bedrock_slow_to_begin_is_waited_for_longer_than_the_idle_time()
    {
        using var factory = new ApiFactory();
        var bedrock = new Bedrock(_ => [TimeSpan.FromSeconds(1.6), new MessageStartEvent { Role = ConversationRole.Assistant }, TimeSpan.FromSeconds(1.6), Text, Stop, Metadata()]);

        var response = await Post(On(factory, bedrock, ("Model:IdleSeconds", "1")), Ask());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.All(Chunks(await response.Content.ReadAsStringAsync()), c => Assert.Null(c["error"]));
        Assert.Equal(("stop", 30), (TheCall(factory).StopReason, TheCall(factory).InputTokens));
    }

    [Fact]
    public async Task Bedrock_message_start_does_not_begin_a_reply()
    {
        using var factory = new ApiFactory();
        var bedrock = new Bedrock(_ => [new MessageStartEvent { Role = ConversationRole.Assistant }, Stall]);

        var sse = await (await Post(On(factory, bedrock, ("Model:IdleSeconds", "600"), ("Model:FirstChunkSeconds", "1")), Ask())).Content.ReadAsStringAsync();

        // The stream had opened, so the error is an event in it.
        Assert.Equal("AWS Bedrock (us-east-1) didn't begin its reply within 1 seconds, so the reply was ended.", (string)Chunks(sse)[^1]["error"]!["message"]!);
        Assert.EndsWith("data: [DONE]\n\n", sse);
        Assert.Equal("timeout", TheCall(factory).StopReason);
    }

    [Fact]
    public async Task Bedrock_stream_that_will_not_stop_is_left_at_the_idle_time_all_the_same()
    {
        using var factory = new ApiFactory();
        // A read that ignores being cancelled, as a blocked socket read can.
        var bedrock = new Bedrock(_ => [Text, new Deaf(TimeSpan.FromSeconds(3)), Stop]);
        var client = On(factory, bedrock, ("Model:IdleSeconds", "1"));

        using var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/model/chat/completions") { Content = JsonContent.Create(Ask()) }, HttpCompletionOption.ResponseHeadersRead);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        // Timed from the first thing the model sent, when the silence begins: starting the host isn't part of it.
        string? line;
        while ((line = await reader.ReadLineAsync()) is not null && !line.StartsWith("data:", StringComparison.Ordinal)) { }
        var watch = Stopwatch.StartNew();
        while (line is not null && !line.Contains("\"error\""))
            line = await reader.ReadLineAsync();

        // The caller has its error after the idle time, not when the read finally gives up.
        Assert.Contains("sent nothing for 1 seconds", line);
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(2.5));
        await reader.ReadToEndAsync();
        Assert.Equal("timeout", TheCall(factory).StopReason);
    }

    [Fact]
    public async Task Bedrock_events_reset_the_idle_timer()
    {
        using var factory = new ApiFactory();
        var slow = TimeSpan.FromMilliseconds(600);
        var bedrock = new Bedrock(_ => [slow, Text, slow, Text, slow, Stop, Metadata()]);

        var sse = await (await Post(On(factory, bedrock, ("Model:IdleSeconds", "1")), Ask())).Content.ReadAsStringAsync();

        Assert.All(Chunks(sse), c => Assert.Null(c["error"]));
        Assert.Equal(("stop", 30), (TheCall(factory).StopReason, TheCall(factory).InputTokens));
    }

    [Fact]
    public async Task Bedrock_failure_midway_is_recorded_as_an_error_and_not_asked_again()
    {
        using var factory = new ApiFactory();
        var bedrock = new Bedrock(_ => [Text, new ThrottlingException("Too many requests.") { StatusCode = HttpStatusCode.TooManyRequests }]);

        var sse = await (await Post(On(factory, bedrock), Ask())).Content.ReadAsStringAsync();

        // "Hello" has gone to the caller: asking again would say it twice.
        Assert.Contains("Too many requests.", (string)Chunks(sse)[^1]["error"]!["message"]!);
        Assert.Single(bedrock.Streamed);
        Assert.Equal((1, "error"), (TheCall(factory).Attempts, TheCall(factory).StopReason));
    }

    public static TheoryData<Exception> Busy => new()
    {
        new ThrottlingException("Too many requests.") { StatusCode = HttpStatusCode.TooManyRequests },
        new ServiceUnavailableException("No capacity.") { StatusCode = HttpStatusCode.ServiceUnavailable },
        new ModelNotReadyException("Warming up.") { StatusCode = HttpStatusCode.TooManyRequests },
        Failure("Service Unavailable", HttpStatusCode.ServiceUnavailable)
    };

    [Theory]
    [MemberData(nameof(Busy))]
    public async Task Bedrock_busy_before_the_first_event_is_asked_again(Exception busy)
    {
        using var factory = new ApiFactory();
        var bedrock = new Bedrock(n => n < 3 ? [busy] : [Text, Stop, Metadata()]);

        var response = await Post(On(factory, bedrock), Ask());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var said = string.Concat(Chunks(await response.Content.ReadAsStringAsync()).Select(c => (string?)c["choices"]?[0]?["delta"]?["content"]));
        Assert.Equal("Hello", said);
        Assert.Equal(3, bedrock.Streamed.Count);
        var call = TheCall(factory);
        Assert.Equal((3, "stop", 30), (call.Attempts, call.StopReason, call.InputTokens));
    }

    [Fact]
    public async Task Bedrock_that_stays_busy_is_asked_three_times_then_fails_with_its_status()
    {
        using var factory = new ApiFactory();
        var bedrock = new Bedrock(_ => [new ThrottlingException("Too many requests.") { StatusCode = HttpStatusCode.TooManyRequests }]);

        var response = await Post(On(factory, bedrock), Ask());

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(3, bedrock.Streamed.Count);
        Assert.Equal((3, "error"), (TheCall(factory).Attempts, TheCall(factory).StopReason));
    }

    [Fact]
    public async Task Bedrock_refusal_is_not_asked_again()
    {
        using var factory = new ApiFactory();
        var bedrock = new Bedrock(_ => [Failure("You don't have access to the model.", HttpStatusCode.Forbidden)]);

        var response = await Post(On(factory, bedrock), Ask());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Single(bedrock.Streamed);
    }

    [Fact]
    public async Task Bedrock_whole_reply_is_asked_again_when_busy()
    {
        using var factory = new ApiFactory();
        var bedrock = new Bedrock(_ => [])
        {
            Reply = n => n == 1 ? throw new ServiceUnavailableException("No capacity.") { StatusCode = HttpStatusCode.ServiceUnavailable }
                : new ConverseResponse { StopReason = StopReason.End_turn, Usage = new TokenUsage { InputTokens = 5, OutputTokens = 3 } }
        };

        (await Post(On(factory, bedrock), Ask(stream: false))).EnsureSuccessStatusCode();

        Assert.Equal(2, bedrock.Asked.Count);
        Assert.Equal((2, "stop"), (TheCall(factory).Attempts, TheCall(factory).StopReason));
    }

    [Fact]
    public async Task Bedrock_requests_cache_the_system_prompt_and_the_tools()
    {
        using var factory = new ApiFactory();
        var bedrock = new Bedrock(_ => [Text, Stop]) { Reply = _ => new ConverseResponse() };
        var client = On(factory, bedrock);

        await Post(client, Ask());
        await Post(client, Ask(stream: false));

        Assert.True(new BedrockModelOptions().PromptCaching);
        foreach (var (system, tools) in new[] { (bedrock.Streamed[0].System, bedrock.Streamed[0].ToolConfig.Tools), (bedrock.Asked[0].System, bedrock.Asked[0].ToolConfig.Tools) })
        {
            // The text, then the point up to which it is cached; the same after the last tool.
            Assert.Equal("Be brief.", system[0].Text);
            Assert.Equal(CachePointType.Default, system[1].CachePoint.Type);
            Assert.Equal(2, system.Count);
            Assert.Equal("weather", tools[0].ToolSpec.Name);
            Assert.Equal(CachePointType.Default, tools[1].CachePoint.Type);
            Assert.Null(tools[1].ToolSpec);
            Assert.Equal(2, tools.Count);
        }
        // Nothing in the conversation itself is marked.
        Assert.All(bedrock.Streamed[0].Messages.SelectMany(m => m.Content), b => Assert.Null(b.CachePoint));
    }

    [Fact]
    public async Task Bedrock_requests_without_a_system_prompt_or_tools_have_no_cache_point_to_hang()
    {
        using var factory = new ApiFactory();
        var bedrock = new Bedrock(_ => [Text, Stop]);
        var body = Ask(tools: false);
        body["messages"]!.AsArray().RemoveAt(0);

        await Post(On(factory, bedrock), body);

        Assert.True(bedrock.Streamed[0].System is null or { Count: 0 });
        Assert.Null(bedrock.Streamed[0].ToolConfig);
    }

    [Fact]
    public async Task Bedrock_prompt_caching_can_be_turned_off()
    {
        using var factory = new ApiFactory();
        var bedrock = new Bedrock(_ => [Text, Stop]);

        await Post(On(factory, bedrock, ("Model:Bedrock:PromptCaching", "false")), Ask());

        Assert.Equal("Be brief.", Assert.Single(bedrock.Streamed[0].System).Text);
        Assert.Equal("weather", Assert.Single(bedrock.Streamed[0].ToolConfig.Tools).ToolSpec.Name);
    }

    private static bool HasCachePoint(ConverseStreamRequest request) =>
        (request.System ?? []).Any(s => s.CachePoint is not null) || (request.ToolConfig?.Tools ?? []).Any(t => t.CachePoint is not null);

    [Fact]
    public async Task A_model_that_refuses_cache_points_is_called_without_them_and_asked_again_ever_less_often()
    {
        using var factory = new ApiFactory();
        Bedrock? bedrock = null;
        // As Bedrock answers a model with no prompt caching: a validation error, for any request carrying a cache point.
        bedrock = new Bedrock(n => HasCachePoint(bedrock!.Streamed[n - 1])
            ? [new ValidationException("This model doesn't support the cachePoint field.") { StatusCode = HttpStatusCode.BadRequest }]
            : [Text, Stop, Metadata()]);
        var clock = new Clock();
        var client = On(factory, bedrock, clock);

        var first = await Post(client, Ask());
        var second = await Post(client, Ask());

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        // Asked with cache points, then without; from then on without, straight away.
        Assert.Equal([true, false, false], bedrock.Streamed.Select(HasCachePoint));
        Assert.Equal([2, 1], Calls(factory).Select(c => c.Attempts));
        Assert.All(Calls(factory), c => Assert.Equal("stop", c.StopReason));

        // A minute on they are tried again, and refused again: this time they are left out for two minutes.
        clock.Pass(BedrockCaching.FirstPause + TimeSpan.FromSeconds(1));
        await Post(client, Ask());
        clock.Pass(BedrockCaching.FirstPause + TimeSpan.FromSeconds(1));
        await Post(client, Ask());
        clock.Pass(BedrockCaching.FirstPause);
        await Post(client, Ask());

        Assert.Equal([true, false, false, true, false, false, true, false], bedrock.Streamed.Select(HasCachePoint));

        // However often it refuses, it is asked again within the hour.
        for (var n = 0; n < 12; n++)
        {
            clock.Pass(BedrockCaching.MostPause + TimeSpan.FromSeconds(1));
            await Post(client, Ask());
        }
        Assert.Equal(12, bedrock.Streamed.Skip(8).Count(HasCachePoint));
    }

    [Fact]
    public async Task One_request_refused_for_another_reason_that_then_works_does_not_turn_caching_off_for_good()
    {
        using var factory = new ApiFactory();
        // A validation error that had nothing to do with cache points, and was gone when the call was made again.
        var bedrock = new Bedrock(n => n == 1 ? [new ValidationException("The input is too long.") { StatusCode = HttpStatusCode.BadRequest }] : [Text, Stop, Metadata()]);
        var clock = new Clock();
        var client = On(factory, bedrock, clock);

        await Post(client, Ask());
        await Post(client, Ask());
        clock.Pass(BedrockCaching.FirstPause + TimeSpan.FromSeconds(1));
        await Post(client, Ask());
        await Post(client, Ask());

        // Refused, made again without; left out for a minute; then back, and taken, for good.
        Assert.Equal([true, false, false, true, true], bedrock.Streamed.Select(HasCachePoint));

        // Taken once, the count of refusals starts over: the next one costs a minute again, not two.
        var caching = new BedrockCaching(Options.Create(new ModelOptions { Method = "bedrock" }), clock);
        caching.Refused();
        caching.Refused();
        caching.Taken();
        caching.Refused();
        clock.Pass(BedrockCaching.FirstPause + TimeSpan.FromSeconds(1));
        Assert.True(caching.Use);
    }

    [Fact]
    public async Task A_request_refused_for_another_reason_keeps_its_error_and_caching_stays_on()
    {
        using var factory = new ApiFactory();
        var bedrock = new Bedrock(n => n <= 2 ? [new ValidationException("The input is too long.") { StatusCode = HttpStatusCode.BadRequest }] : [Text, Stop]);
        var client = On(factory, bedrock);

        var refused = await Post(client, Ask());
        var next = await Post(client, Ask());

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("The input is too long.", (string)(await Body(refused))["error"]!["message"]!);
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        Assert.Equal([true, false, true], bedrock.Streamed.Select(HasCachePoint));
    }

    [Fact]
    public async Task A_bad_request_that_is_not_a_validation_error_is_not_asked_again_without_cache_points()
    {
        using var factory = new ApiFactory();
        var bedrock = new Bedrock(_ => [Failure("The request couldn't be read.", HttpStatusCode.BadRequest)]);

        var response = await Post(On(factory, bedrock), Ask());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Single(bedrock.Streamed);
        Assert.Equal((1, "error"), (TheCall(factory).Attempts, TheCall(factory).StopReason));
    }

    [Fact]
    public async Task The_real_client_leaves_a_stream_that_has_gone_quiet_when_told_to()
    {
        // A server that answers Converse's stream with its headers, then sends nothing. The AWS client's Timeout
        // covers the wait for those headers only, so nothing but the caller's own limit ends the read after them.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var served = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(served.Token);
            var stream = client.GetStream();
            await stream.ReadAsync(new byte[64 * 1024], served.Token);
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/vnd.amazon.eventstream\r\nTransfer-Encoding: chunked\r\n\r\n"), served.Token);
            await Task.Delay(Timeout.Infinite, served.Token);
        });
        using var bedrock = new AwsBedrockModel(Options.Create(new ModelOptions
        {
            Method = "bedrock", Bedrock = { ServiceUrl = $"http://127.0.0.1:{port}", AccessKey = "a", SecretKey = "b" }
        }));
        using var idle = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var request = new ConverseStreamRequest { ModelId = ModelId, Messages = [new Message { Role = ConversationRole.User, Content = [new ContentBlock { Text = "hi" }] }] };
        var watch = Stopwatch.StartNew();

        // Cancelled, and nothing else: closing a stream mid-read makes the AWS decoder throw, which is not the caller's concern.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in bedrock.ConverseStream(request, idle.Token)) { }
        });

        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(10));
        served.Cancel();
    }

    // ---- Other calls to the model ----

    [Fact]
    public async Task A_scenario_types_draft_is_recorded_for_no_scenario()
    {
        using var factory = new ApiFactory();
        const string stages = """{ "stages": [ { "title": "Target", "purpose": "What the team attacks." } ], "summaryAfterStage": 0 }""";
        var reply = new JsonObject
        {
            ["model"] = "fake-q4", ["usage"] = new JsonObject { ["prompt_tokens"] = 300, ["completion_tokens"] = 40 },
            ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = stages }, ["finish_reason"] = "stop" })
        }.ToJsonString();
        using var app = Local(factory, new Upstream(_ => Json(reply)));
        var admin = ApiFactory.SignedIn(app);
        var created = await admin.PostAsJsonAsync("/api/admin/scenario-types", new { name = "Red Team Exercise", description = "A small team attacks a mock enterprise.", topology = true });
        var id = (string)(await Body(created))["id"]!;

        (await admin.PostAsJsonAsync($"/api/admin/scenario-types/{id}/draft/stages", new { model = "fake" })).EnsureSuccessStatusCode();

        var call = TheCall(factory);
        Assert.Null(call.ScenarioId);
        Assert.Equal((300, 40, "stop", "fake-q4", "dev"), (call.InputTokens, call.OutputTokens, call.StopReason, call.Model, call.User));
    }

    [Fact]
    public async Task A_draft_the_model_server_fails_is_recorded_as_an_error()
    {
        using var factory = new ApiFactory();
        using var app = Local(factory, new Upstream(_ => Json("""{"error":"down"}""", HttpStatusCode.InternalServerError)));
        var admin = ApiFactory.SignedIn(app);
        var created = await admin.PostAsJsonAsync("/api/admin/scenario-types", new { name = "Red Team Exercise", description = "A small team attacks a mock enterprise.", topology = true });
        var id = (string)(await Body(created))["id"]!;

        var response = await admin.PostAsJsonAsync($"/api/admin/scenario-types/{id}/draft/stages", new { model = "fake" });

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal("error", TheCall(factory).StopReason);
    }

    private const string DraftedStages = """{ "stages": [ { "title": "Target", "purpose": "What the team attacks." } ], "summaryAfterStage": 0 }""";

    private static async Task<string> NewScenarioType(HttpClient admin)
    {
        var created = await admin.PostAsJsonAsync("/api/admin/scenario-types", new { name = "Red Team Exercise", description = "A small team attacks a mock enterprise.", topology = true });
        return (string)(await Body(created))["id"]!;
    }

    [Fact]
    public async Task A_draft_asks_a_busy_model_server_again()
    {
        using var factory = new ApiFactory();
        var reply = new JsonObject
        {
            ["model"] = "fake-q4", ["usage"] = new JsonObject { ["prompt_tokens"] = 300, ["completion_tokens"] = 40 },
            ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = DraftedStages }, ["finish_reason"] = "stop" })
        }.ToJsonString();
        var upstream = new Upstream(n => n switch
        {
            1 => Json("""{"error":"loading"}""", HttpStatusCode.ServiceUnavailable),
            2 => throw new HttpRequestException("Connection refused"),
            _ => Json(reply)
        });
        using var app = Local(factory, upstream);
        var admin = ApiFactory.SignedIn(app);
        var id = await NewScenarioType(admin);

        (await admin.PostAsJsonAsync($"/api/admin/scenario-types/{id}/draft/stages", new { model = "fake" })).EnsureSuccessStatusCode();

        Assert.Equal(3, upstream.Sent.Count);
        var call = TheCall(factory);
        Assert.Equal((3, "stop", 300), (call.Attempts, call.StopReason, call.InputTokens));
    }

    [Fact]
    public async Task A_draft_does_not_ask_again_after_a_gateway_timeout_or_a_refusal()
    {
        using var factory = new ApiFactory();
        var upstream = new Upstream(n => Json("""{"error":"no"}""", n == 1 ? HttpStatusCode.GatewayTimeout : HttpStatusCode.BadRequest));
        using var app = Local(factory, upstream);
        var admin = ApiFactory.SignedIn(app);
        var id = await NewScenarioType(admin);

        await admin.PostAsJsonAsync($"/api/admin/scenario-types/{id}/draft/stages", new { model = "fake" });
        await admin.PostAsJsonAsync($"/api/admin/scenario-types/{id}/draft/stages", new { model = "fake" });

        Assert.Equal(2, upstream.Sent.Count);
        Assert.All(Calls(factory), c => Assert.Equal((1, "error"), (c.Attempts, c.StopReason)));
    }

    [Fact]
    public async Task A_draft_asks_a_busy_Bedrock_again()
    {
        using var factory = new ApiFactory();
        var bedrock = new Bedrock(_ => [])
        {
            Reply = n => n == 1 ? throw new ThrottlingException("Too many requests.") { StatusCode = HttpStatusCode.TooManyRequests }
                : new ConverseResponse
                {
                    StopReason = StopReason.End_turn,
                    Output = new ConverseOutput { Message = new Message { Role = ConversationRole.Assistant, Content = [new ContentBlock { Text = DraftedStages }] } },
                    Usage = new TokenUsage { InputTokens = 5, OutputTokens = 3 }
                }
        };
        var admin = On(factory, bedrock);
        var id = await NewScenarioType(admin);

        (await admin.PostAsJsonAsync($"/api/admin/scenario-types/{id}/draft/stages", new { model = ModelId })).EnsureSuccessStatusCode();

        Assert.Equal(2, bedrock.Asked.Count);
        Assert.Equal((2, "stop", 5), (TheCall(factory).Attempts, TheCall(factory).StopReason, TheCall(factory).InputTokens));
    }

    // ---- Where the records show ----

    private static async Task<int> ScenarioWithCalls(ApiFactory factory, WebApplicationFactory<Program> app, string user = "dev")
    {
        var id = await CreateScenario(factory.Client(user));
        var agent = ApiFactory.SignedIn(app, user, agent: true);
        agent.DefaultRequestHeaders.Add("X-Scenario", id.ToString());
        for (var n = 0; n < 3; n++)
            (await Chat(agent)).EnsureSuccessStatusCode();
        return id;
    }

    /// <summary>Call 1 has usage, call 2 has none, call 3 is cut off at the output limit after a retry.</summary>
    private static Upstream Three()
    {
        var call = 0;
        return new Upstream(_ => ++call switch
        {
            1 => Streaming(Sse(Chunk(finish: "stop"), UsageChunk, "[DONE]")),
            2 => Streaming(Sse(Chunk(finish: "stop"), "[DONE]")),
            3 => Json("{}", HttpStatusCode.ServiceUnavailable),
            _ => Streaming(Sse(Chunk(finish: "length"), """{"choices":[],"usage":{"prompt_tokens":100,"completion_tokens":50,"prompt_tokens_details":{"cached_tokens":80}}}""", "[DONE]"))
        });
    }

    [Fact]
    public async Task A_scenarios_model_use_adds_up_its_calls()
    {
        using var factory = new ApiFactory();
        using var app = Local(factory, Three());
        var id = await ScenarioWithCalls(factory, app);
        // Another scenario's call, and one for none, are not this scenario's.
        await ScenarioWithCalls(factory, Local(factory, new Upstream(_ => Streaming(Sse(Chunk(finish: "stop"), UsageChunk, "[DONE]")))));

        var use = await factory.Client().GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/model-use");

        Assert.Equal(3, (int)use!["calls"]!);
        Assert.Equal(1, (int)use["retries"]!);
        var model = Assert.Single(use["byModel"]!.AsArray())!;
        Assert.Equal("""{"model":"fake-q4","calls":3,"input":110,"output":55,"cacheRead":80,"cacheWrite":0,"missing":1}""", model.ToJsonString());
        Assert.Equal("""[{"reason":"stop","calls":2},{"reason":"length","calls":1}]""", use["stopReasons"]!.ToJsonString());
    }

    [Fact]
    public async Task Model_use_is_added_up_by_the_database_not_from_every_row()
    {
        using var factory = new ApiFactory();
        using var app = Local(factory, Three());
        var id = await ScenarioWithCalls(factory, app);
        var sql = new List<string>();
        var options = new DbContextOptionsBuilder<BuilderDb>().UseSqlite($"Data Source={factory.Database}")
            .LogTo(sql.Add, [Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuted]).Options;
        await using var db = new BuilderDb(options);

        var use = await Endpoints.Scenarios.ModelUseView.Of(db.ModelCalls.AsNoTracking().Where(c => c.ScenarioId == id), CancellationToken.None);

        // Two queries, each grouped: one row a model and one a stop reason, however many calls there are.
        Assert.Equal(2, sql.Count);
        Assert.All(sql, q => Assert.Contains("GROUP BY", q));
        Assert.Contains("\"model\"", sql[0]);
        Assert.Contains("\"stop_reason\"", sql[1]);
        Assert.Equal((3, 1), (use.Calls, use.Retries));
        Assert.Equal(new Endpoints.Scenarios.ModelUseByModel("fake-q4", 3, 110, 55, 80, 0, 1), Assert.Single(use.ByModel));
        Assert.Equal([new("stop", 2), new Endpoints.Scenarios.StopReasonCount("length", 1)], use.StopReasons);
    }

    [Fact]
    public async Task A_scenario_with_no_calls_has_empty_model_use_and_an_unknown_one_is_404()
    {
        using var factory = new ApiFactory();
        var client = factory.Client();
        var id = await CreateScenario(client);

        var use = await client.GetFromJsonAsync<JsonObject>($"/api/scenarios/{id}/model-use");
        var missing = await client.GetAsync("/api/scenarios/9999/model-use");

        Assert.Equal("""{"calls":0,"retries":0,"byModel":[],"stopReasons":[]}""", use!.ToJsonString());
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("SCENARIO_UNKNOWN", await Code(missing));
    }

    [Fact]
    public async Task Members_read_a_scenarios_model_use_and_anyone_else_gets_the_404_of_a_missing_scenario()
    {
        using var factory = new ApiFactory { Local = true, Roles = new() { ["ro"] = [AppRoles.RangeOperator], ["pat"] = [], ["eve"] = [] } };
        using var app = Local(factory, Three());
        var id = await ScenarioWithCalls(factory, app, "lee");
        (await factory.Client("lee").PutAsJsonAsync($"/api/scenarios/{id}/members/pat", new { role = "Participant" })).EnsureSuccessStatusCode();
        var path = $"/api/scenarios/{id}/model-use";

        // Its owner, a member who only reads it, and those who see every scenario.
        foreach (var user in new[] { "lee", "pat", "ro", "dev" })
            Assert.Equal(3, (int)(await factory.Client(user).GetFromJsonAsync<JsonObject>(path))!["calls"]!);

        var refused = await factory.Client("eve").GetAsync(path);
        var unknown = await factory.Client("eve").GetAsync("/api/scenarios/9999/model-use");
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.Equal((await unknown.Content.ReadAsStringAsync()).Replace("9999", id.ToString()), await refused.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Administrators_read_the_totals_across_scenarios_and_nobody_else_does()
    {
        using var factory = new ApiFactory { Local = true, Roles = new() { ["ro"] = [AppRoles.RangeOperator] } };
        using var app = Local(factory, new Upstream(_ => Streaming(Sse(Chunk(finish: "stop"), UsageChunk, "[DONE]"))));
        await ScenarioWithCalls(factory, app, "lee");
        await ScenarioWithCalls(factory, app, "dev");
        (await Chat(ApiFactory.SignedIn(app, "dev"))).EnsureSuccessStatusCode();   // for no scenario

        var use = await factory.Client("dev").GetFromJsonAsync<JsonObject>("/api/admin/model-use");

        Assert.Equal(7, (int)use!["calls"]!);
        Assert.Equal("""[{"model":"fake-q4","calls":7,"input":70,"output":35,"cacheRead":0,"cacheWrite":0,"missing":0}]""", use["byModel"]!.ToJsonString());
        Assert.Equal("""[{"reason":"stop","calls":7}]""", use["stopReasons"]!.ToJsonString());
        foreach (var other in new[] { factory.Client("lee"), factory.Client("ro"), factory.Client("dev", agent: true) })
        {
            var refused = await other.GetAsync("/api/admin/model-use");
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal("NOT_ADMIN", await Code(refused));
        }
    }

    [Fact]
    public async Task The_table_is_made_in_a_file_from_before_it()
    {
        using var factory = new ApiFactory();
        using var app = Local(factory, new Upstream(_ => Streaming(Sse(Chunk(finish: "stop"), UsageChunk, "[DONE]"))));
        (await Chat(ApiFactory.SignedIn(app))).EnsureSuccessStatusCode();
        using (var scope = factory.Services.CreateScope())
            scope.ServiceProvider.GetRequiredService<BuilderDb>().Database.ExecuteSqlRaw("""DROP TABLE "model_calls";""");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        // A second start on that file, as after an upgrade.
        using var later = new ApiFactory(factory.Database);
        using var again = Local(later, new Upstream(_ => Streaming(Sse(Chunk(finish: "stop"), UsageChunk, "[DONE]"))));
        (await Chat(ApiFactory.SignedIn(again))).EnsureSuccessStatusCode();

        Assert.Equal(10, TheCall(later).InputTokens);
    }
}
