// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Tests;

/// <summary>Model:Method = bedrock: the agent still speaks the OpenAI shape, and the API speaks Converse.</summary>
public class BedrockTests
{
    private const string ModelId = "us.anthropic.claude-sonnet-5-5";

    /// <summary>Stands in for Bedrock: keeps what it was sent, and answers with the reply or the events it was given, or fails.</summary>
    private sealed class Bedrock : IBedrockModel
    {
        public ConverseRequest? Asked { get; private set; }
        public ConverseStreamRequest? Streamed { get; private set; }
        public ConverseResponse Reply { get; init; } = new();
        public object[] Events { get; init; } = [];
        public Exception? Fails { get; init; }
        public Exception? FailsMidway { get; init; }

        public Task<ConverseResponse> Converse(ConverseRequest request, CancellationToken ct)
        {
            Asked = request;
            return Fails is null ? Task.FromResult(Reply) : Task.FromException<ConverseResponse>(Fails);
        }

        public async IAsyncEnumerable<object> ConverseStream(ConverseStreamRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            Streamed = request;
            await Task.Yield();
            if (Fails is not null) throw Fails;
            foreach (var e in Events)
                yield return e;
            if (FailsMidway is not null) throw FailsMidway;
        }
    }

    private static HttpClient On(ApiFactory factory, Bedrock bedrock) =>
        ApiFactory.SignedIn(factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Model:Method", "bedrock");
            b.UseSetting("Model:Bedrock:Model", ModelId);
            b.ConfigureTestServices(s => s.Replace(ServiceDescriptor.Singleton<IBedrockModel>(bedrock)));
        }));

    private static JsonObject Body(bool stream = true) => JsonNode.Parse($$"""
        {
          "model": "{{ModelId}}", "stream": {{(stream ? "true" : "false")}}, "stream_options": { "include_usage": true },
          "max_tokens": 8192, "temperature": 0.2,
          "messages": [
            { "role": "system", "content": "Be brief." },
            { "role": "user", "content": "Weather in two cities?" },
            { "role": "assistant", "content": null, "tool_calls": [
              { "id": "a", "type": "function", "function": { "name": "weather", "arguments": "{\"city\":\"Erie\",\"days\":2}" } },
              { "id": "b", "type": "function", "function": { "name": "weather", "arguments": "{\"city\":\"Akron\"}" } } ] },
            { "role": "tool", "tool_call_id": "a", "content": "Snow" },
            { "role": "tool", "tool_call_id": "b", "content": "" }
          ],
          "tools": [ { "type": "function", "function": { "name": "weather", "description": "The weather",
            "parameters": { "type": "object", "properties": { "city": { "type": "string" } }, "required": ["city"] } } } ]
        }
        """)!.AsObject();

    private static List<JsonObject> Chunks(string sse) =>
        [.. sse.Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Select(e => e["data: ".Length..]).Where(d => d != "[DONE]").Select(d => JsonNode.Parse(d)!.AsObject())];

    [Fact]
    public void A_chat_completions_request_becomes_a_converse_request()
    {
        var request = BedrockChat.ToConverse(Body(), ModelId, 16000);

        Assert.Equal(ModelId, request.ModelId);
        Assert.Equal("Be brief.", Assert.Single(request.System).Text);
        // user, assistant (two tool calls), user (both results in one message: Converse wants roles to alternate)
        Assert.Equal([ConversationRole.User, ConversationRole.Assistant, ConversationRole.User], request.Messages.Select(m => m.Role));
        var calls = request.Messages[1].Content;
        Assert.Equal(["a", "b"], calls.Select(c => c.ToolUse.ToolUseId));
        Assert.Equal("Erie", calls[0].ToolUse.Input.AsDictionary()["city"].AsString());
        Assert.Equal(2, calls[0].ToolUse.Input.AsDictionary()["days"].AsInt());
        var results = request.Messages[2].Content;
        Assert.Equal(["a", "b"], results.Select(r => r.ToolResult.ToolUseId));
        Assert.Equal("Snow", results[0].ToolResult.Content[0].Text);
        Assert.Equal("(nothing)", results[1].ToolResult.Content[0].Text);   // Converse rejects blank text
        var tool = Assert.Single(request.ToolConfig.Tools).ToolSpec;
        Assert.Equal("weather", tool.Name);
        Assert.Equal("object", tool.InputSchema.Json.AsDictionary()["type"].AsString());
        Assert.Null(request.ToolConfig.ToolChoice);
        // The agent asked for 8192; the floor wins. Sampling settings are not passed on: the model rejects them.
        Assert.Equal(16000, request.InferenceConfig.MaxTokens);
        Assert.Equal(0f, request.InferenceConfig.Temperature);
    }

    [Fact]
    public async Task A_stream_comes_back_as_openai_chunks()
    {
        using var factory = new ApiFactory();
        var bedrock = new Bedrock
        {
            Events =
            [
                new MessageStartEvent { Role = ConversationRole.Assistant },
                new ContentBlockDeltaEvent { ContentBlockIndex = 0, Delta = new ContentBlockDelta { Text = "Checking" } },
                new ContentBlockDeltaEvent { ContentBlockIndex = 0, Delta = new ContentBlockDelta { Text = " now." } },
                new ContentBlockStopEvent { ContentBlockIndex = 0 },
                new ContentBlockStartEvent { ContentBlockIndex = 1, Start = new ContentBlockStart { ToolUse = new ToolUseBlockStart { ToolUseId = "t1", Name = "weather" } } },
                new ContentBlockDeltaEvent { ContentBlockIndex = 1, Delta = new ContentBlockDelta { ToolUse = new ToolUseBlockDelta { Input = "{\"city\":" } } },
                new ContentBlockDeltaEvent { ContentBlockIndex = 1, Delta = new ContentBlockDelta { ToolUse = new ToolUseBlockDelta { Input = "\"Erie\"}" } } },
                new ContentBlockStartEvent { ContentBlockIndex = 2, Start = new ContentBlockStart { ToolUse = new ToolUseBlockStart { ToolUseId = "t2", Name = "weather" } } },
                new ContentBlockDeltaEvent { ContentBlockIndex = 2, Delta = new ContentBlockDelta { ToolUse = new ToolUseBlockDelta { Input = "{}" } } },
                new MessageStopEvent { StopReason = StopReason.Tool_use },
                new ConverseStreamMetadataEvent { Usage = new TokenUsage { InputTokens = 30, OutputTokens = 12, TotalTokens = 42 } }
            ]
        };

        var response = await On(factory, bedrock).PostAsJsonAsync("/api/model/chat/completions", Body());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("text/event-stream", response.Content.Headers.ContentType!.ToString());
        var sse = await response.Content.ReadAsStringAsync();
        Assert.EndsWith("data: [DONE]\n\n", sse);
        var chunks = Chunks(sse);
        Assert.Equal(ModelId, bedrock.Streamed!.ModelId);
        Assert.All(chunks, c => Assert.Equal(ModelId, (string)c["model"]!));
        var deltas = chunks.Where(c => c["choices"]!.AsArray().Count > 0).Select(c => c["choices"]![0]!).ToList();
        Assert.Equal("assistant", (string)deltas[0]["delta"]!["role"]!);
        Assert.Equal("Checking now.", string.Concat(deltas.Select(d => (string?)d["delta"]!["content"])));
        var calls = deltas.SelectMany(d => d["delta"]!["tool_calls"]?.AsArray().ToList() ?? []).ToList();
        Assert.Equal(["t1", "t2"], calls.Where(c => c!["id"] is not null).Select(c => (string)c!["id"]!));
        Assert.Equal("{\"city\":\"Erie\"}", string.Concat(calls.Where(c => (int)c!["index"]! == 0).Select(c => (string)c!["function"]!["arguments"]!)));
        Assert.Equal("{}", string.Concat(calls.Where(c => (int)c!["index"]! == 1).Select(c => (string)c!["function"]!["arguments"]!)));
        Assert.Equal("tool_calls", (string)deltas[^1]["finish_reason"]!);
        var usage = chunks[^1]["usage"]!;
        Assert.Equal(30, (int)usage["prompt_tokens"]!);
        Assert.Equal(12, (int)usage["completion_tokens"]!);
    }

    [Fact]
    public async Task A_whole_reply_comes_back_as_a_chat_completion()
    {
        using var factory = new ApiFactory();
        var bedrock = new Bedrock
        {
            Reply = new ConverseResponse
            {
                StopReason = StopReason.Max_tokens,
                Output = new ConverseOutput { Message = new Message { Role = ConversationRole.Assistant, Content = [new ContentBlock { Text = "Cut sho" }] } },
                Usage = new TokenUsage { InputTokens = 5, OutputTokens = 3, TotalTokens = 8 }
            }
        };

        var completion = await (await On(factory, bedrock).PostAsJsonAsync("/api/model/chat/completions", Body(stream: false))).Content.ReadFromJsonAsync<JsonObject>();

        var choice = completion!["choices"]![0]!;
        Assert.Equal("Cut sho", (string)choice["message"]!["content"]!);
        Assert.Equal("length", (string)choice["finish_reason"]!);
        Assert.Equal(8, (int)completion["usage"]!["total_tokens"]!);
    }

    [Fact]
    public async Task What_bedrock_refuses_is_an_error_with_its_status()
    {
        using var factory = new ApiFactory();
        var bedrock = new Bedrock { Fails = new AmazonBedrockRuntimeException("You don't have access to the model.") { StatusCode = HttpStatusCode.Forbidden } };

        var response = await On(factory, bedrock).PostAsJsonAsync("/api/model/chat/completions", Body());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var message = (string)(await response.Content.ReadFromJsonAsync<JsonObject>())!["error"]!["message"]!;
        Assert.Contains("AWS Bedrock (us-east-1)", message);
        Assert.Contains("You don't have access to the model.", message);
    }

    [Fact]
    public async Task A_failure_midway_is_sent_as_an_error_event()
    {
        using var factory = new ApiFactory();
        var bedrock = new Bedrock
        {
            Events = [new ContentBlockDeltaEvent { ContentBlockIndex = 0, Delta = new ContentBlockDelta { Text = "Half" } }],
            FailsMidway = new AmazonBedrockRuntimeException("The model stream broke.")
        };

        var sse = await (await On(factory, bedrock).PostAsJsonAsync("/api/model/chat/completions", Body())).Content.ReadAsStringAsync();

        var chunks = Chunks(sse);
        Assert.Contains("The model stream broke.", (string)chunks[^1]["error"]!["message"]!);
        Assert.EndsWith("data: [DONE]\n\n", sse);
    }

    [Fact]
    public async Task Only_the_configured_model_is_offered()
    {
        using var factory = new ApiFactory();
        var client = On(factory, new Bedrock());

        var list = await client.GetFromJsonAsync<JsonObject>("/api/model/models");
        var model = Assert.Single(list!["data"]!.AsArray())!;
        Assert.Equal(ModelId, (string)model["id"]!);
        Assert.Equal(200000, (int)model["context_window"]!);

        var other = Body();
        other["model"] = "fake";
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/model/chat/completions", other)).StatusCode);
    }
}
