// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json;
using System.Text.Json.Nodes;
using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;
using Amazon.Runtime.Documents;
using MissionControl.Api.Domain;

namespace MissionControl.Api.Infrastructure;

/// <summary>
/// Between the OpenAI chat-completions shape the agent speaks and Bedrock's Converse API: a request in, and the reply
/// out whole or as the chunks of a stream. Nothing here calls anything.
/// </summary>
public static class BedrockChat
{
    /// <summary>
    /// The Converse request for an OpenAI chat-completions body. Sampling settings (temperature, top_p) are left
    /// out: current Claude models on Bedrock reject them. Tool choice is always the model's own. With
    /// <paramref name="cachePoint"/>, a cache point follows the system prompt and another the tools: both are the same
    /// on every turn of a conversation, so each turn after the first reads them from the cache.
    /// </summary>
    public static ConverseRequest ToConverse(JsonObject body, string modelId, int leastMaxTokens, bool cachePoint = false)
    {
        var request = new ConverseRequest { ModelId = modelId, Messages = [], InferenceConfig = new InferenceConfiguration() };
        var system = new List<SystemContentBlock>();

        foreach (var message in (body["messages"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var role = Text(message["role"]);
            switch (role)
            {
                case "system" or "developer":
                    if (TextOf(message["content"]) is { Length: > 0 } instructions)
                        system.Add(new SystemContentBlock { Text = instructions });
                    break;
                case "assistant":
                    var said = new List<ContentBlock>();
                    if (TextOf(message["content"]) is { Length: > 0 } words)
                        said.Add(new ContentBlock { Text = words });
                    foreach (var call in (message["tool_calls"] as JsonArray ?? []).OfType<JsonObject>())
                        said.Add(new ContentBlock
                        {
                            ToolUse = new ToolUseBlock
                            {
                                ToolUseId = Text(call["id"]),
                                Name = Text(call["function"]?["name"]),
                                Input = Arguments(Text(call["function"]?["arguments"]))
                            }
                        });
                    Append(request.Messages, ConversationRole.Assistant, said);
                    break;
                case "tool":
                    Append(request.Messages, ConversationRole.User,
                    [
                        new ContentBlock
                        {
                            ToolResult = new ToolResultBlock
                            {
                                ToolUseId = Text(message["tool_call_id"]),
                                Content = [new ToolResultContentBlock { Text = TextOf(message["content"]) is { Length: > 0 } result ? result : "(nothing)" }]
                            }
                        }
                    ]);
                    break;
                default:
                    if (TextOf(message["content"]) is { Length: > 0 } asked)
                        Append(request.Messages, ConversationRole.User, [new ContentBlock { Text = asked }]);
                    break;
            }
        }
        if (system.Count > 0)
        {
            if (cachePoint)
                system.Add(new SystemContentBlock { CachePoint = CachePoint() });
            request.System = system;
        }

        var tools = (body["tools"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(t => t["function"] as JsonObject).OfType<JsonObject>()
            .Select(f => new Tool
            {
                ToolSpec = new ToolSpecification
                {
                    Name = Text(f["name"]),
                    Description = Text(f["description"]) is { Length: > 0 } d ? d : null,
                    InputSchema = new ToolInputSchema { Json = ToDocument(f["parameters"] ?? new JsonObject { ["type"] = "object" }) }
                }
            }).ToList();
        if (tools.Count > 0)
        {
            if (cachePoint)
                tools.Add(new Tool { CachePoint = CachePoint() });
            request.ToolConfig = new ToolConfiguration { Tools = tools };
        }

        var asksFor = Number(body["max_completion_tokens"]) ?? Number(body["max_tokens"]) ?? 0;
        request.InferenceConfig.MaxTokens = Math.Max(asksFor, leastMaxTokens);
        var stop = body["stop"] switch
        {
            JsonArray many => many.Select(Text).Where(s => s.Length > 0).ToList(),
            JsonValue one when Text(one) is { Length: > 0 } s => [s],
            _ => []
        };
        if (stop.Count > 0)
            request.InferenceConfig.StopSequences = stop;
        return request;
    }

    public static ConverseStreamRequest ToConverseStream(JsonObject body, string modelId, int leastMaxTokens, bool cachePoint = false)
    {
        var whole = ToConverse(body, modelId, leastMaxTokens, cachePoint);
        return new ConverseStreamRequest
        {
            ModelId = whole.ModelId, Messages = whole.Messages, System = whole.System,
            ToolConfig = whole.ToolConfig, InferenceConfig = whole.InferenceConfig
        };
    }

    /// <summary>A whole reply as an OpenAI chat completion.</summary>
    public static JsonObject Completion(ConverseResponse response, string id, string model)
    {
        var blocks = response.Output?.Message?.Content ?? [];
        var message = new JsonObject { ["role"] = "assistant" };
        var text = string.Concat(blocks.Where(b => b.Text is not null).Select(b => b.Text));
        message["content"] = text.Length > 0 ? text : null;
        var calls = new JsonArray(blocks.Where(b => b.ToolUse is not null).Select(b => (JsonNode)new JsonObject
        {
            ["id"] = b.ToolUse.ToolUseId,
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = b.ToolUse.Name, ["arguments"] = (ToJson(b.ToolUse.Input) ?? new JsonObject()).ToJsonString() }
        }).ToArray());
        if (calls.Count > 0)
            message["tool_calls"] = calls;
        var completion = new JsonObject
        {
            ["id"] = id, ["object"] = "chat.completion", ["created"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), ["model"] = model,
            ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["message"] = message, ["finish_reason"] = Finish(response.StopReason) })
        };
        if (UsageOf(response.Usage) is { } usage)
            completion["usage"] = Usage(usage);
        return completion;
    }

    /// <summary>
    /// Turns a Converse stream's events into OpenAI chat-completion chunks, one event at a time. The model's
    /// reasoning, when it sends any, is not passed on: the OpenAI shape has no place for it. It keeps the stream's
    /// stop reason and usage for the call's record, whether or not the caller asked for usage.
    /// </summary>
    public sealed class Chunks(string id, string model, bool withUsage)
    {
        private readonly long _created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        private readonly Dictionary<int, int> _calls = [];   // content block index -> tool call index

        /// <summary>Why the model stopped, once it has said; and what Bedrock counted, once it has sent its metadata.</summary>
        public string? Stopped { get; private set; }
        public ModelUsage? Counted { get; private set; }

        public JsonObject First() => Chunk(new JsonObject { ["role"] = "assistant", ["content"] = "" }, null);

        /// <summary>The chunk for an event, or null when it has nothing to say.</summary>
        public JsonObject? For(object streamEvent)
        {
            switch (streamEvent)
            {
                case ContentBlockStartEvent { Start.ToolUse: { } start } e:
                    var index = _calls[e.ContentBlockIndex] = _calls.Count;
                    return Chunk(new JsonObject
                    {
                        ["tool_calls"] = new JsonArray(new JsonObject
                        {
                            ["index"] = index, ["id"] = start.ToolUseId, ["type"] = "function",
                            ["function"] = new JsonObject { ["name"] = start.Name, ["arguments"] = "" }
                        })
                    }, null);
                case ContentBlockDeltaEvent { Delta.Text: { Length: > 0 } text }:
                    return Chunk(new JsonObject { ["content"] = text }, null);
                case ContentBlockDeltaEvent { Delta.ToolUse.Input: { Length: > 0 } input } e when _calls.TryGetValue(e.ContentBlockIndex, out var call):
                    return Chunk(new JsonObject
                    {
                        ["tool_calls"] = new JsonArray(new JsonObject { ["index"] = call, ["function"] = new JsonObject { ["arguments"] = input } })
                    }, null);
                case MessageStopEvent stop:
                    Stopped = Finish(stop.StopReason);
                    return Chunk(new JsonObject(), Stopped);
                case ConverseStreamMetadataEvent { Usage: { } usage }:
                    Counted = UsageOf(usage);
                    if (!withUsage)
                        return null;
                    var last = Chunk(null, null);
                    last["usage"] = Usage(Counted!);
                    return last;
                default:
                    return null;
            }
        }

        private JsonObject Chunk(JsonObject? delta, string? finish) => new()
        {
            ["id"] = id, ["object"] = "chat.completion.chunk", ["created"] = _created, ["model"] = model,
            ["choices"] = delta is null ? new JsonArray() : new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = delta, ["finish_reason"] = finish })
        };
    }

    /// <summary>Why the model stopped, in OpenAI's words.</summary>
    public static string Finish(StopReason? reason) => reason?.Value switch
    {
        "tool_use" => "tool_calls",
        "max_tokens" or "model_context_window_exceeded" => "length",
        "content_filtered" or "guardrail_intervened" or "refusal" => "content_filter",
        _ => "stop"
    };

    /// <summary>
    /// Bedrock's counts. Converse counts what was read from and written to the cache apart from the rest of the input;
    /// here, as in the OpenAI shape, the input is all of it, and the two cache counts are parts of it.
    /// </summary>
    public static ModelUsage? UsageOf(TokenUsage? usage) => usage is null ? null
        : new ModelUsage(usage.InputTokens + usage.CacheReadInputTokens + usage.CacheWriteInputTokens, usage.OutputTokens,
            usage.CacheReadInputTokens, usage.CacheWriteInputTokens);

    private static JsonObject Usage(ModelUsage usage)
    {
        var (input, output) = (usage.Input ?? 0, usage.Output ?? 0);
        var json = new JsonObject { ["prompt_tokens"] = input, ["completion_tokens"] = output, ["total_tokens"] = input + output };
        if (usage.CacheRead > 0 || usage.CacheWrite > 0)
            json["prompt_tokens_details"] = new JsonObject { ["cached_tokens"] = usage.CacheRead ?? 0, ["cache_write_tokens"] = usage.CacheWrite ?? 0 };
        return json;
    }

    private static CachePointBlock CachePoint() => new() { Type = CachePointType.Default };

    /// <summary>Adds blocks to the conversation; Converse wants roles to alternate, so a second message from one role joins the first.</summary>
    private static void Append(List<Message> messages, ConversationRole role, List<ContentBlock> blocks)
    {
        if (blocks.Count == 0)
            return;
        if (messages.Count > 0 && messages[^1].Role == role)
            messages[^1].Content.AddRange(blocks);
        else
            messages.Add(new Message { Role = role, Content = blocks });
    }

    private static string Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    private static int? Number(JsonNode? node) => node is JsonValue v && v.TryGetValue<int>(out var n) ? n : null;

    /// <summary>A message's content as text: a string, or the text parts of a list. Blank is nothing: Converse rejects blank text.</summary>
    private static string TextOf(JsonNode? content)
    {
        var text = content switch
        {
            JsonArray parts => string.Join("\n", parts.OfType<JsonObject>().Where(p => Text(p["type"]) == "text").Select(p => Text(p["text"]))),
            _ => Text(content)
        };
        return string.IsNullOrWhiteSpace(text) ? "" : text;
    }

    /// <summary>A tool call's arguments, which OpenAI carries as a JSON string; anything unreadable is no arguments.</summary>
    private static Document Arguments(string json)
    {
        try
        {
            return ToDocument(JsonNode.Parse(json) as JsonObject ?? new JsonObject());
        }
        catch (JsonException)
        {
            return ToDocument(new JsonObject());
        }
    }

    public static Document ToDocument(JsonNode? node) => node switch
    {
        JsonObject o => new Document(o.ToDictionary(p => p.Key, p => ToDocument(p.Value))),
        JsonArray a => new Document(a.Select(ToDocument).ToList()),
        JsonValue v when v.TryGetValue<bool>(out var b) => new Document(b),
        JsonValue v when v.TryGetValue<string>(out var s) => new Document(s),
        JsonValue v when v.TryGetValue<long>(out var l) => l is >= int.MinValue and <= int.MaxValue ? new Document((int)l) : new Document(l),
        JsonValue v when v.TryGetValue<double>(out var d) => new Document(d),
        _ => new Document()
    };

    public static JsonNode? ToJson(Document document)
    {
        if (document.IsNull()) return null;
        if (document.IsDictionary()) return new JsonObject(document.AsDictionary().Select(p => KeyValuePair.Create(p.Key, ToJson(p.Value))));
        if (document.IsList()) return new JsonArray([.. document.AsList().Select(ToJson)]);
        if (document.IsBool()) return document.AsBool();
        if (document.IsString()) return document.AsString();
        if (document.IsInt()) return document.AsInt();
        if (document.IsLong()) return document.AsLong();
        if (document.IsDouble()) return document.AsDouble();
        return null;
    }
}
