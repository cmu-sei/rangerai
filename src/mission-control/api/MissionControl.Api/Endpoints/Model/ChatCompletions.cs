// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Amazon.Runtime;
using Microsoft.Extensions.Options;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Model;

/// <summary>
/// POST /model/chat/completions — the only path from the agent to the model. The agent speaks the OpenAI shape either
/// way. For a local model the request is relayed as it is, with the server's key added, and the answer streams
/// through. For Bedrock it is turned into a Converse call and the answer is turned back, chunk by chunk.
/// Errors keep the OpenAI shape, so the agent reports them as the model's.
/// </summary>
public class ChatCompletionsEndpoint : IEndpoint
{
    public const string Client = "models";

    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/model/chat/completions", async (HttpContext http, IOptions<ModelOptions> options, IHttpClientFactory clients, IBedrockModel bedrock) =>
        {
            var ct = http.RequestAborted;
            if (await JsonNode.ParseAsync(http.Request.Body, cancellationToken: ct) is not JsonObject body)
                return Error(StatusCodes.Status400BadRequest, "The request body must be a JSON object.");
            var name = body["model"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
            var model = options.Value;
            if (name != model.Name)
                return Error(StatusCodes.Status404NotFound, $"No model named '{name}'. Configured: {model.Name}.");

            return model.IsBedrock ? await OnBedrock(body, model, bedrock, ct) : await OnLocal(body, model, clients, ct);
        }).Requires(Need.UseModel).WithTags(tag);

    private static async Task<IResult> OnLocal(JsonObject body, ModelOptions model, IHttpClientFactory clients, CancellationToken ct)
    {
        var local = model.Local;
        var request = new HttpRequestMessage(HttpMethod.Post, local.ChatCompletionsUrl)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrEmpty(local.ApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", local.ApiKey);

        try
        {
            var upstream = await clients.CreateClient(Client).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            return new Relay(upstream);
        }
        catch (HttpRequestException e)
        {
            return Error(StatusCodes.Status502BadGateway, $"Can't reach the model server at {local.Url}: {e.Message}");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return Error(StatusCodes.Status504GatewayTimeout,
                $"The model server at {local.Url} didn't answer within {model.TimeoutMinutes} minutes.");
        }
    }

    private static async Task<IResult> OnBedrock(JsonObject body, ModelOptions model, IBedrockModel bedrock, CancellationToken ct)
    {
        var id = $"chatcmpl-{Guid.NewGuid():N}";
        var streamed = body["stream"] is JsonValue sv && sv.TryGetValue<bool>(out var on) && on;
        var withUsage = body["stream_options"]?["include_usage"] is JsonValue uv && uv.TryGetValue<bool>(out var usage) && usage;
        IAsyncEnumerator<object>? events = null;
        try
        {
            if (!streamed)
            {
                var whole = await bedrock.Converse(BedrockChat.ToConverse(body, model.Bedrock.Model, model.Bedrock.MaxTokens), ct);
                return Results.Json(BedrockChat.Completion(whole, id, model.Name));
            }

            // The first event is read before anything is sent, so a refused call is still an error with a status.
            events = bedrock.ConverseStream(BedrockChat.ToConverseStream(body, model.Bedrock.Model, model.Bedrock.MaxTokens), ct).GetAsyncEnumerator(ct);
            var any = await events.MoveNextAsync();
            return new Stream(events, any, new BedrockChat.Chunks(id, model.Name, withUsage));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            if (events is not null) await events.DisposeAsync();
            return Error(StatusCodes.Status504GatewayTimeout, $"AWS Bedrock ({model.Bedrock.Region}) didn't answer within {model.TimeoutMinutes} minutes.");
        }
        catch (Exception e) when (e is AmazonServiceException or AmazonClientException or HttpRequestException)
        {
            if (events is not null) await events.DisposeAsync();
            // Bedrock's own 4xx (a bad request, no access to the model, throttling) keeps its status; anything else is a bad gateway.
            var status = e is AmazonServiceException { StatusCode: var code } && (int)code is >= 400 and < 500 ? (int)code : StatusCodes.Status502BadGateway;
            return Error(status, $"AWS Bedrock ({model.Bedrock.Region}) failed: {e.Message}");
        }
    }

    private static IResult Error(int status, string message) => Results.Json(new { error = new { message } }, statusCode: status);

    /// <summary>Copies the upstream status, content type and body to the caller, chunk by chunk.</summary>
    private sealed class Relay(HttpResponseMessage upstream) : IResult
    {
        public async Task ExecuteAsync(HttpContext http)
        {
            using (upstream)
            {
                http.Response.StatusCode = (int)upstream.StatusCode;
                if (upstream.Content.Headers.ContentType is { } type)
                    http.Response.ContentType = type.ToString();
                await using var stream = await upstream.Content.ReadAsStreamAsync(http.RequestAborted);
                await stream.CopyToAsync(http.Response.Body, http.RequestAborted);
            }
        }
    }

    /// <summary>Sends a Converse stream as OpenAI server-sent events, each as it arrives. A failure midway is sent as an error event.</summary>
    private sealed class Stream(IAsyncEnumerator<object> events, bool any, BedrockChat.Chunks chunks) : IResult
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

            await using (events)
            {
                try
                {
                    await Send(chunks.First().ToJsonString());
                    while (any)
                    {
                        if (chunks.For(events.Current) is { } chunk)
                            await Send(chunk.ToJsonString());
                        any = await events.MoveNextAsync();
                    }
                }
                catch (Exception e) when (e is AmazonServiceException or AmazonClientException or HttpRequestException or IOException
                    || (e is OperationCanceledException && !ct.IsCancellationRequested))
                {
                    await Send(new JsonObject { ["error"] = new JsonObject { ["message"] = $"AWS Bedrock stopped answering: {e.Message}" } }.ToJsonString());
                }
                await Send("[DONE]");
            }
        }
    }
}
